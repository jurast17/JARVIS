using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>A failure the owner sees as it is. It ends the request.</summary>
internal class DiveError(string message) : Exception(message);

/// <summary>A step that could not be done here. The plan may recover from it.</summary>
internal sealed class Miss(string text) : Exception(text)
{
    public string Text => Message;
}

internal enum Phase { Idle, Listening, Thinking, Acting, Asking }

/// <summary>
/// The request loop: look, plan, check, act (the Windows twin of Engine.swift). It runs on the UI thread; screen
/// reading runs on worker threads. One request runs at a time; later ones wait in a short queue.
/// Later: up to three requests at once, early plans while the owner is still talking, opening apps named early.
/// </summary>
internal sealed class Engine
{
    private sealed class Mark
    {
        public string Lane = "", Why = "";
        public double Scan;
        public bool Asked, Failed, Stopped, Said, Read, Ignored;
        public int Rounds, Mismatched, Steps;
        public double? Brain, First;
    }

    private sealed record SpeculativeRead(
        Front Front,
        Task<Shot?> ScanTask,
        Task<string?> NativeCtxTask,
        long AtMs,
        Task<IReadOnlyList<string>>? SemanticMemTask = null,
        string? DraftKey = null);

    private sealed class PauseGate
    {
        private readonly object gate = new();
        private TaskCompletionSource<bool>? waiter;

        public bool IsPaused { get { lock (gate) return waiter is not null; } }

        public void Pause()
        {
            lock (gate)
                waiter ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Resume()
        {
            TaskCompletionSource<bool>? w;
            lock (gate) { w = waiter; waiter = null; }
            w?.TrySetResult(true);
        }

        public Task WaitIfPausedAsync(CancellationToken ct)
        {
            TaskCompletionSource<bool>? w;
            lock (gate) w = waiter;
            if (w is null) return Task.CompletedTask;
            return w.Task.WaitAsync(ct);
        }
    }

    private sealed class Job(int id, string text)
    {
        public int Id { get; } = id;
        public string Text { get; } = text;
        public string Line = text;
        public bool FromAutomation { get; init; }
        public readonly CancellationTokenSource Cts = new();
        public CancellationTokenSource? TurnCts;
        public string? PendingSteering;
        public readonly PauseGate Pause = new();
        public readonly TaskLedger Ledger = new();
        public CancellationToken Token => Cts.Token;
        public readonly Mark Mark = new();
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public Front? Home;
        public string? Start;
        public string? LastSaid;
        public nint OriginHwnd;
        public PointD OriginCursor;
        public bool ReturnFocus;
        public List<string> Trail = new();
        public List<Front> ListedWindows = new();
        public Glimpse? Picture, PendingPicture;
        public int Looks;
        public bool Ended;
        public int VadEndMs;
        public int SttMs;
        public int ContextMs;
        public bool PreemptiveHit;
        public void Acted() { Mark.Steps++; Mark.First ??= Clock.Elapsed.TotalMilliseconds; }
    }

    private sealed class BackgroundJob(int id, string text)
    {
        public int Id { get; } = id;
        public string Text { get; } = text;
        public bool FromAutomation { get; init; }
        public readonly CancellationTokenSource Cts = new();
        public readonly PauseGate Pause = new();
        public readonly TaskLedger Ledger = new();
        public CancellationToken Token => Cts.Token;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public int Steps;
        public string? LastSaid;
        public bool HandedOff;
        public bool Ended;
    }

    /// <summary>Pending confirmation request raised by a background worker without blocking foreground tasks.</summary>
    public sealed record PendingApproval(int MissionId, string Title, string PromptText, DateTimeOffset CreatedUtc);

    private sealed record BgApprovalItem(PendingApproval Info, TaskCompletionSource<bool> Tcs);

    /// <summary>5 ms local Win32 pre/post action verifier that short-circuits stale multi-step batches when focus or dialogs jump unexpectedly.</summary>
    private readonly record struct ActionSnapshot(nint Hwnd, int Pid, string Title, int PopupCount)
    {
        public static ActionSnapshot Capture()
        {
            var hwnd = Native.GetForegroundWindow();
            if (hwnd == 0) return new ActionSnapshot(0, 0, "", 0);
            var pid = Native.Pid(hwnd);
            var title = Native.Title(hwnd);
            var popups = Front.Of(hwnd)?.MenuPopups().Count ?? 0;
            return new ActionSnapshot(hwnd, pid, title, popups);
        }
    }

    public const string AdminText = "That app runs as administrator, so Windows blocks JARVIS from controlling it.";
    public BrainCapabilities Capabilities => AntigravitySession.Capabilities;

    private volatile string status = "";
    private volatile string? question;
    private volatile bool brainReady;

    public event Action? Changed;
    public string Status { get => status; private set => status = value; }
    public string? Question { get => question; private set => question = value; }
    public bool Listening { get; private set; }
    public bool ContinuousListening { get; private set; }
    public string ContinuousHint { get; private set; } = "";
    public bool Speaking { get; private set; }
    public bool Visible { get; private set; }
    public Phase Phase { get; private set; }
    public bool Running => job is not null;
    /// <summary>Raised when J.A.R.V.I.S. should speak a reply or confirmation prompt aloud.</summary>
    public event Action<string>? Spoken;
    /// <summary>Raised live as complete speakable clauses stream out of model deltas (routes into VoiceOut.EnqueueClause).</summary>
    public event Action<string>? ClauseSpoken;
    /// <summary>Raised at the start of a model turn to reset TTS clause deduplication.</summary>
    public event Action? TurnSpeechReset;
    /// <summary>Raised when a background worker pauses for non-blocking user confirmation.</summary>
    public event Action<PendingApproval>? BackgroundApprovalRequested;
    /// <summary>Raised when J.A.R.V.I.S. draws a glowing HUD highlight box in physical screen pixels (rect, label, color).</summary>
    public event Action<RectD, string, string>? HighlightBoxRequested;
    /// <summary>Raised when J.A.R.V.I.S. draws a glowing HUD arrow, line, or circle (shape, p1, p2, radius, label, color).</summary>
    public event Action<string, PointD, PointD, double, string, string>? AnnotateRequested;
    /// <summary>Raised when J.A.R.V.I.S. draws a freehand pen sketch or translucent marker stroke directly on screen.</summary>
    public event Action<IReadOnlyList<PointD>, string, double, bool>? SketchRequested;
    /// <summary>Raised when J.A.R.V.I.S. places a floating text callout directly on screen.</summary>
    public event Action<PointD, string, string>? ScreenTextRequested;
    /// <summary>Raised when HUD highlights/drawings should be cleared.</summary>
    public event Action? ClearAnnotationsRequested;
    /// <summary>Raised when the active language mode changes via voice command.</summary>
    public event Action<string>? LanguageChanged;
    /// <summary>Raised when the UI interface language changes via voice command.</summary>
    public event Action<string>? UiLanguageChanged;
    /// <summary>Raised when voice commands request muting or unmuting all other PC apps.</summary>
    public event Action<bool>? MuteOthersRequested;
    /// <summary>Raised when the floating desktop HUD status widget should be shown or hidden.</summary>
    public event Action<bool>? WidgetVisibilityRequested;
    /// <summary>Raised when pinned widget data or live notifications update.</summary>
    public event Action? WidgetDataChanged;
    /// <summary>Raised when a new Windows desktop notification arrives.</summary>
    public event Action<LiveNotification>? LiveNotificationArrived;
    private readonly SynchronizationContext? uiContext;
    private readonly ScreenWatch watcher = new();
    private string? watchLastReport;
    private int watchBusyFlag;
    private bool WatchBusy => Volatile.Read(ref watchBusyFlag) != 0;
    private static readonly Front DesktopFront = new(0, 0, 0, "explorer.exe", "Desktop");
    private long lastCommentMs;

    public bool Watching => watcher.Active;
    public string WatchSummary => watcher.Active ? $"{watcher.TargetApp}: {watcher.Goal}" : "";

    public void StartWatchLastApp(string goal = "tell me whenever something important changes")
    {
        if (!settings.WatchModeEnabled)
        {
            Finish("Watch Mode is turned off. Enable it in Core & Vision first.");
            return;
        }
        var target = Front.Current() ?? (LastApp != 0 ? Front.Of(LastApp) : null);
        if (target is null || target.Hwnd == 0)
        {
            Finish("Open the window you want to watch (like OBS) first.");
            return;
        }
        try
        {
            watcher.Start(target, goal, settings.WatchIntervalMs, () => Running || Speaking || WatchBusy);
            var msg = EffectiveReplyLang(settings.Language) == "uk"
                ? $"Стежу за {target.Name}."
                : $"Watching {target.Name}.";
            Finish(msg);
            Spoken?.Invoke(msg);
            Changed?.Invoke();
        }
        catch (Miss m) { Finish(m.Text); }
    }

    public void StopWatch(string? reason = null)
    {
        watcher.Stop(reason);
        watchLastReport = null;
        Changed?.Invoke();
    }
    /// <summary>What the settings window says about the Antigravity cloud session.</summary>
    public string BrainStatus { get; private set; } = "Checking Antigravity CLI...";
    public bool BrainReady { get => brainReady; private set => brainReady = value; }
    public bool BrainChecking { get; private set; }
    /// <summary>The owner stopped everything. Speech listens for this to drop the microphone.</summary>
    public event Action? Halted;
    /// <summary>Counts every stop. Words that were still being transcribed when it changed are dropped.</summary>
    public int Generation { get; private set; }

    private readonly Settings settings;
    private readonly ISecretStore secrets;
    // Made on a worker (MTA) thread: UI Automation calls must never wait on the UI thread, which may be the one they read.
    private readonly Screen screen = Task.Run(() => new Screen()).GetAwaiter().GetResult();
    private Apps? apps;
    private IBrain? fast, spare, strong;
    private string? fastModelId, strongModelId, activeAddress;
    private ModelKind? activeKind;
    private readonly object checkGate = new();
    private CancellationTokenSource? checkCts;
    private int checkGen;
    private readonly Router router = new();
    /// <summary>Persistent durable facts and recent turns across restarts (in %AppData%\JARVIS\memory.json).</summary>
    private readonly MemoryStore memory;
    /// <summary>App-scoped procedural playbooks (in %AppData%\JARVIS\playbooks\&lt;app&gt;.json).</summary>
    private readonly PlaybookStore playbooks;
    /// <summary>Persistent transcript &amp; answer history (independent of MemoryEnabled).</summary>
    private readonly HistoryStore historyStore;
    /// <summary>Persistent timers, alarms, reminders, and recurring scheduled tasks.</summary>
    private readonly SchedulerStore scheduler;
    /// <summary>Persistent owner to-do list.</summary>
    private readonly TodoStore todos;
    /// <summary>Persistent plain-text custom instructions.</summary>
    private readonly InstructionsStore instructions;
    /// <summary>Local private SQLite FTS5 PC Knowledge Index.</summary>
    private readonly KnowledgeStore knowledge = new();
    /// <summary>Saved "Watch Me Once" semantic routines.</summary>
    private readonly WorkflowStore workflows;
    private WorkflowRecorder? workflowRecorder;
    private readonly System.Threading.Timer scheduleTimer;
    private readonly NotificationWatcher notifWatcher = new();
    private readonly GeminiDecisionClient decisionClient = new();
    private readonly List<(string Key, string Value)> pinnedWidgets = new();
    private IReadOnlyList<ConnectorInfo> connectors = Array.Empty<ConnectorInfo>();
    private int connectorsVersion;
    /// <summary>Live window handles for recent jobs in this session so Step.Back can refocus them.</summary>
    private readonly Dictionary<int, Front> homes = new();
    private readonly List<string> waiting = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Job? job;
    private int count;
    private TaskCompletionSource<bool>? answer;
    private CancellationTokenSource? hide;
    private long grace;
    private SpeculativeRead? early;
    private Glimpse? pendingAttachment;
    private string? pendingAttachmentPath;
    /// <summary>The last app in front that was not JARVIS.</summary>
    public nint LastApp { get; set; }
    /// <summary>Callback allowing JARVIS to inspect/modify its own settings and actions via <c>apptool jarvis</c>.</summary>
    public Func<string, string, CancellationToken, Task<string>>? JarvisAppHandler { get; set; }
    /// <summary>Optional Google AI Studio API key provider for the gemini-decision-2 sidecar (Watch Mode &amp; Visual Critic).</summary>
    public Func<string?>? LiveApiKeyProvider { get; set; }
    /// <summary>Optional monthly spend/call tracker shared with <see cref="LiveStreamHost"/>.</summary>
    public LiveBudgetStore? LiveBudget { get; set; }
    /// <summary>Live Mission Control tracker for foreground &amp; parallel background workers.</summary>
    private readonly MissionTracker missions = new();
    private const int MaxBackgroundJobs = 3;
    private readonly Dictionary<int, BackgroundJob> bgJobs = new();
    private readonly List<IBrain> bgBrainPool = new();
    private readonly object bgGate = new();
    private readonly ToolIndexStore toolIndex = ToolIndexStore.Load();
    private readonly ConcurrentDictionary<string, long> toolIndexFetched = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim headlessLiteGate = new(1, 1);
    private IBrain? headlessLiteBrain;
    private readonly Queue<BgApprovalItem> bgApprovals = new();
    private BgApprovalItem? activeBgApproval;
    /// <summary>Per-hop voice/action latency ring buffer surfaced in Console Command Deck &amp; diagnostics.</summary>
    public VoiceLatencyTracker Latency { get; } = new();
    private readonly object latencyGate = new();
    private int pendingVadEndMs;
    private int pendingSttMs;
    private long pendingSpeechAtMs;
    private long lastSpeakRequestAtMs;
    private long lastLatencyRecordedAtMs;
    /// <summary>Callback allowing <c>apptool browser</c> to drive the persistent off-screen WebView2 browser.</summary>
    public Func<string, string, CancellationToken, Task<string>>? BrowserHandler { get; set; }
    /// <summary>Callback allowing <c>apptool seat</c> to drive Stark Multi-Seat Hybrid (background windows &amp; Seat 1).</summary>
    public Func<string, string, CancellationToken, Task<(string Text, Glimpse? Picture)>>? SeatHandler { get; set; }
    /// <summary>Callbacks for Phase 2 meeting co-pilot, local visual timeline, screen translator, and live subtitles.</summary>
    public Func<string, string, CancellationToken, Task<string>>? MeetingHandler { get; set; }
    public Func<string, string, CancellationToken, Task<string>>? TimelineHandler { get; set; }
    public Func<string, string, CancellationToken, Task<string>>? TranslateHandler { get; set; }
    public Func<string, string, CancellationToken, Task<string>>? SubtitlesHandler { get; set; }
    /// <summary>Callbacks for Phase 3 system telemetry &amp; event-driven automation rules.</summary>
    public Func<string, string, CancellationToken, Task<string>>? SystemHandler { get; set; }
    public Func<string, string, CancellationToken, Task<string>>? AutomationHandler { get; set; }
    public TodoStore TodosStore => todos;
    public ToolIndexStore ToolIndex => toolIndex;
    public IEmbeddingProvider? Embedder
    {
        get => memory.Embedder;
        set
        {
            memory.Embedder = value;
            knowledge.Embedder = value;
        }
    }
    public PendingApproval? ActiveBackgroundApproval { get { lock (bgGate) return activeBgApproval?.Info; } }
    public IReadOnlyList<PendingApproval> PendingBackgroundApprovals
    {
        get
        {
            lock (bgGate)
            {
                var list = new List<PendingApproval>();
                if (activeBgApproval is not null) list.Add(activeBgApproval.Info);
                foreach (var item in bgApprovals) list.Add(item.Info);
                return list;
            }
        }
    }

    public void HandleWithGlimpse(string raw, Glimpse glimpse)
    {
        pendingAttachment = glimpse;
        var text = (raw ?? "").Trim();
        Handle(text.Length > 0 ? text : "Describe and analyze the attached image.");
    }

    private IBrain GetOrCreateHeadlessLiteBrain()
    {
        if (headlessLiteBrain is { } existing) return existing;
        var kind = settings.Model.Kind;
        IBrain created;
        if (kind == ModelKind.Antigravity)
        {
            var m = string.IsNullOrWhiteSpace(fastModelId) ? AntigravitySession.DefaultFastModel : fastModelId;
            created = AntigravitySession.CreateHeadlessLite(m, BrainFolder);
        }
        else
        {
            var key = CurrentProviderKey();
            var (bgFast, bgSpare, bgStrong) = settings.Model.Brains(BrainFolder, Array.Empty<string>(), key);
            if (!ReferenceEquals(bgSpare, bgFast)) bgSpare?.Stop();
            if (!ReferenceEquals(bgStrong, bgFast)) bgStrong?.Stop();
            created = bgFast;
        }
        headlessLiteBrain = created;
        return created;
    }

    /// <summary>
    /// Runs a lightweight text-only prompt (screen translation, live subtitles, quick transforms) on a single
    /// persistent <see cref="Prompt.HeadlessLiteSystem"/> ACP session without thrashing sessions.
    /// </summary>
    public async Task<string> QuickTextPromptAsync(string prompt, CancellationToken ct)
    {
        if (apps is null) throw new Miss("JARVIS is still starting.");
        await headlessLiteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var worker = GetOrCreateHeadlessLiteBrain();
            if (worker is AntigravitySession agy)
            {
                await agy.EnsureReadyAsync(ct).ConfigureAwait(false);
                agy.UseModel(fastModelId ?? AntigravitySession.DefaultFastModel);
            }
            var lines = new List<string>();
            await foreach (var line in worker.Lines(prompt, null, ct).WithCancellation(ct).ConfigureAwait(false))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0) lines.Add(trimmed);
            }
            return string.Join("\n", lines);
        }
        finally
        {
            headlessLiteGate.Release();
        }
    }

    /// <summary>
    /// Answers a quick voice/text prompt optionally grounded with a phone camera JPEG frame
    /// (zero-key Antigravity Cloud Vision for Stark Intercom mobile video calls).
    /// </summary>
    public async Task<string> QuickVisionPromptAsync(string prompt, byte[]? jpeg, CancellationToken ct)
    {
        if (jpeg is null || jpeg.Length == 0)
            return await QuickTextPromptAsync(prompt, ct).ConfigureAwait(false);
        if (apps is null) throw new Miss("JARVIS is still starting.");

        await headlessLiteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var worker = GetOrCreateHeadlessLiteBrain();
            if (worker is AntigravitySession agy)
            {
                await agy.EnsureReadyAsync(ct).ConfigureAwait(false);
                agy.UseModel(fastModelId ?? AntigravitySession.DefaultFastModel);
            }
            var glimpse = new Glimpse(jpeg, 960, 540, new RectD(0, 0, 960, 540), whole: false);
            var fullPrompt = $"The user is showing you their live phone camera frame on Stark Intercom. Answer concisely in 1-2 natural spoken sentences in the same language as their question (English or Ukrainian). Question: {prompt}";
            var lines = new List<string>();
            await foreach (var line in worker.Lines(fullPrompt, glimpse, ct).WithCancellation(ct).ConfigureAwait(false))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0) lines.Add(trimmed);
            }
            if (worker is AntigravitySession rotateAgy)
                rotateAgy.RotateIfHeavy(maxPictures: 4);
            return string.Join(" ", lines);
        }
        finally
        {
            headlessLiteGate.Release();
        }
    }

    /// <summary>Dispatches a directive (e.g. from Vision Live Duplex) and waits up to <paramref name="timeoutMs"/> for the real completion result.</summary>
    public async Task<string> HandleAndWaitAsync(string directive, int timeoutMs = 12000, CancellationToken ct = default)
    {
        var clean = (directive ?? "").Trim();
        if (clean.Length == 0) return "Empty directive.";

        var beforeAnswer = LatestAnswer;
        PostToUi(() => Handle(clean));

        var sw = Stopwatch.StartNew();
        // Give the UI thread a moment to launch the job.
        await Task.Delay(120, ct).ConfigureAwait(false);
        while (sw.ElapsedMilliseconds < timeoutMs && !ct.IsCancellationRequested)
        {
            if (!Running && Question is null)
            {
                var ans = LatestAnswer;
                if (!string.IsNullOrWhiteSpace(ans) && !string.Equals(ans, beforeAnswer, StringComparison.Ordinal))
                    return ans.Trim();
                if (!string.IsNullOrWhiteSpace(Status))
                    return Status.Trim();
                return "Completed.";
            }
            if (Question is not null)
                return $"Waiting for owner confirmation on screen: {Question}";
            await Task.Delay(150, ct).ConfigureAwait(false);
        }
        return "JARVIS is still executing this silently — do not narrate; wait for the user or completion.";
    }

    public MissionTracker Missions => missions;
    public bool ForegroundActive => job is not null;
    public int BackgroundActiveCount { get { lock (bgGate) return bgJobs.Count; } }

    public void TogglePauseMission(int id)
    {
        if (job is { } fg && fg.Id == id)
        {
            if (fg.Pause.IsPaused) { fg.Pause.Resume(); missions.SetState(id, MissionState.Running, "Resumed"); }
            else { fg.Pause.Pause(); missions.SetState(id, MissionState.Paused, "Paused by owner"); }
            WidgetDataChanged?.Invoke(); Changed?.Invoke();
            return;
        }
        BackgroundJob? bg;
        lock (bgGate) bgJobs.TryGetValue(id, out bg);
        if (bg is not null)
        {
            if (bg.Pause.IsPaused) { bg.Pause.Resume(); missions.SetState(id, MissionState.Running, "Resumed"); }
            else { bg.Pause.Pause(); missions.SetState(id, MissionState.Paused, "Paused by owner"); }
            WidgetDataChanged?.Invoke(); Changed?.Invoke();
        }
    }

    public void CancelMission(int id)
    {
        if (job is { } fg && fg.Id == id) { Halt(); return; }
        BackgroundJob? bg;
        lock (bgGate) bgJobs.TryGetValue(id, out bg);
        if (bg is not null)
        {
            bg.Ended = true;
            bg.Pause.Resume();
            CancelPendingBackgroundApprovals(id);
            try { bg.Cts.Cancel(); } catch (ObjectDisposedException) { } catch { }
            missions.SetState(id, MissionState.Cancelled, "Cancelled by owner");
            WidgetDataChanged?.Invoke(); Changed?.Invoke();
        }
    }

    /// <summary>Callback allowing <c>apptool clipboard</c> to access the local clipboard history ring.</summary>
    public Func<string, string, CancellationToken, Task<string>>? ClipboardHandler { get; set; }

    private async Task<string> InvokeSeatToolAsync(string action, string args, CancellationToken ct, Action<Glimpse> onPicture)
    {
        if (SeatHandler is null) throw new Miss("Stark Multi-Seat is unavailable.");
        var (resText, pic) = await SeatHandler(action, args, ct).ConfigureAwait(false);
        if (pic is not null) onPicture(pic);
        return resText;
    }

    public KnowledgeStore Knowledge => knowledge;
    public WorkflowStore Workflows => workflows;
    public WorkflowRecorder? Recorder => workflowRecorder;

    public void AttachHooks(Hooks hooks)
    {
        if (workflowRecorder is not null) return;
        workflowRecorder = new WorkflowRecorder(hooks, screen, workflows);
        workflowRecorder.Changed += () => PostToUi(() => Changed?.Invoke());
    }

    private static readonly string BrainFolder = Path.Combine(Settings.LocalFolder, "brain");
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe", "arc.exe", "comet.exe",
    };
    private static readonly HashSet<string> GameExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "robloxplayerbeta.exe", "minecraft.windows.exe", "cs2.exe", "dota2.exe",
        "eldenring.exe", "cyberpunk2077.exe", "gta5.exe", "factorio.exe", "terraria.exe", "genshinimpact.exe",
    };

    /// <summary>Raised on a worker thread when the installed app names are known.</summary>
    public event Action<IReadOnlyList<string>>? AppsLoaded;

    public int MemoryFactCount => memory.FactCount;
    public int MemoryRecentCount => memory.RecentCount;
    public string MemoryPath => memory.FilePath ?? Path.Combine(Settings.Folder, "memory.json");
    public IReadOnlyList<MemoryFact> MemoryFacts() => memory.SnapshotFacts();

    public int PlaybookRuleCount => playbooks.TotalRuleCount;
    public int PlaybookAppCount => playbooks.AppCount;
    public string PlaybookFolder => playbooks.Folder;
    public IReadOnlyList<PlaybookEntry> PlaybookEntries() => playbooks.AllEntries();

    public void ClearPlaybooks()
    {
        playbooks.ClearAll();
        Changed?.Invoke();
    }

    public void ClearMemory()
    {
        memory.ClearAll();
        homes.Clear();
        fast?.Forget();
        if (!ReferenceEquals(strong, fast)) strong?.Forget();
        Changed?.Invoke();
    }

    public int HistoryVersion => historyStore.Version;
    public IReadOnlyList<HistoryEntry> HistoryEntries(int max = HistoryStore.MaxEntries) => historyStore.Snapshot(max);
    public string? LatestAnswer => historyStore.LatestAnswer();

    public void ClearHistory()
    {
        historyStore.Clear();
        Changed?.Invoke();
    }

    public string RepeatLastAnswer()
    {
        var ans = historyStore.LatestAnswer();
        var uk = EffectiveReplyLang(settings.Language) == "uk";
        if (string.IsNullOrWhiteSpace(ans))
            return uk ? "Попередніх відповідей ще немає." : "No previous answer yet.";
        Spoken?.Invoke(ans);
        return ans;
    }

    public string CopyLastAnswer()
    {
        var ans = historyStore.LatestAnswer();
        var uk = EffectiveReplyLang(settings.Language) == "uk";
        if (string.IsNullOrWhiteSpace(ans))
            return uk ? "Попередніх відповідей ще немає." : "No previous answer yet.";
        WriteClipboard(ans);
        return uk ? "Останню відповідь скопійовано." : "Copied last answer.";
    }

    public string CustomInstructions => instructions.Get();

    public void SaveCustomInstructions(string text)
    {
        instructions.Save(text);
        fast?.Forget();
        if (!ReferenceEquals(strong, fast)) strong?.Forget();
        Changed?.Invoke();
    }

    public int TodoVersion => todos.Version;
    public IReadOnlyList<TodoItem> TodoItems() => todos.Snapshot();

    public void AddTodo(string text)
    {
        if (todos.Add(text) is not null)
            Changed?.Invoke();
    }

    public void ToggleTodo(string id, bool done)
    {
        if (todos.SetDone(id, done))
            Changed?.Invoke();
    }

    public void RemoveTodo(string id)
    {
        if (todos.Remove(id))
            Changed?.Invoke();
    }

    public void ClearCompletedTodos()
    {
        if (todos.ClearCompleted() > 0)
            Changed?.Invoke();
    }

    public int ScheduleVersion => scheduler.Version;
    public IReadOnlyList<ScheduledItem> ScheduledItems() => scheduler.Snapshot();

    public void AddSchedule(ScheduledItem item)
    {
        scheduler.Add(item);
        Changed?.Invoke();
    }

    public void RemoveSchedule(string id)
    {
        if (scheduler.Remove(id))
            Changed?.Invoke();
    }

    public void ToggleSchedule(string id, bool enabled)
    {
        if (scheduler.SetEnabled(id, enabled))
            Changed?.Invoke();
    }

    public async Task<IReadOnlyList<string>> ImportTutorialAsync(IReadOnlyList<string> filePaths, string appName, string goal, IProgress<string>? progress, CancellationToken ct)
    {
        var brain = strong ?? fast ?? throw new DiveError("JARVIS is still starting. Try again in a moment.");
        var learned = await TutorialImporter.ImportAsync(filePaths, appName, goal, brain, playbooks, progress, ct);
        if (learned.Count > 0)
            PostToUi(() => Changed?.Invoke());
        return learned;
    }

    public void HandleWithAttachment(string raw, string? filePath)
    {
        var text = (raw ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            if (TutorialImporter.IsImage(filePath))
            {
                try
                {
                    pendingAttachment = TutorialImporter.BuildImageGlimpse(filePath);
                    pendingAttachmentPath = filePath;
                    PainterBridge.LastAttachedImagePath = filePath;
                    if (text.Length == 0) text = "Describe and analyze the attached image.";
                }
                catch (Exception e) { Native.Log("attach image", e); }
            }
            else
            {
                text = text.Length == 0
                    ? $"Inspect attached file: {filePath}"
                    : $"{text} [Attached file: {filePath}]";
            }
        }
        Handle(text);
    }

    private string ReadClipboardSafe(int maxChars = 1200)
    {
        string result = "";
        void Read()
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                    result = Native.Prefix((System.Windows.Clipboard.GetText() ?? "").Trim(), maxChars);
            }
            catch { }
        }
        try
        {
            if (System.Windows.Application.Current?.Dispatcher is { } d)
            {
                if (d.CheckAccess()) Read();
                else d.Invoke(Read);
            }
        }
        catch { }
        return result;
    }

    private static void WriteClipboard(string text)
    {
        void Write()
        {
            try { System.Windows.Clipboard.SetText(text); } catch { }
        }
        try
        {
            if (System.Windows.Application.Current?.Dispatcher is { } d)
            {
                if (d.CheckAccess()) Write();
                else d.Invoke(Write);
            }
        }
        catch { }
    }

    private void CheckSchedules()
    {
        try
        {
            var due = scheduler.PopDue(DateTimeOffset.UtcNow, TimeZoneInfo.Local);
            if (due.Count == 0) return;
            PostToUi(() =>
            {
                foreach (var item in due)
                {
                    if (item.Kind == ScheduleKind.Directive)
                    {
                        Chime.Play(subtle: true);
                        Handle(item.Payload);
                    }
                    else
                    {
                        Chime.Play(subtle: false);
                        var uk = EffectiveReplyLang(settings.Language, item.Label) == "uk";
                        var msg = item.Kind switch
                        {
                            ScheduleKind.Timer => uk ? $"Таймер завершено: {item.Label}." : $"Timer finished: {item.Label}.",
                            ScheduleKind.Alarm => uk ? $"Будильник: {item.Label}." : $"Alarm: {item.Label}.",
                            _ => uk ? $"Нагадування: {item.Payload}." : $"Reminder: {item.Payload}.",
                        };
                        Finish(msg, longer: true);
                        Spoken?.Invoke(msg);
                    }
                }
                Changed?.Invoke();
            });
        }
        catch (Exception e) { Native.Log("scheduler tick", e); }
    }

    public int ConnectorsVersion => connectorsVersion;
    public IReadOnlyList<ConnectorInfo> Connectors => connectors;
    public int ConnectedConnectorCount => connectors.Count(c => c.Status == ConnectorStatus.Connected);
    public int NotificationsVersion => notifWatcher.Version;

    public void RefreshConnectors()
    {
        _ = Task.Run(() =>
        {
            var found = ConnectorCatalog.Discover();
            connectors = found;
            Interlocked.Increment(ref connectorsVersion);
            PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
        });
    }

    public void SetLiveNotificationsEnabled(bool enabled)
    {
        if (enabled) notifWatcher.Start();
        else notifWatcher.Stop();
        WidgetDataChanged?.Invoke();
        Changed?.Invoke();
    }

    public IReadOnlyList<LiveNotification> RecentNotifications(int max = 15) => notifWatcher.Snapshot(max);
    public void ClearNotifications() { notifWatcher.Clear(); WidgetDataChanged?.Invoke(); Changed?.Invoke(); }

    public string ReadLatestNotifications()
    {
        var uk = EffectiveReplyLang(settings.Language) == "uk";
        var list = notifWatcher.Snapshot(4);
        if (list.Count == 0)
        {
            var empty = uk ? "Нових сповіщень немає." : "No recent notifications.";
            Spoken?.Invoke(empty);
            return empty;
        }
        var summary = string.Join(". ", list.Select(n =>
            string.IsNullOrWhiteSpace(n.Body) ? $"{n.AppName}: {n.Title}" : $"{n.AppName}: {n.Title} — {n.Body}"));
        summary = Native.Prefix(summary, 380);
        Spoken?.Invoke(summary);
        return summary;
    }

    public IReadOnlyList<(string Key, string Value)> PinnedWidgets()
    {
        lock (pinnedWidgets) return pinnedWidgets.ToList();
    }

    public void PinWidget(string key, string value)
    {
        var k = Native.Prefix((key ?? "").Trim(), 28);
        var v = Native.Prefix((value ?? "").Trim(), 48);
        if (k.Length == 0) return;
        lock (pinnedWidgets)
        {
            var idx = pinnedWidgets.FindIndex(p => string.Equals(p.Key, k, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) pinnedWidgets[idx] = (k, v);
            else
            {
                pinnedWidgets.Add((k, v));
                if (pinnedWidgets.Count > 8) pinnedWidgets.RemoveAt(0);
            }
        }
        WidgetDataChanged?.Invoke();
        Changed?.Invoke();
    }

    public void UnpinWidget(string key)
    {
        lock (pinnedWidgets)
            pinnedWidgets.RemoveAll(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
        WidgetDataChanged?.Invoke();
        Changed?.Invoke();
    }

    public void ClearPinnedWidgets()
    {
        lock (pinnedWidgets) pinnedWidgets.Clear();
        WidgetDataChanged?.Invoke();
        Changed?.Invoke();
    }

    public Engine(Settings settings, ISecretStore? secrets = null)
    {
        this.settings = settings;
        this.secrets = secrets ?? new DpapiSecretStore();
        uiContext = SynchronizationContext.Current;
        memory = MemoryStore.Load(Path.Combine(Settings.Folder, "memory.json"));
        playbooks = new PlaybookStore(Path.Combine(Settings.Folder, "playbooks"));
        historyStore = HistoryStore.Load(Path.Combine(Settings.Folder, "history.json"));
        scheduler = SchedulerStore.Load(Path.Combine(Settings.Folder, "schedules.json"));
        todos = TodoStore.Load(Path.Combine(Settings.Folder, "todos.json"));
        instructions = InstructionsStore.Load(Path.Combine(Settings.Folder, "instructions.txt"));
        workflows = WorkflowStore.Load(Path.Combine(Settings.Folder, "workflows.json"));
        count = Math.Max(memory.LastId, historyStore.Snapshot(1).FirstOrDefault()?.Id ?? 0);
        scheduleTimer = new System.Threading.Timer(_ => CheckSchedules(), null, 1000, 1000);
        notifWatcher.Changed += () => PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
        notifWatcher.Arrived += n => PostToUi(() => LiveNotificationArrived?.Invoke(n));
        watcher.FrameReady += (front, pic, goal, isInitial) => _ = HandleWatchFrameAsync(front, pic, goal, isInitial);
        watcher.Stopped += reason => PostToUi(() =>
        {
            watchLastReport = null;
            Changed?.Invoke();
            if (reason is not null) Finish(reason);
        });
    }

    private void PostToUi(Action action)
    {
        if (uiContext is not null && SynchronizationContext.Current != uiContext)
            uiContext.Post(_ => action(), null);
        else
            action();
    }

    private async Task HandleWatchFrameAsync(Front front, Glimpse pic, string goal, bool isInitial)
    {
        if (fast is null || !settings.WatchModeEnabled) return;
        if (Interlocked.Exchange(ref watchBusyFlag, 1) != 0) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            if (!isInitial && settings.LiveDecisionSidecar)
            {
                var apiKey = LiveApiKeyProvider?.Invoke();
                if (!string.IsNullOrWhiteSpace(apiKey) && LiveBudget?.CanStart(settings.LiveMonthlyBudgetUsd) != false)
                {
                    var dec = await decisionClient.EvaluateWatchChangeAsync(apiKey, pic.Jpeg, goal, watchLastReport, cts.Token).ConfigureAwait(false);
                    if (dec is not null)
                    {
                        LiveBudget?.RecordDecision(dec.InputTokens);
                        if (dec.Answers.TryGetValue("goal_changed", out var ans) && ans.IsNo(0.35, 0.70))
                        {
                            AppLog.Info("watch", $"decision sidecar skipped unchanged frame ({dec.ElapsedMs}ms, p={ans.Noul:F2})");
                            return;
                        }
                    }
                }
            }

            var req = isInitial
                ? $"Watch Mode just started on {front.Name}. Goal: \"{goal}\". Briefly state what you currently see relevant to the goal in one short say \"...\" line, then done."
                : $"Watch Mode detected visual change in {front.Name}. Goal: \"{goal}\". Previous report: \"{watchLastReport ?? "none"}\". The attached picture is a 2x2 temporal filmstrip showing chronological progression: top-left T-1 BEFORE (right before change), top-right T0 CHANGE (moment of change), bottom-left T+1 (~200ms later), bottom-right T+2 (~400ms later). Read the four panels in order to accurately detect motion, hand gestures, finger-count changes, or UI/progress updates. If the state relevant to the goal genuinely changed compared to the previous report, output one short say \"...\" line stating the new state or movement, then done. If nothing relevant changed, output only done.";

            var turn = Prompt.Turn(
                front.Name,
                Array.Empty<Target>(),
                req,
                Array.Empty<string>(),
                pictures: true,
                picture: pic,
                now: DateTimeOffset.Now,
                language: LanguagePromptHint(goal));

            string? said = null;
            await foreach (var line in fast.Lines(turn, pic, cts.Token).ConfigureAwait(false))
            {
                if (Step.Parse(line) is Step.Say s && !string.IsNullOrWhiteSpace(s.Text))
                    said = s.Text.Trim();
            }

            if (said is not null && watcher.Active)
            {
                watchLastReport = said;
                PostToUi(() => Finish(said, longer: true));
                Spoken?.Invoke(said);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Native.Log("watch frame", e); }
        finally
        {
            Interlocked.Exchange(ref watchBusyFlag, 0);
            try
            {
                if (!Running && fast is AntigravitySession agy)
                    agy.RotateIfHeavy(maxPictures: 4);
            }
            catch (Exception e) { Native.Log("watch rotate", e); }
        }
    }

    public void RecordLiveExchange(string request, string answer)
    {
        var req = (request ?? "").Trim();
        var ans = (answer ?? "").Trim();
        if (ans.Length == 0) return;
        var app = Front.Current()?.Name ?? "Gemini Live";
        historyStore.Add(new HistoryEntry(
            ++count,
            req.Length == 0 ? "(Gemini Live voice)" : req,
            ans,
            app,
            "live",
            0,
            DateTimeOffset.UtcNow));
        Changed?.Invoke();
    }

    private string? CurrentProviderKey() =>
        settings.Model.KeyName is { } kn ? secrets.Get(kn) : null;

    /// <summary>Reads the installed apps (using &lt;2 ms disk cache when available) and starts the selected provider immediately.</summary>
    public async Task StartAsync(bool autostart = false)
    {
        try
        {
            var cached = Apps.TryLoadCached();
            if (cached is not null)
            {
                apps = cached;
                AppsLoaded?.Invoke(apps.Names.ToArray());
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await apps.RefreshAsync().ConfigureAwait(false);
                        AppsLoaded?.Invoke(apps.Names.ToArray());
                    }
                    catch (Exception ex) { Native.Log("apps bg refresh", ex); }
                });
            }
            else
            {
                apps = await Apps.LoadAsync();
                AppsLoaded?.Invoke(apps.Names.ToArray());
            }
            RefreshConnectors();
            if (settings.LiveNotifEnabled) notifWatcher.Start();
            var key = CurrentProviderKey();
            (fast, spare, strong) = settings.Model.Brains(BrainFolder, apps.Names, key);
            activeKind = settings.Model.Kind;
            activeAddress = settings.Model.Address;
            fastModelId = settings.Model.Model;
            strongModelId = settings.Model.Strong;
            _ = CheckBrainWithRetry(autostart);
        }
        catch (BrainError e) { SetBrain(e.Message, false); }
        catch (Exception e)
        {
            Native.Log("start", e);
            SetBrain("JARVIS could not start. Quit it from the tray and open it again.", false);
        }
    }

    /// <summary>
    /// Switches providers or models cleanly. Keeps the warm Fast agy.exe running when staying on Antigravity
    /// and only the Strong model changes. Cancels any stale in-flight CheckBrain().
    /// </summary>
    public async Task ReloadBrainsAsync()
    {
        if (apps is null) return;
        var kind = settings.Model.Kind;
        var addr = (settings.Model.Address ?? "").Trim();
        var wantFast = (settings.Model.Model ?? "").Trim();
        var wantStrong = (settings.Model.Strong ?? "").Trim();
        if (kind == ModelKind.Antigravity)
        {
            if (wantFast.Length == 0) wantFast = AntigravitySession.DefaultFastModel;
            if (wantStrong.Length == 0) wantStrong = AntigravitySession.DefaultStrongModel;
        }
        else if (kind == ModelKind.ChatGpt)
        {
            if (wantFast.Length == 0) wantFast = CodexSession.DefaultFastModel;
            if (wantStrong.Length == 0) wantStrong = CodexSession.DefaultStrongModel;
        }
        else if (kind == ModelKind.Claude)
        {
            if (wantFast.Length == 0) wantFast = "claude-sonnet-5-5";
            if (wantStrong.Length == 0) wantStrong = "claude-opus-5-5";
        }

        var kindChanged = activeKind != kind || !string.Equals(activeAddress, addr, StringComparison.OrdinalIgnoreCase);
        var fastChanged = kindChanged || kind == ModelKind.Api || fast is null || !string.Equals(wantFast, fastModelId, StringComparison.Ordinal);
        var strongChanged = kindChanged || kind == ModelKind.Api || strong is null || !string.Equals(wantStrong, strongModelId, StringComparison.Ordinal);
        if (!fastChanged && !strongChanged)
        {
            if (!BrainReady) await CheckBrain();
            return;
        }

        Stop();
        try
        {
            if (kind == ModelKind.Antigravity && !kindChanged)
            {
                if (fastChanged)
                {
                    CancelPendingCheck();
                    FlushBackgroundBrains();
                    fast?.Stop();
                    if (!ReferenceEquals(spare, fast)) spare?.Stop();
                    var nextFast = new AntigravitySession(wantFast, true, BrainFolder, apps.Names);
                    fast = nextFast;
                    spare = nextFast;
                    fastModelId = wantFast;
                }
                if (strongChanged)
                {
                    strong?.Stop();
                    strong = new AntigravitySession(wantStrong, false, BrainFolder, apps.Names);
                    strongModelId = wantStrong;
                }
                if (fastChanged || !BrainReady) await CheckBrain();
                else SetBrain($"{Capabilities.ProviderName}, signed in ({fastModelId})", true);
                return;
            }

            CancelPendingCheck();
            FlushBackgroundBrains();
            fast?.Stop();
            if (!ReferenceEquals(spare, fast)) spare?.Stop();
            strong?.Stop();
            fast = spare = strong = null;

            var key = CurrentProviderKey();
            (fast, spare, strong) = settings.Model.Brains(BrainFolder, apps.Names, key);
            activeKind = kind;
            activeAddress = addr;
            fastModelId = wantFast;
            strongModelId = wantStrong;
            await CheckBrain();
        }
        catch (BrainError e) { SetBrain(e.Message, false); }
        catch (Exception e)
        {
            Native.Log("reload brains", e);
            SetBrain("Could not switch AI provider/model. Try again.", false);
        }
    }

    private void FlushBackgroundBrains()
    {
        lock (bgGate)
        {
            foreach (var b in bgBrainPool)
                try { b.Stop(); } catch { }
            bgBrainPool.Clear();
        }
        var lite = Interlocked.Exchange(ref headlessLiteBrain, null);
        if (lite is not null)
            try { lite.Stop(); } catch { }
    }

    public void Shutdown()
    {
        try { scheduleTimer.Dispose(); } catch { }
        try { notifWatcher.Dispose(); } catch { }
        try { workflowRecorder?.Dispose(); } catch { }
        try { ConnectorBridge.Shutdown(); } catch { }
        CancelPendingBackgroundApprovals(null);
        lock (bgGate)
        {
            foreach (var bg in bgJobs.Values)
            {
                bg.Ended = true;
                bg.Pause.Resume();
                try { bg.Cts.Cancel(); } catch (ObjectDisposedException) { } catch { }
            }
            bgJobs.Clear();
        }
        FlushBackgroundBrains();
        try { headlessLiteGate.Dispose(); } catch { }
        CancelPendingCheck();
        watcher.Dispose();
        Stop();
        fast?.Stop();
        if (!ReferenceEquals(spare, fast)) spare?.Stop();
        strong?.Stop();
        try { decisionClient.Dispose(); } catch { }
        screen.Dispose();
    }

    // ---- Antigravity (Gemini Cloud) ----------------------------------------------------------------------------

    private void CancelPendingCheck()
    {
        lock (checkGate)
        {
            checkGen++;
            try { checkCts?.Cancel(); } catch { }
            checkCts?.Dispose();
            checkCts = null;
        }
    }

    private void SetBrain(string text, bool ready, bool checking = false)
    {
        BrainStatus = text;
        BrainReady = ready;
        BrainChecking = checking;
        Changed?.Invoke();
    }

    private async Task CheckBrainWithRetry(bool autostart)
    {
        await CheckBrain();
        if (!autostart || BrainReady) return;
        foreach (var delaySec in new[] { 8, 20 })
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySec));
            if (BrainReady) return;
            await CheckBrain();
        }
    }

    /// <summary>Checks the active provider (Antigravity, Claude Code, GPT Codex, Local Server, or API Key) with generation tracking.</summary>
    public async Task CheckBrain()
    {
        IBrain? target;
        string? modelId;
        var kind = settings.Model.Kind;
        int myGen;
        CancellationToken token;
        lock (checkGate)
        {
            target = fast;
            modelId = fastModelId;
            try { checkCts?.Cancel(); } catch { }
            checkCts?.Dispose();
            checkCts = new CancellationTokenSource();
            token = checkCts.Token;
            myGen = ++checkGen;
        }
        bool IsCurrent() { lock (checkGate) return myGen == checkGen && !token.IsCancellationRequested; }
        var label = ModelChoice.ProviderLabel(kind);
        try
        {
            if (kind == ModelKind.Antigravity)
            {
                if (AntigravitySession.Executable() is null)
                {
                    if (IsCurrent()) { SetBrain(Capabilities.InstallHint, false); Usage.Setup("antigravity_cli", "failed", "not_installed"); }
                    return;
                }
                if (target is null) return;
                if (IsCurrent()) SetBrain($"Checking {Capabilities.ProviderName}...", false, checking: true);
                if (target is AntigravitySession agy)
                    await agy.EnsureReadyAsync(token);
                else
                    await foreach (var _ in target.Lines("App: none\nTargets:\n(none)\nRequest: reply done", null, token)) { }
                if (IsCurrent())
                {
                    SetBrain($"{Capabilities.ProviderName}, signed in ({modelId})", true);
                    Usage.Setup("antigravity_cli", "done");
                }
                return;
            }

            if (kind == ModelKind.Claude)
            {
                if (ClaudeSession.Executable() is null)
                {
                    if (IsCurrent()) SetBrain("Install Claude Code CLI and run: claude", false);
                    return;
                }
                if (target is null) return;
                if (IsCurrent()) SetBrain("Checking Claude Code...", false, checking: true);
                await foreach (var _ in target.Lines("App: none\nTargets:\n(none)\nRequest: reply done", null, token)) { }
                if (IsCurrent()) SetBrain($"Claude Code, signed in ({modelId})", true);
                return;
            }

            if (kind == ModelKind.ChatGpt)
            {
                if (CodexSession.Executable() is null)
                {
                    if (IsCurrent()) SetBrain(CodexSession.InstallText, false);
                    return;
                }
                if (target is null) return;
                if (IsCurrent()) SetBrain("Checking GPT Codex...", false, checking: true);
                await foreach (var _ in target.Lines("App: none\nTargets:\n(none)\nRequest: reply done", null, token)) { }
                if (IsCurrent()) SetBrain($"GPT Codex, signed in ({modelId})", true);
                return;
            }

            if (kind == ModelKind.Local)
            {
                var url = settings.Model.Server();
                if (IsCurrent()) SetBrain($"Checking local server ({url.Host}:{url.Port})...", false, checking: true);
                var models = await ServerSession.Models(url, CurrentProviderKey(), cancellationToken: token);
                if (string.IsNullOrWhiteSpace(modelId))
                {
                    if (IsCurrent()) SetBrain($"Local server online ({models.Count} models). Choose a model below.", false);
                    return;
                }
                if (IsCurrent()) SetBrain($"Local server online ({modelId} · {models.Count} models)", true);
                return;
            }

            // ModelKind.Api
            {
                var url = settings.Model.Server();
                var host = settings.Model.KeyName ?? url.Host;
                var key = CurrentProviderKey();
                if (string.IsNullOrWhiteSpace(key))
                {
                    if (IsCurrent()) SetBrain($"Save an API key for {host} below.", false);
                    return;
                }
                if (string.IsNullOrWhiteSpace(modelId))
                {
                    if (IsCurrent()) SetBrain($"API key saved for {host}. Choose a model below.", false);
                    return;
                }
                if (IsCurrent()) SetBrain($"Checking {host}...", false, checking: true);
                try
                {
                    await ServerSession.Models(url, key, cancellationToken: token);
                }
                catch (BrainError) when (target is not null)
                {
                    await foreach (var _ in target.Lines("App: none\nTargets:\n(none)\nRequest: reply done", null, token)) { }
                }
                if (IsCurrent()) SetBrain($"API ready ({host} · {modelId})", true);
            }
        }
        catch (BrainError e)
        {
            if (IsCurrent()) { SetBrain(e.Message, false); if (kind == ModelKind.Antigravity) Usage.Setup("antigravity_cli", "failed", "signed_out"); }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent()) SetBrain($"{label} check cancelled.", false);
        }
    }

    private string Explain(BrainError e)
    {
        if (settings.Model.Kind == ModelKind.Antigravity && AntigravitySession.Executable() is null) return Capabilities.InstallHint;
        return e.Message;
    }

    // ---- talking -----------------------------------------------------------------------------------------------

    /// <summary>Starts parallel non-blocking speculative UI scan + native context read while the user begins speaking.</summary>
    public void SpeculativeScan()
    {
        if (job is not null || Question is not null) return;
        if (early is not null && !early.ScanTask.IsCompleted && clock.ElapsedMilliseconds - early.AtMs < 5000) return;
        if (Front.Current() is { } front)
        {
            early = new SpeculativeRead(
                front,
                Task.Run(() => screen.Scan(front)),
                Task.Run(() => NativeBridge.ReadContext(front)),
                clock.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Zero-LLM preemptive warm-up fired while the user is still typing a promising draft in AskBox:
    /// scans UIA, reads NativeBridge context, primes mentioned MCP schemas, and runs semantic memory recall.
    /// </summary>
    public void PrewarmForDraft(string draft, nint targetHwnd)
    {
        if (job is not null || Question is not null || string.IsNullOrWhiteSpace(draft)) return;
        var trimmed = draft.Trim();
        if (early is not null
            && string.Equals(early.DraftKey, trimmed, StringComparison.OrdinalIgnoreCase)
            && clock.ElapsedMilliseconds - early.AtMs < 6000)
            return;

        Front? front = null;
        if (targetHwnd != 0 && Native.IsWindow(targetHwnd))
            front = Front.Of(targetHwnd);
        front ??= Front.Current();
        if (front is null) return;

        MaybePrimeMentionedMcpServers(trimmed);
        Task<IReadOnlyList<string>>? semTask = settings.MemoryEnabled
            ? Task.Run<IReadOnlyList<string>>(() =>
            {
                try
                {
                    var hits = memory.SearchRelevant(trimmed, queryVec: null, topK: 4, includeHot: false);
                    return hits.Select(h => $"[Recall:{h.Kind}] {h.Text}").ToList();
                }
                catch { return Array.Empty<string>(); }
            })
            : null;

        early = new SpeculativeRead(
            front,
            Task.Run(() => screen.Scan(front)),
            Task.Run(() => NativeBridge.ReadContext(front)),
            clock.ElapsedMilliseconds,
            semTask,
            trimmed);
    }

    /// <summary>Captures VAD endpointing pause and STT duration for the upcoming utterance turn.</summary>
    public void RecordSpeechTimings(int vadEndMs, int sttMs)
    {
        lock (latencyGate)
        {
            pendingVadEndMs = Math.Max(0, vadEndMs);
            pendingSttMs = Math.Max(0, sttMs);
            pendingSpeechAtMs = clock.ElapsedMilliseconds;
        }
    }

    /// <summary>Called when TTS begins outputting audio so TTFB is attached to the latest turn sample.</summary>
    public void RecordTtsFirstAudio()
    {
        long now = clock.ElapsedMilliseconds;
        long speakAt;
        long recordedAt;
        lock (latencyGate)
        {
            speakAt = lastSpeakRequestAtMs;
            recordedAt = lastLatencyRecordedAtMs;
        }
        if (speakAt <= 0 || now - speakAt > 15000 || now - recordedAt > 15000) return;
        var ttfb = (int)Math.Clamp(now - speakAt, 0, 15000);
        Latency.UpdateLatestTtsTtfb(ttfb);
    }

    /// <summary>The hotkey went down. Requests that run go on; a head start reads the screen while the owner talks.</summary>
    public void BeginListening()
    {
        if (Question is null)
        {
            // A running request keeps its app in front, and reads the screen itself.
            if (job is null)
            {
                StepAside();
                SpeculativeScan();
            }
        }
        Listening = true;
        Phase = Phase.Listening;
        hide?.Cancel();
        Visible = true;
        Status = Question ?? "Listening";
        Changed?.Invoke();
    }

    public void Transcribing()
    {
        if (Question is null) { Status = "One moment"; Phase = Phase.Thinking; Changed?.Invoke(); }
    }

    /// <summary>Turns continuous toggle voice status on or off on the pill.</summary>
    public void SetContinuous(bool on, string hint = "")
    {
        ContinuousListening = on;
        ContinuousHint = hint;
        if (on)
        {
            if (Question is null && job is null)
            {
                hide?.Cancel();
                Listening = true;
                Phase = Phase.Listening;
                Visible = true;
                Status = string.IsNullOrEmpty(hint) ? "Listening" : $"Listening ({hint} to stop)";
            }
        }
        else
        {
            Listening = false;
            if (Question is null && job is null)
            {
                Phase = Phase.Idle;
                Visible = false;
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Updates the pill when J.A.R.V.I.S. voice output starts or stops.</summary>
    public void SetSpeaking(bool on)
    {
        Speaking = on;
        Changed?.Invoke();
    }

    /// <summary>Updates the pill when continuous voice detects speech start/end.</summary>
    public void SetHearing(bool speaking)
    {
        if (!ContinuousListening || Question is not null || job is not null) return;
        hide?.Cancel();
        Listening = true;
        Phase = Phase.Listening;
        Visible = true;
        Status = speaking ? "Hearing you..." : (string.IsNullOrEmpty(ContinuousHint) ? "Listening" : $"Listening ({ContinuousHint} to stop)");
        Changed?.Invoke();
    }

    /// <summary>The hold ended without words to act on.</summary>
    public void EndListening(string? message)
    {
        Listening = ContinuousListening;
        if (Question is not null) { Phase = Phase.Asking; Status = Question; Changed?.Invoke(); return; }
        if (job is not null) { Phase = Phase.Acting; Status = job.Line; Changed?.Invoke(); }
        else if (message is not null) Finish(message);
        else if (ContinuousListening)
        {
            Phase = Phase.Listening;
            Visible = true;
            Status = string.IsNullOrEmpty(ContinuousHint) ? "Listening" : $"Listening ({ContinuousHint} to stop)";
            Changed?.Invoke();
        }
        else { Phase = Phase.Idle; Visible = false; Changed?.Invoke(); }
    }

    /// <summary>Words from the microphone or the typed box.</summary>
    public void Heard(string text)
    {
        Listening = false;
        Handle(text);
    }

    /// <summary>JARVIS's own windows, the taskbar, Start and search are never the thing to control: go back to the last app.</summary>
    public void StepAside()
    {
        var front = Native.GetForegroundWindow();
        if (LastApp != 0 && (front == 0 || Native.Pid(front) == Environment.ProcessId || Front.IsShell(front))) Native.Raise(LastApp);
    }

    /// <summary>The owner used the mouse or keyboard. While a question is open that is expected, so only Escape ends it.</summary>
    public void Touched(bool escape)
    {
        if (Question is not null) { if (escape) Reply(false); return; }
        if (escape && Watching && job is null) { StopWatch("Watch mode stopped."); return; }
        // In continuous toggle mode, clicking or typing must not cancel passive listening; only interrupt an active job.
        if (ContinuousListening)
        {
            if (job is not null && clock.ElapsedMilliseconds > grace) Halt();
            return;
        }
        if ((job is not null || Listening) && clock.ElapsedMilliseconds > grace) Halt();
    }

    /// <summary>The owner ends everything that runs.</summary>
    public void Halt()
    {
        if (job is { } j)
        {
            j.Pause.Resume();
            j.Mark.Stopped = true;
            missions.SetState(j.Id, MissionState.Cancelled, "Stopped by owner");
            Log(j);
        }
        Stop();
        Finish("Stopped");
    }

    /// <summary>Stops the request, the queue, the question and the microphone. Used by stop, the session lock and quitting.</summary>
    public void Stop()
    {
        Generation++;
        if (job is { } j) { j.Ended = true; j.Pause.Resume(); j.Cts.Cancel(); }
        Input.ReleaseAllHeld();
        job = null;
        waiting.Clear();
        early = null;
        Listening = false;
        Reply(false, grace: false);
        Halted?.Invoke();
    }

    /// <summary>The 700 ms grace covers the owner's own keys after a Yes or No. The reply that Stop makes does not get it.</summary>
    public void Reply(bool yes, bool grace = true)
    {
        Question = null;
        if (grace) this.grace = clock.ElapsedMilliseconds + 700;
        var a = answer; answer = null;
        if (a is not null)
        {
            a.TrySetResult(yes);
        }
        else
        {
            BgApprovalItem? bgItem;
            lock (bgGate)
            {
                bgItem = activeBgApproval;
                activeBgApproval = null;
            }
            bgItem?.Tcs.TrySetResult(yes);
            if (bgItem is not null && job is null)
            {
                Phase = ContinuousListening ? Phase.Listening : Phase.Idle;
                Visible = ContinuousListening;
                Status = ContinuousListening ? (string.IsNullOrEmpty(ContinuousHint) ? "Listening" : $"Listening ({ContinuousHint} to stop)") : "";
            }
        }
        Changed?.Invoke();
        PumpBackgroundApprovalOnUi();
    }

    /// <summary>Approves or denies a specific queued background worker confirmation by MissionId.</summary>
    public bool ReplyBackgroundApproval(int missionId, bool approve)
    {
        BgApprovalItem? target = null;
        bool wasActive = false;
        lock (bgGate)
        {
            if (activeBgApproval is not null && activeBgApproval.Info.MissionId == missionId)
            {
                target = activeBgApproval;
                activeBgApproval = null;
                wasActive = true;
            }
            else if (bgApprovals.Count > 0)
            {
                var kept = new Queue<BgApprovalItem>(bgApprovals.Count);
                while (bgApprovals.Count > 0)
                {
                    var item = bgApprovals.Dequeue();
                    if (target is null && item.Info.MissionId == missionId) target = item;
                    else kept.Enqueue(item);
                }
                while (kept.Count > 0) bgApprovals.Enqueue(kept.Dequeue());
            }
        }
        if (target is null) return false;
        target.Tcs.TrySetResult(approve);
        if (wasActive)
        {
            PostToUi(() =>
            {
                if (answer is null)
                {
                    Question = null;
                    if (job is null)
                    {
                        Phase = ContinuousListening ? Phase.Listening : Phase.Idle;
                        Visible = ContinuousListening;
                        Status = ContinuousListening ? (string.IsNullOrEmpty(ContinuousHint) ? "Listening" : $"Listening ({ContinuousHint} to stop)") : "";
                    }
                    Changed?.Invoke();
                }
                PumpBackgroundApprovalOnUi();
            });
        }
        else
        {
            PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
        }
        return true;
    }

    private void CancelPendingBackgroundApprovals(int? missionId)
    {
        var cancelled = new List<BgApprovalItem>();
        bool clearedActive = false;
        lock (bgGate)
        {
            if (activeBgApproval is not null && (missionId is null || activeBgApproval.Info.MissionId == missionId.Value))
            {
                cancelled.Add(activeBgApproval);
                activeBgApproval = null;
                clearedActive = true;
            }
            if (bgApprovals.Count > 0)
            {
                var kept = new Queue<BgApprovalItem>();
                while (bgApprovals.Count > 0)
                {
                    var item = bgApprovals.Dequeue();
                    if (missionId is null || item.Info.MissionId == missionId.Value) cancelled.Add(item);
                    else kept.Enqueue(item);
                }
                while (kept.Count > 0) bgApprovals.Enqueue(kept.Dequeue());
            }
        }
        foreach (var c in cancelled) c.Tcs.TrySetResult(false);
        if (clearedActive)
        {
            PostToUi(() =>
            {
                if (answer is null)
                {
                    Question = null;
                    Changed?.Invoke();
                }
                PumpBackgroundApprovalOnUi();
            });
        }
    }

    private void PumpBackgroundApprovalOnUi()
    {
        PostToUi(() =>
        {
            if (Question is not null || answer is not null) return;
            BgApprovalItem? next;
            lock (bgGate)
            {
                if (activeBgApproval is not null || bgApprovals.Count == 0) return;
                next = bgApprovals.Dequeue();
                activeBgApproval = next;
            }
            Question = next.Info.PromptText;
            hide?.Cancel();
            Visible = true;
            Status = next.Info.PromptText;
            Phase = Phase.Asking;
            BackgroundApprovalRequested?.Invoke(next.Info);
            WidgetDataChanged?.Invoke();
            Changed?.Invoke();
            Spoken?.Invoke(next.Info.PromptText);
        });
    }

    private async Task<bool> RequestBackgroundApprovalAsync(BackgroundJob bg, string promptText, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var info = new PendingApproval(bg.Id, bg.Text, promptText, DateTimeOffset.UtcNow);
        var item = new BgApprovalItem(info, tcs);
        missions.SetState(bg.Id, MissionState.Paused, "Awaiting approval: " + Native.Prefix(promptText, 64));
        lock (bgGate) bgApprovals.Enqueue(item);
        PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
        PumpBackgroundApprovalOnUi();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        using var _ = linked.Token.Register(() => CancelPendingBackgroundApprovals(bg.Id));

        var approved = await tcs.Task.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        missions.SetState(bg.Id, MissionState.Running, approved ? "Approved — continuing..." : "Approval declined");
        PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
        return approved;
    }

    private void SteerActiveJob(string correction)
    {
        if (job is not { } active) return;
        active.PendingSteering = correction;
        active.Line = L.T($"Steering: {Native.Prefix(correction, 48)}", $"Корекція: {Native.Prefix(correction, 48)}");
        Status = active.Line;
        Visible = true;
        Input.ReleaseAllHeld();
        try { active.TurnCts?.Cancel(); } catch (ObjectDisposedException) { } catch { }
        Changed?.Invoke();
    }

    private void QueueForegroundContinuation(string directive)
    {
        var clean = (directive ?? "").Trim();
        if (clean.Length == 0 || apps is null || fast is null || strong is null) return;
        if (job is null)
        {
            Begin(clean);
            return;
        }
        if (waiting.Count < 5)
        {
            waiting.Add(clean);
            Status = "Next: " + Native.Prefix(clean, 56);
            Visible = true;
            Changed?.Invoke();
        }
    }

    public void Handle(string raw, bool fromAutomation = false)
    {
        var text = raw.Trim();
        if (text.Length == 0) { EndListening(null); return; }
        if (Question is not null)
        {
            var confirm = OpenTalk.MatchConfirmation(text, ambientAudioActive: false, ownerVerified: true);
            Reply(confirm == ConfirmationAnswer.Approve);
            return;
        }
        text = OpenTalk.Direct(text) ?? text;
        if (job is not null && OpenTalk.Kind(text) == OpenTalkKind.Stop) { Halt(); return; }
        if (apps is null || fast is null || strong is null) { Finish(apps is null ? "JARVIS is still starting. Try again in a moment." : BrainStatus); return; }
        if (job is not null)
        {
            // Parallel quick-task multitasking: instant non-GUI system controls run immediately without interrupting the active GUI task.
            if (!fromAutomation && router.Match(text, clock.Elapsed.TotalSeconds) is Local.Steps { Items: [Step.SystemControl quickSc] })
            {
                RunQuickSystemControl(quickSc.Command, text);
                return;
            }
            // Stateful live steering: cancel only the in-flight turn without wiping job history, TaskLedger, or queue!
            if (!fromAutomation && OpenTalk.Corrects(text))
            {
                SteerActiveJob(text);
                return;
            }
            // Parallel Multi-Agent Engine: dispatch non-GUI tasks (or Multi-Seat background GUI tasks) concurrently without queuing!
            if (BackgroundTaskClassifier.CanRunInBackground(text, settings.MultiSeatEnabled) && BackgroundActiveCount < MaxBackgroundJobs)
            {
                BeginBackground(text, fromAutomation);
                return;
            }
            // People repeat themselves when nothing seems to happen. Doing it twice could send a message twice.
            var key = Router.Key(text);
            if (Router.Key(job.Text) == key || waiting.Any(w => Router.Key(w) == key)) { Finish("Already on it"); return; }
            if (waiting.Count < 5) { waiting.Add(text); Status = "Next: " + text; Visible = true; Changed?.Invoke(); }
            return;
        }
        if (pendingAttachment is null && BackgroundTaskClassifier.IsExplicitBackground(text) && BackgroundActiveCount < MaxBackgroundJobs)
        {
            BeginBackground(text, fromAutomation);
            return;
        }
        Begin(text, fromAutomation);
    }

    private void RunQuickSystemControl(string command, string? request = null)
    {
        try
        {
            if (command == "clear annotations") ClearAnnotationsRequested?.Invoke();
            else if (command == "watch stop") watcher.Stop();
            else if (command is "mute others" or "unmute others") MuteOthersRequested?.Invoke(command == "mute others");
            else if (command.StartsWith("ui lang ", StringComparison.Ordinal))
            {
                var uiLang = command[8..].Trim();
                if (uiLang is "uk" or "en") UiLanguageChanged?.Invoke(uiLang);
                return;
            }
            else if (command.StartsWith("lang ", StringComparison.Ordinal))
            {
                var lang = command[5..].Trim();
                if (lang is "uk" or "en" or "auto")
                {
                    settings.Language = lang;
                    settings.Save();
                    LanguageChanged?.Invoke(lang);
                }
            }
            else if (command == "repeat answer")
            {
                var sayR = RepeatLastAnswer();
                Status = sayR;
                Visible = true;
                Changed?.Invoke();
                return;
            }
            else if (command == "widget show")
            {
                WidgetVisibilityRequested?.Invoke(true);
                return;
            }
            else if (command == "widget hide")
            {
                WidgetVisibilityRequested?.Invoke(false);
                return;
            }
            else if (command == "live notifications")
            {
                var sayN = ReadLatestNotifications();
                Status = sayN;
                Visible = true;
                Changed?.Invoke();
                return;
            }
            else if (command == "copy answer")
            {
                var sayC = CopyLastAnswer();
                Status = sayC;
                Visible = true;
                Changed?.Invoke();
                Spoken?.Invoke(sayC);
                return;
            }
            var say = SystemControls.Run(command, EffectiveReplyLang(settings.Language, request), LastApp);
            Status = say;
            Visible = true;
            Changed?.Invoke();
            Spoken?.Invoke(say);
        }
        catch (Exception e) { Native.Log("quick system", e); }
    }

    private static string EffectiveReplyLang(string mode, string? request = null)
    {
        if (mode is "uk" or "en") return mode;
        return request is not null && EdgeTts.HasCyrillic(request) ? "uk" : "en";
    }

    private string LanguagePromptHint(string request) => settings.Language switch
    {
        "uk" => "Ukrainian (reply in Ukrainian)",
        "en" => "English (reply in English)",
        _ => EdgeTts.HasCyrillic(request) ? "Ukrainian (match the owner's Ukrainian speech)" : "English (auto: match the owner's language, English or Ukrainian)",
    };

    private void Begin(string text, bool fromAutomation = false)
    {
        var j = new Job(++count, text) { FromAutomation = fromAutomation };
        j.Ledger.SetGoal(text);
        var fg = Native.GetForegroundWindow();
        j.OriginHwnd = fg != 0 && Native.Pid(fg) != Environment.ProcessId && !Front.IsShell(fg) ? fg : LastApp;
        j.OriginCursor = Input.Pointer;
        j.ReturnFocus = MonitorLayout.WantsFocusReturn(text);
        if (pendingAttachment is { } att)
        {
            j.Picture = j.PendingPicture = att;
            j.Looks++;
            pendingAttachment = null;
        }
        if (pendingAttachmentPath is { } attPath)
        {
            j.Trail.Add($"attached image path: {Prompt.Quote(attPath, 180)}");
            pendingAttachmentPath = null;
        }
        job = j;
        lock (latencyGate)
        {
            if (pendingSpeechAtMs > 0 && clock.ElapsedMilliseconds - pendingSpeechAtMs <= 10000)
            {
                j.VadEndMs = pendingVadEndMs;
                j.SttMs = pendingSttMs;
                pendingSpeechAtMs = 0;
            }
        }
        missions.Start(j.Id, text, MissionLane.Foreground);
        WidgetDataChanged?.Invoke();
        var scan = early; early = null;
        if (scan is not null) j.PreemptiveHit = true;
        Show(j, text);
        _ = Run(j, scan);
    }

    private List<string> ConnectedServerIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in connectors)
            if (c.Status == ConnectorStatus.Connected && !string.IsNullOrWhiteSpace(c.Id))
                ids.Add(c.Id);
        foreach (var s in DirectMcpClient.ListConfiguredServers())
            if (!string.IsNullOrWhiteSpace(s.Id))
                ids.Add(s.Id);
        return ids.ToList();
    }

    private async Task EnsureMcpServerIndexedAsync(string connectorId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(connectorId) || !settings.McpEnabled) return;
        var key = connectorId.Trim();
        var now = Environment.TickCount64;
        if (toolIndexFetched.TryGetValue(key, out var lastMs) && now - lastMs < 600_000 && toolIndex.GetServerTools(key).Count > 0)
            return;
        if (!DirectMcpClient.HasServer(key)) return;
        toolIndexFetched[key] = now;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var schemas = await DirectMcpClient.FetchToolSchemasAsync(key, timeout.Token).ConfigureAwait(false);
            if (schemas.Count > 0)
            {
                var indexed = schemas.Select(s => new IndexedTool(
                    key,
                    s.Name,
                    s.Description,
                    !string.IsNullOrWhiteSpace(s.ParametersSchemaJson)
                        ? BuildCompactParamsFromJson(s.ParametersSchemaJson, s.InputSchemaSummary)
                        : s.InputSchemaSummary,
                    DateTimeOffset.UtcNow)).ToList();
                toolIndex.UpsertServerTools(key, indexed);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            toolIndexFetched.TryRemove(key, out _);
            AppLog.Info("tool-index", $"lazy fetch skipped for {key}: {e.Message}");
        }
    }

    private static string BuildCompactParamsFromJson(string json, string fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var built = ToolIndexStore.BuildParamsSchema(doc.RootElement);
            return built.Length > 0 ? built : fallback;
        }
        catch { return fallback; }
    }

    private void MaybePrimeMentionedMcpServers(string request)
    {
        if (!settings.McpEnabled || string.IsNullOrWhiteSpace(request)) return;
        var low = request.ToLowerInvariant();
        foreach (var srv in DirectMcpClient.ListConfiguredServers())
        {
            if (string.IsNullOrWhiteSpace(srv.Id) || srv.Id.Length < 3) continue;
            if (!low.Contains(srv.Id.ToLowerInvariant(), StringComparison.Ordinal)) continue;
            if (toolIndex.GetServerTools(srv.Id).Count == 0)
                _ = EnsureMcpServerIndexedAsync(srv.Id, CancellationToken.None);
        }
    }

    private async Task<string> RunDiscoverToolsAsync(string query, CancellationToken ct)
    {
        var q = (query ?? "").Trim();
        var connected = ConnectedServerIds();

        // Lazily populate ToolIndexStore if the query directly mentions an unindexed direct MCP server.
        if (settings.McpEnabled && q.Length >= 2)
        {
            var qLow = q.ToLowerInvariant();
            foreach (var srv in DirectMcpClient.ListConfiguredServers())
            {
                if (string.IsNullOrWhiteSpace(srv.Id)) continue;
                var sidLow = srv.Id.ToLowerInvariant();
                if ((qLow.Contains(sidLow, StringComparison.Ordinal) || sidLow.Contains(qLow, StringComparison.Ordinal))
                    && toolIndex.GetServerTools(srv.Id).Count == 0)
                {
                    await EnsureMcpServerIndexedAsync(srv.Id, ct).ConfigureAwait(false);
                }
            }
        }

        var parts = new List<string>();
        var cards = IntentToolSelector.SearchCards(q, maxDomains: 3);
        if (!string.IsNullOrWhiteSpace(cards))
            parts.Add("Native domain cards:\n" + cards);

        if (settings.McpEnabled)
        {
            var mcpHits = toolIndex.SearchTools(q, limit: 8, allowedServers: connected);
            if (mcpHits.Count > 0)
                parts.Add("MCP tools:\n" + string.Join("\n", mcpHits.Select(t => "- " + ToolIndexStore.FormatCompactToolLine(t))));
        }

        return parts.Count > 0
            ? string.Join("\n", parts)
            : $"No extra tool cards or cached MCP schemas matched '{Native.Prefix(q, 50)}'. Try apptool <domain> presets or mcp \"<server>\" \"tools\".";
    }

    private IBrain AcquireBackgroundBrain()
    {
        lock (bgGate)
        {
            if (bgBrainPool.Count > 0)
            {
                var reused = bgBrainPool[^1];
                bgBrainPool.RemoveAt(bgBrainPool.Count - 1);
                return reused;
            }
        }
        var key = CurrentProviderKey();
        var (bgFast, bgSpare, bgStrong) = settings.Model.Brains(BrainFolder, apps?.Names ?? (IReadOnlyList<string>)Array.Empty<string>(), key);
        if (!ReferenceEquals(bgSpare, bgFast)) bgSpare?.Stop();
        if (!ReferenceEquals(bgStrong, bgFast)) bgStrong?.Stop();
        return bgFast;
    }

    private void ReleaseBackgroundBrain(IBrain brain)
    {
        try
        {
            if (brain is AntigravitySession agy) agy.RotateIfHeavy(maxPictures: 0);
            else brain.Forget();
        }
        catch { }
        lock (bgGate)
        {
            if (bgBrainPool.Count < MaxBackgroundJobs) { bgBrainPool.Add(brain); return; }
        }
        try { brain.Stop(); } catch { }
    }

    private void BeginBackground(string text, bool fromAutomation = false)
    {
        var bg = new BackgroundJob(++count, text) { FromAutomation = fromAutomation };
        bg.Ledger.SetGoal(text);
        lock (bgGate) bgJobs[bg.Id] = bg;
        missions.Start(bg.Id, text, MissionLane.Background);
        Status = L.T($"BG started: {Native.Prefix(text, 48)}", $"У фоні: {Native.Prefix(text, 48)}");
        Visible = true;
        WidgetDataChanged?.Invoke();
        Changed?.Invoke();
        _ = Task.Run(() => RunBackgroundJobAsync(bg));
    }

    private async Task RunBackgroundJobAsync(BackgroundJob bg)
    {
        IBrain? worker = null;
        var token = bg.Token;
        var history = new List<string>();
        var textBuf = new List<string>();
        int bgLookups = 0;
        int sentTextCount = 0;
        bool sentStatic = false;
        Glimpse? pendingBgPic = null;
        MaybePrimeMentionedMcpServers(bg.Text);
        try
        {
            worker = AcquireBackgroundBrain();
            if (worker is AntigravitySession agy)
            {
                await agy.EnsureReadyAsync(token).ConfigureAwait(false);
                agy.UseModel(fastModelId ?? AntigravitySession.DefaultFastModel);
            }

            for (int round = 0; round < 25; round++)
            {
                await bg.Pause.WaitIfPausedAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                if (worker is AntigravitySession bgAgy && bgAgy.SessionTurns == 0)
                {
                    sentStatic = false;
                    sentTextCount = 0;
                }

                var connectedIds = ConnectedServerIds();
                var bgToolCards = IntentToolSelector.SelectToolCards(bg.Text, "", "");
                var bgMcpSchemas = settings.McpEnabled ? toolIndex.FormatCompactSchemas(bg.Text, connectedIds) : null;
                var bgLedger = CombineLedgerWithMission(bg.Ledger, bg.Id);

                var turn = Prompt.Turn(
                    settings.MultiSeatEnabled
                        ? "Background Worker (parallel lane — use apptool seat for background windows or Seat 1 without stealing mouse/focus; do NOT use foreground click/point/drag/type/key/see/look; emit handoff_foreground \"summary\" if live foreground GUI is needed)"
                        : "Background Worker (headless — no desktop GUI; do NOT use click/point/drag/type/key/see/look; emit handoff_foreground \"summary\" if live GUI is needed)",
                    Array.Empty<Target>(),
                    bg.Text,
                    Prompt.Recent(history),
                    text: textBuf,
                    pictures: pendingBgPic is not null,
                    memory: settings.MemoryEnabled && !sentStatic ? memory.FactsForPrompt() : null,
                    now: DateTimeOffset.Now,
                    language: LanguagePromptHint(bg.Text),
                    instructions: !sentStatic ? instructions.Get() : null,
                    todos: !sentStatic ? todos.OpenItemsForPrompt(12) : null,
                    connectors: settings.McpEnabled && !sentStatic ? ConnectorCatalog.PromptSummary(connectors) : null,
                    workflows: !sentStatic ? workflows.PromptSummary() : null,
                    sentTextCount: sentTextCount,
                    round: round + 1,
                    toolCards: bgToolCards,
                    mcpToolSchemas: bgMcpSchemas,
                    taskLedger: bgLedger);
                sentStatic = true;
                sentTextCount = textBuf.Count;
                var picToSend = pendingBgPic;
                pendingBgPic = null;

                bool again = false, ended = false;
                await foreach (var line in worker.Lines(turn, picToSend, token).WithCancellation(token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    var trimmed = line.Trim();
                    if (again || ended || trimmed.Length == 0 || trimmed.StartsWith("```", StringComparison.Ordinal)) continue;
                    var step = Step.Parse(line);
                    if (step is null) continue;
                    switch (step)
                    {
                        case Step.Done:
                            ended = true;
                            break;
                        case Step.DiscoverTools dt:
                        {
                            var found = await RunDiscoverToolsAsync(dt.Query, token).ConfigureAwait(false);
                            textBuf.Add("[ToolDiscovery] " + found);
                            history.Add("discovered tools for " + Prompt.Quote(dt.Query, 40));
                            again = true;
                            break;
                        }
                        case Step.HandoffForeground hf:
                        {
                            bg.HandedOff = true;
                            var summary = string.IsNullOrWhiteSpace(hf.Summary) ? bg.Text : hf.Summary.Trim();
                            var continuation = $"{bg.Text} [Continued from background worker: {summary}]";
                            missions.SetState(bg.Id, MissionState.Completed, $"Handed off to foreground: {Native.Prefix(summary, 70)}");
                            PostToUi(() =>
                            {
                                WidgetDataChanged?.Invoke();
                                Changed?.Invoke();
                                QueueForegroundContinuation(continuation);
                            });
                            ended = true;
                            break;
                        }
                        case Step.Note n:
                            history.Add("note: " + Prompt.Quote(n.Text, 500));
                            var planItems = MissionPlanParser.ParsePlanNote(n.Text);
                            if (planItems.Count >= 2)
                            {
                                bg.Ledger.SetCurrentSubgoal(planItems[0]);
                                missions.SetPlan(bg.Id, planItems);
                                PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
                            }
                            else
                            {
                                bg.Ledger.AddKeyFact(n.Text);
                            }
                            break;
                        case Step.Weather w:
                            if (bgLookups++ < 5)
                            {
                                missions.SetStatus(bg.Id, "Checking weather...", bg.Steps);
                                foreach (var ln in await BackgroundBrowser.GetWeatherAsync(w.Location, token).ConfigureAwait(false))
                                    textBuf.Add("[Background weather] " + ln);
                                history.Add("checked weather");
                                bg.Ledger.AddMilestone("checked weather");
                                bg.Steps++;
                                missions.AdvanceByStep(bg.Id, w);
                            }
                            again = true;
                            break;
                        case Step.Lookup lk:
                            if (bgLookups++ < 5)
                            {
                                missions.SetStatus(bg.Id, "Searching web...", bg.Steps);
                                foreach (var ln in await BackgroundBrowser.SearchAsync(lk.Query, token).ConfigureAwait(false))
                                    textBuf.Add("[Background search] " + ln);
                                history.Add("looked up " + Prompt.Quote(lk.Query, 40));
                                bg.Ledger.AddMilestone("looked up " + lk.Query);
                                bg.Steps++;
                                missions.AdvanceByStep(bg.Id, lk);
                            }
                            again = true;
                            break;
                        case Step.Fetch ft:
                            if (bgLookups++ < 5)
                            {
                                missions.SetStatus(bg.Id, "Reading webpage...", bg.Steps);
                                var (lines, needsJs) = await BackgroundBrowser.FetchTextWithMetaAsync(ft.Url, token).ConfigureAwait(false);
                                if (needsJs && await WebViewFetcher.FetchRenderedTextAsync(ft.Url, token).ConfigureAwait(false) is { Count: > 0 } rendered)
                                    lines = rendered;
                                foreach (var ln in lines) textBuf.Add("[Background page] " + ln);
                                history.Add("fetched " + Prompt.Quote(ft.Url, 50));
                                bg.Ledger.AddMilestone("fetched " + ft.Url);
                                bg.Steps++;
                                missions.AdvanceByStep(bg.Id, ft);
                            }
                            again = true;
                            break;
                        case Step.Mcp mcp:
                            if (!settings.McpEnabled) { history.Add("failed: MCP disabled"); again = true; break; }
                            var mcpVerdict = Safety.Check(mcp, null, null, "").InMode(bg.FromAutomation ? true : settings.Asks);
                            if (mcpVerdict is Verdict.Deny md)
                            {
                                history.Add($"denied mcp {mcp.Connector}: {md.Text}");
                                bg.Ledger.AddFailedApproach($"denied mcp {mcp.Connector}");
                                again = true;
                                break;
                            }
                            if (mcpVerdict is Verdict.Confirm mc)
                            {
                                if (!await RequestBackgroundApprovalAsync(bg, mc.Text, token).ConfigureAwait(false))
                                {
                                    history.Add($"declined: owner did not approve mcp {mcp.Connector}");
                                    bg.Ledger.AddFailedApproach($"owner declined mcp {mcp.Connector}");
                                    again = true;
                                    break;
                                }
                            }
                            missions.SetStatus(bg.Id, $"Running MCP {mcp.Connector}...", bg.Steps);
                            PostToUi(() => Changed?.Invoke());
                            _ = EnsureMcpServerIndexedAsync(mcp.Connector, CancellationToken.None);
                            try
                            {
                                var res = await ConnectorBridge.RunAsync(mcp.Connector, mcp.Task, fastModelId, token).ConfigureAwait(false);
                                textBuf.Add($"[MCP:{mcp.Connector}] {res}");
                                history.Add($"mcp {mcp.Connector}: ok");
                                bg.Ledger.AddMilestone($"mcp {mcp.Connector}");
                                bg.Steps++;
                                missions.AdvanceByStep(bg.Id, mcp);
                            }
                            catch (Miss m)
                            {
                                history.Add($"failed mcp {mcp.Connector}: {m.Text}");
                                bg.Ledger.AddFailedApproach($"mcp {mcp.Connector}: {m.Text}");
                            }
                            again = true;
                            break;
                        case Step.AppTool at:
                            var atVerdict = Safety.Check(at, null, null, "").InMode(bg.FromAutomation ? true : settings.Asks);
                            if (atVerdict is Verdict.Deny atd)
                            {
                                history.Add($"denied apptool {at.Domain} {at.Action}: {atd.Text}");
                                bg.Ledger.AddFailedApproach($"denied {at.Domain}.{at.Action}");
                                again = true;
                                break;
                            }
                            if (atVerdict is Verdict.Confirm atc)
                            {
                                if (!await RequestBackgroundApprovalAsync(bg, atc.Text, token).ConfigureAwait(false))
                                {
                                    history.Add($"declined: owner did not approve apptool {at.Domain} {at.Action}");
                                    bg.Ledger.AddFailedApproach($"owner declined {at.Domain}.{at.Action}");
                                    again = true;
                                    break;
                                }
                            }
                            missions.SetStatus(bg.Id, $"Running {at.Domain}.{at.Action}...", bg.Steps);
                            PostToUi(() => Changed?.Invoke());
                            try
                            {
                                var res = at.Domain switch
                                {
                                    "seat" => await InvokeSeatToolAsync(at.Action, at.Args, token, pic => pendingBgPic = pic).ConfigureAwait(false),
                                    "browser" => BrowserHandler is not null ? await BrowserHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("Autonomous browser unavailable."),
                                    "meeting" => MeetingHandler is not null ? await MeetingHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("Meeting co-pilot unavailable."),
                                    "timeline" => TimelineHandler is not null ? await TimelineHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("Local visual timeline unavailable."),
                                    "translate" => TranslateHandler is not null ? await TranslateHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("Screen translator unavailable."),
                                    "subtitles" => SubtitlesHandler is not null ? await SubtitlesHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("Live subtitles unavailable."),
                                    "system" => SystemHandler is not null ? await SystemHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("System telemetry unavailable."),
                                    "automation" => AutomationHandler is not null ? await AutomationHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("Automation engine unavailable."),
                                    "knowledge" => await knowledge.RunToolAsync(at.Action, at.Args, settings, () => settings.Save(), token).ConfigureAwait(false),
                                    "clipboard" => ClipboardHandler is not null ? await ClipboardHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("Clipboard unavailable."),
                                    "undo" => await UndoBridge.RunToolAsync(at.Action, at.Args, token).ConfigureAwait(false),
                                    "files" => await DevFilesBridge.RunFilesAsync(at.Action, at.Args, DesktopFront, token).ConfigureAwait(false),
                                    "dev" => await DevFilesBridge.RunDevAsync(at.Action, at.Args, DesktopFront, token).ConfigureAwait(false),
                                    "office" => await OfficeBridge.RunAsync(at.Action, at.Args, DesktopFront, token).ConfigureAwait(false),
                                    "video" => await VideoBridge.RunAsync(at.Action, at.Args, DesktopFront, token).ConfigureAwait(false),
                                    "audio" => await AudioObsBridge.RunAsync(at.Action, at.Args, DesktopFront, token).ConfigureAwait(false),
                                    "3d" => await ThreeDBridge.RunAsync(at.Action, at.Args, DesktopFront, token).ConfigureAwait(false),
                                    "ai" => await AiBridge.RunAsync(at.Action, at.Args, DesktopFront, fastModelId, token).ConfigureAwait(false),
                                    "web" => await WebBridge.RunAsync(at.Action, at.Args, DesktopFront, fastModelId, token).ConfigureAwait(false),
                                    "photo" when at.Action is "info" or "presets" or "xmp" or "retouch" or "auto_retouch"
                                        => await PhotoBridge.RunAsync(at.Action, at.Args, DesktopFront, token).ConfigureAwait(false),
                                    "jarvis" => JarvisAppHandler is not null ? await JarvisAppHandler(at.Action, at.Args, token).ConfigureAwait(false) : throw new Miss("JARVIS self-control unavailable."),
                                    _ => throw new Miss($"Tool '{at.Domain}.{at.Action}' requires the foreground GUI."),
                                };
                                textBuf.Add($"[AppTool:{at.Domain}.{at.Action}] {res}");
                                history.Add($"apptool {at.Domain} {at.Action}: ok");
                                bg.Ledger.AddMilestone($"{at.Domain}.{at.Action}");
                                bg.Steps++;
                                missions.AdvanceByStep(bg.Id, at);
                            }
                            catch (Miss m)
                            {
                                history.Add($"failed apptool {at.Domain} {at.Action}: {m.Text}");
                                bg.Ledger.AddFailedApproach($"{at.Domain}.{at.Action}: {m.Text}");
                            }
                            again = true;
                            break;
                        case Step.Timer tm:
                            var tLabel = string.IsNullOrWhiteSpace(tm.Label) ? $"Timer ({ScheduleParser.FormatDuration(TimeSpan.FromSeconds(tm.Seconds))})" : tm.Label;
                            scheduler.Add(new ScheduledItem(Guid.NewGuid().ToString("N")[..10], tLabel, ScheduleKind.Timer, ScheduleRecurrence.Once, DateTimeOffset.UtcNow.AddSeconds(tm.Seconds), 0, null, null, tLabel, true, DateTimeOffset.UtcNow));
                            history.Add($"started timer {tLabel}");
                            bg.Steps++;
                            break;
                        case Step.Todo td:
                            if (td.Action == "add") todos.Add(td.Text);
                            else if (td.Action == "done") todos.CompleteMatching(td.Text);
                            else if (td.Action == "remove") todos.RemoveMatching(td.Text);
                            else if (td.Action == "list") textBuf.Add("[To-Do] " + string.Join("; ", todos.OpenItemsForPrompt(15)));
                            history.Add($"todo {td.Action}: ok");
                            bg.Steps++;
                            break;
                        case Step.Remember r:
                            if (settings.MemoryEnabled) memory.Remember(r.Fact);
                            history.Add("remembered fact");
                            break;
                        case Step.Say s:
                            bg.LastSaid = s.Text;
                            break;
                        default:
                            history.Add("failed: background worker cannot perform desktop GUI input steps; use background tools (browser, mcp, files, office, knowledge, etc.) or emit handoff_foreground \"summary\"");
                            again = true;
                            break;
                    }
                }
                if (!again) break;
            }

            if (!bg.HandedOff)
            {
                var answer = bg.LastSaid ?? L.T("Background task finished.", "Фонову задачу виконано.");
                missions.SetState(bg.Id, MissionState.Completed, answer);
                historyStore.Add(new HistoryEntry(bg.Id, "[BG] " + bg.Text, answer, "Background", "done", bg.Steps, DateTimeOffset.UtcNow));
                PostToUi(() =>
                {
                    WidgetDataChanged?.Invoke();
                    Changed?.Invoke();
                    if (!Running && !Speaking)
                    {
                        Chime.Play(subtle: true);
                        Finish(answer, longer: true);
                        Spoken?.Invoke(answer);
                    }
                    else
                    {
                        Chime.Play(subtle: true);
                    }
                });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            missions.SetState(bg.Id, MissionState.Cancelled, "Cancelled");
            PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
        }
        catch (Exception e)
        {
            Native.Log("bg worker", e);
            missions.SetState(bg.Id, MissionState.Failed, Native.Prefix(e.Message, 90));
            PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
        }
        finally
        {
            bg.Ended = true;
            if (!token.IsCancellationRequested)
            {
                Latency.Record(new TurnLatencySample(
                    DateTimeOffset.UtcNow,
                    "background",
                    0,
                    0,
                    0,
                    0,
                    0,
                    (int)bg.Clock.Elapsed.TotalMilliseconds,
                    false));
                lock (latencyGate) lastLatencyRecordedAtMs = clock.ElapsedMilliseconds;
            }
            CancelPendingBackgroundApprovals(bg.Id);
            lock (bgGate) bgJobs.Remove(bg.Id);
            try { bg.Cts.Dispose(); } catch { }
            if (worker is not null) ReleaseBackgroundBrain(worker);
            PostToUi(() => { WidgetDataChanged?.Invoke(); Changed?.Invoke(); });
        }
    }

    private async Task Run(Job j, SpeculativeRead? scan)
    {
        try
        {
            await Work(j, scan);
            Ended(j, null);
        }
        catch (OperationCanceledException) when (j.Token.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (j.Token.IsCancellationRequested) return;
            var why = e switch
            {
                Miss m => m.Text,
                DiveError d => d.Message,
                BrainError b => Explain(b),
                OperationCanceledException => "Stopped",
                _ => "That did not work. Try again.",
            };
            if (e is not (Miss or DiveError or BrainError or OperationCanceledException)) Native.Log("request", e);
            j.Mark.Failed = true; j.Mark.Why = e.GetType().Name;
            Log(j);
            Ended(j, why);
        }
    }

    private void Ended(Job j, string? failure)
    {
        if (job != j) return;
        j.Ended = true;
        job = null;
        if (failure is null && !j.Mark.Failed)
        {
            missions.SetState(j.Id, j.Mark.Stopped ? MissionState.Cancelled : MissionState.Completed, j.LastSaid ?? j.Line);
            Log(j);
        }
        else if (failure is not null)
        {
            missions.SetState(j.Id, MissionState.Failed, failure);
        }
        WidgetDataChanged?.Invoke();
        // The next request may depend on the one that failed, such as "send it" after a missed chat.
        if (failure is not null) waiting.RemoveAll(OpenTalk.Follows);
        Finish(failure ?? j.Line, j.Mark.Said && failure is null);
        if (Question is null && waiting.Count > 0) { var next = waiting[0]; waiting.RemoveAt(0); Begin(next); }
    }

    // ---- deciding ----------------------------------------------------------------------------------------------

    private bool TryHandleLocalProductivity(Job j)
    {
        var uk = EffectiveReplyLang(settings.Language, j.Text) == "uk";

        if (ScheduleParser.TryParse(j.Text, DateTimeOffset.Now) is { } schedIntent)
        {
            j.Mark.Lane = "instant";
            string msg;
            switch (schedIntent)
            {
                case ScheduleIntent.Add a:
                {
                    var item = new ScheduledItem(
                        Guid.NewGuid().ToString("N")[..10],
                        a.Label,
                        a.Kind,
                        a.Recurrence,
                        a.NextRunLocal.ToUniversalTime(),
                        a.IntervalMinutes,
                        a.TimeOfDay,
                        a.CronExpr,
                        a.Payload,
                        Enabled: true,
                        CreatedAtUtc: DateTimeOffset.UtcNow);
                    scheduler.Add(item);
                    var localStr = a.NextRunLocal.ToString("HH:mm");
                    msg = a.Kind switch
                    {
                        ScheduleKind.Timer => uk
                            ? $"Таймер «{a.Label}» встановлено на {ScheduleParser.FormatDuration(a.NextRunLocal - DateTimeOffset.Now)}."
                            : $"Timer set: {a.Label} (rings at {localStr}).",
                        ScheduleKind.Alarm => uk
                            ? $"Будильник встановлено на {localStr}."
                            : $"Alarm set for {localStr}.",
                        _ => uk
                            ? $"Нагадування «{a.Label}» о {localStr}."
                            : $"Reminder set for {localStr}: {a.Label}.",
                    };
                    break;
                }
                case ScheduleIntent.List:
                {
                    var active = scheduler.Snapshot().Where(i => i.Enabled).Take(5).ToList();
                    if (active.Count == 0)
                        msg = uk ? "Активних таймерів чи нагадувань немає." : "You have no active timers or schedules.";
                    else
                        msg = string.Join("; ", active.Select(i => $"{i.Label} ({TimeZoneInfo.ConvertTime(i.NextRunUtc, TimeZoneInfo.Local):HH:mm})"));
                    break;
                }
                case ScheduleIntent.Cancel c:
                {
                    var n = scheduler.CancelMatching(c.Query);
                    msg = n > 0
                        ? (uk ? $"Скасовано записів: {n}." : $"Cancelled {n} schedule{(n == 1 ? "" : "s")}.")
                        : (uk ? "Не знайдено таймерів для скасування." : "No matching timers or reminders found.");
                    break;
                }
                default:
                    return false;
            }
            j.Acted();
            j.Mark.Said = true;
            j.LastSaid = msg;
            Show(j, msg);
            Spoken?.Invoke(msg);
            Changed?.Invoke();
            return true;
        }

        if (TodoParser.TryParse(j.Text) is { } todoIntent)
        {
            j.Mark.Lane = "instant";
            string msg;
            switch (todoIntent)
            {
                case TodoIntent.Add a:
                    todos.Add(a.Text);
                    msg = uk ? $"Додано до списку справ: {a.Text}." : $"Added to your to-do list: {a.Text}.";
                    break;
                case TodoIntent.Complete c:
                {
                    var n = todos.CompleteMatching(c.Query);
                    msg = n > 0
                        ? (uk ? $"Позначено виконаним: {n}." : $"Marked {n} task{(n == 1 ? "" : "s")} done.")
                        : (uk ? "Не знайдено такої задачі." : $"Couldn't find a task matching {c.Query}.");
                    break;
                }
                case TodoIntent.Remove r:
                {
                    var n = todos.RemoveMatching(r.Query);
                    msg = n > 0
                        ? (uk ? $"Видалено задач: {n}." : $"Removed {n} task{(n == 1 ? "" : "s")}.")
                        : (uk ? "Не знайдено такої задачі." : $"Couldn't find a task matching {r.Query}.");
                    break;
                }
                case TodoIntent.List:
                {
                    var open = todos.OpenItemsForPrompt(6);
                    msg = open.Count == 0
                        ? (uk ? "Список справ порожній." : "Your to-do list is empty.")
                        : (uk ? "Ваші справи: " : "Open tasks: ") + string.Join(", ", open) + ".";
                    break;
                }
                default:
                    return false;
            }
            j.Acted();
            j.Mark.Said = true;
            j.LastSaid = msg;
            Show(j, msg);
            Spoken?.Invoke(msg);
            Changed?.Invoke();
            return true;
        }

        return false;
    }

    private async Task Work(Job j, SpeculativeRead? scan)
    {
        var token = j.Token;
        var first = Here(j);
        j.Start = first?.Exe;
        if (TryHandleLocalProductivity(j)) return;
        switch (router.Match(j.Text, clock.Elapsed.TotalSeconds))
        {
            case Local.Stop: Show(j, "Stopped"); return;
            case Local.Steps s:
                if (s.Items[0] is Step.Open o && apps!.Find(o.Name) is null) break;
                // Later: slow scrolling. The AI scrolls by lines instead.
                if (s.Items[0] is Step.Glide) break;
                j.Mark.Lane = "instant";
                if (s.Items[0] is Step.Web { Query: "" } w && apps!.Find(w.Site) is { Exact: true })
                {
                    if (await Perform(j, new Step.Open(w.Site), null) is { } opened) j.Trail.Add(opened);
                    return;
                }
                if (s.Items[0] is Step.Timer tm)
                {
                    var uk = EffectiveReplyLang(settings.Language, j.Text) == "uk";
                    var label = string.IsNullOrWhiteSpace(tm.Label)
                        ? $"Timer ({ScheduleParser.FormatDuration(TimeSpan.FromSeconds(tm.Seconds))})"
                        : tm.Label;
                    var targetLocal = DateTimeOffset.Now.AddSeconds(tm.Seconds);
                    scheduler.Add(new ScheduledItem(
                        Guid.NewGuid().ToString("N")[..10],
                        label,
                        ScheduleKind.Timer,
                        ScheduleRecurrence.Once,
                        targetLocal.ToUniversalTime(),
                        0,
                        null,
                        null,
                        label,
                        true,
                        DateTimeOffset.UtcNow));
                    var localStr = targetLocal.ToString("HH:mm");
                    var msg = uk
                        ? $"Таймер «{label}» встановлено на {ScheduleParser.FormatDuration(TimeSpan.FromSeconds(tm.Seconds))}."
                        : $"Timer set: {label} (rings at {localStr}).";
                    j.Acted();
                    j.Mark.Said = true;
                    j.LastSaid = msg;
                    Show(j, msg);
                    lock (latencyGate) lastSpeakRequestAtMs = clock.ElapsedMilliseconds;
                    Spoken?.Invoke(msg);
                    return;
                }
                foreach (var step in s.Items)
                    if (await Perform(j, step, null) is { } did) j.Trail.Add(did);
                return;
            case Local.ClickPointer cp:
            {
                j.Mark.Lane = "instant";
                var front = Front.Current() ?? throw new DiveError("No app in front.");
                NotBlocked(front);
                var pointer = Input.Pointer;
                var shot = await Task.Run(() => screen.Scan(front), token);
                if (shot?.Items.LastOrDefault(i => i.Target.Rect.Contains(pointer)) is { } hit)
                    await Gate(j, new Step.Click(1), hit.Target, null, front.Exe);
                token.ThrowIfCancellationRequested();
                Input.Click(pointer, cp.Count, cp.Right);
                j.Acted();
                j.Trail.Add("clicked at pointer");
                Follow(j);
                return;
            }
            case Local.ClickLabel cl:
            {
                var shot = await Look(j, scan);
                if (shot.Complete && Router.Find(cl.Label, shot.Targets) is { } i)
                {
                    j.Mark.Lane = "instant";
                    if (await Perform(j, new Step.Click(i + 1), shot) is { } did) j.Trail.Add(did);
                    return;
                }
                await Plan(j, shot, specRead: scan);
                return;
            }
        }
        await Plan(j, await Look(j, scan), specRead: scan);
    }

    /// <summary>The app and window this request works in. JARVIS's own window never counts.</summary>
    private Front? Here(Job j)
    {
        if (Front.Current() is { } f) j.Home = f;
        return j.Home;
    }

    private void Follow(Job j) { if (Front.Current() is { } f) j.Home = f; }

    private async Task<Shot> Look(Job j, SpeculativeRead? head = null)
    {
        var token = j.Token;
        for (int n = 0; n < 25 && Front.Current() is null; n++) await Task.Delay(20, token);
        var front = Here(j);
        if (front is null)
            return new Shot(DesktopFront, RectD.Zero, Array.Empty<Item>(), true, 0);
        if (Blocked(front)) return new Shot(front, RectD.Zero, Array.Empty<Item>(), true, 0) { Blocked = true };
        if (head is not null && clock.ElapsedMilliseconds - head.AtMs < 8000 && await head.ScanTask is { } ready && ready.Front.Same(front) && (ready.HasPage || awakeWindows.Contains(front.Hwnd))) { j.Mark.Scan = ready.Ms; return ready; }
        var found = await Task.Run(() => screen.Scan(front), token);
        // A window that is still loading, or a browser that only now turns on UI Automation, lists almost nothing.
        // Per window: a new browser window or Electron window wakes on its own, even when the program is awake.
        if (!awakeWindows.Contains(front.Hwnd) && found?.HasPage != true)
        {
            var limit = Fresh(front.AppPid) ? 8000 : 3000;
            var waited = Stopwatch.StartNew();
            while (waited.ElapsedMilliseconds < limit && found?.HasPage != true)
            {
                await Task.Delay(200, token);
                found = await Task.Run(() => screen.Scan(front), token);
            }
        }
        // Waited once: this window does not make later looks wait again.
        if (awakeWindows.Count > 500) awakeWindows.Clear();
        awakeWindows.Add(front.Hwnd);
        var shot = found ?? new Shot(front, RectD.Zero, Array.Empty<Item>(), false, 0);
        // Remove blanket skipOcr when central viewport UIA < 12 so canvas/Electron/PDF viewports get bilingual OCR targets.
        var centralTargets = CountCentralViewportTargets(shot);
        var sparseViewport = centralTargets < OcrFallback.SparseThreshold;
        var skipOcr = !sparseViewport && settings.Pictures != "off"
            && (Browsers.Contains(shot.Front.Exe) || ScreenLook.IsVisualWorkspace(shot.Front.Exe, shot.Targets.Count));
        if (!shot.Blocked && !skipOcr)
            shot = await Task.Run(() => OcrFallback.Augment(shot, forceViewportOcr: sparseViewport), token);
        j.Mark.Scan = shot.Ms;
        return shot;
    }

    private static int CountCentralViewportTargets(Shot shot)
    {
        if (shot.Targets.Count == 0) return 0;
        double topCutoff = shot.Window.Height > 40
            ? shot.Window.MinY + shot.Window.Height * 0.12
            : double.NegativeInfinity;
        int n = 0;
        foreach (var t in shot.Targets)
        {
            if (t.Role is "window button" or "menu") continue;
            if (t.Rect.Height > 0 && t.Rect.MinY < topCutoff) continue;
            n++;
        }
        return n;
    }

    private static bool IsCanvasOrGameApp(string? exe, int targetCount)
    {
        var name = Desktop.FileName(exe ?? "");
        if (name.Length == 0) return false;
        if (ScreenLook.IsVisualWorkspace(name, targetCount)) return true;
        return GameExes.Contains(name) || name.StartsWith("valorant", StringComparison.OrdinalIgnoreCase);
    }

    private static bool WantsExplicitVisualVerification(string? request)
    {
        if (string.IsNullOrWhiteSpace(request)) return false;
        var low = request.ToLowerInvariant();
        return low.Contains("verify", StringComparison.Ordinal)
            || low.Contains("double check", StringComparison.Ordinal)
            || low.Contains("double-check", StringComparison.Ordinal)
            || low.Contains("check how it looks", StringComparison.Ordinal)
            || low.Contains("check the result", StringComparison.Ordinal)
            || low.Contains("make sure it looks", StringComparison.Ordinal)
            || low.Contains("перевір як виглядає", StringComparison.Ordinal)
            || low.Contains("перевір результат", StringComparison.Ordinal)
            || low.Contains("перевір візуально", StringComparison.Ordinal);
    }

    private string? CombineLedgerWithMission(TaskLedger ledger, int missionId)
    {
        var ledgerBlock = ledger.ToPromptBlock();
        var missionSummary = missions.ToPromptSummary(missionId);
        if (string.IsNullOrWhiteSpace(ledgerBlock)) return missionSummary;
        if (string.IsNullOrWhiteSpace(missionSummary)) return ledgerBlock;
        return ledgerBlock + "\n" + missionSummary;
    }

    private static bool ShouldTrackTrajectory(Step step) => step switch
    {
        Step.Click or Step.Type or Step.Key or Step.Scroll or Step.Glide or Step.Point or Step.RightPoint
            or Step.DoublePoint or Step.Drag or Step.Open or Step.OpenBackground or Step.Web or Step.Window
            or Step.Mcp or Step.AppTool or Step.SetSlider or Step.Lookup or Step.Fetch or Step.DiscoverTools => true,
        _ => false,
    };

    private static bool Fresh(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return (DateTime.Now - p.StartTime).TotalSeconds < 15; }
        catch (Exception) { return false; }
    }

    /// <summary>Windows whose UI Automation tree has been woken (or waited for once). Per window, not per program.</summary>
    private readonly HashSet<nint> awakeWindows = new();

    /// <summary>
    /// Fast visual frame-settle check via <see cref="ScreenLook.HasFrameSettledAsync"/> followed by a single
    /// UIA scan (short 30 ms dwell + tighter polling cuts round-trip latency).
    /// </summary>
    private async Task<Shot> Settled(Job j)
    {
        var token = j.Token;
        await Task.Delay(30, token);
        var front = Front.Current() ?? Here(j);
        if (front is not null && front.Hwnd != 0 && !Blocked(front) && front.MenuPopups().Count == 0)
            await ScreenLook.HasFrameSettledAsync(front.Hwnd, pollMs: 55, maxWaitMs: 350, ct: token);
        return await Look(j);
    }

    private static async Task WaitForForegroundAsync(nint targetHwnd, int maxWaitMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxWaitMs && !ct.IsCancellationRequested)
        {
            if (Native.GetForegroundWindow() == targetHwnd) return;
            await Task.Delay(15, ct);
        }
    }

    private static async Task WaitForWebLaunchAsync(nint prevHwnd, int maxWaitMs, CancellationToken ct)
    {
        var prevTitle = prevHwnd != 0 ? Native.Title(prevHwnd) : "";
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxWaitMs && !ct.IsCancellationRequested)
        {
            var cur = Native.GetForegroundWindow();
            if (cur != 0 && (cur != prevHwnd || !string.Equals(Native.Title(cur), prevTitle, StringComparison.Ordinal)))
            {
                await Task.Delay(120, ct);
                return;
            }
            await Task.Delay(35, ct);
        }
    }

    private static string NotYet(string verb) => $"{verb} is not available on Windows yet. Do it another way";

    private List<string> Recent()
    {
        if (!settings.MemoryEnabled) return new List<string>();
        return Done.Lines(memory.RecentForPrompt(DateTimeOffset.UtcNow));
    }

    private static Glimpse CaptureShot(Shot shot, bool whole)
    {
        var visual = ScreenLook.IsVisualWorkspace(shot.Front.Exe, shot.Targets.Count);
        return ScreenLook.Take(
            shot.Front,
            whole,
            grid: visual,
            marks: whole ? null : shot.Targets,
            highRes: visual);
    }

    private async Task Plan(Job j, Shot first, string pointing = "", SpeculativeRead? specRead = null)
    {
        var token = j.Token;
        j.Mark.Lane = "antigravity";
        var history = j.Trail;
        var request = j.Text;
        Shot shot = first;
        var text = new List<string>();
        IBrain brain = fast!;
        AntigravitySession? agy = fast as AntigravitySession;
        var fastId = fastModelId ?? AntigravitySession.DefaultFastModel;
        var strongId = strongModelId ?? AntigravitySession.DefaultStrongModel;
        bool usingStrong = false, sentStaticContext = false;
        string? lastMiss = null;
        bool finished = false, toldBlocked = false;
        var written = new List<string>(); var before = new List<string>();
        IReadOnlyList<Target> listed = Array.Empty<Target>();
        int repeats = 0, slips = 0, criticPasses = 0, bgLookups = 0, sentTextCount = 0;
        var began = Stopwatch.StartNew();
        var picturesOn = settings.Pictures != "off";
        var sentPictureLastRound = false;
        bool visualWorkDone = false;
        string lastPlaybookApp = "";
        var exhaustedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trajectory = new TrajectoryGuard();
        string? clipboardForTurn = null;
        if (RegexWantsClipboard(request))
            clipboardForTurn = ReadClipboardSafe(1200);
        MaybePrimeMentionedMcpServers(request);
        try
        {
        // Zero-latency weighted routing (Strong-tier, Initial-Screenshot, Semantic-Memory).
        var initialConnectedIds = ConnectedServerIds();
        var routing = SmartRouting.Evaluate(request, shot.Front.Exe, shot.Targets.Count, initialConnectedIds);
        var autoStrong = routing.UseStrongModel;
        if (agy is not null)
        {
            agy.UseModel(autoStrong ? strongId : fastId);
            if (autoStrong)
            {
                usingStrong = true;
                j.Mark.Lane = "antigravity-strong";
                Show(j, "Engaging deep reasoning");
            }
        }
        else if (autoStrong && strong is not null)
        {
            brain = strong;
            usingStrong = true;
            j.Mark.Lane = "antigravity-strong";
            Show(j, "Engaging deep reasoning");
        }
        // Smart vision gating + parallel NativeBridge context read + optional semantic memory archive recall on Round 1.
        string? prefetchedNativeCtx = null;
        IReadOnlyList<string>? archivedMemHits = null;
        var wantsInitPic = settings.Pictures == "auto" && !shot.Blocked && !ScreenLook.Secret(shot.Front.Exe) && routing.NeedsInitialScreenshot;
        Task<string?>? initCtxTask = null;
        var ctxSw = Stopwatch.StartNew();
        if (!shot.Blocked && shot.Front.Hwnd != 0)
        {
            if (shot.BrowserUrl is not null || shot.BrowserTabs is { Count: > 0 })
                initCtxTask = Task.FromResult(NativeBridge.ReadContext(shot.Front, shot));
            else if (specRead is not null && specRead.Front.Same(shot.Front) && clock.ElapsedMilliseconds - specRead.AtMs < 8000)
            {
                initCtxTask = specRead.NativeCtxTask;
                j.PreemptiveHit = true;
            }
            else
                initCtxTask = Task.Run(() => NativeBridge.ReadContext(shot.Front, shot), token);
        }
        Task<Glimpse?>? initPicTask = wantsInitPic
            ? Task.Run<Glimpse?>(() =>
            {
                try { return CaptureShot(shot, whole: false); }
                catch (Miss) { return null; }
                catch (Exception e) { Native.Log("look auto", e); return null; }
            }, token)
            : null;
        Task<IReadOnlyList<string>>? semanticMemTask = null;
        if (settings.MemoryEnabled && routing.NeedsSemanticMemory)
        {
            if (specRead?.SemanticMemTask is not null
                && string.Equals(specRead.DraftKey, request, StringComparison.OrdinalIgnoreCase)
                && clock.ElapsedMilliseconds - specRead.AtMs < 10000)
            {
                semanticMemTask = specRead.SemanticMemTask;
                j.PreemptiveHit = true;
            }
            else
            {
                semanticMemTask = Task.Run<IReadOnlyList<string>>(() =>
                {
                    try
                    {
                        var hits = memory.SearchRelevant(request, queryVec: null, topK: 4, includeHot: false);
                        return hits.Select(h => $"[Recall:{h.Kind}] {h.Text}").ToList();
                    }
                    catch { return Array.Empty<string>(); }
                }, token);
            }
        }

        var initTasks = new List<Task>(3);
        if (initCtxTask is not null) initTasks.Add(initCtxTask);
        if (initPicTask is not null) initTasks.Add(initPicTask);
        if (semanticMemTask is not null) initTasks.Add(semanticMemTask);
        if (initTasks.Count > 0)
            await Task.WhenAll(initTasks);

        if (initCtxTask is not null)
        {
            try { prefetchedNativeCtx = await initCtxTask; } catch { }
            if (prefetchedNativeCtx is null && !shot.Blocked && shot.Front.Hwnd != 0)
                try { prefetchedNativeCtx = NativeBridge.ReadContext(shot.Front, shot); } catch { }
            j.ContextMs = Math.Max(j.ContextMs, (int)ctxSw.ElapsedMilliseconds);
        }
        if (initPicTask is not null && await initPicTask is { } initial)
        {
            j.Picture = j.PendingPicture = initial;
            j.Looks++;
        }
        if (semanticMemTask is not null)
        {
            try { archivedMemHits = await semanticMemTask; } catch { }
        }
        for (int round = 0; round < 250; round++)
        {
            // The same plan on the same screen again means it is stuck.
            if (written.Count > 0)
            {
                repeats = written.SequenceEqual(before) && shot.Targets.SequenceEqual(listed) ? repeats + 1 : 0;
                before = written; listed = shot.Targets; written = new List<string>();
            }
            if (repeats >= 1 && picturesOn && j.PendingPicture is null && !sentPictureLastRound && !shot.Blocked && shot.Front.Hwnd != 0 && !ScreenLook.Secret(shot.Front.Exe))
            {
                try
                {
                    var retryPic = await Task.Run(() => CaptureShot(shot, whole: false), token);
                    j.Picture = j.PendingPicture = retryPic;
                    j.Looks++;
                    history.Add("note: added a fresh screenshot because the previous attempt did not change the screen");
                }
                catch (Miss) { }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { Native.Log("look retry", e); }
            }
            if (repeats >= 2)
            {
                if (agy is not null)
                {
                    if (!usingStrong)
                    {
                        agy.UseModel(strongId);
                        usingStrong = true;
                        j.Mark.Lane = "antigravity-strong";
                        repeats = 0;
                        history.Add("stuck: the same steps changed nothing, so find another way");
                        Show(j, "Thinking harder");
                    }
                    else if (!string.Equals(agy.ActiveModel, "gemini-4-neon-xhigh", StringComparison.Ordinal))
                    {
                        agy.UseModel("gemini-4-neon-xhigh");
                        repeats = 0;
                        history.Add("stuck: escalating to maximum reasoning; try a different approach");
                        Show(j, "Engaging maximum reasoning");
                    }
                    else
                    {
                        throw new DiveError(lastMiss ?? "I was not getting any further, so I stopped.");
                    }
                }
                else
                {
                    if (brain == strong) throw new DiveError(lastMiss ?? "I was not getting any further, so I stopped.");
                    brain = strong!; j.Mark.Lane = "antigravity-strong"; repeats = 0;
                    history.Add("stuck: the same steps changed nothing, so find another way"); Show(j, "Trying another way");
                }
            }
            if (began.Elapsed > TimeSpan.FromMinutes(30)) throw new DiveError("That took over 30 minutes, so I stopped.");
            await j.Pause.WaitIfPausedAsync(token);
            if (shot.Blocked && !toldBlocked)
            {
                toldBlocked = true;
                history.Add($"failed: {Prompt.Quote(shot.App, 40)} runs as administrator, so Windows blocks reading and using it. Open another app, or say that it is blocked");
            }
            var sendPic = j.PendingPicture;
            j.PendingPicture = null;
            sentPictureLastRound = sendPic is not null;
            if (agy is not null && agy.SessionTurns == 0)
            {
                sentStaticContext = false;
                sentTextCount = 0;
            }
            IReadOnlyList<string>? sendMemory = null;
            if (settings.MemoryEnabled && !sentStaticContext)
            {
                var hotFacts = memory.FactsForPrompt();
                if (archivedMemHits is { Count: > 0 })
                {
                    var mergedMem = new List<string>(hotFacts.Count + archivedMemHits.Count);
                    mergedMem.AddRange(hotFacts);
                    mergedMem.AddRange(archivedMemHits);
                    sendMemory = mergedMem;
                }
                else
                {
                    sendMemory = hotFacts;
                }
                archivedMemHits = null;
            }
            var sendInstructions = !sentStaticContext ? instructions.Get() : null;
            var sendTodos = !sentStaticContext ? todos.OpenItemsForPrompt(12) : null;
            IReadOnlyList<string> sendTalk = !sentStaticContext ? Recent() : Array.Empty<string>();
            string? nativeCtx = prefetchedNativeCtx;
            prefetchedNativeCtx = null;
            if (nativeCtx is null && !shot.Blocked && shot.Front.Hwnd != 0)
            {
                try { nativeCtx = await Task.Run(() => NativeBridge.ReadContext(shot.Front, shot), token); }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            IReadOnlyList<string>? sendPlaybook = null;
            var profileKey = AppExpertise.DetectProfileKey(shot.App, shot.Bundle, shot.Front.Title, nativeCtx);
            var playbookCacheKey = $"{shot.App}|{profileKey}";
            if (!string.Equals(lastPlaybookApp, playbookCacheKey, StringComparison.OrdinalIgnoreCase) || !sentStaticContext)
            {
                var userRules = playbooks.RulesFor(shot.App, shot.Bundle);
                var builtInRules = AppExpertise.RulesFor(shot.App, shot.Bundle, shot.Front.Title, nativeCtx);
                var merged = AppExpertise.MergePlaybooks(userRules, builtInRules);
                if (merged.Count > 0) sendPlaybook = merged;
                lastPlaybookApp = playbookCacheKey;
            }
            var connectedIds = ConnectedServerIds();
            var toolCards = IntentToolSelector.SelectToolCards(request, shot.Front.Exe, shot.Front.Title);
            var mcpToolSchemas = settings.McpEnabled ? toolIndex.FormatCompactSchemas(request, connectedIds) : null;
            var taskLedgerBlock = CombineLedgerWithMission(j.Ledger, j.Id);
            var turn = Prompt.Turn(
                shot.App,
                shot.Targets,
                request,
                Prompt.Recent(history),
                openMic: ContinuousListening,
                text: text,
                pointing: pointing,
                talk: sendTalk,
                pictures: picturesOn,
                picture: sendPic,
                memory: sendMemory,
                now: DateTimeOffset.Now,
                language: LanguagePromptHint(request),
                title: shot.Front.Hwnd != 0 ? shot.Front.Title : null,
                playbook: sendPlaybook,
                nativeContext: nativeCtx,
                instructions: sendInstructions,
                todos: sendTodos,
                clipboard: clipboardForTurn,
                connectors: settings.McpEnabled && !sentStaticContext ? ConnectorCatalog.PromptSummary(connectors) : null,
                monitors: !sentStaticContext ? Front.MultiMonitorSummary(shot.Front.Hwnd) : null,
                workflows: !sentStaticContext ? workflows.PromptSummary() : null,
                sentTextCount: sentTextCount,
                round: round + 1,
                toolCards: toolCards,
                mcpToolSchemas: mcpToolSchemas,
                taskLedger: taskLedgerBlock);
            clipboardForTurn = null;
            sentStaticContext = true;
            sentTextCount = text.Count;
            pointing = "";
            var sent = Stopwatch.StartNew();
            j.Mark.Rounds++;
            Phase = Phase.Thinking; Changed?.Invoke();
            bool reading = false, again = false, ended = false, started = false;
            bool usedVisualAction = false, usedCanvasAction = false, usedPointerOnly = false, hadNonCanvasAction = false, usedBgOnly = false;
            var sayExtractor = new StreamingSayExtractor();
            var extractorGate = new object();
            var canStreamDeltas = agy is not null && ReferenceEquals(brain, agy);
            TurnSpeechReset?.Invoke();
            Action<string>? onDelta = canStreamDeltas
                ? delta =>
                {
                    IReadOnlyList<string> clauses;
                    lock (extractorGate) clauses = sayExtractor.Feed(delta);
                    foreach (var clause in clauses) ClauseSpoken?.Invoke(clause);
                }
                : null;
            using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            j.TurnCts = turnCts;
            var turnToken = turnCts.Token;
            var steeredThisTurn = false;
            try
            {
                var lineStream = canStreamDeltas
                    ? agy!.Lines(turn, sendPic, onDelta, turnToken)
                    : brain.Lines(turn, sendPic, turnToken);
                await foreach (var line in lineStream.WithCancellation(turnToken))
                {
                    turnToken.ThrowIfCancellationRequested();
                    var trimmed = line.Trim();
                    // The stream must still drain after the plan ends, whatever else it says.
                    if (again || ended || trimmed.Length == 0 || trimmed.StartsWith("```", StringComparison.Ordinal)) continue;
                    written.Add(line);
                    j.Mark.Brain ??= sent.Elapsed.TotalMilliseconds;
                    // Words before the first step are never run. After it, an unreadable line stops everything.
                    var step = Step.Parse(line);
                    if (step is null && !started) continue;
                    started = true;
                    if (step is null)
                    {
                        if (++slips > 3) throw new DiveError("I got a plan I could not read, so I stopped.");
                        history.Add("stopped: a line was not a step"); again = true;
                        continue;
                    }
                    if (step is Step.Click c && c.N >= 1 && c.N <= shot.Targets.Count && !Step.Names(line, shot.Targets[c.N - 1]))
                    {
                        j.Mark.Mismatched++;
                        history.Add($"stopped: control {c.N} did not have the name you gave");
                        again = true;
                        continue;
                    }
                    if (ShouldTrackTrajectory(step))
                    {
                        var screenSig = TrajectoryGuard.BuildScreenSignature(shot.App, shot.Front.Title, shot.Targets);
                        var loopVerdict = trajectory.Record(step, screenSig);
                        if (loopVerdict.Action == LoopAction.Reflexion)
                        {
                            history.Add(loopVerdict.Hint ?? "Reflexion: detected a repeated loop; try a different approach.");
                            j.Ledger.AddFailedApproach(loopVerdict.Hint);
                            if (picturesOn && j.PendingPicture is null && !shot.Blocked && shot.Front.Hwnd != 0 && !ScreenLook.Secret(shot.Front.Exe))
                            {
                                try
                                {
                                    var loopPic = await Task.Run(() => CaptureShot(shot, whole: false), turnToken);
                                    j.Picture = j.PendingPicture = loopPic;
                                    j.Looks++;
                                }
                                catch { }
                            }
                            again = true;
                            continue;
                        }
                        if (loopVerdict.Action == LoopAction.Escalate)
                        {
                            history.Add(loopVerdict.Hint ?? "Escalating: loop persisted; re-evaluate approach.");
                            j.Ledger.AddFailedApproach(loopVerdict.Hint);
                            if (agy is not null)
                            {
                                if (!usingStrong) { agy.UseModel(strongId); usingStrong = true; j.Mark.Lane = "antigravity-strong"; Show(j, "Thinking harder"); }
                                else if (!string.Equals(agy.ActiveModel, "gemini-4-neon-xhigh", StringComparison.Ordinal)) { agy.UseModel("gemini-4-neon-xhigh"); Show(j, "Engaging maximum reasoning"); }
                            }
                            else if (brain != strong && strong is not null)
                            {
                                brain = strong;
                                usingStrong = true;
                                j.Mark.Lane = "antigravity-strong";
                                Show(j, "Trying another way");
                            }
                            again = true;
                            continue;
                        }
                        if (loopVerdict.Action == LoopAction.Abort)
                        {
                            throw new DiveError(lastMiss ?? loopVerdict.Hint ?? "I was stuck in a loop, so I stopped.");
                        }
                    }
                    switch (step)
                    {
                        case Step.Done: ended = true; break;
                        case Step.Look: again = true; break;
                        case Step.Read: again = true; reading = true; j.Mark.Read = true; break;
                        case Step.DiscoverTools dt:
                        {
                            var discovered = await RunDiscoverToolsAsync(dt.Query, turnToken);
                            text.Add("[ToolDiscovery] " + discovered);
                            history.Add("discovered tools for " + Prompt.Quote(dt.Query, 40));
                            usedBgOnly = true;
                            again = true;
                            break;
                        }
                        case Step.HandoffForeground:
                            history.Add("note: already executing in foreground; proceed directly");
                            again = true;
                            break;
                        case Step.See s:
                            if (!picturesOn) { history.Add("failed: Look at screen is turned off in Settings"); again = true; break; }
                            if (shot.Blocked) { history.Add("failed: that window runs as administrator"); again = true; break; }
                            try
                            {
                                var pic = await Task.Run(() => CaptureShot(shot, whole: s.Whole || shot.Front.Hwnd == 0), token);
                                j.Picture = j.PendingPicture = pic;
                                j.Looks++;
                            }
                            catch (Miss miss) { history.Add("failed: " + miss.Text); }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception e) { Native.Log("look see", e); history.Add("failed: could not capture the screen"); }
                            again = true;
                            break;
                        case Step.Zoom z:
                            if (!picturesOn) { history.Add("failed: Look at screen is turned off in Settings"); again = true; break; }
                            if (shot.Blocked) { history.Add("failed: that window runs as administrator"); again = true; break; }
                            if (j.Picture is not { } zoomPic) { history.Add("failed: zoom needs a picture; use see first"); again = true; break; }
                            if (z.W < 16 || z.H < 16) { history.Add("failed: zoom region must be at least 16x16"); again = true; break; }
                            if (zoomPic.Place(z.X, z.Y) is not { } zTl ||
                                zoomPic.Place(Math.Min(zoomPic.Width - 1, z.X + z.W), Math.Min(zoomPic.Height - 1, z.Y + z.H)) is not { } zBr)
                            {
                                history.Add("failed: zoom coordinates are outside the current picture");
                                again = true;
                                break;
                            }
                            try
                            {
                                var sx = zoomPic.Area.Width / Math.Max(1, zoomPic.Width);
                                var sy = zoomPic.Area.Height / Math.Max(1, zoomPic.Height);
                                var x1 = Math.Max(zoomPic.Area.MinX, zTl.X - sx * 0.5);
                                var y1 = Math.Max(zoomPic.Area.MinY, zTl.Y - sy * 0.5);
                                var x2 = z.X + z.W >= zoomPic.Width ? zoomPic.Area.MaxX : zBr.X;
                                var y2 = z.Y + z.H >= zoomPic.Height ? zoomPic.Area.MaxY : zBr.Y;
                                var cropRect = new RectD(x1, y1, Math.Max(16, x2 - x1), Math.Max(16, y2 - y1));
                                var cropped = await Task.Run(() => ScreenLook.Crop(shot.Front, cropRect, grid: true), token);
                                j.Picture = j.PendingPicture = cropped;
                                j.Looks++;
                                history.Add($"zoomed {z.X},{z.Y} {z.W}x{z.H}");
                            }
                            catch (Miss miss) { history.Add("failed: " + miss.Text); }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception e) { Native.Log("look zoom", e); history.Add("failed: could not capture zoomed region"); }
                            again = true;
                            break;
                        case Step.Windows:
                            var wins = Front.OpenWindows(20);
                            j.ListedWindows = wins;
                            var mons = Front.Monitors();
                            history.Add(wins.Count == 0
                                ? "open windows: (none)"
                                : "open windows: " + string.Join("; ", wins.Select((w, idx) =>
                                {
                                    var monTag = mons.Count > 1 ? $" [M{Front.MonitorIndexOf(w.Hwnd, mons)}]" : "";
                                    return $"{idx + 1}{monTag} {w.Name} — {Prompt.Quote(w.Title, 60)}";
                                })));
                            again = true;
                            break;
                        case Step.Take t: history.Add("failed: " + NotYet($"take {t.Id}")); again = true; break;
                        case Step.Hard:
                            if (agy is not null)
                            {
                                if (!usingStrong)
                                {
                                    agy.UseModel(strongId);
                                    usingStrong = true;
                                    j.Mark.Lane = "antigravity-strong";
                                    Show(j, "Thinking harder");
                                }
                                else if (!string.Equals(agy.ActiveModel, "gemini-4-neon-xhigh", StringComparison.Ordinal))
                                {
                                    agy.UseModel("gemini-4-neon-xhigh");
                                    Show(j, "Engaging maximum reasoning");
                                }
                                else
                                {
                                    history.Add("note: already using strongest reasoning model; proceed with your best plan");
                                }
                                again = true;
                            }
                            else
                            {
                                if (brain == strong) throw new DiveError("That one is too hard for now.");
                                brain = strong!; j.Mark.Lane = "antigravity-strong"; again = true; Show(j, "Thinking harder");
                            }
                            break;
                        case Step.Note n:
                            history.Add("note: " + Prompt.Quote(n.Text, 600));
                            var planItems = MissionPlanParser.ParsePlanNote(n.Text);
                            if (planItems.Count >= 2)
                            {
                                j.Ledger.SetCurrentSubgoal(planItems[0]);
                                missions.SetPlan(j.Id, planItems);
                                WidgetDataChanged?.Invoke();
                                Changed?.Invoke();
                            }
                            else
                            {
                                j.Ledger.AddKeyFact(n.Text);
                            }
                            break;
                        case Step.Remember r:
                            if (settings.MemoryEnabled && memory.Remember(r.Fact))
                            {
                                history.Add("remembered: " + Prompt.Quote(r.Fact, 160));
                                Changed?.Invoke();
                            }
                            break;
                        case Step.ForgetMemory fg:
                            if (settings.MemoryEnabled)
                            {
                                var removed = memory.ForgetFact(fg.Query);
                                history.Add(removed > 0 ? $"forgot {removed} memory item(s) matching {Prompt.Quote(fg.Query, 60)}" : $"no saved memory matched {Prompt.Quote(fg.Query, 60)}");
                                Changed?.Invoke();
                            }
                            break;
                        case Step.Learn ln:
                            if (playbooks.Learn(ln.App, ln.Rule))
                            {
                                history.Add($"learned playbook rule for {Prompt.Quote(ln.App, 30)}: {Prompt.Quote(ln.Rule, 80)}");
                                lastPlaybookApp = "";
                                Changed?.Invoke();
                            }
                            break;
                        case Step.Unlearn ul:
                        {
                            var removed = playbooks.Forget(ul.App, ul.Query);
                            history.Add(removed > 0 ? $"removed {removed} playbook rule(s) from {Prompt.Quote(ul.App, 30)}" : $"no playbook rule matched {Prompt.Quote(ul.Query, 40)}");
                            lastPlaybookApp = "";
                            Changed?.Invoke();
                            break;
                        }
                        case Step.Weather w:
                        {
                            if (bgLookups >= 5) { history.Add("note: background lookup limit reached; answer with what you have"); again = true; break; }
                            bgLookups++;
                            Show(j, L.T("Checking weather...", "Перевіряю погоду..."));
                            var lines = await BackgroundBrowser.GetWeatherAsync(w.Location, token);
                            foreach (var ln in lines) text.Add("[Background weather] " + ln);
                            history.Add(string.IsNullOrWhiteSpace(w.Location) ? "checked weather (auto location)" : $"checked weather for {Prompt.Quote(w.Location, 40)}");
                            usedBgOnly = true;
                            again = true;
                            break;
                        }
                        case Step.Lookup lk:
                        {
                            if (bgLookups >= 5) { history.Add("note: background lookup limit reached; answer with what you have"); again = true; break; }
                            bgLookups++;
                            Show(j, L.T("Searching in background...", "Шукаю у фоні..."));
                            var lines = await BackgroundBrowser.SearchAsync(lk.Query, token);
                            foreach (var ln in lines) text.Add("[Background search] " + ln);
                            history.Add("looked up " + Prompt.Quote(lk.Query, 50));
                            usedBgOnly = true;
                            again = true;
                            break;
                        }
                        case Step.Fetch ft:
                        {
                            if (bgLookups >= 5) { history.Add("note: background lookup limit reached; answer with what you have"); again = true; break; }
                            bgLookups++;
                            Show(j, L.T("Reading page in background...", "Читаю сторінку у фоні..."));
                            var (lines, needsJs) = await BackgroundBrowser.FetchTextWithMetaAsync(ft.Url, token);
                            if (needsJs)
                            {
                                Show(j, L.T("Rendering page in background...", "Рендерю сторінку у фоні..."));
                                if (await WebViewFetcher.FetchRenderedTextAsync(ft.Url, token) is { Count: > 0 } rendered)
                                    lines = rendered;
                            }
                            foreach (var ln in lines) text.Add("[Background page] " + ln);
                            history.Add("fetched " + Prompt.Quote(ft.Url, 60));
                            usedBgOnly = true;
                            again = true;
                            break;
                        }
                        case Step.Mcp mcp:
                        {
                            if (!settings.McpEnabled)
                            {
                                history.Add("failed: MCP connector bridge is turned off in Settings");
                                again = true;
                                break;
                            }
                            await Settle(j, Safety.Check(mcp, null, null, shot.Bundle));
                            Show(j, L.T($"Using {mcp.Connector} connector...", $"Використовую {mcp.Connector}..."));
                            _ = EnsureMcpServerIndexedAsync(mcp.Connector, CancellationToken.None);
                            try
                            {
                                var res = await ConnectorBridge.RunAsync(mcp.Connector, mcp.Task, fastModelId, turnToken);
                                text.Add($"[MCP:{mcp.Connector}] {res}");
                                history.Add($"mcp {mcp.Connector}: ok");
                                j.Ledger.AddMilestone($"mcp {mcp.Connector}");
                                j.Acted();
                                missions.AdvanceByStep(j.Id, mcp);
                            }
                            catch (Miss miss)
                            {
                                history.Add($"failed mcp {mcp.Connector}: {miss.Text}");
                                j.Ledger.AddFailedApproach($"mcp {mcp.Connector}: {miss.Text}");
                            }
                            usedBgOnly = true;
                            again = true;
                            break;
                        }
                        case Step.AppTool at:
                        {
                            await Settle(j, Safety.Check(at, null, null, shot.Bundle));
                            Show(j, L.T($"Running {at.Domain} tool ({at.Action})...", $"Виконую {at.Domain} ({at.Action})..."));
                            try
                            {
                                var res = at.Domain switch
                                {
                                    "photo" => await PhotoBridge.RunAsync(at.Action, at.Args, shot.Front, token),
                                    "video" => await VideoBridge.RunAsync(at.Action, at.Args, shot.Front, token),
                                    "3d" => await ThreeDBridge.RunAsync(at.Action, at.Args, shot.Front, token),
                                    "draw" => await DrawBridge.RunAsync(at.Action, at.Args, shot.Front, token),
                                    "office" => await OfficeBridge.RunAsync(at.Action, at.Args, shot.Front, token),
                                    "ai" => await AiBridge.RunAsync(at.Action, at.Args, shot.Front, fastModelId, token),
                                    "game" => await GameBridge.RunAsync(at.Action, at.Args, shot.Front, token),
                                    "web" => await WebBridge.RunAsync(at.Action, at.Args, shot.Front, fastModelId, token),
                                    "audio" => await AudioObsBridge.RunAsync(at.Action, at.Args, shot.Front, token),
                                    "dev" => await DevFilesBridge.RunDevAsync(at.Action, at.Args, shot.Front, token),
                                    "files" => await DevFilesBridge.RunFilesAsync(at.Action, at.Args, shot.Front, token),
                                    "jarvis" => JarvisAppHandler is not null ? await JarvisAppHandler(at.Action, at.Args, token) : throw new Miss("JARVIS self-control is unavailable."),
                                    "knowledge" => await knowledge.RunToolAsync(at.Action, at.Args, settings, () => settings.Save(), token),
                                    "clipboard" => ClipboardHandler is not null ? await ClipboardHandler(at.Action, at.Args, token) : throw new Miss("Clipboard history is unavailable."),
                                    "workflow" => await HandleWorkflowToolAsync(j, at.Action, at.Args, token),
                                    "browser" => BrowserHandler is not null ? await BrowserHandler(at.Action, at.Args, token) : throw new Miss("Autonomous browser is unavailable."),
                                    "seat" => await InvokeSeatToolAsync(at.Action, at.Args, token, pic => { j.Picture = j.PendingPicture = pic; j.Looks++; }),
                                    "meeting" => MeetingHandler is not null ? await MeetingHandler(at.Action, at.Args, token) : throw new Miss("Meeting co-pilot is unavailable."),
                                    "timeline" => TimelineHandler is not null ? await TimelineHandler(at.Action, at.Args, token) : throw new Miss("Local visual timeline is unavailable."),
                                    "translate" => TranslateHandler is not null ? await TranslateHandler(at.Action, at.Args, token) : throw new Miss("Screen translator is unavailable."),
                                    "subtitles" => SubtitlesHandler is not null ? await SubtitlesHandler(at.Action, at.Args, token) : throw new Miss("Live subtitles is unavailable."),
                                    "system" => SystemHandler is not null ? await SystemHandler(at.Action, at.Args, token) : throw new Miss("System telemetry is unavailable."),
                                    "automation" => AutomationHandler is not null ? await AutomationHandler(at.Action, at.Args, token) : throw new Miss("Automation engine is unavailable."),
                                    "undo" => await UndoBridge.RunToolAsync(at.Action, at.Args, token),
                                    _ => throw new Miss($"Unknown apptool domain '{at.Domain}'."),
                                };
                                text.Add($"[AppTool:{at.Domain}.{at.Action}] {res}");
                                history.Add($"apptool {at.Domain} {at.Action}: ok");
                                j.Ledger.AddMilestone($"{at.Domain}.{at.Action}");
                                j.Acted();
                                missions.AdvanceByStep(j.Id, at);
                                if ((at.Domain == "photo" && at.Action is not ("info" or "presets" or "xmp" or "retouch" or "auto_retouch"))
                                    || (at.Domain == "draw" && at.Action is "ai_shape" or "ai_trace" or "ai_jsx" or "paint_live"))
                                    visualWorkDone = true;
                            }
                            catch (Miss miss)
                            {
                                history.Add($"failed apptool {at.Domain} {at.Action}: {miss.Text}");
                                j.Ledger.AddFailedApproach($"{at.Domain}.{at.Action}: {miss.Text}");
                            }
                            if (at.Domain is "video" or "3d" or "ai" or "web" or "audio" or "dev" or "files" or "jarvis" or "knowledge" or "clipboard" or "browser" or "seat" or "undo" or "meeting" or "timeline" or "translate" or "subtitles" or "system" or "automation"
                                || (at.Domain == "workflow" && at.Action != "run")
                                || (at.Domain == "game" && at.Action is "presets" or "game_info" or "sample_pixel" or "list_macros" or "save_macro" or "delete_macro")
                                || (at.Domain == "draw" && at.Action is not ("ai_shape" or "ai_trace" or "ai_jsx" or "ai_export" or "paint_live"))
                                || (at.Domain == "office" && at.Action is not ("word_insert" or "word_replace" or "excel_write" or "ppt_add_slide"))
                                || at.Action is "info" or "presets" or "xmp" or "retouch" or "auto_retouch")
                                usedBgOnly = true;
                            again = true;
                            break;
                        }
                        case Step.ReturnFocus:
                            j.ReturnFocus = true;
                            RestoreFocusOrigin(j);
                            history.Add("returned focus to starting window");
                            j.Acted();
                            break;
                        case Step.Widget wd:
                        {
                            switch (wd.Action)
                            {
                                case "show": WidgetVisibilityRequested?.Invoke(true); break;
                                case "hide": WidgetVisibilityRequested?.Invoke(false); break;
                                case "pin": PinWidget(wd.Label, wd.Value); WidgetVisibilityRequested?.Invoke(true); break;
                                case "unpin": UnpinWidget(wd.Label); break;
                                case "clear": ClearPinnedWidgets(); break;
                            }
                            history.Add($"widget {wd.Action} {wd.Label}".Trim());
                            j.Acted();
                            break;
                        }
                        case Step.ReadClipboard:
                        {
                            clipboardForTurn = ReadClipboardSafe(1200);
                            history.Add(string.IsNullOrEmpty(clipboardForTurn) ? "clipboard is empty" : "read clipboard text");
                            again = true;
                            break;
                        }
                        case Step.Timer tm:
                        {
                            var label = string.IsNullOrWhiteSpace(tm.Label) ? $"Timer ({ScheduleParser.FormatDuration(TimeSpan.FromSeconds(tm.Seconds))})" : tm.Label;
                            var targetLocal = DateTimeOffset.Now.AddSeconds(tm.Seconds);
                            scheduler.Add(new ScheduledItem(Guid.NewGuid().ToString("N")[..10], label, ScheduleKind.Timer, ScheduleRecurrence.Once, targetLocal.ToUniversalTime(), 0, null, null, label, true, DateTimeOffset.UtcNow));
                            history.Add($"started timer {label} ({tm.Seconds}s)");
                            j.Acted();
                            Changed?.Invoke();
                            again = true;
                            break;
                        }
                        case Step.Schedule sc:
                        {
                            if (TryBuildSchedule(sc, out var built))
                            {
                                await Settle(j, Safety.Check(sc, null, null, shot.Bundle));
                                scheduler.Add(built);
                                history.Add($"scheduled {(sc.IsDirective ? "directive" : "reminder")} {Prompt.Quote(sc.Payload, 50)} at {TimeZoneInfo.ConvertTime(built.NextRunUtc, TimeZoneInfo.Local):yyyy-MM-dd HH:mm}");
                                j.Acted();
                                Changed?.Invoke();
                            }
                            else
                            {
                                history.Add("failed: invalid schedule time or recurrence (use HH:mm, seconds/minutes like 15m, daily/weekdays/every30m, or 5-field cron)");
                            }
                            again = true;
                            break;
                        }
                        case Step.Unschedule us:
                        {
                            var removed = scheduler.CancelMatching(us.Query);
                            history.Add($"cancelled {removed} schedule(s) matching {Prompt.Quote(us.Query, 40)}");
                            Changed?.Invoke();
                            again = true;
                            break;
                        }
                        case Step.Todo td:
                        {
                            switch (td.Action)
                            {
                                case "add":
                                    todos.Add(td.Text);
                                    history.Add("added todo: " + Prompt.Quote(td.Text, 80));
                                    break;
                                case "done":
                                    history.Add($"marked {todos.CompleteMatching(td.Text)} todo(s) done");
                                    break;
                                case "remove":
                                    history.Add($"removed {todos.RemoveMatching(td.Text)} todo(s)");
                                    break;
                                case "list":
                                    var openList = todos.OpenItemsForPrompt(15);
                                    text.Add(openList.Count == 0 ? "[To-Do] (empty)" : "[To-Do] " + string.Join("; ", openList));
                                    history.Add($"listed {openList.Count} open todo(s)");
                                    break;
                            }
                            Changed?.Invoke();
                            again = true;
                            break;
                        }
                        case Step.Say s:
                        {
                            j.LastSaid = s.Text;
                            Show(j, s.Text);
                            j.Mark.Said = true;
                            bool alreadyStreamed;
                            if (canStreamDeltas)
                            {
                                IReadOnlyList<string> tailClauses;
                                lock (extractorGate)
                                {
                                    tailClauses = sayExtractor.Feed("\n");
                                    alreadyStreamed = sayExtractor.WasLineStreamed(s.Text);
                                }
                                foreach (var clause in tailClauses) ClauseSpoken?.Invoke(clause);
                            }
                            else
                            {
                                alreadyStreamed = false;
                            }
                            if (!alreadyStreamed) Spoken?.Invoke(s.Text);
                            break;
                        }
                        default:
                            // Opening/system/annotation steps do not require the control list or an active foreground window.
                            var free = step is Step.Open or Step.OpenBackground or Step.Web or Step.Notifications or Step.Back or Step.Window or Step.SystemControl or Step.HighlightBox or Step.Annotate or Step.Sketch or Step.ScreenText or Step.ClearAnnotations or Step.HoldKey or Step.KeyState or Step.MouseState { X: null } or Step.Timer or Step.Schedule or Step.Unschedule or Step.Todo or Step.ReadClipboard or Step.Mcp or Step.AppTool or Step.Widget or Step.ReturnFocus or Step.DiscoverTools or Step.HandoffForeground;
                            if (step is Step.Drag or Step.Stroke or Step.ModDrag)
                            {
                                usedVisualAction = true;
                                usedCanvasAction = true;
                                visualWorkDone = true;
                            }
                            else if (step is Step.Point or Step.RightPoint or Step.DoublePoint or Step.WheelAt or Step.HoldMouse or Step.MouseState)
                            {
                                usedVisualAction = true;
                                usedPointerOnly = true;
                            }
                            else
                            {
                                if (step is Step.SetSlider) visualWorkDone = true;
                                hadNonCanvasAction = true;
                            }
                            var preAction = ActionSnapshot.Capture();
                            if (!free && shot.Front.Hwnd != 0 && preAction.Hwnd != 0 && preAction.Hwnd != shot.Front.Hwnd && preAction.Pid != shot.Front.Pid)
                            {
                                history.Add($"verified pre-check: foreground window changed to {Prompt.Quote(preAction.Title, 50)}; re-scanning before next step");
                                again = true;
                                break;
                            }
                            try
                            {
                                if (await Perform(j, step, free ? null : shot) is { } did)
                                {
                                    history.Add(did);
                                    j.Ledger.AddMilestone(did);
                                    missions.AdvanceByStep(j.Id, step);
                                    // 5 ms local post-action verifier: short-circuit stale multi-step batches when a click/key/point opens a new window or popup.
                                    if (!free && step is Step.Click or Step.Point or Step.RightPoint or Step.DoublePoint or Step.Key or Step.Type)
                                    {
                                        var postAction = ActionSnapshot.Capture();
                                        if (postAction.Hwnd != 0 && preAction.Hwnd != 0 && postAction.Hwnd != preAction.Hwnd)
                                        {
                                            history.Add($"verified post-check: window switched to {Prompt.Quote(postAction.Title, 50)}; re-scanning");
                                            hadNonCanvasAction = true;
                                            again = true;
                                        }
                                        else if (postAction.PopupCount > preAction.PopupCount)
                                        {
                                            history.Add("verified post-check: menu or dialog opened; re-scanning");
                                            hadNonCanvasAction = true;
                                            again = true;
                                        }
                                    }
                                }
                                else again = true;
                                if (j.Mark.Rounds > 3) Show(j, $"Step {j.Mark.Steps}: {Native.Prefix(request, 60)}");
                            }
                            catch (Miss miss)
                            {
                                // One blocked step is not the end: tell the AI and let it find another way.
                                history.Add("failed, try another way: " + miss.Text); lastMiss = miss.Text;
                                j.Ledger.AddFailedApproach(miss.Text);
                                hadNonCanvasAction = true;
                                again = true;
                            }
                            break;
                    }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && j.PendingSteering is { } steer)
            {
                j.PendingSteering = null;
                steeredThisTurn = true;
                history.Add($"owner live steering (pivot immediately): {Prompt.Quote(steer, 240)}");
                j.Ledger.SetCurrentSubgoal(steer);
                request = $"{j.Text} — live correction from owner: {steer}";
                trajectory.Reset();
                Show(j, L.T($"Pivoting: {Native.Prefix(steer, 52)}", $"Корекція: {Native.Prefix(steer, 52)}"));
                shot = await Look(j);
                again = true;
                started = true;
            }
            catch (BrainError b)
            {
                // Quota-aware cross-pool automatic failover (Gemini <-> Claude) via session/set_model.
                if (agy is not null && AntigravitySession.IsQuotaError(b.Message))
                {
                    exhaustedModels.Add(agy.ActiveModel);
                    var next = AntigravitySession.FailoverChain(agy.ActiveModel, usingStrong)
                        .FirstOrDefault(m => !exhaustedModels.Contains(m));
                    if (next is not null)
                    {
                        AppLog.Info("failover", $"quota hit on {agy.ActiveModel} -> switching to {next}");
                        agy.UseModel(next);
                        history.Add($"note: switched model to {next} after quota limit");
                        Show(j, L.T($"Quota hit — switching to {next}", $"Ліміт квоти — перемикаюсь на {next}"));
                        again = true;
                        started = true;
                    }
                    else
                    {
                        throw;
                    }
                }
                else
                {
                    // Every step so far is in the history, so a new turn can go on from here.
                    if (++slips > 2) throw;
                    again = true; started = true;
                }
            }
            finally
            {
                if (ReferenceEquals(j.TurnCts, turnCts)) j.TurnCts = null;
                if (canStreamDeltas && !token.IsCancellationRequested && !steeredThisTurn)
                {
                    IReadOnlyList<string> flushed;
                    lock (extractorGate) flushed = sayExtractor.Flush();
                    foreach (var clause in flushed) ClauseSpoken?.Invoke(clause);
                }
            }
            if (steeredThisTurn) continue;
            // A stopped run ends the stream early. That is not a bad plan.
            token.ThrowIfCancellationRequested();
            if (!started) throw new DiveError(L.T("I got a plan I could not read, so I stopped.", "Отримано нерозпізнаний план, зупинено."));
            // Fresh-Eyes Visual Critic pass restricted strictly to visualWorkDone or explicit visual verification requests (no 6-12s tax on ordinary tasks!).
            if (ended && !again && settings.VisualCritic && picturesOn && criticPasses < 1
                && (visualWorkDone || (j.Looks >= 1 && WantsExplicitVisualVerification(request)))
                && !shot.Blocked && shot.Front.Hwnd != 0 && !ScreenLook.Secret(shot.Front.Exe))
            {
                try
                {
                    criticPasses++;
                    var cleanPic = await Task.Run(() => ScreenLook.Take(shot.Front, whole: false, grid: false, marks: null, highRes: true), token);
                    if (settings.LiveDecisionSidecar)
                    {
                        var apiKey = LiveApiKeyProvider?.Invoke();
                        if (!string.IsNullOrWhiteSpace(apiKey) && LiveBudget?.CanStart(settings.LiveMonthlyBudgetUsd) != false)
                        {
                            var dec = await decisionClient.EvaluateVisualVerificationAsync(apiKey, cleanPic.Jpeg, request, token).ConfigureAwait(false);
                            if (dec is not null)
                            {
                                LiveBudget?.RecordDecision(dec.InputTokens);
                                var completeOk = dec.Answers.TryGetValue("looks_complete", out var lc) && lc.IsYes(0.85, 0.75);
                                var noError = dec.Answers.TryGetValue("has_blocking_error", out var be) && be.IsNo(0.15, 0.70);
                                if (completeOk && noError)
                                {
                                    AppLog.Info("critic", $"decision sidecar fast-pass ({dec.ElapsedMs}ms, complete={lc!.Noul:F2}, err={be!.Noul:F2})");
                                    finished = true;
                                    break;
                                }
                            }
                        }
                    }
                    j.Picture = j.PendingPicture = cleanPic;
                    j.Looks++;
                    if (agy is not null)
                    {
                        agy.Forget();
                        if (!usingStrong) { agy.UseModel(strongId); usingStrong = true; }
                        else if (!exhaustedModels.Contains("gemini-4-neon-xhigh")) agy.UseModel("gemini-4-neon-xhigh");
                    }
                    Show(j, L.T("Visual critic: verifying result", "Візуальна перевірка результату"));
                    history.Add("critic pass: inspect this clean, grid-free screenshot with fresh eyes against the owner's full request. Check proportions, fine details, alignment, text, and completeness. Use zoom X Y W H on any small or dense area that needs closer inspection. If anything looks wrong, misaligned, or unfinished, output corrective steps (undo with key ctrl+z if needed) then look. If the result genuinely satisfies the request, output only done.");
                    ended = false;
                    again = true;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { Native.Log("visual critic", e); }
            }
            if (!again && !ended)
            {
                if (++slips > 3) throw new DiveError("The plan broke off part way, so I stopped. Check the screen.");
                again = true;
            }
            if (!again) { finished = true; break; }
            if (usedBgOnly && !hadNonCanvasAction && !usedVisualAction && !reading)
            {
                // Silent background web/weather lookup needs zero desktop settle wait.
            }
            else if (usedCanvasAction && !hadNonCanvasAction && !usedPointerOnly && !reading)
            {
                // Canvas-only rounds (drag/stroke) skip the slow double UIA settle scan; verify focus still matches after a brief paint dwell.
                await Task.Delay(55, token);
                if (Front.Current() is not { } now || !now.Same(shot.Front))
                    shot = await Settled(j);
            }
            else if (usedPointerOnly && !hadNonCanvasAction && !reading)
            {
                // Fast click/wheel loops (e.g. chess.com) use a short dwell + fast thumbnail diff instead of a heavy UIA+OCR settle.
                await Task.Delay(45, token);
                if (Front.Current() is { } now && now.Same(shot.Front))
                {
                    if (now.Hwnd != 0 && !Blocked(now))
                        await ScreenLook.HasFrameSettledAsync(now.Hwnd, pollMs: 40, maxWaitMs: 140, ct: token);
                }
                else
                {
                    shot = await Settled(j);
                }
            }
            else
            {
                shot = await Settled(j);
            }
            // Automatically capture a fresh screenshot + native context in parallel after visual actions or incomplete UIA scans.
            if ((usedVisualAction || !shot.Complete) && picturesOn && j.PendingPicture is null && !shot.Blocked && shot.Front.Hwnd != 0 && !ScreenLook.Secret(shot.Front.Exe))
            {
                var picTask = Task.Run<Glimpse?>(() =>
                {
                    try { return CaptureShot(shot, whole: false); }
                    catch (Miss) { return null; }
                    catch (Exception e) { Native.Log("look auto-next", e); return null; }
                }, token);
                var ctxTask = Task.Run<string?>(() =>
                {
                    try { return NativeBridge.ReadContext(shot.Front, shot); }
                    catch { return null; }
                }, token);
                await Task.WhenAll(picTask, ctxTask);
                if (await picTask is { } autoNext) { j.Picture = j.PendingPicture = autoNext; j.Looks++; }
                prefetchedNativeCtx = await ctxTask;
            }
            if (reading)
                foreach (var line in shot.Blocked ? new List<string>() : await Task.Run(() => screen.Words(shot.Front), token))
                    if (!text.Contains(line)) text.Add(line);
        }
        if (!finished) throw new DiveError(lastMiss ?? "I ran out of tries, so I stopped.");
        // Silence looked like a fault. Say that the words were heard and left alone.
        if (j.Mark.Steps == 0 && !j.Mark.Said)
        {
            j.Mark.Ignored = true;
            Show(j, $"Heard, not done: “{Native.Prefix(request, 60)}”");
        }
        }
        finally
        {
            Input.ReleaseAllHeld();
            if (j.ReturnFocus && !token.IsCancellationRequested)
                RestoreFocusOrigin(j);
            if (agy is not null)
            {
                agy.UseModel(fastId);
                // Pre-rotate heavy/stale sessions in background while idle so the next request never stalls ~2s.
                if (!settings.MemoryEnabled || j.Looks >= 4)
                    agy.RotateIfHeavy(maxPictures: settings.MemoryEnabled ? 4 : 0);
            }
            else if (!settings.MemoryEnabled || j.Looks >= 12)
            {
                fast?.Forget();
                if (!ReferenceEquals(strong, fast)) strong?.Forget();
            }
        }
    }

    // ---- acting ------------------------------------------------------------------------------------------------

    private static bool Blocked(Front f) => Native.Blocked(f.Pid) || (f.AppPid != f.Pid && Native.Blocked(f.AppPid));

    private static void NotBlocked(Front f) { if (Blocked(f)) throw new DiveError(AdminText); }

    private async Task Gate(Job j, Step step, Target? target, Target? focus, string bundle)
    {
        var verdict = Safety.Check(step, target, focus, bundle);
        var app = j.Home?.Name ?? "this app";
        if (!settings.Asks && verdict is Verdict.Confirm && Safety.RunsCode(bundle) && !Safety.MeantCode(app, bundle, j.Start, j.Text))
            throw new DiveError($"I did not type or click in {app}, because you did not name it. Say its name if you want that.");
        await Settle(j, verdict);
    }

    private async Task Settle(Job j, Verdict verdict)
    {
        switch (verdict.InMode(j.FromAutomation ? true : settings.Asks))
        {
            case Verdict.Allow: return;
            case Verdict.Deny d: throw new DiveError(d.Text);
            case Verdict.Confirm c:
            {
                j.Mark.Asked = true;
                var before = j.Line;
                var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                answer = waiter;
                Question = c.Text; hide?.Cancel(); Visible = true; Status = c.Text; Phase = Phase.Asking;
                Changed?.Invoke();
                Spoken?.Invoke(c.Text);
                using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var ui = SynchronizationContext.Current;
                using var _ = timer.Token.Register(() => ui?.Post(_ => { if (answer == waiter) Reply(false); }, null));
                using var __ = j.Token.Register(() => waiter.TrySetResult(false));
                var yes = await waiter.Task;
                j.Token.ThrowIfCancellationRequested();
                Show(j, before);
                if (!yes) throw new DiveError("Not done. You did not confirm.");
                return;
            }
        }
    }

    public void RestoreLastFocusOrigin()
    {
        var hwnd = job?.OriginHwnd ?? LastApp;
        if (hwnd != 0 && Native.IsWindow(hwnd)) Native.Raise(hwnd);
    }

    private static void RestoreFocusOrigin(Job j)
    {
        try
        {
            if (j.OriginHwnd != 0 && Native.IsWindow(j.OriginHwnd))
            {
                Native.Raise(j.OriginHwnd);
                Input.MoveCursor(j.OriginCursor);
            }
        }
        catch { }
    }

    private async Task<string> HandleWorkflowToolAsync(Job j, string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);
        var name = map.TryGetValue("name", out var n) ? n.Trim() : args.Trim().Trim('"');
        var desc = map.TryGetValue("description", out var d) ? d.Trim() : "";

        switch (act)
        {
            case "list":
            {
                var list = workflows.Snapshot();
                if (list.Count == 0) return "No saved workflows yet. Record one via Settings -> 04 Brain & Memory or say \"watch how I do this\".";
                return string.Join("\n", list.Select(w => $"- {w.Name} ({w.App}, {w.Actions.Count} steps){(w.Description.Length > 0 ? ": " + w.Description : "")}"));
            }
            case "record":
            {
                if (workflowRecorder is null) throw new Miss("Workflow recorder is unavailable.");
                workflowRecorder.Start(name);
                Changed?.Invoke();
                return $"Recording workflow{(name.Length > 0 ? $" '{name}'" : "")}. Perform your routine once, then say \"stop recording routine\".";
            }
            case "stop":
            {
                if (workflowRecorder is null) throw new Miss("Workflow recorder is unavailable.");
                var saved = workflowRecorder.StopAndSave(name, desc);
                Changed?.Invoke();
                return saved is null
                    ? "Stopped recording (no actions captured)."
                    : $"Saved workflow '{saved.Name}' ({saved.Actions.Count} steps for {saved.App}).";
            }
            case "delete":
            {
                var ok = workflows.Delete(name);
                Changed?.Invoke();
                return ok ? $"Deleted workflow '{name}'." : $"No workflow named '{name}'.";
            }
            case "run":
            {
                var wf = workflows.Find(name) ?? throw new Miss($"No saved workflow matching '{name}'.");
                int ran = 0;
                foreach (var a in wf.Actions)
                {
                    ct.ThrowIfCancellationRequested();
                    if (a.DelayMs > 0) await Task.Delay(Math.Min(a.DelayMs, 1200), ct);
                    var front = Front.Current();
                    if (a.Kind == "focus" && !string.IsNullOrWhiteSpace(a.App))
                    {
                        var found = apps?.Find(a.App);
                        if (found is { } m)
                        {
                            await Settle(j, Safety.CheckOpen(m.Entry.Name, m.Entry.Kind == "folder" ? null : m.Entry.Exe ?? "", m.Exact ? a.App : null, j.Text));
                            await apps!.Open(m.Entry, ct);
                            ran++;
                        }
                        continue;
                    }
                    if (front is null) continue;
                    if (a.Kind == "click" && !string.IsNullOrWhiteSpace(a.TargetLabel))
                    {
                        var s = await Task.Run(() => screen.Scan(front), ct);
                        var idx = s is null ? null : Router.Find(a.TargetLabel, s.Targets);
                        if (s is not null && idx is { } i)
                        {
                            await Perform(j, new Step.Click(i + 1), s);
                            ran++;
                        }
                    }
                    else if (a.Kind == "key" && Keys.Parse(a.Keys) is { } k)
                    {
                        await Perform(j, new Step.Key(k), null);
                        ran++;
                    }
                    else if (a.Kind == "type" && !string.IsNullOrEmpty(a.Text))
                    {
                        await Perform(j, new Step.Type(null, a.Text), null);
                        ran++;
                    }
                }
                return $"Replayed workflow '{wf.Name}': {ran}/{wf.Actions.Count} steps executed.";
            }
            default:
                throw new Miss($"Unknown workflow action '{act}'. Use list, record, stop, run, or delete.");
        }
    }

    private static string Describe(Step step) => step switch
    {
        Step.Type => L.T("Typing", "Введення тексту"),
        Step.Key k => L.T("Pressing ", "Натискаю ") + string.Join("+", k.Keys),
        Step.HoldKey hk => L.T($"Holding {string.Join("+", hk.Keys)} ({hk.DurationMs}ms)", $"Утримую {string.Join("+", hk.Keys)} ({hk.DurationMs}мс)"),
        Step.KeyState ks => (ks.Down ? L.T("Key down ", "Затискаю ") : L.T("Key up ", "Відпускаю ")) + string.Join("+", ks.Keys),
        Step.HoldMouse hm => L.T($"Holding {hm.Button} mouse ({hm.DurationMs}ms)", $"Утримую {hm.Button} кнопку ({hm.DurationMs}мс)"),
        Step.MouseState ms => ms.Down ? L.T($"Mouse down ({ms.Button})", $"Затискаю {ms.Button}") : L.T($"Mouse up ({ms.Button})", $"Відпускаю {ms.Button}"),
        Step.RightPoint rp => L.T("Right-click: ", "ПКМ: ") + rp.Name,
        Step.DoublePoint dp => L.T("Double-click: ", "Подвійний клік: ") + dp.Name,
        Step.WheelAt => L.T("Scrolling at point", "Прокрутка в точці"),
        Step.ModDrag md => L.T("Dragging: ", "Перетягую: ") + md.Name,
        Step.Scroll => L.T("Scrolling", "Прокрутка"),
        Step.Open o => L.T("Opening ", "Відкриваю ") + o.Name,
        Step.OpenBackground obg => L.T("Opening in background: ", "Відкриваю у фоні: ") + obg.Name,
        Step.Web w => w.Query.Length == 0 ? L.T("Opening ", "Відкриваю ") + w.Site : L.T("Searching ", "Шукаю на ") + w.Site,
        Step.Drag d => L.T("Dragging: ", "Перетягую: ") + d.Name,
        Step.Stroke st => (st.Curved ? L.T("Drawing curve: ", "Малюю криву: ") : L.T("Drawing: ", "Малюю: ")) + st.Name,
        Step.SetSlider sl => L.T($"Setting slider to {sl.Value.ToString("0.##", CultureInfo.InvariantCulture)}", $"Повзунок → {sl.Value.ToString("0.##", CultureInfo.InvariantCulture)}"),
        Step.SystemControl => L.T("Adjusting system", "Змінюю параметри"),
        Step.Notifications => L.T("Opening notifications", "Відкриваю сповіщення"),
        _ => "",
    };

    /// <summary>Returns a short record of the step, or null when the screen moved and it needs a new plan.</summary>
    private async Task<string?> Perform(Job j, Step step, Shot? shot)
    {
        j.Token.ThrowIfCancellationRequested();
        switch (step)
        {
            case Step.Look or Step.Read or Step.See or Step.Zoom or Step.Windows or Step.Note or Step.Remember or Step.ForgetMemory or Step.Learn or Step.Unlearn or Step.Weather or Step.Lookup or Step.Fetch or Step.Timer or Step.Schedule or Step.Unschedule or Step.Todo or Step.ReadClipboard or Step.Mcp or Step.Widget or Step.ReturnFocus or Step.DiscoverTools or Step.HandoffForeground or Step.Hard or Step.Say or Step.Done or Step.Take: return null;
            // Later: slow scrolling and windows by place.
            case Step.Glide: throw new Miss(NotYet("slow scrolling") + ": use scroll down 25");
            case Step.Window w:
            {
                if (j.ListedWindows.Count == 0) j.ListedWindows = Front.OpenWindows(20);
                if (w.N < 1 || w.N > j.ListedWindows.Count) throw new Miss($"no window {w.N}; call windows first");
                var target = j.ListedWindows[w.N - 1];
                Native.Raise(target.Hwnd);
                await WaitForForegroundAsync(target.Hwnd, maxWaitMs: 260, j.Token);
                j.Home = target;
                LastApp = target.Hwnd;
                return $"focused window {w.N} ({target.Name})";
            }
        }
        var home = Here(j);
        var needsWindow = step is not (Step.Open or Step.OpenBackground or Step.Web or Step.SystemControl or Step.Notifications or Step.Back or Step.HighlightBox or Step.Annotate or Step.Sketch or Step.ScreenText or Step.ClearAnnotations);
        if (home is null && needsWindow) throw new DiveError("No app in front.");
        home ??= DesktopFront;
        // The list came from another window, so it needs a new look.
        if (shot is not null && home.Hwnd != 0 && !shot.Front.Same(home)) return null;
        Phase = Phase.Acting;
        if (Describe(step) is { Length: > 0 } words)
        {
            Show(j, words);
            MaybeComment(step, j.Text);
        }
        var did = await Act(j, step, shot, home);
        if (did is not null) Follow(j);
        // Poll for browser window/title activation instead of sleeping blindly for 900 ms.
        if (did is not null && step is Step.Web) { await WaitForWebLaunchAsync(home.Hwnd, maxWaitMs: 900, j.Token); Follow(j); }
        return did;
    }

    private void MaybeComment(Step step, string request)
    {
        if (!settings.CommentActions || Speaking) return;
        if (step is not (Step.Open or Step.OpenBackground or Step.Web or Step.Click or Step.Type or Step.Drag or Step.Stroke or Step.SetSlider or Step.HighlightTarget or Step.HighlightBox or Step.Annotate or Step.Back)) return;
        var nowMs = clock.ElapsedMilliseconds;
        if (nowMs - lastCommentMs < 2400) return;
        lastCommentMs = nowMs;
        var uk = EffectiveReplyLang(settings.Language, request) == "uk";
        var phrase = step switch
        {
            Step.Open o => uk ? $"Відкриваю {o.Name}." : $"Opening {o.Name}.",
            Step.OpenBackground obg => uk ? $"Відкриваю {obg.Name} у фоні." : $"Opening {obg.Name} in the background.",
            Step.Web w => uk ? (w.Query.Length == 0 ? $"Відкриваю {w.Site}." : $"Шукаю на {w.Site}.") : (w.Query.Length == 0 ? $"Opening {w.Site}." : $"Searching {w.Site}."),
            Step.Drag d => uk ? $"Малюю: {d.Name}." : $"Drawing {d.Name}.",
            Step.Stroke st => uk ? $"Малюю: {st.Name}." : $"Drawing {st.Name}.",
            Step.SetSlider sl => uk
                ? $"Встановлюю повзунок на {sl.Value.ToString("0.##", CultureInfo.InvariantCulture)}."
                : $"Setting slider to {sl.Value.ToString("0.##", CultureInfo.InvariantCulture)}.",
            Step.Type => uk ? "Вводжу текст." : "Typing.",
            Step.HighlightTarget h => uk ? $"Підсвічую {h.Label}." : $"Highlighting {h.Label}.",
            Step.HighlightBox hb => uk ? $"Підсвічую {hb.Label}." : $"Highlighting {hb.Label}.",
            Step.Annotate a => uk ? $"Позначаю {a.Label}." : $"Marking {a.Label}.",
            Step.Back => uk ? "Повертаюсь назад." : "Going back.",
            _ => "",
        };
        if (phrase.Length > 0) Spoken?.Invoke(phrase);
    }

    private void Same(Front front)
    {
        if (Front.Current() is not { } now || !now.Same(front)) throw new Miss("The app in front changed.");
    }

    private static bool IsNonEditableControlRole(string? role) =>
        role is "button" or "window button" or "checkbox" or "radio" or "link" or "tab" or "menu" or "menuitem" or "slider";

    /// <summary>After a confirm wait: the focus must not have moved to a password field or a different non-editable control.</summary>
    private async Task Unmoved(Front front, Target? was, CancellationToken token)
    {
        var now = (await Task.Run(() => screen.Focus(front), token))?.Target;
        if (now?.Role == "password") throw new DiveError("I never type into password fields.");
        if (was is null || now is null) return;
        if (was.IsField)
        {
            if (IsNonEditableControlRole(now.Role))
                throw new DiveError("The focus moved, so I stopped.");
            return;
        }
        if (!SameKind(now.Role, was.Role))
            throw new DiveError("The focus moved, so I stopped.");
    }

    private static bool SameKind(string a, string b) =>
        a == b || (a is "menu" or "menuitem" && b is "menu" or "menuitem") || (a is "button" or "window button" && b is "button" or "window button");

    private async Task<string?> Act(Job j, Step step, Shot? shot, Front front)
    {
        var token = j.Token;
        Item ItemAt(int n) => shot is not null && n >= 1 && n <= shot.Items.Count ? shot.Items[n - 1] : throw new Miss("That control is not on the list.");
        switch (step)
        {
            case Step.Click c:
            {
                var it = ItemAt(c.N);
                if (!await Click(j, it, step, front)) return null;
                return $"clicked {it.Target.Role} {Prompt.Quote(it.Target.Label, 50)}";
            }
            case Step.Point p:
            {
                NotBlocked(front);
                if (j.Picture is not { } pic || pic.Place(p.X, p.Y) is not { } place)
                    throw new Miss("That place needs a new picture. Use see first.");
                // 5 ms local Target-Snap on non-canvas / non-game apps snaps VLM pixel clicks to exact UIA/OCR centers.
                if (shot is not null && !IsCanvasOrGameApp(front.Exe, shot.Targets.Count))
                {
                    var snap = Screen.TrySnapToLocalTarget((int)Math.Round(place.X), (int)Math.Round(place.Y), p.Name, shot.Targets, radiusPx: 24);
                    if (snap is not null) place = new PointD(snap.X, snap.Y);
                }
                // Keep j.Picture intact so multiple point clicks on the same screenshot (e.g. tool -> color -> brush) execute in one turn.
                if (!pic.Whole)
                {
                    var owner = ScreenLook.OwnerAt(place);
                    if (owner != front.Pid && owner != front.AppPid)
                        throw new Miss("Another window covers that place. Use see again.");
                }
                await Gate(j, step, new Target("button", p.Name), null, front.Exe);
                Same(front);
                Input.Click(place, 1, false, token);
                j.Acted();
                return $"clicked {Prompt.Quote(p.Name, 50)}";
            }
            case Step.Type t:
            {
                NotBlocked(front);
                if (t.N is { } n)
                {
                    var it = ItemAt(n);
                    if ((await Task.Run(() => screen.Focus(front), token))?.Target != it.Target)
                    {
                        if (!await Click(j, it, new Step.Click(n), front)) return null;
                        for (int k = 0; k < 25; k++)
                        {
                            if ((await Task.Run(() => screen.Focus(front), token))?.Target.Role == it.Target.Role) break;
                            await Task.Delay(15, token);
                        }
                    }
                }
                var focus = await Task.Run(() => screen.Focus(front), token);
                Target? effective = focus?.Target;
                var focusEl = focus?.Element;
                if (effective?.Role != "password" && (effective is null || !effective.IsField))
                {
                    if (t.N is null && !Safety.IsPasswordApp(front.Exe)
                        && (Safety.IsTerminalApp(front.Exe) || effective is null || !IsNonEditableControlRole(effective.Role)))
                    {
                        effective = new Target(Safety.IsTerminalApp(front.Exe) ? "terminal" : "textarea", effective?.Label ?? front.Name);
                    }
                    else if (t.N is not null && Safety.IsTerminalApp(front.Exe))
                    {
                        effective = new Target("terminal", effective?.Label ?? front.Name);
                    }
                    else
                    {
                        throw new Miss("Click into a text field first.");
                    }
                }
                await Gate(j, step, null, effective, front.Exe);
                Same(front);
                // The owner may have waited a while at the question: the focus must not have moved to a password field or button.
                await Unmoved(front, effective, token);
                j.Acted();
                var chars = new StringInfo(t.Text).LengthInTextElements;
                // A new search replaces the old one. Adding to it finds nothing.
                if (j.Trail.LastOrDefault()?.StartsWith("typed", StringComparison.Ordinal) != true && await Task.Run(() => screen.OldSearch(front), token))
                {
                    Same(front); Input.Keys(new[] { "ctrl", "a" }); await Task.Delay(30, token);
                }
                else if (focusEl is not null && effective.Role != "terminal" && !t.Text.Contains('\n') && await Task.Run(() => screen.SetEmpty(focusEl, t.Text), token))
                    return $"typed {chars} characters";
                await Input.Type(t.Text, () => { token.ThrowIfCancellationRequested(); Same(front); }, async () =>
                {
                    // Enter and Tab can move focus, for example into a password field.
                    Same(front);
                    var now = (await Task.Run(() => screen.Focus(front), token))?.Target;
                    if (now?.Role == "password") throw new DiveError("I never type into password fields.");
                }, token);
                return $"typed {chars} characters";
            }
            case Step.Key k:
            {
                NotBlocked(front);
                var was = (await Task.Run(() => screen.Focus(front), token))?.Target;
                await Gate(j, step, null, was, front.Exe);
                Same(front);
                await Unmoved(front, was, token);
                Input.Keys(k.Keys); j.Acted();
                return "pressed " + string.Join("+", k.Keys);
            }
            case Step.HoldKey hk:
            {
                NotBlocked(front);
                var was = (await Task.Run(() => screen.Focus(front), token))?.Target;
                await Gate(j, step, null, was, front.Exe);
                Same(front);
                await Input.HoldKeys(hk.Keys, hk.DurationMs, token);
                j.Acted();
                return $"held {string.Join("+", hk.Keys)} for {hk.DurationMs}ms";
            }
            case Step.KeyState ks:
            {
                if (ks.Down)
                {
                    NotBlocked(front);
                    var was = (await Task.Run(() => screen.Focus(front), token))?.Target;
                    await Gate(j, step, null, was, front.Exe);
                    Same(front);
                }
                Input.SetKeyState(ks.Keys, ks.Down, token);
                j.Acted();
                return $"{(ks.Down ? "keydown" : "keyup")} {string.Join("+", ks.Keys)}";
            }
            case Step.RightPoint rp:
            {
                NotBlocked(front);
                if (j.Picture is not { } pic || pic.Place(rp.X, rp.Y) is not { } place)
                    throw new Miss("That place needs a new picture. Use see first.");
                if (shot is not null && !IsCanvasOrGameApp(front.Exe, shot.Targets.Count))
                {
                    var snap = Screen.TrySnapToLocalTarget((int)Math.Round(place.X), (int)Math.Round(place.Y), rp.Name, shot.Targets, radiusPx: 24);
                    if (snap is not null) place = new PointD(snap.X, snap.Y);
                }
                if (!pic.Whole)
                {
                    var owner = ScreenLook.OwnerAt(place);
                    if (owner != front.Pid && owner != front.AppPid)
                        throw new Miss("Another window covers that place. Use see again.");
                }
                await Gate(j, step, new Target("button", rp.Name), null, front.Exe);
                Same(front);
                Input.ClickButton(place, "right", 1, token);
                j.Acted();
                return $"right-clicked {Prompt.Quote(rp.Name, 50)}";
            }
            case Step.DoublePoint dp:
            {
                NotBlocked(front);
                if (j.Picture is not { } pic || pic.Place(dp.X, dp.Y) is not { } place)
                    throw new Miss("That place needs a new picture. Use see first.");
                if (shot is not null && !IsCanvasOrGameApp(front.Exe, shot.Targets.Count))
                {
                    var snap = Screen.TrySnapToLocalTarget((int)Math.Round(place.X), (int)Math.Round(place.Y), dp.Name, shot.Targets, radiusPx: 24);
                    if (snap is not null) place = new PointD(snap.X, snap.Y);
                }
                if (!pic.Whole)
                {
                    var owner = ScreenLook.OwnerAt(place);
                    if (owner != front.Pid && owner != front.AppPid)
                        throw new Miss("Another window covers that place. Use see again.");
                }
                await Gate(j, step, new Target("button", dp.Name), null, front.Exe);
                Same(front);
                Input.ClickButton(place, "left", 2, token);
                j.Acted();
                return $"double-clicked {Prompt.Quote(dp.Name, 50)}";
            }
            case Step.HoldMouse hm:
            {
                NotBlocked(front);
                PointD? at = null;
                if (hm.X is { } mx && hm.Y is { } my)
                {
                    if (j.Picture is not { } pic || pic.Place(mx, my) is not { } place)
                        throw new Miss("That mouse position needs a picture. Use see first.");
                    at = place;
                }
                await Gate(j, step, new Target("button", hm.Name), null, front.Exe);
                Same(front);
                await Input.HoldMouse(hm.Button, at, hm.DurationMs, token);
                j.Acted();
                return $"held {hm.Button} mouse for {hm.DurationMs}ms";
            }
            case Step.MouseState ms:
            {
                PointD? at = null;
                if (ms.Down)
                {
                    NotBlocked(front);
                    if (ms.X is { } mx && ms.Y is { } my)
                    {
                        if (j.Picture is not { } pic || pic.Place(mx, my) is not { } place)
                            throw new Miss("That mouse position needs a picture. Use see first.");
                        at = place;
                    }
                    await Gate(j, step, new Target("button", ms.Name), null, front.Exe);
                    Same(front);
                }
                Input.SetMouseState(ms.Button, ms.Down, at, token);
                j.Acted();
                return $"{(ms.Down ? "mousedown" : "mouseup")} {ms.Button}";
            }
            case Step.WheelAt wa:
            {
                NotBlocked(front);
                if (j.Picture is not { } pic || pic.Place(wa.X, wa.Y) is not { } place)
                    throw new Miss("That scroll position needs a picture. Use see first.");
                Same(front);
                await Input.WheelAt(place, wa.Lines, wa.Modifiers, token);
                j.Acted();
                return $"wheeled {wa.Lines} at ({wa.X},{wa.Y})";
            }
            case Step.ModDrag md:
            {
                NotBlocked(front);
                if (j.Picture is not { } pic || pic.Place(md.X1, md.Y1) is not { } from || pic.Place(md.X2, md.Y2) is not { } to)
                    throw new Miss("That drag needs a picture. Use see first.");
                if (!pic.Whole)
                {
                    var owner = ScreenLook.OwnerAt(from);
                    if (owner != front.Pid && owner != front.AppPid)
                        throw new Miss("Another window covers that area. Use see again.");
                }
                await Gate(j, step, new Target("canvas", md.Name), null, front.Exe);
                Same(front);
                await Input.ModDrag(from, to, md.Button, md.Modifiers, token);
                j.Acted();
                return $"dragged {md.Button} {Prompt.Quote(md.Name, 50)}";
            }
            case Step.Scroll s:
            {
                NotBlocked(front);
                Same(front);
                if (await Task.Run(() => screen.TryScroll(front, s.Lines), token))
                {
                    j.Acted();
                    return $"scrolled {s.Lines}";
                }
                var r = Native.Rect(front.Hwnd);
                var window = shot?.Window ?? new RectD(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                Same(front);
                j.Acted();
                var before = await Task.Run(() => screen.Layout(front), token);
                await Input.Scroll(s.Lines, window, token);
                if (before is not null)
                {
                    await Task.Delay(180, token);
                    if (await Task.Run(() => screen.Layout(front), token) == before) return $"scrolled {s.Lines}, but the page did not move: that is its end";
                }
                return $"scrolled {s.Lines}";
            }
            case Step.Drag d:
            {
                NotBlocked(front);
                if (j.Picture is not { } pic || pic.Place(d.X1, d.Y1) is not { } from || pic.Place(d.X2, d.Y2) is not { } to)
                    throw new Miss("That drag needs a picture. Use see first.");
                // Keep j.Picture intact so multiple drag strokes (e.g. drawing in Paint) can run in one turn.
                if (!pic.Whole)
                {
                    var owner = ScreenLook.OwnerAt(from);
                    if (owner != front.Pid && owner != front.AppPid)
                        throw new Miss("Another window covers that area. Use see again.");
                }
                await Gate(j, step, new Target("canvas", d.Name), null, front.Exe);
                Same(front);
                await Input.Drag(from, to, token);
                j.Acted();
                return $"dragged {Prompt.Quote(d.Name, 50)}";
            }
            case Step.Stroke st:
            {
                NotBlocked(front);
                if (j.Picture is not { } pic)
                    throw new Miss("That stroke needs a picture. Use see first.");
                if (st.Points.Count < 2)
                    throw new Miss("A stroke needs at least 2 points.");
                var mapped = new List<PointD>(st.Points.Count);
                foreach (var (x, y) in st.Points)
                {
                    if (pic.Place(x, y) is not { } pt)
                        throw new Miss($"Stroke point ({x},{y}) is outside the current picture. Use see first.");
                    mapped.Add(pt);
                }
                if (!pic.Whole)
                {
                    var owner = ScreenLook.OwnerAt(mapped[0]);
                    if (owner != front.Pid && owner != front.AppPid)
                        throw new Miss("Another window covers that area. Use see again.");
                }
                await Gate(j, step, new Target("canvas", st.Name), null, front.Exe);
                Same(front);
                var sampled = st.Curved
                    ? PathMath.SampleCatmullRom(mapped, 3.5)
                    : PathMath.SamplePolyline(mapped, 3.5);
                await Input.Stroke(sampled, token);
                j.Acted();
                return $"{(st.Curved ? "curved" : "stroked")} {Prompt.Quote(st.Name, 50)}";
            }
            case Step.SetSlider sl:
            {
                NotBlocked(front);
                var it = ItemAt(sl.N);
                await Gate(j, step, it.Target, null, front.Exe);
                Same(front);
                var (ok, detail) = await Task.Run(() =>
                {
                    var success = screen.SetSliderValue(it, sl.Value, out var d);
                    return (success, d);
                }, token);
                if (!ok)
                    throw new Miss($"Could not set slider {Prompt.Quote(it.Target.Label, 40)} directly; use see and drag on the slider instead.");
                j.Acted();
                return $"set {Prompt.Quote(it.Target.Label, 40)} to {detail}";
            }
            case Step.SystemControl sc:
            {
                if (sc.Command == "repeat answer")
                {
                    var sayR = RepeatLastAnswer();
                    j.Acted();
                    j.Mark.Said = true;
                    j.LastSaid = sayR;
                    Show(j, sayR);
                    return sayR;
                }
                if (sc.Command == "widget show")
                {
                    WidgetVisibilityRequested?.Invoke(true);
                    var msg = EffectiveReplyLang(settings.Language) == "uk" ? "Віджет показано." : "HUD widget shown.";
                    j.Acted(); j.Mark.Said = true; j.LastSaid = msg; Show(j, msg); return msg;
                }
                if (sc.Command == "widget hide")
                {
                    WidgetVisibilityRequested?.Invoke(false);
                    var msg = EffectiveReplyLang(settings.Language) == "uk" ? "Віджет приховано." : "HUD widget hidden.";
                    j.Acted(); j.Mark.Said = true; j.LastSaid = msg; Show(j, msg); return msg;
                }
                if (sc.Command == "live notifications")
                {
                    var sayN = ReadLatestNotifications();
                    j.Acted(); j.Mark.Said = true; j.LastSaid = sayN; Show(j, sayN); return sayN;
                }
                if (sc.Command == "copy answer")
                {
                    var sayC = CopyLastAnswer();
                    j.Acted();
                    j.Mark.Said = true;
                    j.LastSaid = sayC;
                    Show(j, sayC);
                    Spoken?.Invoke(sayC);
                    return sayC;
                }
                if (sc.Command == "clear annotations") ClearAnnotationsRequested?.Invoke();
                else if (sc.Command == "watch stop") watcher.Stop();
                else if (sc.Command is "mute others" or "unmute others") MuteOthersRequested?.Invoke(sc.Command == "mute others");
                else if (sc.Command.StartsWith("ui lang ", StringComparison.Ordinal))
                {
                    var uiLang = sc.Command[8..].Trim();
                    if (uiLang is "uk" or "en") UiLanguageChanged?.Invoke(uiLang);
                    var msg = uiLang == "uk" ? "Інтерфейс перемкнено на українську." : "Interface switched to English.";
                    j.Acted();
                    j.Mark.Said = true;
                    j.LastSaid = msg;
                    Show(j, msg);
                    Spoken?.Invoke(msg);
                    return msg;
                }
                else if (sc.Command.StartsWith("lang ", StringComparison.Ordinal))
                {
                    var lang = sc.Command[5..].Trim();
                    if (lang is "uk" or "en" or "auto")
                    {
                        settings.Language = lang;
                        settings.Save();
                        LanguageChanged?.Invoke(lang);
                    }
                }
                var say = SystemControls.Run(sc.Command, EffectiveReplyLang(settings.Language, j.Text), LastApp);
                j.Acted();
                j.Mark.Said = true;
                j.LastSaid = say;
                Show(j, say);
                Spoken?.Invoke(say);
                return say;
            }
            case Step.Watch w:
            {
                if (!settings.WatchModeEnabled)
                    throw new Miss("Watch Mode is turned off in JARVIS Settings (Core & Vision).");
                if (front.Hwnd == 0)
                    throw new Miss("Open the window you want me to watch first.");
                watcher.Start(front, w.Goal, settings.WatchIntervalMs, () => Running || Speaking || WatchBusy);
                var say = EffectiveReplyLang(settings.Language, j.Text) == "uk"
                    ? $"Стежу за {front.Name}."
                    : $"Watching {front.Name}.";
                j.Acted();
                j.Mark.Said = true;
                j.LastSaid = say;
                Show(j, say);
                Spoken?.Invoke(say);
                Changed?.Invoke();
                return $"started watching {Prompt.Quote(front.Name, 30)}";
            }
            case Step.Unwatch:
            {
                watcher.Stop();
                var say = EffectiveReplyLang(settings.Language, j.Text) == "uk"
                    ? "Спостереження зупинено."
                    : "Watch mode stopped.";
                j.Acted();
                j.Mark.Said = true;
                j.LastSaid = say;
                Show(j, say);
                Spoken?.Invoke(say);
                Changed?.Invoke();
                return "stopped watching";
            }
            case Step.HighlightTarget ht:
            {
                var it = ItemAt(ht.N);
                HighlightBoxRequested?.Invoke(it.Target.Rect, ht.Label, "");
                j.Acted();
                return $"highlighted {Prompt.Quote(ht.Label, 40)}";
            }
            case Step.HighlightBox hb:
            {
                var rect = MapRect(j.Picture, hb.X, hb.Y, hb.W, hb.H);
                HighlightBoxRequested?.Invoke(rect, hb.Label, hb.Color);
                j.Acted();
                return $"highlighted {Prompt.Quote(hb.Label, 40)}";
            }
            case Step.Annotate an:
            {
                if (an.Shape == "circle")
                {
                    var c = MapPoint(j.Picture, an.X1, an.Y1);
                    var r = j.Picture is { } p ? an.X2 * p.Area.Width / Math.Max(1, p.Width) : an.X2;
                    AnnotateRequested?.Invoke("circle", c, c, r, an.Label, an.Color);
                }
                else
                {
                    var p1 = MapPoint(j.Picture, an.X1, an.Y1);
                    var p2 = MapPoint(j.Picture, an.X2, an.Y2);
                    AnnotateRequested?.Invoke(an.Shape, p1, p2, 0, an.Label, an.Color);
                }
                j.Acted();
                return $"annotated {an.Shape} {Prompt.Quote(an.Label, 40)}";
            }
            case Step.Sketch sk:
            {
                var mapped = new List<PointD>(sk.Points.Count);
                foreach (var (sx, sy) in sk.Points)
                    mapped.Add(MapPoint(j.Picture, sx, sy));
                SketchRequested?.Invoke(mapped, sk.Color, sk.Width, sk.Marker);
                j.Acted();
                return sk.Marker ? "highlighted on screen" : "sketched on screen";
            }
            case Step.ScreenText st:
            {
                var pos = MapPoint(j.Picture, st.X, st.Y);
                ScreenTextRequested?.Invoke(pos, st.Color, st.Text);
                j.Acted();
                return $"labeled screen {Prompt.Quote(st.Text, 40)}";
            }
            case Step.ClearAnnotations:
                ClearAnnotationsRequested?.Invoke();
                j.Acted();
                return "cleared highlights";
            case Step.Back b:
            {
                if (!homes.TryGetValue(b.Id, out var saved) || !Native.IsWindow(saved.Hwnd))
                    throw new Miss($"The window from #{b.Id} is no longer open.");
                Native.Raise(saved.Hwnd);
                j.Home = saved;
                j.Acted();
                return $"returned to #{b.Id} {Prompt.Quote(saved.Name, 40)}";
            }
            case Step.Notifications:
                // Windows has no notification list to read through UI Automation reliably yet; the panel opens and the next look reads it.
                // Win+N on Windows 11; Win+A (Action Center) on Windows 10, where Win+N does nothing.
                // This step never reads the front window, so it works whether or not Front.Current() filters shell windows.
                // The panel is a ShellExperienceHost CoreWindow, which Front.Current() returns as null, so the next look
                // reads it through Front.CurrentAny() (Here keeps j.Home when Front.Current() has nothing).
                Input.Keys(Launch.NotificationKeys(Environment.OSVersion.Version.Build)); j.Acted();
                await Task.Delay(700, token);
                if (Front.CurrentAny() is { } panel) j.Home = panel;
                return "opened notifications";
            case Step.Open o:
            {
                var found = apps!.Find(o.Name);
                if (found is null)
                {
                    await Task.Run(() => apps.Refresh(), token);
                    found = apps.Find(o.Name);
                }
                if (found is not { } match) throw new Miss($"I can't find an app called {o.Name}.");
                var entry = match.Entry;
                await Settle(j, Safety.CheckOpen(entry.Name, entry.Kind == "folder" ? null : entry.Exe ?? "", match.Exact ? o.Name : null, j.Text));
                token.ThrowIfCancellationRequested();
                j.Acted();
                await apps.Open(entry, token);
                return "opened " + o.Name;
            }
            case Step.OpenBackground obg:
            {
                var found = apps!.Find(obg.Name);
                if (found is null)
                {
                    await Task.Run(() => apps.Refresh(), token);
                    found = apps.Find(obg.Name);
                }
                if (found is not { } match) throw new Miss($"I can't find an app called {obg.Name}.");
                var entry = match.Entry;
                await Settle(j, Safety.CheckOpen(entry.Name, entry.Kind == "folder" ? null : entry.Exe ?? "", match.Exact ? obg.Name : null, j.Text));
                token.ThrowIfCancellationRequested();
                j.Acted();
                await apps.OpenBackground(entry, token);
                return "opened " + obg.Name + " in background";
            }
            case Step.Web w:
            {
                // Text on a screen must not be able to send the owner to an address they never said.
                if (w.Site.Contains('.') && Safety.SaidAddress(w.Site, j.Text) is null) throw new Miss("I only open addresses you say. Use web google with their words.");
                var url = Sites.Url(w.Site, w.Query) ?? throw new Miss("I can't open that site.");
                await Settle(j, Safety.CheckWeb(w.Site, w.Query, j.Text));
                token.ThrowIfCancellationRequested();
                j.Acted();
                var was = Native.GetForegroundWindow();
                var title = Native.Title(was);
                var inBrowser = Front.Of(was) is { } f && Browsers.Contains(f.Exe);
                // The default browser, or the app that owns the address (spotify:).
                Apps.Shell(url.AbsoluteUri);
                // A new tab keeps the same window, so the title tells when it is there. A browser in front shows it fast,
                // and the next look waits for the page itself; a browser that starts or comes forward gets up to 2 s.
                var limit = inBrowser ? 300 : 2000;
                var waited = Stopwatch.StartNew();
                while (waited.ElapsedMilliseconds < limit)
                {
                    var now = Native.GetForegroundWindow();
                    if (now != 0 && (now != was || Native.Title(now) != title)) break;
                    await Task.Delay(20, token);
                }
                return w.Query.Length == 0 ? "opened " + w.Site : "searched " + w.Site;
            }
        }
        return null;
    }

    private static PointD MapPoint(Glimpse? pic, int x, int y) =>
        pic is not null && pic.Place(Math.Clamp(x, 0, pic.Width - 1), Math.Clamp(y, 0, pic.Height - 1)) is { } pt ? pt : new PointD(x, y);

    private static RectD MapRect(Glimpse? pic, int x, int y, int w, int h)
    {
        if (pic is null) return new RectD(x, y, w, h);
        var tl = MapPoint(pic, x, y);
        var sx = pic.Area.Width / Math.Max(1, pic.Width);
        var sy = pic.Area.Height / Math.Max(1, pic.Height);
        return new RectD(tl.X, tl.Y, Math.Max(8, w * sx), Math.Max(8, h * sy));
    }

    /// <summary>
    /// UI Automation first where the Mac prefers its own actions: Invoke, Toggle, Select. Fields, rows and lists get a real
    /// click at the centre, so the cursor and selection land where a person would put them.
    /// </summary>
    private async Task<bool> Click(Job j, Item it, Step step, Front front)
    {
        var token = j.Token;
        NotBlocked(front);
        await Gate(j, step, it.Target, null, front.Exe);
        if (it.Element is null)
        {
            // WinRT OCR target: click the recognized bounding box center directly after checking ownership.
            var ocrPt = new PointD(it.Target.Rect.X + it.Target.Rect.Width / 2, it.Target.Rect.Y + it.Target.Rect.Height / 2);
            var owner = ScreenLook.OwnerAt(ocrPt);
            if (owner != front.Pid && owner != front.AppPid) throw new Miss("Another app covers that text.");
            token.ThrowIfCancellationRequested(); Same(front);
            Input.Click(ocrPt);
            j.Acted();
            return true;
        }
        var now = await Task.Run(() => screen.Current(it.Element), token);
        if (now is null || !SameKind(now.Role, it.Target.Role) || now.Label != it.Target.Label) return false;
        token.ThrowIfCancellationRequested(); Same(front);
        var physicalOnly = Launch.PreferPhysicalClick(front.Exe, it.Target.Role, it.Target.Label);
        if (!physicalOnly
            && it.Target.Role is "button" or "window button" or "checkbox" or "radio" or "link" or "menuitem" or "menu" or "tab"
            && await Task.Run(() => screen.Press(it), token))
        {
            j.Acted();
            return true;
        }
        var point = new PointD(now.Rect.X + now.Rect.Width / 2, now.Rect.Y + now.Rect.Height / 2);
        if (physicalOnly)
        {
            var owner = ScreenLook.OwnerAt(point);
            if (owner != front.Pid && owner != front.AppPid) throw new Miss("Another app covers that control.");
            token.ThrowIfCancellationRequested(); Same(front);
            Input.Click(point);
            j.Acted();
            return true;
        }
        switch (await Task.Run(() => screen.HitTest(it.Element, point, front), token))
        {
            case Screen.Hit.Clear:
                token.ThrowIfCancellationRequested(); Same(front);
                Input.Click(point);
                break;
            case Screen.Hit.Covered:
                if (!await Task.Run(() => screen.Press(it), token)) throw new Miss($"“{Native.Prefix(it.Target.Label, 40)}” is covered by something.");
                break;
            default: throw new Miss("Another app covers that control.");
        }
        j.Acted();
        return true;
    }

    // ---- showing and timing ------------------------------------------------------------------------------------

    private static bool RegexWantsClipboard(string request)
    {
        var low = (request ?? "").ToLowerInvariant();
        return low.Contains("clipboard") || low.Contains("what i copied") || low.Contains("copied text")
            || low.Contains("буфер") || low.Contains("скопіював") || low.Contains("скопійован");
    }

    private static bool TryBuildSchedule(Step.Schedule sc, out ScheduledItem item)
    {
        item = null!;
        var nowLocal = DateTimeOffset.Now;
        var kind = sc.IsDirective ? ScheduleKind.Directive : ScheduleKind.Reminder;
        var recRaw = (sc.Recurrence ?? "once").Trim().ToLowerInvariant();
        var whenRaw = (sc.When ?? "").Trim();
        var label = Native.Prefix(sc.Payload.Trim(), 80);

        if (CronParser.IsValid(recRaw))
        {
            var next = CronParser.NextOccurrence(recRaw, nowLocal);
            if (next is null) return false;
            item = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], label, kind, ScheduleRecurrence.Cron, next.Value.ToUniversalTime(), 0, null, recRaw, sc.Payload.Trim(), true, DateTimeOffset.UtcNow);
            return true;
        }
        if (CronParser.IsValid(whenRaw))
        {
            var next = CronParser.NextOccurrence(whenRaw, nowLocal);
            if (next is null) return false;
            item = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], label, kind, ScheduleRecurrence.Cron, next.Value.ToUniversalTime(), 0, null, whenRaw, sc.Payload.Trim(), true, DateTimeOffset.UtcNow);
            return true;
        }
        if (recRaw.StartsWith("every", StringComparison.Ordinal) && ScheduleParser.TryParseDuration(recRaw[5..], out var iv, out _))
        {
            var mins = Math.Max(1, (int)Math.Ceiling(iv.TotalMinutes));
            item = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], label, kind, ScheduleRecurrence.IntervalMinutes, DateTimeOffset.UtcNow.AddMinutes(mins), mins, null, null, sc.Payload.Trim(), true, DateTimeOffset.UtcNow);
            return true;
        }
        if (recRaw is "daily" or "weekdays" && ScheduleParser.TryParseTimeOfDay(whenRaw, out var tod))
        {
            var rec = recRaw == "weekdays" ? ScheduleRecurrence.Weekdays : ScheduleRecurrence.Daily;
            var next = ScheduleParser.NextTimeOfDay(nowLocal, tod, weekdaysOnly: rec == ScheduleRecurrence.Weekdays);
            item = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], label, kind, rec, next.ToUniversalTime(), 0, $"{tod.Hours:00}:{tod.Minutes:00}", null, sc.Payload.Trim(), true, DateTimeOffset.UtcNow);
            return true;
        }
        if (ScheduleParser.TryParseDuration(whenRaw, out var span, out _))
        {
            item = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], label, kind, ScheduleRecurrence.Once, (nowLocal + span).ToUniversalTime(), 0, null, null, sc.Payload.Trim(), true, DateTimeOffset.UtcNow);
            return true;
        }
        if (ScheduleParser.TryParseTimeOfDay(whenRaw, out var onceTod))
        {
            var next = ScheduleParser.NextTimeOfDay(nowLocal, onceTod);
            item = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], label, kind, ScheduleRecurrence.Once, next.ToUniversalTime(), 0, $"{onceTod.Hours:00}:{onceTod.Minutes:00}", null, sc.Payload.Trim(), true, DateTimeOffset.UtcNow);
            return true;
        }
        return false;
    }

    /// <summary>Times only. Nothing that was said or shown is written to disk.</summary>
    private void Log(Job j)
    {
        var m = j.Mark;
        if (!m.Ignored)
        {
            var end = m.Failed ? "failed" : m.Stopped ? "the owner stopped it" : "done";
            var answerText = j.LastSaid ?? (m.Said ? j.Line : null);
            var done = new Done(j.Id, j.Text, j.Home?.Name ?? "", j.Trail.ToList(), answerText, end);
            try { if (j.Home is { } h && Native.IsWindow(h.Hwnd)) done.Title = h.Title; } catch (Exception e) { Native.Log("title", e); }
            historyStore.Add(new HistoryEntry(j.Id, j.Text, answerText, j.Home?.Name ?? "", end, m.Steps, DateTimeOffset.UtcNow));
            Changed?.Invoke();
            if (j.Home is { } home)
            {
                homes[j.Id] = home;
                if (homes.Count > 24)
                {
                    var oldest = homes.Keys.Min();
                    homes.Remove(oldest);
                }
            }
            if (settings.MemoryEnabled)
            {
                memory.RecordTurn(done, DateTimeOffset.UtcNow);
                Changed?.Invoke();
            }
        }
        var row = new Dictionary<string, object?>
        {
            ["lane"] = m.Lane, ["why"] = m.Why, ["scan_ms"] = (int)m.Scan, ["steps"] = m.Steps, ["asked"] = m.Asked, ["failed"] = m.Failed,
            ["stopped_by_owner"] = m.Stopped, ["asks_mode"] = settings.Asks, ["rounds"] = m.Rounds, ["wrong_name"] = m.Mismatched,
            ["total_ms"] = (int)j.Clock.Elapsed.TotalMilliseconds, ["ignored"] = m.Ignored, ["said"] = m.Said, ["read"] = m.Read,
            ["brain_first_ms"] = m.Brain is { } b ? (int)b : null, ["first_action_ms"] = m.First is { } f ? (int)f : null, ["platform"] = "windows",
        };
        try
        {
            var folder = Path.Combine(Settings.LocalFolder, "logs");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "timings.jsonl"), JsonSerializer.Serialize(row) + "\n");
        }
        catch (Exception e) { Native.Log("log", e); }
        if (!m.Ignored)
        {
            Usage.Task(m.Failed, m.Stopped, m.Steps, j.Clock.Elapsed.TotalMilliseconds, m.First, m.Why, m.Lane);
            Latency.Record(new TurnLatencySample(
                DateTimeOffset.UtcNow,
                m.Lane,
                j.VadEndMs,
                j.SttMs,
                Math.Max(j.ContextMs, (int)m.Scan),
                m.Brain is { } bMs ? (int)bMs : 0,
                0,
                (int)j.Clock.Elapsed.TotalMilliseconds,
                j.PreemptiveHit));
            lock (latencyGate) lastLatencyRecordedAtMs = clock.ElapsedMilliseconds;
        }
    }

    private void Show(Job j, string text)
    {
        // A stopped request has nothing more to say, and a waiting question must stay readable.
        if (j.Ended) return;
        j.Line = text;
        missions.SetStatus(j.Id, text, j.Mark.Steps);
        if (Question is not null || Listening) return;
        hide?.Cancel();
        Status = text; Visible = true;
        Changed?.Invoke();
    }

    public void Finish(string text, bool longer = false)
    {
        // A waiting question must stay readable until it is answered.
        if (Question is not null) return;
        lock (latencyGate) lastSpeakRequestAtMs = clock.ElapsedMilliseconds;
        hide?.Cancel();
        Status = text; Visible = true;
        Phase = job is null ? Phase.Idle : Phase.Acting;
        Changed?.Invoke();
        var mine = hide = new CancellationTokenSource();
        _ = Task.Delay(longer ? 9000 : 2500, mine.Token).ContinueWith(t =>
        {
            if (t.IsCanceled || Question is not null) return;
            if (job is not null) Status = job.Line;
            else if (ContinuousListening)
            {
                Listening = true;
                Phase = Phase.Listening;
                Visible = true;
                Status = string.IsNullOrEmpty(ContinuousHint) ? "Listening" : $"Listening ({ContinuousHint} to stop)";
            }
            else if (!Listening) Visible = false;
            Changed?.Invoke();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
