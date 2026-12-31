using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

internal static class Program
{
    private const string MutexName = "Local\\JARVIS.SingleInstance";
    private const string ShowName = "Local\\JARVIS.ShowSettings";
    private static Main? running;

    [STAThread]
    public static int Main()
    {
        var cliArgs = Environment.GetCommandLineArgs();
        var csIdx = Array.FindIndex(cliArgs, a => string.Equals(a, "--enable-child-sessions", StringComparison.OrdinalIgnoreCase));
        if (csIdx >= 0)
        {
            var resultPath = csIdx + 1 < cliArgs.Length ? cliArgs[csIdx + 1] : null;
            return ChildSessionSeatHost.RunElevatedEnableSelf(resultPath);
        }

        // Prevent Child Session / secondary RDP logons from spawning a duplicate headless JARVIS that locks install binaries.
        const int SM_REMOTESESSION = 0x1000;
        var isAutostart = cliArgs.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));
        var isRemoteSession = GetSystemMetrics(SM_REMOTESESSION) != 0;
        int currentSessionId;
        using (var self = Process.GetCurrentProcess()) currentSessionId = self.SessionId;
        var others = new List<(int Pid, int SessionId, string? ExePath)>();
        foreach (var p in Process.GetProcessesByName("JARVIS"))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                string? exePath = null;
                try { exePath = p.MainModule?.FileName; } catch (Exception) { }
                others.Add((p.Id, p.SessionId, exePath));
            }
            catch (Exception) { }
            finally { p.Dispose(); }
        }
        if (UpdateStage.ShouldSkipDuplicateSessionLaunch(
            Environment.ProcessId, currentSessionId, Environment.ProcessPath, isAutostart, isRemoteSession, others))
        {
            AppLog.Info("start", $"skipped duplicate instance in session {currentSessionId} (another JARVIS session is active)");
            return 0;
        }

        DataMigration.EnsureMigrated();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) { Log("crash", ex); Usage.Error(ex, "crash", true); }
            running?.RestoreAudio();
            // The process ends now. Without this the tray keeps a dead icon until the mouse passes over it.
            running?.RemoveTray();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => running?.RestoreAudio();
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("task", e.Exception); Usage.Error(e.Exception, "task", false); e.SetObserved(); };

        using var mutex = new Mutex(true, MutexName, out var first);
        if (!first)
        {
            // JARVIS runs already. Started again, it opens the settings of the running one. This process was just started
            // by the owner, so it may hand the right to come to the front over to the running one.
            try
            {
                AllowSetForegroundWindow(ASFW_ANY);
                using var show = EventWaitHandle.OpenExisting(ShowName);
                show.Set();
            }
            catch (Exception e) { Log("second start", e); }
            return 0;
        }
        AppLog.Info("start", $"JARVIS {typeof(Program).Assembly.GetName().Version} on {Environment.OSVersion.VersionString}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        AntigravitySession.Diagnostics = text => AppLog.Info("agy", text);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var main = running = new Main(app.Dispatcher);
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log("ui", e.Exception);
            Usage.Error(e.Exception, "ui", false);
            e.Handled = true;
            main.Oops();
        };
        app.Startup += (_, _) => main.Start();
        app.SessionEnding += (_, _) => main.RestoreAudio();
        app.Exit += (_, _) => main.Dispose();
        var waiter = new Thread(() =>
        {
            while (signal.WaitOne()) app.Dispatcher.BeginInvoke(main.OpenSettings);
        }) { IsBackground = true, Name = "JARVIS second start" };
        waiter.Start();
        return app.Run();
    }
}

/// <summary>Wires the parts together on the UI thread.</summary>
internal sealed class Main(Dispatcher ui) : IDisposable
{
    private const int TypeHotkey = 1;
    private const int MuteOthersHotkeyId = 2;
    private const int StopHotkeyId = 3;
    private const int SnipHotkeyId = 4;
    private const int RadialHotkeyId = 5;
    private const int SpatialHotkeyId = 6;
    public Settings Settings { get; } = Settings.Load();
    public DpapiSecretStore Secrets { get; } = new();
    public LiveBudgetStore LiveBudget { get; } = LiveBudgetStore.Load(Path.Combine(Settings.Folder, "live-usage.json"));
    public LiveStreamHost? LiveStream { get; private set; }
    public Engine Engine { get; private set; } = null!;
    private bool liveResumeActive, liveResumeStandby;
    public bool LiveStreamActive => LiveStream?.Active == true;
    public bool LiveStreamConnecting => LiveStream?.Connecting == true;
    /// <summary>True while Vision Live owns the microphone and speakers — JARVIS stays strictly silent and acts as backend only.</summary>
    public bool VisionLiveOwnsAudio => LiveStreamActive || LiveStreamConnecting;
    private Overlay? overlay;
    private AnnotationOverlay? annotations;
    private WidgetOverlay? widgetOverlay;
    private AskBox? ask;
    private SettingsWindow? window;
    private Tray? tray;
    public Updater? Updater { get; private set; }
    private Hooks? hooks;
    private Speech speech = null!;
    private OpenMic? openMic;
    private VoiceOut? voiceOut;
    private AudioFocus? audioFocus;
    private ClipboardMonitor? clipboardMonitor;
    public AutonomousBrowser? Browser { get; private set; }
    public SpatialWorkspaceWindow? SpatialWorkspace { get; private set; }
    public MultiSeatManager? MultiSeat { get; private set; }
    public AudioCaptureHub? AudioHub { get; private set; }
    public VoiceBiometrics? Biometrics { get; private set; }
    public OnnxEmbedder? Embedder { get; private set; }
    public TimelineStore? Timeline { get; private set; }
    public AutomationEngine? Automations { get; private set; }
    public RemoteWebServer? RemoteWeb { get; private set; }
    public TelegramRemoteBridge? TelegramBridge { get; private set; }
    private SubtitleOverlay? subtitleOverlay;
    private SnipOverlay? snipOverlay;
    private RadialWheelOverlay? radialWheel;
    private readonly SelfEcho selfEcho = new();
    private Phase lastEnginePhase = Phase.Idle;
    private long captionSeq;
    private readonly SemaphoreSlim captionTranslateGate = new(1, 1);
    private string? lastUndoToastTxId;
    private readonly HashSet<int> shownBgApprovalIds = new();
    private bool tailscaleServeActive;
    private int tailscaleServePort;
    private HwndSource? messages;
    private Desktop.Combo? typeCombo, muteCombo, stopCombo, snipCombo, radialCombo, spatialCombo;
    private string? typeComboTaken, registeredTypeHotkeyId, muteComboTaken, registeredMuteHotkeyId, stopComboTaken, registeredStopHotkeyId, snipComboTaken, registeredSnipHotkeyId, radialComboTaken, registeredRadialHotkeyId, spatialComboTaken, registeredSpatialHotkeyId;
    private bool activeListening;
    public bool ContinuousActive => activeListening && openMic?.Active == true;
    public bool StandbyActive => !activeListening && openMic?.Active == true;
    public bool MediaDetected => openMic?.MediaPlaying == true;
    public string? ActiveCallApp => Settings.CallAutoPause ? audioFocus?.ActiveExternalMicApp() : null;
    public bool ManualMuteOthers => audioFocus?.IsManualMuted == true;
    public bool MutingOthers => audioFocus?.IsMutingOthers == true;

    // The talk key: in hold mode, the microphone starts at once and the pill only after a moment;
    // in toggle mode, pressing and releasing the key alone turns continuous listening on or off.
    private DispatcherTimer? talkTimer;
    private bool talkShown, micOn, warnedBrain;

    /// <summary>The active microphones for the settings window.</summary>
    public List<MicDevice> MicDevices() => speech.Devices();

    /// <summary>The owner picked a microphone (null: follow the Windows default).</summary>
    public void SetMic(string? id)
    {
        Settings.MicDevice = id;
        speech.DeviceId = id;
        if (openMic is not null) openMic.DeviceId = id;
        Settings.Save();
    }
    public string? HooksProblem => hooks?.Problem;

    /// <summary>What settings say about the typed-box hotkey.</summary>
    public string TypeComboText => typeCombo is null
        ? L.T("No hotkey is free right now. Use Directive console in the tray menu.", "Немає вільної комбінації. Використовуйте пункт меню в треї.")
        : typeComboTaken is null
            ? L.T($"{typeCombo.Name} opens the directive console.", $"{typeCombo.Name} відкриває консоль команд.")
            : L.T($"{typeComboTaken} is used by another app, so {typeCombo.Name} opens the directive console.", $"{typeComboTaken} зайнято іншою програмою, тому використовується {typeCombo.Name}.");

    /// <summary>What settings say about the mute-other-apps hotkey.</summary>
    public string MuteOthersComboText => muteCombo is null
        ? L.T("No hotkey is free right now. Use the tray menu item instead.", "Немає вільної комбінації. Використовуйте меню в треї.")
        : muteComboTaken is null
            ? L.T($"{muteCombo.Name} toggles muting all other PC apps (keeps JARVIS audible).", $"{muteCombo.Name} вимикає звук в інших програмах (JARVIS чутно).")
            : L.T($"{muteComboTaken} is used by another app, so {muteCombo.Name} toggles muting other apps.", $"{muteComboTaken} зайнято, тому використовується {muteCombo.Name}.");

    /// <summary>What settings say about the stop-response hotkey.</summary>
    public string StopComboText => stopCombo is null
        ? L.T("No hotkey is free right now. Use Stop / silence JARVIS in the tray menu.", "Немає вільної комбінації. Використовуйте пункт у треї.")
        : stopComboTaken is null
            ? L.T($"{stopCombo.Name} immediately stops JARVIS speaking or cancels an active task.", $"{stopCombo.Name} миттєво зупиняє мовлення або активну задачу.")
            : L.T($"{stopComboTaken} is used by another app, so {stopCombo.Name} stops JARVIS.", $"{stopComboTaken} зайнято, тому використовується {stopCombo.Name}.");

    public string SnipComboText => snipCombo is null
        ? L.T("No hotkey is free right now. Use the Radial Wheel instead.", "Немає вільної комбінації. Використовуйте радіальне меню.")
        : snipComboTaken is null
            ? L.T($"{snipCombo.Name} opens the Snip & Ask visual region lasso.", $"{snipCombo.Name} відкриває ласо «Виділити й запитати».")
            : L.T($"{snipComboTaken} is used by another app, so {snipCombo.Name} opens Snip & Ask.", $"{snipComboTaken} зайнято, тому використовується {snipCombo.Name}.");

    public string RadialComboText => radialCombo is null
        ? L.T("No hotkey is free right now.", "Немає вільної комбінації.")
        : radialComboTaken is null
            ? L.T($"{radialCombo.Name} opens the Stark Radial Command Wheel at your cursor.", $"{radialCombo.Name} відкриває радіальне меню JARVIS біля курсора.")
            : L.T($"{radialComboTaken} is used by another app, so {radialCombo.Name} opens the Radial Wheel.", $"{radialComboTaken} зайнято, тому використовується {radialCombo.Name}.");

    public string SpatialComboText => spatialCombo is null
        ? L.T("No hotkey is free right now. Use Spatial Lab in the tray menu.", "Немає вільної комбінації. Використовуйте меню в треї.")
        : spatialComboTaken is null
            ? L.T($"{spatialCombo.Name} toggles the Stark Spatial Lab (hand-gesture workspace).", $"{spatialCombo.Name} відкриває просторовий HUD жестів.")
            : L.T($"{spatialComboTaken} is used by another app, so {spatialCombo.Name} opens Spatial Lab.", $"{spatialComboTaken} зайнято, тому використовується {spatialCombo.Name}.");

    public void Start()
    {
        L.Lang = Settings.UiLanguage;
        if (Settings.BootWithPc && !StartupManager.IsEnabled())
            StartupManager.SetEnabled(true);
        var autostart = Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));
        Usage.Start(Settings);
        // Speech comes first so the warm-up starts at once, with the saved choices.
        Try("speech", () =>
        {
            SpeechSetup.Preferred = Settings.Engine switch
            {
                "parakeet-v3" => SpeechEngine.ParakeetMulti,
                "whisper" => SpeechEngine.Whisper,
                _ => SpeechEngine.Parakeet,
            };
            SpeechSetup.WhisperModel = Settings.Speech;
            SpeechSetup.Language = Settings.Language;
            Biometrics = new VoiceBiometrics { Enabled = Settings.VoiceLockEnabled };
            Embedder = new OnnxEmbedder(autoLoad: false);
            if (Settings.SemanticSearchEnabled)
                _ = Task.Run(() => Embedder.TryInitialize());
            speech = new Speech { DeviceId = Settings.MicDevice, DenoiseEnabled = Settings.MicDenoiseEnabled };
            openMic = new OpenMic
            {
                DeviceId = Settings.MicDevice,
                UseUkrainianFallback = Settings.Language == "uk",
                HardwareAecEnabled = Settings.HardwareAec,
                AcousticTriggersEnabled = Settings.AcousticTriggersEnabled,
                Biometrics = Biometrics,
            };
            openMic.AcousticTriggerDetected += kind => ui.BeginInvoke(() => HandleAcousticTrigger(kind));
            openMic.VoiceChanged += speaking =>
            {
                if (activeListening && voiceOut?.IsSpeaking != true)
                    ui.BeginInvoke(() =>
                    {
                        Engine?.SetHearing(speaking);
                        if (speaking) Engine?.SpeculativeScan();
                    });
            };
            openMic.UtteranceReady += audio => _ = ui.BeginInvoke(() => _ = HandleContinuousUtterance(audio));
            openMic.WakeWordDetected += kw => ui.BeginInvoke(() =>
            {
                if (VisionLiveOwnsAudio || activeListening || !Settings.WakeOnWord) return;
                if (!StartContinuousVoice(quiet: true, fromWakeWord: true)) return;
                if (Settings.TtsMode != "off" && !VisionLiveOwnsAudio)
                    voiceOut?.Speak(Settings.Language == "uk" ? "Слухаю." : "Yes?");
            });
            openMic.Failed += msg => ui.BeginInvoke(() => StopContinuousVoice(msg, forceOff: true));
            openMic.DevicesChanged += () => ui.BeginInvoke(() => window?.RefreshMics());
            voiceOut = new VoiceOut
            {
                Mode = Settings.TtsMode,
                Voice = Settings.TtsVoice,
                UkrainianVoice = Settings.TtsUkrainianVoice,
                LanguageMode = Settings.Language,
                KokoroEnabled = Settings.KokoroEnabled,
                KokoroVoice = Settings.KokoroVoice,
                SupertonicVoice = Settings.SupertonicVoice,
                SupertonicSteps = Settings.SupertonicSteps,
                SpeechSpeed = Settings.SpeechSpeed,
                PocketRefWavPath = Settings.PocketRefWav,
                ElevenLabsKeyProvider = () => Secrets.GetElevenLabsKey(),
                ElevenLabsVoiceId = Settings.ElevenLabsVoiceId,
                ElevenLabsModel = Settings.ElevenLabsModel,
            };
            voiceOut.SpeechStarted += text =>
            {
                selfEcho.Record(text, DateTimeOffset.UtcNow);
                Engine?.RecordTtsFirstAudio();
            };
            voiceOut.SpeakingChanged += speaking =>
            {
                openMic?.SetPlaybackActive(speaking);
                ui.BeginInvoke(() => Engine?.SetSpeaking(speaking));
            };
            // Pre-warm active local neural TTS engine shortly after boot so turn 1 has 0 ms cold-load stall.
            // Guard against native C++ aborts (e.g. exit(-1) in sherpa-onnx) locking the user out of startup.
            var prewarmLockPath = Path.Combine(Settings.LocalFolder, "tts-prewarm.lock");
            var prewarmMode = LocalVoiceProtocol.NormalizeTtsMode(Settings.TtsMode);
            var crashedEngine = "";
            try
            {
                if (File.Exists(prewarmLockPath))
                    crashedEngine = File.ReadAllText(prewarmLockPath).Trim();
            }
            catch { }
            if (crashedEngine.Length > 0 && string.Equals(crashedEngine, prewarmMode, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(prewarmLockPath); } catch { }
                AppLog.Info("voice", $"previous startup aborted while loading '{prewarmMode}'; falling back to cloud TTS");
                Settings.TtsMode = LocalVoiceProtocol.ModeCloud;
                voiceOut.Mode = LocalVoiceProtocol.ModeCloud;
                try { Settings.Save(); } catch { }
            }
            else if (prewarmMode is LocalVoiceProtocol.ModeSupertonic or LocalVoiceProtocol.ModePocket or LocalVoiceProtocol.ModeKokoro or LocalVoiceProtocol.ModePiper
                || Settings.KokoroEnabled)
            {
                var preWarmVoice = voiceOut;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1500).ConfigureAwait(false);
                    try
                    {
                        Directory.CreateDirectory(Settings.LocalFolder);
                        File.WriteAllText(prewarmLockPath, prewarmMode);
                        await preWarmVoice.PreWarmAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        try { if (File.Exists(prewarmLockPath)) File.Delete(prewarmLockPath); } catch { }
                    }
                });
            }
        });
        speech ??= new Speech();
        Screen.EnableAppAccessibility();
        Try("audio focus", () =>
        {
            audioFocus = new AudioFocus();
            audioFocus.Changed += () => ui.BeginInvoke(() => { UpdateTray(); window?.Refresh(); });
        });
        // The tray comes first: whatever fails after it, the owner can still open settings, read the log or quit.
        Try("tray", () =>
        {
            tray = new Tray(
                () => ui.BeginInvoke(OpenAsk, DispatcherPriority.ApplicationIdle),
                () => ui.BeginInvoke(ToggleContinuousVoice),
                () => ui.BeginInvoke(ToggleLiveStream),
                () => ui.BeginInvoke(ToggleMuteOtherApps),
                () => ui.BeginInvoke(StopResponse),
                () => ui.BeginInvoke(StopWatch),
                () => ui.BeginInvoke(ToggleHudWidget),
                OpenSettings,
                OpenLogs,
                () => { RestoreAudio(); Application.Current.Shutdown(); });
            tray.OnSnip = () => ui.BeginInvoke(OpenSnipLasso);
            tray.OnRadial = () => ui.BeginInvoke(OpenRadialWheel);
            tray.OnToggleSpatial = () => ui.BeginInvoke(() => ToggleSpatialWorkspace(compactHud: false));
            tray.OnToggleSeatPip = () => ui.BeginInvoke(ToggleSeatPip);
            tray.OnTranslate = () => ui.BeginInvoke(() => _ = TranslateFrontWindowAsync(null, Settings.Language == "uk" ? "uk" : "en"));
            tray.OnToggleSubtitles = () => ui.BeginInvoke(ToggleSubtitles);
            tray.OnToggleMeeting = () => ui.BeginInvoke(() => ToggleMeetingNotes());
            tray.OnToggleBrowser = () => ui.BeginInvoke(ToggleInvisibleBrowser);
            tray.OnUndoLast = () => ui.BeginInvoke(UndoLastAction);
        });
        Try("annotations", () => annotations = new AnnotationOverlay { AnimationsEnabled = Settings.UiAnimations });
        Try("clipboard", () =>
        {
            clipboardMonitor = new ClipboardMonitor(Settings, ui);
            clipboardMonitor.Changed += () => ui.BeginInvoke(() => window?.Refresh());
        });
        Try("browser", () =>
        {
            Browser = new AutonomousBrowser(ui);
            Browser.StateChanged += () => ui.BeginInvoke(() => { UpdateTray(); window?.Refresh(); });
            UndoBridge.Changed += () => ui.BeginInvoke(OnUndoBridgeChanged);
        });
        Try("audio hub", () =>
        {
            subtitleOverlay = new SubtitleOverlay(SetSubtitleTranslateMode, () => { AudioHub?.SetSubtitles(false); subtitleOverlay?.Hide(); UpdateTray(); window?.Refresh(); });
            subtitleOverlay.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
            subtitleOverlay.RestorePosition(Settings.SubtitleLeft, Settings.SubtitleTop);
            subtitleOverlay.PositionSaved = (left, top) =>
            {
                Settings.SubtitleLeft = left;
                Settings.SubtitleTop = top;
                Settings.Save();
            };
            subtitleOverlay.SetClickThrough(Settings.SubtitleClickThrough, notify: false);
            subtitleOverlay.ClickThroughChanged += locked =>
            {
                Settings.SubtitleClickThrough = locked;
                Settings.Save();
                window?.Refresh();
            };
            subtitleOverlay.SetActiveMode(Settings.SubtitleTranslate);
            AudioHub = new AudioCaptureHub(speech, Settings)
            {
                Biometrics = Biometrics,
                IsJarvisSpeaking = () => voiceOut?.IsSpeaking == true,
            };
            if (openMic is not null)
            {
                openMic.LoopbackAudioReceived += (samples, rate) =>
                {
                    if (AudioHub is { UseExternalLoopback: true } hub)
                        hub.FeedLoopbackSamples(samples, rate);
                };
            }
            AudioHub.Changed += () => ui.BeginInvoke(() => { UpdateTray(); window?.Refresh(); });
            AudioHub.CaptionProduced += OnCaptionProduced;
            snipOverlay = new SnipOverlay();
            snipOverlay.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
            radialWheel = new RadialWheelOverlay();
            radialWheel.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
        });
        Try("timeline", () =>
        {
            Timeline = new TimelineStore(Settings) { Embedder = Settings.SemanticSearchEnabled ? Embedder : null };
            Timeline.Changed += () => ui.BeginInvoke(() => window?.Refresh());
            if (Settings.TimelineEnabled) Timeline.SetEnabled(true);
        });
        Try("engine", () =>
        {
            SystemActions.AppFeatureHandler = HandleAppFeatureCommand;
            Engine = new Engine(Settings, Secrets)
            {
                Embedder = Settings.SemanticSearchEnabled ? Embedder : null,
                LiveApiKeyProvider = () => Secrets.GetGeminiLiveKey(),
                LiveBudget = LiveBudget,
            };
            Engine.JarvisAppHandler = HandleJarvisAppToolAsync;
            Engine.BrowserHandler = (act, args, ct) => Browser is not null
                ? Browser.RunToolAsync(act, args, ct)
                : Task.FromException<string>(new Miss("Autonomous browser is unavailable."));
            Engine.SeatHandler = (act, args, ct) => MultiSeat is not null
                ? MultiSeat.RunToolAsync(act, args, ct)
                : Task.FromException<(string, Glimpse?)>(new Miss("Stark Multi-Seat is unavailable."));
            Engine.MeetingHandler = (act, args, ct) => AudioHub is not null
                ? AudioHub.RunMeetingToolAsync(act, args, Engine.TodosStore, ct)
                : Task.FromException<string>(new Miss("Meeting co-pilot is unavailable."));
            Engine.TimelineHandler = (act, args, ct) => Timeline is not null
                ? Timeline.RunToolAsync(act, args, Settings, () => Settings.Save(), ct)
                : Task.FromException<string>(new Miss("Local visual timeline is unavailable."));
            Engine.TranslateHandler = (act, args, ct) => HandleTranslateToolAsync(act, args, ct);
            Engine.SubtitlesHandler = (act, args, ct) => AudioHub is not null
                ? AudioHub.RunSubtitlesToolAsync(
                    act, args,
                    show => ui.BeginInvoke(() => { if (show) subtitleOverlay?.Show(); else subtitleOverlay?.Hide(); }),
                    SetSubtitleTranslateMode)
                : Task.FromException<string>(new Miss("Live subtitles are unavailable."));
            Engine.SystemHandler = (act, args, ct) => SystemDiagnosticsBridge.RunToolAsync(act, args, ct);
            Automations = new AutomationEngine(
                directive => ui.BeginInvoke(() => Engine.Handle(directive, fromAutomation: true)),
                announce => ui.BeginInvoke(() => { Engine.Finish(announce, longer: true); if (!VisionLiveOwnsAudio) voiceOut?.Speak(announce); }),
                mute => ui.BeginInvoke(() => { if (audioFocus is not null && audioFocus.IsMutingOthers != mute) audioFocus.ToggleMute(); UpdateTray(); window?.Refresh(); }),
                () => ui.BeginInvoke(ReindexKnowledge));
            Automations.SafetyGatedDirectiveHandler = (dir, fromAuto) => ui.BeginInvoke(() => Engine.Handle(dir, fromAutomation: fromAuto));
            Automations.Changed += () => ui.BeginInvoke(() => window?.Refresh());
            Engine.AutomationHandler = (act, args, ct) => Automations.RunToolAsync(act, args, ct);
            Engine.ClipboardHandler = (act, args, ct) => clipboardMonitor is not null
                ? clipboardMonitor.RunToolAsync(act, args, ct)
                : Task.FromException<string>(new Miss("Clipboard history is unavailable."));
            Engine.Changed += () =>
            {
                var phase = Engine.Phase;
                if (phase == Phase.Thinking && lastEnginePhase != Phase.Thinking && Settings.TtsMode == "cloud")
                    _ = EdgeTts.WarmConnectAsync();
                lastEnginePhase = phase;
                SyncPendingBackgroundApprovals();
                SyncOverlayMissionProgress();
                overlay?.Show(Engine);
                window?.Refresh();
            };
            Engine.BackgroundApprovalRequested += pa => ui.BeginInvoke(() =>
            {
                shownBgApprovalIds.Add(pa.MissionId);
                overlay?.ShowBackgroundApproval(
                    pa.MissionId,
                    pa.Title,
                    pa.PromptText,
                    ok => Engine.ReplyBackgroundApproval(pa.MissionId, ok));
                window?.Refresh();
            });
            Engine.Halted += () =>
            {
                CancelTalk();
                speech.Stop();
                voiceOut?.Stop();
                annotations?.ClearAll();
                DismissAllShownBackgroundApprovals();
            };
            Engine.Spoken += text =>
            {
                if (VisionLiveOwnsAudio) return;
                voiceOut?.Speak(text);
                if (StarkIntercom.HasActiveSessions && voiceOut is not null && !string.IsNullOrWhiteSpace(text))
                {
                    var replyCopy = text;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var audio = await voiceOut.SynthesizeAudioBytesAsync(replyCopy, CancellationToken.None).ConfigureAwait(false);
                            await StarkIntercom.BroadcastSpokenAsync(replyCopy, audio, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception ex) { Log("intercom broadcast", ex); }
                    });
                }
            };
            Engine.ClauseSpoken += clause => { if (!VisionLiveOwnsAudio) voiceOut?.EnqueueClause(clause); };
            Engine.TurnSpeechReset += () => voiceOut?.ResetClauseDedupe();
            Engine.HighlightBoxRequested += (rect, label, color) => annotations?.AddBox(rect, label, color);
            Engine.AnnotateRequested += (shape, p1, p2, radius, label, color) =>
            {
                if (shape == "circle") annotations?.AddCircle(p1, radius, label, color);
                else annotations?.AddLineOrArrow(shape == "arrow", p1, p2, label, color);
            };
            Engine.SketchRequested += (pts, color, width, marker) => annotations?.AddSketch(pts, color, width, marker);
            Engine.ScreenTextRequested += (pos, color, text) => annotations?.AddText(pos, color, text);
            Engine.ClearAnnotationsRequested += () => annotations?.ClearAll();
            Engine.LanguageChanged += lang =>
            {
                SpeechSetup.Language = lang;
                if (voiceOut is not null) voiceOut.LanguageMode = lang;
                if (openMic is not null) openMic.UseUkrainianFallback = lang == "uk";
                window?.Refresh();
            };
            Engine.UiLanguageChanged += uiLang => ui.BeginInvoke(() => SetUiLanguage(uiLang));
            Engine.MuteOthersRequested += mute => ui.BeginInvoke(() =>
            {
                if (audioFocus is not null && audioFocus.IsMutingOthers != mute)
                    audioFocus.ToggleMute();
                UpdateTray();
                window?.Refresh();
            });
            Engine.WidgetVisibilityRequested += show => ui.BeginInvoke(() => SetHudWidgetVisible(show));
            Engine.WidgetDataChanged += () => ui.BeginInvoke(() =>
            {
                widgetOverlay?.RefreshData();
                SyncPendingBackgroundApprovals();
                SyncOverlayMissionProgress();
            });
            Engine.LiveNotificationArrived += n => ui.BeginInvoke(() =>
            {
                Automations?.OnNotificationArrived(n);
                widgetOverlay?.RefreshData();
                if (!NotificationParser.ShouldAnnounce(n, Settings.LiveAlertsMode)) return;
                if (VisionLiveOwnsAudio || Engine.Running || voiceOut?.IsSpeaking == true || ActiveCallApp is not null) return;
                Chime.Play(subtle: true);
                var spoken = string.IsNullOrWhiteSpace(n.Body)
                    ? $"{n.AppName}: {n.Title}"
                    : $"{n.AppName}: {n.Title}. {n.Body}";
                spoken = Native.Prefix(spoken, 180);
                Engine.Finish(spoken, longer: true);
                voiceOut?.Speak(spoken);
            });
            Engine.AppsLoaded += names => ui.BeginInvoke(() => speech.Vocabulary = names);
        });
        if (Engine is null) { UpdateTray(); return; }
        Try("live stream", () =>
        {
            LiveStream = new LiveStreamHost(
                Settings,
                Secrets,
                LiveBudget,
                () => ActiveCallApp,
                (directive, ct) => Engine is not null ? Engine.HandleAndWaitAsync(directive, 12000, ct) : Task.FromResult("Engine unavailable."),
                (userText, modelText) => ui.BeginInvoke(() => Engine?.RecordLiveExchange(userText, modelText)));
            LiveStream.StateChanged += () => ui.BeginInvoke(() =>
            {
                if (LiveStreamActive || LiveStreamConnecting)
                    overlay?.ShowLive(LiveStream, Engine);
                else if (Engine is not null)
                    overlay?.Show(Engine);
                UpdateTray();
                window?.Refresh();
            });
            LiveStream.Stopped += reason => ui.BeginInvoke(() => RestoreMicAfterLiveStream(reason));
        });
        Try("spatial", () =>
        {
            SpatialWorkspace = new SpatialWorkspaceWindow(
                ui,
                Settings,
                (prompt, ct) => Engine.QuickTextPromptAsync(prompt, ct),
                action => ui.BeginInvoke(() => ExecuteSpatialOrAcousticAction(action)),
                looking => ui.BeginInvoke(() => HandleSpatialAttentionChanged(looking)),
                () => ui.BeginInvoke(() => Save()));
            SpatialWorkspace.StateChanged += () => ui.BeginInvoke(() => { UpdateTray(); window?.Refresh(); });
        });
        Try("multiseat", () =>
        {
            MultiSeat = new MultiSeatManager(ui, Settings);
            MultiSeat.StateChanged += () => ui.BeginInvoke(() => { UpdateTray(); window?.Refresh(); });
        });
        Try("widget", () =>
        {
            widgetOverlay = new WidgetOverlay(this);
            if (Settings.ShowHudWidget) widgetOverlay.Show();
        });
        Try("overlay", () =>
        {
            overlay = new Overlay();
            overlay.ApplyAppearance(Settings.UiTransparency, Settings.UiAnimations, Settings.HudTheme);
            overlay.SetStopHotkey(Desktop.StopCombo(Settings.StopHotkey).Name);
            overlay.Answered += yes => Engine.Reply(yes);
        });
        Try("typed box", () =>
        {
            ask = new AskBox();
            ask.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
            ask.WorkflowsProvider = () => Engine.Workflows.Snapshot();
            ask.ClipboardPreviewProvider = () => clipboardMonitor?.RecentPreviews(5) ?? Array.Empty<string>();
            ask.SlashCommandInvoked += HandleAskSlashCommand;
            ask.DraftPreempting += (draft, hwnd) => Engine?.PrewarmForDraft(draft, hwnd);
            ask.SentWithFile += (text, filePath, app) =>
            {
                if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath) && TutorialImporter.IsImage(filePath))
                    PainterBridge.LastAttachedImagePath = filePath;
                // Give the request back to its app before the box goes, so the request never lands on JARVIS.
                if (app != 0) Raise(app);
                ask.Hide();
                Engine.StepAside();
                Engine.HandleWithAttachment(text, filePath);
            };
        });
        Try("remote companion", () =>
        {
            RemoteWeb = new RemoteWebServer(
                Secrets,
                () => new
                {
                    brainReady = Engine.BrainReady,
                    status = Engine.Status,
                    pendingQuestion = Engine.Question,
                    latestAnswer = Engine.LatestAnswer,
                    lang = Settings.UiLanguage,
                    telemetry = SystemTelemetryRules.FormatCompactHudBar(SystemDiagnosticsBridge.TakeSnapshot()),
                    missions = Engine.Missions.SnapshotActive().Select(m => $"{(m.Lane == MissionLane.Foreground ? "FG" : "BG")}: {m.Title}").ToList(),
                    workflows = Engine.Workflows.Snapshot().Select(w => w.Name).ToList(),
                },
                cmd => ui.BeginInvoke(() => Engine.Handle(cmd)),
                async pcm =>
                {
                    var txt = await speech.Transcribe(pcm, Settings.Speech, CancellationToken.None).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(txt)) _ = ui.BeginInvoke(() => Engine.Handle(txt));
                    return txt;
                },
                yes => ui.BeginInvoke(() => Engine.Reply(yes)),
                () => ui.BeginInvoke(StopResponse),
                wf => ui.BeginInvoke(() => Engine.Handle($"run saved workflow \"{wf}\"")),
                CaptureRemoteScreenshotJpeg);
            RemoteWeb.GetUiLanguage = () => Settings.UiLanguage;
            RemoteWeb.FileDropped += path => ui.BeginInvoke(() => HandleRemoteFileDropped(path));
            RemoteWeb.QuickActionHandler = HandleRemoteQuickAction;
            RemoteWeb.WebSocketUpgradeHandler = (stream, subProto, ct) => StarkIntercom.HandleWebSocketAsync(
                stream,
                subProto,
                pcm => speech.Transcribe(pcm, Settings.Speech, ct),
                (text, jpeg, tct) => Engine.QuickVisionPromptAsync(text, jpeg, tct),
                (reply, tct) => voiceOut is not null ? voiceOut.SynthesizeAudioBytesAsync(reply, tct) : Task.FromResult<byte[]?>(null),
                () => ui.BeginInvoke(StopResponse),
                ct);
            RemoteWeb.StateChanged += () => ui.BeginInvoke(() => window?.Refresh());
            if (Settings.RemoteWebEnabled) RemoteWeb.Start(Settings.RemoteWebPort);
            SyncTailscaleServe();

            TelegramBridge = new TelegramRemoteBridge(
                Settings,
                Secrets,
                () => RemoteWeb.PairingPin,
                () => $"{(Engine.BrainReady ? "ONLINE" : "OFFLINE")} — {Engine.Status}\n{SystemTelemetryRules.FormatCompactHudBar(SystemDiagnosticsBridge.TakeSnapshot())}",
                () =>
                {
                    var wfs = Engine.Workflows.Snapshot();
                    return wfs.Count == 0 ? "No saved workflows." : string.Join("\n", wfs.Select(w => $"• {w.Name} ({w.App})"));
                },
                () => Engine.LatestAnswer,
                cmd => ui.BeginInvoke(() => Engine.Handle(cmd)),
                async pcm =>
                {
                    var txt = await speech.Transcribe(pcm, Settings.Speech, CancellationToken.None).ConfigureAwait(false);
                    return txt;
                },
                yes => ui.BeginInvoke(() => Engine.Reply(yes)),
                () => ui.BeginInvoke(StopResponse),
                CaptureRemoteScreenshotJpeg,
                () => ui.BeginInvoke(() => window?.Refresh()));
            TelegramBridge.TryConsumePin = RemoteWeb.TryConsumePairingPin;
            TelegramBridge.StateChanged += () => ui.BeginInvoke(() => window?.Refresh());
            if (Settings.TelegramRemoteEnabled) TelegramBridge.Start();
        });
        Try("hooks", () =>
        {
            hooks = new Hooks(ui, Settings.Hotkey);
            hooks.Talk += (down, alone) => { if (down) TalkDown(); else _ = TalkUp(alone); };
            hooks.TalkJoined += TalkJoined;
            hooks.Front += hwnd =>
            {
                Engine.LastApp = hwnd;
                if (overlay?.IsVisible == true) ui.BeginInvoke(() => overlay?.ReassertTopmost(Engine));
                if (Front.Of(hwnd) is { } fr)
                {
                    SpatialWorkspace?.NotifyForegroundApp(Desktop.FileName(fr.Exe));
                    Automations?.OnFrontWindowChanged(fr);
                }
            };
            hooks.Health += _ => { UpdateTray(); window?.Refresh(); };
            if (Front.Current() is { } f) Engine.LastApp = f.Hwnd;
            Engine.AttachHooks(hooks);
        });
        Try("messages", () =>
        {
            // A hidden top-level window gets the typed-box hotkey, the session lock and sleep. Message-only windows miss broadcasts.
            var p = new HwndSourceParameters("JARVIS messages") { Width = 0, Height = 0, WindowStyle = 0, ExtendedWindowStyle = (int)WS_EX_TOOLWINDOW };
            messages = new HwndSource(p);
            messages.AddHook(OnMessage);
            RegisterTypeHotkey();
            RegisterMuteOthersHotkey();
            RegisterStopHotkey();
            RegisterSnipHotkey();
            RegisterRadialHotkey();
            RegisterSpatialHotkey();
            AddClipboardFormatListener(messages.Handle);
            if (!WTSRegisterSessionNotification(messages.Handle, NOTIFY_FOR_THIS_SESSION)) AppLog.Info("session", "lock notifications are off");
        });
        UpdateTray();
        Try("updates", () => { Updater = new Updater(Settings, ui, tray, () => Application.Current.Shutdown()); Updater.Start(); });
        _ = Engine.StartAsync(autostart);
        SpeechSetup.Changed += OnSpeechSetupChanged;
        _ = ArmMicOnLaunchAsync(autostart);
        if (!Settings.Welcomed && !autostart) ui.BeginInvoke(OpenWelcome, DispatcherPriority.ApplicationIdle);
    }

    private void OnSpeechSetupChanged()
    {
        if (!SpeechSetup.Status.Ready || SpeechSetup.Status.Installing is not null) return;
        _ = ArmMicOnLaunchAsync(autostart: false);
    }

    private void SyncSharedLoopback()
    {
        if (AudioHub is not null)
            AudioHub.UseExternalLoopback = openMic?.HasActiveLoopback == true;
    }

    private async Task ArmMicOnLaunchAsync(bool autostart)
    {
        if (Settings.VoiceMode != "toggle" || openMic is null) return;
        var wantsActive = autostart && Settings.AutoMicOnBoot;
        var wantsStandby = Settings.WakeOnWord;
        if (!wantsActive && !wantsStandby) return;

        var delays = wantsActive ? new[] { 0, 3, 8 } : new[] { 0, 2, 6 };
        foreach (var sec in delays)
        {
            if (sec > 0) await Task.Delay(TimeSpan.FromSeconds(sec));
            if (!SpeechSetup.Status.Ready) continue;
            if (ContinuousActive || StandbyActive) return;

            // Non-blocking async WASAPI/VAD/KWS startup so the WPF UI thread never freezes on boot.
            var micReady = openMic.Active || await openMic.StartAsync();
            if (!micReady) continue;

            var started = false;
            await ui.InvokeAsync(() =>
            {
                if (!SpeechSetup.Status.Ready || openMic is null || !openMic.Active) return;
                SyncSharedLoopback();
                if (ContinuousActive || StandbyActive) { started = true; return; }
                started = wantsActive
                    ? StartContinuousVoice(quiet: true)
                    : StartStandby(quiet: true);
            });
            if (started) return;
        }
    }

    private static void Try(string part, Action a)
    {
        try { a(); }
        catch (Exception e) { Log("start " + part, e); }
    }

    /// <summary>An unexpected failure on the UI thread. It is logged; the owner sees a short line, and JARVIS keeps running.</summary>
    public void Oops()
    {
        try { Engine?.Finish("Something went wrong. Try again."); } catch (Exception e) { Log("oops", e); }
    }

    /// <summary>Tries the saved combo, then the others, so a combo another app holds never leaves the box without a key.</summary>
    private void RegisterTypeHotkey()
    {
        if (messages is null) return;
        UnregisterHotKey(messages.Handle, TypeHotkey);
        typeCombo = null; typeComboTaken = null;
        foreach (var c in Desktop.TypeComboOrder(Settings.TypeHotkey))
        {
            if (RegisterHotKey(messages.Handle, TypeHotkey, c.Mods | MOD_NOREPEAT, c.Vk)) { typeCombo = c; break; }
            AppLog.Info("hotkey", $"{c.Name} is taken (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        var wanted = Desktop.TypeCombo(Settings.TypeHotkey);
        registeredTypeHotkeyId = wanted.Id;
        if (typeCombo is not null && typeCombo != wanted) typeComboTaken = wanted.Name;
        UpdateTray();
    }

    private void RegisterMuteOthersHotkey()
    {
        if (messages is null) return;
        UnregisterHotKey(messages.Handle, MuteOthersHotkeyId);
        muteCombo = null; muteComboTaken = null;
        foreach (var c in Desktop.MuteOthersComboOrder(Settings.MuteOthersHotkey))
        {
            if (RegisterHotKey(messages.Handle, MuteOthersHotkeyId, c.Mods | MOD_NOREPEAT, c.Vk)) { muteCombo = c; break; }
            AppLog.Info("hotkey", $"{c.Name} is taken (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        var wanted = Desktop.MuteOthersCombo(Settings.MuteOthersHotkey);
        registeredMuteHotkeyId = wanted.Id;
        if (muteCombo is not null && muteCombo != wanted) muteComboTaken = wanted.Name;
        UpdateTray();
    }

    private void RegisterStopHotkey()
    {
        if (messages is null) return;
        UnregisterHotKey(messages.Handle, StopHotkeyId);
        stopCombo = null; stopComboTaken = null;
        foreach (var c in Desktop.StopComboOrder(Settings.StopHotkey))
        {
            if (RegisterHotKey(messages.Handle, StopHotkeyId, c.Mods | MOD_NOREPEAT, c.Vk)) { stopCombo = c; break; }
            AppLog.Info("hotkey", $"{c.Name} is taken (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        var wanted = Desktop.StopCombo(Settings.StopHotkey);
        registeredStopHotkeyId = wanted.Id;
        if (stopCombo is not null && stopCombo != wanted) stopComboTaken = wanted.Name;
        overlay?.SetStopHotkey(stopCombo?.Name ?? wanted.Name);
        UpdateTray();
    }

    private void RegisterSnipHotkey()
    {
        if (messages is null) return;
        UnregisterHotKey(messages.Handle, SnipHotkeyId);
        snipCombo = null; snipComboTaken = null;
        foreach (var c in Desktop.SnipComboOrder(Settings.SnipHotkey))
        {
            if (RegisterHotKey(messages.Handle, SnipHotkeyId, c.Mods | MOD_NOREPEAT, c.Vk)) { snipCombo = c; break; }
            AppLog.Info("hotkey", $"{c.Name} is taken (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        var wanted = Desktop.SnipCombo(Settings.SnipHotkey);
        registeredSnipHotkeyId = wanted.Id;
        if (snipCombo is not null && snipCombo != wanted) snipComboTaken = wanted.Name;
        UpdateTray();
    }

    private void RegisterRadialHotkey()
    {
        if (messages is null) return;
        UnregisterHotKey(messages.Handle, RadialHotkeyId);
        radialCombo = null; radialComboTaken = null;
        foreach (var c in Desktop.RadialComboOrder(Settings.RadialHotkey))
        {
            if (RegisterHotKey(messages.Handle, RadialHotkeyId, c.Mods | MOD_NOREPEAT, c.Vk)) { radialCombo = c; break; }
            AppLog.Info("hotkey", $"{c.Name} is taken (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        var wanted = Desktop.RadialCombo(Settings.RadialHotkey);
        registeredRadialHotkeyId = wanted.Id;
        if (radialCombo is not null && radialCombo != wanted) radialComboTaken = wanted.Name;
        UpdateTray();
    }

    private void RegisterSpatialHotkey()
    {
        if (messages is null) return;
        UnregisterHotKey(messages.Handle, SpatialHotkeyId);
        spatialCombo = null; spatialComboTaken = null;
        foreach (var c in Desktop.SpatialComboOrder(Settings.SpatialHotkey))
        {
            if (RegisterHotKey(messages.Handle, SpatialHotkeyId, c.Mods | MOD_NOREPEAT, c.Vk)) { spatialCombo = c; break; }
            AppLog.Info("hotkey", $"{c.Name} is taken (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        var wanted = Desktop.SpatialCombo(Settings.SpatialHotkey);
        registeredSpatialHotkeyId = wanted.Id;
        if (spatialCombo is not null && spatialCombo != wanted) spatialComboTaken = wanted.Name;
        UpdateTray();
    }

    private void UpdateTray() => tray?.SetText(
        Settings.HotkeyName,
        typeCombo?.Name,
        muteCombo?.Name,
        stopCombo?.Name,
        hooks?.Problem,
        Settings.VoiceMode == "toggle",
        ContinuousActive,
        StandbyActive,
        Engine?.Watching == true,
        MutingOthers,
        LiveStreamActive,
        snipCombo?.Name,
        radialCombo?.Name,
        AudioHub?.SubtitlesActive == true,
        AudioHub?.MeetingActive == true,
        Browser?.IsVisibleToUser == true,
        spatialCombo?.Name,
        SpatialWorkspace?.IsOpen == true,
        Settings.MultiSeatEnabled,
        MultiSeat?.ChildSeatConnected == true,
        MultiSeat?.PipVisible == true);

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_CLIPBOARDUPDATE: clipboardMonitor?.OnClipboardUpdate(); handled = true; break;
            case WM_HOTKEY when wParam == TypeHotkey: OpenAsk(); handled = true; break;
            case WM_HOTKEY when wParam == MuteOthersHotkeyId: ToggleMuteOtherApps(); handled = true; break;
            case WM_HOTKEY when wParam == StopHotkeyId: StopResponse(); handled = true; break;
            case WM_HOTKEY when wParam == SnipHotkeyId: OpenSnipLasso(); handled = true; break;
            case WM_HOTKEY when wParam == RadialHotkeyId: OpenRadialWheel(); handled = true; break;
            case WM_HOTKEY when wParam == SpatialHotkeyId: ToggleSpatialWorkspace(compactHud: false); handled = true; break;
            // Locked, switched user or asleep: nobody watches the screen, so everything stops.
            case WM_WTSSESSION_CHANGE when (int)wParam is WTS_SESSION_LOCK or WTS_CONSOLE_DISCONNECT or WTS_REMOTE_DISCONNECT:
            case WM_POWERBROADCAST when (int)wParam == PBT_APMSUSPEND:
                StopContinuousVoice(null, forceOff: true);
                audioFocus?.RestoreAll();
                Engine?.Stop();
                break;
            case WM_WTSSESSION_CHANGE when (int)wParam == WTS_SESSION_UNLOCK:
                if (Settings.WakeOnWord && Settings.VoiceMode == "toggle" && !ContinuousActive && !StandbyActive)
                    StartStandby(quiet: true);
                break;
        }
        return 0;
    }

    /// <summary>Opens the typed box for the app that was in front.</summary>
    public void OpenAsk()
    {
        if (ask is null || Engine is null) return;
        if (ask.IsVisible) { ask.Open(Engine.LastApp); return; }
        var front = GetForegroundWindow();
        var app = front != 0 && Pid(front) != Environment.ProcessId && !Front.IsShell(front) ? front : Engine.LastApp;
        ask.Open(app);
    }

    public void OpenSettings() => Open(false, null);

    public void OpenSettingsTab(int tab) => Open(false, tab);

    private void OpenWelcome() => Open(true, null);

    private void Open(bool welcome, int? tab)
    {
        // The second-start signal can arrive before Start has built the parts.
        if (Engine is null) return;
        if (window is null)
        {
            window = new SettingsWindow(this, welcome, tab ?? 1);
            window.Closed += (_, _) => window = null;
        }
        else if (tab is { } t)
        {
            window.SelectTab(t);
        }
        window.Bring();
    }

    /// <summary>Saves the settings and applies them: the talk key, the typed-box hotkey, the tray text.</summary>
    public void Save()
    {
        Settings.Save();
        SpeechSetup.Language = Settings.Language;
        if (openMic is not null)
        {
            openMic.UseUkrainianFallback = Settings.Language == "uk";
            openMic.AcousticTriggersEnabled = Settings.AcousticTriggersEnabled;
            if (openMic.HardwareAecEnabled != Settings.HardwareAec)
            {
                openMic.HardwareAecEnabled = Settings.HardwareAec;
                RestartOpenMicForNewModels();
            }
        }
        if (Biometrics is not null)
            Biometrics.Enabled = Settings.VoiceLockEnabled;
        if (speech is not null)
            speech.DenoiseEnabled = Settings.MicDenoiseEnabled;
        if (voiceOut is not null)
        {
            voiceOut.Mode = Settings.TtsMode;
            voiceOut.Voice = Settings.TtsVoice;
            voiceOut.UkrainianVoice = Settings.TtsUkrainianVoice;
            voiceOut.LanguageMode = Settings.Language;
            voiceOut.KokoroEnabled = Settings.KokoroEnabled;
            voiceOut.KokoroVoice = Settings.KokoroVoice;
            voiceOut.SupertonicVoice = Settings.SupertonicVoice;
            voiceOut.SupertonicSteps = Settings.SupertonicSteps;
            voiceOut.SpeechSpeed = Settings.SpeechSpeed;
            voiceOut.PocketRefWavPath = Settings.PocketRefWav;
            voiceOut.ElevenLabsVoiceId = Settings.ElevenLabsVoiceId;
            voiceOut.ElevenLabsModel = Settings.ElevenLabsModel;
            if (Settings.TtsMode == "off") voiceOut.Stop();
            else _ = voiceOut.PreWarmAsync();
        }
        if (Settings.VoiceMode == "hold") StopContinuousVoice(null, forceOff: true);
        else if (Settings.WakeOnWord && !ContinuousActive && !StandbyActive && !VisionLiveOwnsAudio) StartStandby(quiet: true);
        else if (!Settings.WakeOnWord && StandbyActive) StopContinuousVoice(null, forceOff: true);
        if (!Settings.WatchModeEnabled && Engine?.Watching == true) Engine.StopWatch(L.T("Watch mode disabled.", "Режим спостереження вимкнено."));
        if (!Settings.AutoMuteMedia) audioFocus?.SetVoiceMute(false);
        else if (ContinuousActive) audioFocus?.SetVoiceMute(true);
        hooks?.SetKey(Settings.Hotkey);
        if (registeredTypeHotkeyId != Settings.TypeHotkey) RegisterTypeHotkey();
        if (registeredMuteHotkeyId != Settings.MuteOthersHotkey) RegisterMuteOthersHotkey();
        if (registeredStopHotkeyId != Settings.StopHotkey) RegisterStopHotkey();
        overlay?.SetStopHotkey(stopCombo?.Name ?? Desktop.StopCombo(Settings.StopHotkey).Name);
        if (registeredSnipHotkeyId != Settings.SnipHotkey) RegisterSnipHotkey();
        if (registeredRadialHotkeyId != Settings.RadialHotkey) RegisterRadialHotkey();
        if (registeredSpatialHotkeyId != Settings.SpatialHotkey) RegisterSpatialHotkey();
        SyncSemanticSearch();
        Timeline?.SetEnabled(Settings.TimelineEnabled);
        SyncRemoteServices();
        UpdateTray();
        window?.Refresh();
    }

    private void SyncSemanticSearch()
    {
        var active = Settings.SemanticSearchEnabled ? Embedder : null;
        if (Timeline is not null) Timeline.Embedder = active;
        if (Engine is not null) Engine.Embedder = active;
        if (Settings.SemanticSearchEnabled && Embedder is { IsReady: false } && OnnxEmbedder.IsModelInstalled())
        {
            _ = Task.Run(() =>
            {
                Embedder.TryInitialize();
                _ = ui.BeginInvoke(() => window?.Refresh());
            });
        }
    }

    /// <summary>Switches the entire application UI between English ("en") and Ukrainian ("uk") instantly.</summary>
    public void SetUiLanguage(string lang)
    {
        var norm = string.Equals(lang, "uk", StringComparison.OrdinalIgnoreCase) ? "uk" : "en";
        if (Settings.UiLanguage == norm && L.Lang == norm) return;
        Settings.UiLanguage = norm;
        L.Lang = norm;
        Settings.Save();
        overlay?.RefreshLocale();
        ask?.RefreshLocale();
        radialWheel?.RefreshLocale();
        snipOverlay?.RefreshLocale();
        subtitleOverlay?.RefreshLocale();
        widgetOverlay?.RefreshLocale();
        Browser?.RefreshLocale();
        tray?.RefreshLocale();
        UpdateTray();
        if (window is not null)
        {
            var left = window.Left;
            var top = window.Top;
            var width = window.Width;
            var height = window.Height;
            var state = window.WindowState;
            var tab = window.ActiveTabIndex;
            var wasVisible = window.IsVisible;
            window.Close();
            window = new SettingsWindow(this, welcome: false, initialTab: tab)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = left,
                Top = top,
                Width = width,
                Height = height,
                WindowState = state,
            };
            window.Closed += (_, _) => window = null;
            if (wasVisible) window.Bring();
        }
    }

    public void RestartOpenMicForNewModels()
    {
        if (openMic is null || !openMic.Active) return;
        var wasActive = activeListening;
        openMic.Stop();
        SyncSharedLoopback();
        _ = Task.Run(async () =>
        {
            var ok = await openMic.StartAsync().ConfigureAwait(false);
            _ = ui.BeginInvoke(() =>
            {
                if (ok) openMic?.SetStandbyMode(!wasActive);
                SyncSharedLoopback();
                UpdateTray();
                window?.Refresh();
            });
        });
    }

    public void SetSubtitleTranslateMode(string mode)
    {
        var m = (mode ?? "off").Trim().ToLowerInvariant();
        if (m is not ("off" or "to_uk" or "to_en")) m = "off";
        Settings.SubtitleTranslate = m;
        Settings.Save();
        ui.BeginInvoke(() =>
        {
            subtitleOverlay?.SetActiveMode(m);
            window?.Refresh();
        });
    }

    public void ToggleMeetingNotes(bool forceStart = false, bool forceStop = false)
    {
        if (AudioHub is null) return;
        if (forceStop || (!forceStart && AudioHub.MeetingActive)) AudioHub.StopMeeting();
        else AudioHub.StartMeeting();
        UpdateTray();
        window?.Refresh();
    }

    public void ToggleSubtitles()
    {
        if (AudioHub is null) return;
        var next = !AudioHub.SubtitlesActive;
        AudioHub.SetSubtitles(next);
        if (next)
        {
            subtitleOverlay?.SetActiveMode(Settings.SubtitleTranslate);
            subtitleOverlay?.Show();
        }
        else subtitleOverlay?.Hide();
        UpdateTray();
        window?.Refresh();
    }

    public void SetSubtitlesEnabled(bool enabled)
    {
        if (AudioHub is null) return;
        if (AudioHub.SubtitlesActive == enabled) return;
        ToggleSubtitles();
    }

    public void UndoLastAction()
    {
        var res = UndoBridge.Revert();
        Engine?.Finish(res.Summary, longer: true);
        window?.Refresh();
    }

    public void ToggleWorkflowRecording(bool forceStart = false, bool forceStop = false)
    {
        var rec = Engine?.Recorder;
        if (rec is null || Engine is null) return;
        if (forceStop || (!forceStart && rec.IsRecording))
        {
            var saved = rec.StopAndSave("");
            Engine.Finish(saved is null
                ? L.T("Workflow recording stopped (no steps captured).", "Запис сценарію зупинено (дій не зафіксовано).")
                : L.T($"Saved workflow '{saved.Name}' ({saved.Actions.Count} steps).", $"Збережено сценарій «{saved.Name}» ({saved.Actions.Count} кроків)."),
                longer: true);
        }
        else if (!rec.IsRecording)
        {
            rec.Start("");
            Engine.Finish(L.T("Recording workflow steps...", "Записую кроки сценарію..."));
        }
        window?.Refresh();
    }

    public void ExportMeetingNotesAsync()
    {
        if (AudioHub is null || Engine is null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var summary = await AudioHub.ExportNotesAsync("md", null, Engine.TodosStore, addTodos: true).ConfigureAwait(false);
                _ = ui.BeginInvoke(() =>
                {
                    Engine.Finish(summary, longer: true);
                    window?.Refresh();
                });
            }
            catch (Exception ex)
            {
                Native.Log("meeting export", ex);
                _ = ui.BeginInvoke(() => Engine.Finish(ex.Message));
            }
        });
    }

    private string? HandleAppFeatureCommand(string command, bool uk)
    {
        switch (command)
        {
            case "snip":
                _ = ui.BeginInvoke(OpenSnipLasso);
                return uk ? "Відкриваю виділення області." : "Opening Snip & Ask.";
            case "radial":
                _ = ui.BeginInvoke(OpenRadialWheel);
                return uk ? "Відкриваю радіальне меню." : "Opening Radial Wheel.";
            case "translate_screen":
                _ = TranslateFrontWindowAsync(null, uk ? "uk" : "en");
                return uk ? "Перекладаю екран." : "Translating screen.";
            case "subtitles_toggle":
            {
                var active = ui.Invoke(() => { ToggleSubtitles(); return AudioHub?.SubtitlesActive == true; });
                return active
                    ? (uk ? "Живі субтитри увімкнено." : "Live subtitles on.")
                    : (uk ? "Живі субтитри вимкнено." : "Live subtitles off.");
            }
            case "subtitles_on":
                _ = ui.BeginInvoke(() => SetSubtitlesEnabled(true));
                return uk ? "Живі субтитри увімкнено." : "Live subtitles on.";
            case "subtitles_off":
                _ = ui.BeginInvoke(() => SetSubtitlesEnabled(false));
                return uk ? "Живі субтитри вимкнено." : "Live subtitles off.";
            case "meeting_start":
                _ = ui.BeginInvoke(() => ToggleMeetingNotes(forceStart: true));
                return uk ? "Запис зустрічі розпочато." : "Meeting notes started.";
            case "meeting_stop":
                _ = ui.BeginInvoke(() => ToggleMeetingNotes(forceStop: true));
                return uk ? "Запис зустрічі зупинено." : "Meeting notes stopped.";
            case "meeting_export":
                _ = ui.BeginInvoke(ExportMeetingNotesAsync);
                return uk ? "Експортую нотатки зустрічі." : "Exporting meeting notes.";
            case "meeting_toggle":
            {
                var active = ui.Invoke(() => { ToggleMeetingNotes(); return AudioHub?.MeetingActive == true; });
                return active
                    ? (uk ? "Запис зустрічі розпочато." : "Meeting notes started.")
                    : (uk ? "Запис зустрічі зупинено." : "Meeting notes stopped.");
            }
            case "undo_jarvis":
                return UndoBridge.Revert().Summary;
            case "browser_show":
                _ = ui.BeginInvoke(() => { Browser?.ShowWindow(); UpdateTray(); window?.Refresh(); });
                return uk ? "Показую автономний браузер." : "Showing autonomous browser.";
            case "browser_hide":
                _ = ui.BeginInvoke(() => { Browser?.HideWindow(); UpdateTray(); window?.Refresh(); });
                return uk ? "Ховаю автономний браузер." : "Hiding autonomous browser.";
            case "workflow_record":
                _ = ui.BeginInvoke(() => ToggleWorkflowRecording(forceStart: true));
                return uk ? "Починаю запис сценарію." : "Started workflow recording.";
            case "workflow_stop":
                _ = ui.BeginInvoke(() => ToggleWorkflowRecording(forceStop: true));
                return uk ? "Зупиняю запис сценарію." : "Stopped workflow recording.";
            default:
                return null;
        }
    }

    private void HandleAskSlashCommand(string raw)
    {
        if (Engine is null) return;
        var trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0) return;

        var spaceIdx = trimmed.IndexOf(' ');
        var cmd = (spaceIdx < 0 ? trimmed : trimmed[..spaceIdx]).ToLowerInvariant();
        var arg = spaceIdx < 0 ? "" : trimmed[(spaceIdx + 1)..].Trim();

        switch (cmd)
        {
            case "/snip":
                OpenSnipLasso();
                break;
            case "/translate":
                _ = TranslateFrontWindowAsync(null, string.IsNullOrWhiteSpace(arg) ? (Settings.Language == "uk" ? "uk" : "en") : arg);
                break;
            case "/undo":
                UndoLastAction();
                break;
            case "/meeting":
                if (arg.Equals("export", StringComparison.OrdinalIgnoreCase)) ExportMeetingNotesAsync();
                else if (arg.Equals("start", StringComparison.OrdinalIgnoreCase)) ToggleMeetingNotes(forceStart: true);
                else if (arg.Equals("stop", StringComparison.OrdinalIgnoreCase)) ToggleMeetingNotes(forceStop: true);
                else ToggleMeetingNotes();
                break;
            case "/subtitles":
                if (arg.Equals("on", StringComparison.OrdinalIgnoreCase)) SetSubtitlesEnabled(true);
                else if (arg.Equals("off", StringComparison.OrdinalIgnoreCase)) SetSubtitlesEnabled(false);
                else ToggleSubtitles();
                break;
            case "/browser":
                if (arg.Equals("show", StringComparison.OrdinalIgnoreCase)) { Browser?.ShowWindow(); UpdateTray(); window?.Refresh(); }
                else if (arg.Equals("hide", StringComparison.OrdinalIgnoreCase)) { Browser?.HideWindow(); UpdateTray(); window?.Refresh(); }
                else ToggleInvisibleBrowser();
                break;
            case "/mute":
                ToggleMuteOtherApps();
                break;
            case "/bg":
                if (!string.IsNullOrWhiteSpace(arg))
                    Engine.Handle($"in background: {arg}");
                break;
            case "/wf":
                if (!string.IsNullOrWhiteSpace(arg))
                    Engine.Handle($"run saved workflow \"{arg}\"");
                else
                    OpenSettingsTab(4);
                break;
            case "/clip":
                if (string.IsNullOrWhiteSpace(arg))
                    Engine.Handle("list my clipboard history");
                else if (int.TryParse(arg.TrimStart('#'), out var clipIdx))
                    Engine.Handle($"paste clipboard item #{clipIdx}");
                else
                    Engine.Handle($"search clipboard history for {arg}");
                break;
            case "/settings":
                OpenSettingsTab(JarvisControlBridge.TabIndex(string.IsNullOrWhiteSpace(arg) ? "core" : arg));
                break;
            default:
                Engine.Handle(trimmed);
                break;
        }
    }

    private void OnUndoBridgeChanged()
    {
        window?.Refresh();
        var latest = UndoBridge.Journal.Snapshot(1).FirstOrDefault();
        if (latest is not null && !latest.Reverted && !string.Equals(latest.Id, lastUndoToastTxId, StringComparison.Ordinal))
        {
            lastUndoToastTxId = latest.Id;
            var txId = latest.Id;
            overlay?.ShowUndoToast(latest.Description, () =>
            {
                var res = UndoBridge.Revert(txId);
                Engine?.Finish(res.Summary, longer: true);
                window?.Refresh();
            });
        }
    }

    private void SyncPendingBackgroundApprovals()
    {
        if (Engine is null || overlay is null || shownBgApprovalIds.Count == 0) return;
        var activeIds = Engine.PendingBackgroundApprovals.Select(p => p.MissionId).ToHashSet();
        var stale = shownBgApprovalIds.Where(id => !activeIds.Contains(id)).ToList();
        foreach (var id in stale)
        {
            shownBgApprovalIds.Remove(id);
            overlay.DismissBackgroundApproval(id);
        }
    }

    private void DismissAllShownBackgroundApprovals()
    {
        if (overlay is null || shownBgApprovalIds.Count == 0) return;
        foreach (var id in shownBgApprovalIds.ToList())
            overlay.DismissBackgroundApproval(id);
        shownBgApprovalIds.Clear();
    }

    private void SyncOverlayMissionProgress()
    {
        if (Engine is null || overlay is null) return;
        if (!ui.CheckAccess())
        {
            ui.BeginInvoke(SyncOverlayMissionProgress);
            return;
        }
        var activeMissions = Engine.Missions.SnapshotActive();
        int bgCount = Engine.BackgroundActiveCount;
        var primary = activeMissions.FirstOrDefault(m => m.Lane == MissionLane.Foreground) ?? activeMissions.FirstOrDefault();
        string? line = null;
        if (primary is not null)
        {
            var done = primary.Checklist.Count(s => s.State == MissionStepState.Done);
            var prog = primary.Checklist.Count > 0 ? $"[{done}/{primary.Checklist.Count}] " : "";
            line = $"{prog}{primary.Title} — {primary.StatusLine}";
        }
        overlay.UpdateMissionStatus(line, bgCount);
    }

    private void CopyActiveWindowOcrAsync()
    {
        if (Engine is null) return;
        var front = Front.Current() ?? (Engine.LastApp != 0 ? Front.Of(Engine.LastApp) : null);
        if (front is null || front.Hwnd == 0)
        {
            Engine.Finish(L.T("No active window to extract OCR text from.", "Немає активного вікна для розпізнавання тексту."));
            return;
        }
        if (ScreenLook.Secret(front.Exe) || TimelinePrivacy.IsSensitiveWindow(front.Exe, front.Title))
        {
            Engine.Finish(L.T("Skipped OCR on a private/password window.", "OCR пропущено для приватного вікна."));
            return;
        }
        var rect = Native.Rect(front.Hwnd);
        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;
        if (w < 16 || h < 16)
        {
            Engine.Finish(L.T("Active window bounds unavailable for OCR.", "Межі активного вікна недоступні для OCR."));
            return;
        }
        var phys = new RectD(rect.Left, rect.Top, w, h);
        _ = Task.Run(() =>
        {
            try
            {
                using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                    g.CopyFromScreen(rect.Left, rect.Top, 0, 0, new System.Drawing.Size(w, h), System.Drawing.CopyPixelOperation.SourceCopy);
                var text = string.Join("\n", OcrFallback.RecognizeBitmap(bmp, phys).Select(it => it.Text));
                _ = ui.BeginInvoke(() =>
                {
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        Engine.Finish(L.T("No readable text detected in the active window.", "У активному вікні текст не знайдено."));
                        return;
                    }
                    try
                    {
                        Clipboard.SetText(text);
                        Engine.Finish(L.T($"Copied {text.Length} OCR chars to clipboard.", $"Скопійовано OCR-символів: {text.Length}."));
                    }
                    catch (Exception ex)
                    {
                        Native.Log("copy_ocr clipboard", ex);
                        Engine.Finish(L.T("Clipboard busy — try again.", "Буфер обміну зайнятий — спробуйте ще раз."));
                    }
                });
            }
            catch (Exception ex)
            {
                Native.Log("copy_ocr", ex);
                _ = ui.BeginInvoke(() => Engine.Finish(ex.Message));
            }
        });
    }

    public void OpenSnipLasso()
    {
        if (snipOverlay is null || Engine is null) return;
        var fg = GetForegroundWindow();
        var target = fg != 0 && Pid(fg) != Environment.ProcessId ? fg : Engine.LastApp;
        snipOverlay.OpenLasso(
            target,
            (prompt, glimpse) => Engine.HandleWithGlimpse(prompt, glimpse),
            (region, lang) => _ = TranslateFrontWindowAsync(region, lang));
    }

    public void OpenRadialWheel()
    {
        if (radialWheel is null || Engine is null) return;
        var front = Front.Current() ?? (Engine.LastApp != 0 ? Front.Of(Engine.LastApp) : null);
        var state = new RadialLiveState(
            SubtitlesActive: AudioHub?.SubtitlesActive == true,
            MeetingActive: AudioHub?.MeetingActive == true,
            MicLive: ContinuousActive || LiveStreamActive,
            MuteOthersActive: MutingOthers,
            BrowserVisible: Browser?.IsVisibleToUser == true,
            WorkflowRecording: Engine.Recorder?.IsRecording == true,
            ActiveWindowTitle: front?.Title);

        radialWheel.ShowAtCursor(cmd =>
        {
            switch (cmd)
            {
                case "snip": OpenSnipLasso(); break;
                case "translate": _ = TranslateFrontWindowAsync(null, Settings.Language == "uk" ? "uk" : "en"); break;
                case "directive": OpenAsk(); break;
                case "undo": UndoLastAction(); break;
                case "meeting": ToggleMeetingNotes(); break;
                case "subtitles": ToggleSubtitles(); break;
                case "clipboard": Engine.Handle("list my clipboard history"); break;
                case "timeline": OpenSettingsTab(4); break;
                case "browser": ToggleInvisibleBrowser(); break;
                case "workflow": ToggleWorkflowRecording(); break;
                case "mute_others": ToggleMuteOtherApps(); break;
                case "copy_ocr": CopyActiveWindowOcrAsync(); break;
            }
        }, front?.Exe, state);
    }

    private async Task<string> HandleTranslateToolAsync(string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        if (act == "clear")
        {
            _ = ui.BeginInvoke(() => annotations?.ClearAll());
            return "Cleared translated screen overlays.";
        }
        if (act == "window")
        {
            var map = JarvisControlBridge.ParseArgs(args);
            var target = map.TryGetValue("target", out var t) ? t : (Settings.Language == "uk" ? "uk" : "en");
            return await TranslateFrontWindowAsync(null, target, ct).ConfigureAwait(false);
        }
        throw new Miss($"Unknown translate action '{act}'. Use window or clear.");
    }

    public async Task<string> TranslateFrontWindowAsync(RectD? region, string targetLang, CancellationToken ct = default)
    {
        if (Engine is null || annotations is null) return "Translator unavailable.";
        var front = Front.Current() ?? (Engine.LastApp != 0 ? Front.Of(Engine.LastApp) : null);
        if (front is null) return "No app window to translate.";
        try
        {
            var res = await ScreenTranslator.TranslateAsync(
                front,
                region,
                targetLang,
                (prompt, token) => Engine.QuickTextPromptAsync(prompt, token),
                (box, translated) => annotations.AddTranslationPill(box, translated),
                () => _ = ui.BeginInvoke(() => annotations.ClearAll()),
                ct).ConfigureAwait(false);
            _ = ui.BeginInvoke(() => Engine.Finish(res));
            return res;
        }
        catch (Exception e)
        {
            Native.Log("translate", e);
            return e.Message;
        }
    }

    private void OnCaptionProduced(string speaker, string text)
    {
        if (AudioHub?.SubtitlesActive != true || subtitleOverlay is null) return;
        var mySeq = Interlocked.Increment(ref captionSeq);
        subtitleOverlay.ShowCaption(speaker, text);
        var mode = Settings.SubtitleTranslate;
        if (mode is "to_uk" or "to_en" && Engine is not null && ScreenTranslation.NeedsTranslation(text, mode))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await captionTranslateGate.WaitAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException) { return; }
                try
                {
                    // Latest-wins coalescing: skip stale captions so translations never render out of order.
                    if (Volatile.Read(ref captionSeq) != mySeq || AudioHub?.SubtitlesActive != true)
                        return;
                    var targetName = mode == "to_uk" ? "uk" : "en";
                    var prompt = ScreenTranslation.BuildTranslationPrompt(new[] { new OcrTextBlock(1, text, RectD.Zero) }, targetName);
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    var reply = await Engine.QuickTextPromptAsync(prompt, cts.Token).ConfigureAwait(false);
                    if (Volatile.Read(ref captionSeq) != mySeq || AudioHub?.SubtitlesActive != true)
                        return;
                    var parsed = ScreenTranslation.ParseTranslationLines(reply, new[] { new OcrTextBlock(1, text, RectD.Zero) });
                    if (parsed.Count > 0)
                        subtitleOverlay.ShowCaption(speaker, text, parsed[0].Translated);
                }
                catch { }
                finally
                {
                    try { captionTranslateGate.Release(); } catch (ObjectDisposedException) { }
                }
            });
        }
    }

    private void HandleRemoteFileDropped(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var fileName = Path.GetFileName(path);
        var msg = L.T($"Phone dropped: {fileName}", $"З телефону отримано: {fileName}");
        Engine?.Finish(msg, longer: true);
        Chime.Play(subtle: true);
        window?.Refresh();
    }

    private string? HandleRemoteQuickAction(string action)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var lang = Settings.UiLanguage == "uk" ? "uk" : "en";
        return act switch
        {
            "vol_down" => SystemControls.Run("volume down", lang, Engine?.LastApp ?? 0),
            "vol_up" => SystemControls.Run("volume up", lang, Engine?.LastApp ?? 0),
            "vol_mute" => SystemControls.Run("mute", lang, Engine?.LastApp ?? 0),
            "media_toggle" => SystemControls.Run("media play", lang, Engine?.LastApp ?? 0),
            "undo_last" => UndoBridge.Revert().Summary,
            "subtitles_toggle" => ui.Invoke(() => { ToggleSubtitles(); return AudioHub?.SubtitlesActive == true ? L.T("Subtitles on", "Субтитри увімкнено") : L.T("Subtitles off", "Субтитри вимкнено"); }),
            "meeting_toggle" => ui.Invoke(() => { ToggleMeetingNotes(); return AudioHub?.MeetingActive == true ? L.T("Meeting started", "Запис зустрічі розпочато") : L.T("Meeting stopped", "Запис зустрічі зупинено"); }),
            _ => null,
        };
    }

    public void SyncRemoteServices()
    {
        if (RemoteWeb is not null)
        {
            if (Settings.RemoteWebEnabled && (!RemoteWeb.Running || RemoteWeb.Port != Settings.RemoteWebPort))
                RemoteWeb.Start(Settings.RemoteWebPort);
            else if (!Settings.RemoteWebEnabled && RemoteWeb.Running)
                RemoteWeb.Stop();
        }
        if (TelegramBridge is not null)
        {
            if (Settings.TelegramRemoteEnabled && Secrets.Has(TelegramRemoteBridge.TokenSecretKey) && !TelegramBridge.Running)
                TelegramBridge.Start();
            else if ((!Settings.TelegramRemoteEnabled || !Secrets.Has(TelegramRemoteBridge.TokenSecretKey)) && TelegramBridge.Running)
                TelegramBridge.Stop();
        }
        SyncTailscaleServe();
        window?.Refresh();
    }

    private void SyncTailscaleServe()
    {
        var wantHttps = Settings.RemoteWebEnabled && Settings.TailscaleHttpsEnabled;
        if (wantHttps)
        {
            var port = Settings.RemoteWebPort;
            if ((!tailscaleServeActive || tailscaleServePort != port) && StarkIntercom.IsTailscaleInstalled())
            {
                tailscaleServeActive = true;
                tailscaleServePort = port;
                _ = Task.Run(async () =>
                {
                    try { await StarkIntercom.EnableTailscaleServeAsync(port).ConfigureAwait(false); }
                    catch (Exception ex) { Log("tailscale serve sync", ex); }
                });
            }
        }
        else if (tailscaleServeActive)
        {
            tailscaleServeActive = false;
            tailscaleServePort = 0;
            if (StarkIntercom.IsTailscaleInstalled())
            {
                _ = Task.Run(async () =>
                {
                    try { await StarkIntercom.DisableTailscaleServeAsync().ConfigureAwait(false); }
                    catch (Exception ex) { Log("tailscale serve disable", ex); }
                });
            }
        }
    }

    private byte[]? CaptureRemoteScreenshotJpeg()
    {
        try
        {
            var front = Front.Current() ?? (Engine.LastApp != 0 ? Front.Of(Engine.LastApp) : null);
            if (front is null || front.Hwnd == 0) return null;
            if (ScreenLook.Secret(front.Exe) || TimelinePrivacy.IsSensitiveWindow(front.Exe, front.Title)) return null;
            var glimpse = ScreenLook.Take(front, whole: false, grid: false, marks: null, highRes: false);
            return Convert.FromBase64String(glimpse.Base64);
        }
        catch { return null; }
    }

    public void ToggleInvisibleBrowser()
    {
        if (Browser is null) return;
        if (Browser.IsVisibleToUser) Browser.HideWindow();
        else Browser.ShowWindow();
        UpdateTray();
        window?.Refresh();
    }

    public int ClipboardHistoryCount => clipboardMonitor?.Count ?? 0;

    public void ClearClipboardHistory()
    {
        clipboardMonitor?.Clear();
        Engine?.Finish(L.T("Clipboard history cleared.", "Історію буфера очищено."));
        window?.Refresh();
    }

    public void AddKnowledgeFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        var full = Path.GetFullPath(path);
        if (!Settings.KnowledgeFolders.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase)))
        {
            Settings.KnowledgeFolders.Add(full);
            Settings.Save();
        }
        ReindexKnowledge();
    }

    public void ReindexKnowledge()
    {
        if (Engine is null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Engine.Knowledge.IndexFoldersAsync(Settings.KnowledgeFolders, CancellationToken.None);
                _ = ui.BeginInvoke(() => window?.Refresh());
            }
            catch (Exception e) { Log("knowledge index", e); }
        });
        window?.Refresh();
    }

    public void ClearKnowledgeIndex()
    {
        Engine?.Knowledge.Clear();
        Engine?.Finish(L.T("Knowledge index cleared.", "Індекс знань очищено."));
        window?.Refresh();
    }

    public void OpenPlaybooks()
    {
        try
        {
            var dir = Engine?.PlaybookFolder ?? Path.Combine(Settings.Folder, "playbooks");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false });
        }
        catch (Exception e) { Log("playbooks folder", e); }
    }

    public void ClearPlaybooks()
    {
        Engine?.ClearPlaybooks();
        Engine?.Finish(L.T("App playbooks cleared.", "Плейбуки програм очищено."));
        window?.Refresh();
    }

    public void ToggleMuteOtherApps()
    {
        var muted = audioFocus?.ToggleMute() == true;
        Engine?.Finish(muted
            ? L.T("Other apps muted (JARVIS audible).", "Інші програми приглушено (JARVIS чутно).")
            : L.T("Other apps unmuted.", "Звук інших програм повернуто."));
        UpdateTray();
        window?.Refresh();
    }

    /// <summary>Immediately silences JARVIS's spoken reply and halts any running task or pending confirmation.</summary>
    public void StopResponse()
    {
        Input.OwnerTouched();
        annotations?.ClearAll();
        if (LiveStreamActive || LiveStreamConnecting)
        {
            StopLiveStream(L.T("Vision Live stopped.", "Vision Live зупинено."));
            return;
        }
        var wasSpeaking = voiceOut?.IsSpeaking == true || Engine?.Speaking == true;
        voiceOut?.Stop();
        if (Engine is null) return;
        if (Engine.Running || Engine.Question is not null)
        {
            Engine.Halt();
        }
        else if (wasSpeaking)
        {
            Engine.SetSpeaking(false);
            Engine.Finish(L.T("Stopped speaking.", "Мовлення зупинено."));
        }
        else if (Engine.Watching)
        {
            Engine.StopWatch(L.T("Watch mode stopped.", "Спостереження зупинено."));
        }
        UpdateTray();
        window?.Refresh();
    }

    public void RestoreAudio()
    {
        try { audioFocus?.RestoreAll(); } catch (Exception) { }
    }

    public void SetHudWidgetVisible(bool visible)
    {
        Settings.ShowHudWidget = visible;
        Settings.Save();
        if (widgetOverlay is not null)
        {
            if (visible) { widgetOverlay.RefreshData(); widgetOverlay.Show(); }
            else widgetOverlay.Hide();
        }
        window?.Refresh();
    }

    public void ToggleHudWidget() => SetHudWidgetVisible(!Settings.ShowHudWidget);

    public void InstallConnector(ConnectorInfo c)
    {
        if (string.IsNullOrWhiteSpace(c.InstallCommand)) return;
        ConnectorBridge.LaunchInstall(c.InstallCommand, () => ui.BeginInvoke(() => Engine?.RefreshConnectors()));
    }

    public void AuthenticateConnector(ConnectorInfo c)
    {
        if (string.IsNullOrWhiteSpace(c.Id)) return;
        ConnectorBridge.LaunchPluginAuth(c.Id, () => ui.BeginInvoke(() => Engine?.RefreshConnectors()));
    }

    private async Task<string> HandleJarvisAppToolAsync(string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);
        return await ui.InvokeAsync(() =>
        {
            switch (act)
            {
                case "status":
                    return JarvisControlBridge.BuildStatus(Settings, ContinuousActive, LiveStreamActive, MutingOthers, Engine.ConnectedConnectorCount);

                case "logs":
                {
                    var lineCount = map.TryGetValue("lines", out var lv) && int.TryParse(lv, out var parsed) ? parsed : 80;
                    var filter = map.TryGetValue("filter", out var fv) ? fv : null;
                    return JarvisControlBridge.BuildLogsReport(lineCount, filter);
                }

                case "diagnose":
                    return JarvisControlBridge.BuildDiagnosticsReport(
                        Settings,
                        ContinuousActive,
                        LiveStreamActive,
                        Engine.ConnectedConnectorCount,
                        Engine.Status,
                        ActiveCallApp,
                        HooksProblem,
                        Engine.Latency.FormatDiagnosticsSummary());

                case "source":
                {
                    var file = map.TryGetValue("file", out var fp) ? fp : null;
                    var query = map.TryGetValue("query", out var qv) ? qv : null;
                    var startLine = 1;
                    var maxLines = 120;
                    if (map.TryGetValue("lines", out var rangeStr) && !string.IsNullOrWhiteSpace(rangeStr))
                    {
                        var dash = rangeStr.IndexOf('-');
                        if (dash > 0
                            && int.TryParse(rangeStr[..dash].Trim(), out var s0)
                            && int.TryParse(rangeStr[(dash + 1)..].Trim(), out var e0))
                        {
                            startLine = Math.Max(1, s0);
                            maxLines = Math.Clamp(e0 - startLine + 1, 1, 120);
                        }
                        else if (int.TryParse(rangeStr.Trim(), out var single))
                        {
                            startLine = Math.Max(1, single);
                        }
                    }
                    return JarvisControlBridge.ReadSourceSafe(file, query, startLine, maxLines);
                }

                case "open_settings":
                {
                    var tabName = map.TryGetValue("tab", out var tn) ? tn : "core";
                    var idx = JarvisControlBridge.TabIndex(tabName);
                    OpenSettingsTab(idx);
                    return $"Opened JARVIS Settings on tab {idx} ({tabName}).";
                }

                case "set":
                {
                    if (map.Count == 0)
                        return "No settings specified. Pass key=value pairs (e.g. transparency=70 hud_theme=gold tts_mode=cloud).";
                    var res = JarvisControlBridge.ApplySettings(Settings, map);
                    if (res.BootChanged) SetBootWithPc(Settings.BootWithPc);
                    if (res.AppearanceChanged) ApplyAppearance();
                    if (res.WidgetChanged) SetHudWidgetVisible(Settings.ShowHudWidget);
                    if (res.LiveNotifChanged) Engine.SetLiveNotificationsEnabled(Settings.LiveNotifEnabled);
                    if (res.UiLangChanged)
                    {
                        var lang = Settings.UiLanguage;
                        Settings.UiLanguage = lang == "uk" ? "en" : "uk"; // ensure SetUiLanguage detects transition
                        SetUiLanguage(lang);
                    }
                    if (res.GeneralSaveNeeded)
                    {
                        Save();
                    }
                    if (!Settings.MultiSeatEnabled)
                        MultiSeat?.StopChildSeat();
                    Timeline?.SetEnabled(Settings.TimelineEnabled);
                    SyncRemoteServices();
                    if (res.ModelChanged) ReloadModel();
                    window?.Refresh();

                    var parts = new List<string>();
                    if (res.Changed.Count > 0) parts.Add("Updated: " + string.Join(", ", res.Changed));
                    if (res.Unknown.Count > 0) parts.Add("Unknown/invalid: " + string.Join(", ", res.Unknown));
                    return parts.Count > 0 ? string.Join(" | ", parts) : "No settings changed.";
                }

                case "action":
                {
                    var name = (map.TryGetValue("name", out var n) ? n : "").Trim().ToLowerInvariant();
                    switch (name)
                    {
                        case "toggle_mic": ToggleContinuousVoice(); return $"Mic toggled (active={ContinuousActive}).";
                        case "start_mic": if (!ContinuousActive) ToggleContinuousVoice(); return $"Mic started (active={ContinuousActive}).";
                        case "stop_mic": if (ContinuousActive) StopContinuousVoice("Stopped listening", forceOff: true); return "Mic stopped.";
                        case "toggle_live": ToggleLiveStream(); return "Toggled Gemini Live stream.";
                        case "start_live": if (!LiveStreamActive && !LiveStreamConnecting) ToggleLiveStream(); return "Starting Gemini Live stream.";
                        case "stop_live": if (LiveStreamActive || LiveStreamConnecting) StopLiveStream(); return "Stopped Gemini Live stream.";
                        case "toggle_mute_others": ToggleMuteOtherApps(); return $"Mute other apps toggled (muted={MutingOthers}).";
                        case "test_voice": TestVoice(); return "Playing test voice.";
                        case "preview_hud": PreviewSpeechHud(); return "Showing HUD preview.";
                        case "check_update": _ = Updater?.CheckNowAsync(); return "Checking for JARVIS updates.";
                        case "refresh_connectors": Engine.RefreshConnectors(); return "Refreshing connectors.";
                        case "clear_highlights": ClearHighlights(); return "Cleared screen highlights.";
                        case "return_focus": Engine.RestoreLastFocusOrigin(); return "Returned focus to previous window.";
                        case "browser_show": Browser?.ShowWindow(); return "Popped out invisible browser.";
                        case "browser_hide": Browser?.HideWindow(); return "Hidden autonomous browser.";
                        case "undo_last": return UndoBridge.Revert().Summary;
                        case "snip": OpenSnipLasso(); return "Opened Snip & Ask lasso.";
                        case "radial": OpenRadialWheel(); return "Opened Radial Command Wheel.";
                        case "toggle_spatial": ToggleSpatialWorkspace(compactHud: false); return $"Toggled Spatial Lab (open={SpatialWorkspace?.IsOpen == true}).";
                        case "open_spatial": SpatialWorkspace?.ShowWorkspace(compactHud: false); return "Opened Spatial Lab.";
                        case "close_spatial": SpatialWorkspace?.HideWorkspace(); return "Closed Spatial Lab.";
                        case "spatial_compact": ToggleSpatialWorkspace(compactHud: true); return "Toggled Compact OS Gesture HUD.";
                        case "toggle_seat": SetMultiSeatEnabled(!Settings.MultiSeatEnabled); return $"Multi-Seat={(Settings.MultiSeatEnabled ? "on" : "off")}.";
                        case "start_seat": _ = StartChildSeatFromControlAsync(); return "Starting Seat 1.";
                        case "stop_seat": MultiSeat?.StopChildSeat(); return "Stopped Seat 1.";
                        case "toggle_seat_pip": ToggleSeatPip(); return $"Seat 1 PiP toggled (visible={MultiSeat?.PipVisible == true}).";
                        case "meeting_start": ToggleMeetingNotes(forceStart: true); return "Meeting notes started.";
                        case "meeting_stop": ToggleMeetingNotes(forceStop: true); return "Meeting notes stopped.";
                        case "subtitles_toggle": ToggleSubtitles(); return $"Live subtitles={(AudioHub?.SubtitlesActive == true ? "on" : "off")}.";
                        case "translate_window":
                            var lang = map.TryGetValue("target", out var tl) ? tl : "uk";
                            _ = TranslateFrontWindowAsync(null, lang);
                            return $"Translating front window to {lang}.";
                        case "open_logs": OpenLogs(); return "Opened logs folder.";
                        case "auth_connector":
                        {
                            var cid = map.TryGetValue("connector", out var cn) ? cn.Trim() : "";
                            if (string.IsNullOrWhiteSpace(cid)) return "Missing connector=... parameter (e.g. connector=gcalendar).";
                            ConnectorBridge.LaunchPluginAuth(cid, () => ui.BeginInvoke(() => Engine?.RefreshConnectors()));
                            return $"Launched agy CLI OAuth sign-in window for '{cid}'.";
                        }
                        default:
                            return $"Unknown JARVIS action '{name}'. Use toggle_mic, start_mic, stop_mic, toggle_live, stop_live, toggle_mute_others, test_voice, preview_hud, check_update, refresh_connectors, auth_connector, clear_highlights, or open_logs.";
                    }
                }

                case "spatial_spawn":
                {
                    var topic = map.TryGetValue("topic", out var tp) ? tp.Trim() : args.Trim();
                    if (string.IsNullOrWhiteSpace(topic))
                        return "Missing topic=... parameter for spatial_spawn.";
                    if (SpatialWorkspace is null)
                        return "Spatial Lab is unavailable.";
                    _ = SpatialWorkspace.SpawnTopicAsync(topic);
                    return $"Opening Spatial Lab and expanding topic '{topic}'.";
                }

                default:
                    return $"Unknown jarvis action '{act}'. Use status, logs, diagnose, source, set, open_settings, spatial_spawn, or action.";
            }
        });
    }

    public void ApplyAppearance()
    {
        window?.ApplyAppearance(Settings.UiTransparency, Settings.UiAnimations, Settings.HudTheme);
        overlay?.ApplyAppearance(Settings.UiTransparency, Settings.UiAnimations, Settings.HudTheme);
        ask?.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
        widgetOverlay?.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
        subtitleOverlay?.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
        radialWheel?.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
        snipOverlay?.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
        SpatialWorkspace?.RefreshThemeAndSettings();
        if (annotations is not null) annotations.AnimationsEnabled = Settings.UiAnimations;
    }

    public void PreviewSpeechHud()
    {
        var line = L.IsUk
            ? "Усі системи функціонують у штатному режимі. Голографічний інтерфейс активовано."
            : "All systems operational. Holographic vocal telemetry online.";
        Engine?.Finish(line, longer: true);
        if (Settings.TtsMode != "off")
            voiceOut?.Speak(line);
        else
            overlay?.ShowPreview(line, Settings.HudTheme, Settings.UiAnimations);
    }

    public void SetBootWithPc(bool enabled)
    {
        var ok = StartupManager.SetEnabled(enabled);
        Settings.BootWithPc = ok ? enabled : StartupManager.IsEnabled();
        Settings.Save();
        window?.Refresh();
    }

    public async Task<(bool Ok, string Message)> RecordPocketCloneSampleAsync(Action<string> onProgress)
    {
        try
        {
            using var rec = new Mic { DeviceId = Settings.MicDevice };
            if (!rec.Begin())
                return (false, L.T("Could not open microphone. Check Windows microphone privacy.", "Не вдалося відкрити мікрофон."));

            for (int sec = 6; sec >= 1; sec--)
            {
                onProgress(L.T($"Recording voice clone sample... {sec}s left", $"Запис зразка голосу... залишилось {sec}с"));
                await Task.Delay(1000).ConfigureAwait(false);
            }

            var gotOpt = await rec.End().ConfigureAwait(false);
            if (gotOpt is not { } got || got.Audio.Length < AudioMath.SpeechRate * 2)
                return (false, L.T("Recording too short — speak clearly for ~6 seconds.", "Запис занадто короткий — говоріть ~6 секунд."));

            var dir = Path.Combine(SpeechSetup.ModelsFolder, "voice-clones");
            Directory.CreateDirectory(dir);
            var outPath = Path.Combine(dir, "custom-clone.wav");
            var wav = PiperTts.EncodePcm16Wav(got.Audio, AudioMath.SpeechRate);
            await File.WriteAllBytesAsync(outPath, wav).ConfigureAwait(false);
            ui.Invoke(() =>
            {
                Settings.PocketRefWav = outPath;
                Save();
            });
            return (true, L.T($"Saved 6s voice clone sample ({wav.Length / 1024} KB)!", $"Збережено 6с зразок голосу ({wav.Length / 1024} КБ)!"));
        }
        catch (Exception ex)
        {
            Native.Log("pocket record clone", ex);
            return (false, ex.Message);
        }
    }

    public void ToggleSpatialWorkspace(bool compactHud = false) =>
        SpatialWorkspace?.Toggle(compactHud);

    public void SetMultiSeatEnabled(bool enabled)
    {
        Settings.MultiSeatEnabled = enabled;
        if (!enabled) MultiSeat?.StopChildSeat();
        Save();
    }

    public void ToggleSeatPip()
    {
        if (MultiSeat is null) return;
        if (MultiSeat.ChildSeatConnected)
        {
            MultiSeat.TogglePip();
            Save();
        }
        else if (Settings.MultiSeatEnabled && MultiSeat.ChildSessionsSupported && MultiSeat.ChildSessionsEnabled)
        {
            _ = StartChildSeatFromControlAsync();
        }
    }

    private async Task StartChildSeatFromControlAsync()
    {
        if (MultiSeat is null) return;
        try
        {
            var msg = await MultiSeat.StartChildSeatAsync(Settings.MultiSeatShowPip);
            _ = ui.BeginInvoke(() => { Engine?.Finish(msg); UpdateTray(); window?.Refresh(); });
        }
        catch (Exception ex)
        {
            _ = ui.BeginInvoke(() => { Engine?.Finish(ex.Message, longer: true); UpdateTray(); window?.Refresh(); });
        }
    }

    private void HandleAcousticTrigger(AcousticTriggerKind kind)
    {
        if (ActiveCallApp is not null) return;
        var action = kind switch
        {
            AcousticTriggerKind.DoubleClap => Settings.AcousticDoubleClapAction,
            AcousticTriggerKind.FingerSnap => Settings.AcousticFingerSnapAction,
            _ => AcousticActions.Off,
        };
        if (action != AcousticActions.Off)
        {
            AppLog.Info("acoustic", $"executing {kind} -> {action}");
            ExecuteSpatialOrAcousticAction(action);
        }
    }

    private void HandleSpatialAttentionChanged(bool looking)
    {
        if (!Settings.SpatialEyeAutoPauseMedia) return;
        if (!looking && MediaDetected)
            Input.MediaKey(0xB3); // VK_MEDIA_PLAY_PAUSE
        else if (looking && !MediaDetected)
            Input.MediaKey(0xB3);
    }

    public void ExecuteSpatialOrAcousticAction(string action)
    {
        var norm = AcousticActions.Normalize(action, AcousticActions.Off);
        if (norm == AcousticActions.Off) return;

        if (norm.StartsWith("keys:", StringComparison.Ordinal))
        {
            if (AcousticActions.TryParseKeyCombo(norm, out var keys))
                _ = Task.Run(() => { try { Input.Keys(keys); } catch (Exception e) { Log("spatial keys", e); } });
            return;
        }

        if (norm.StartsWith("say:", StringComparison.Ordinal))
        {
            var directive = norm[4..].Trim();
            if (directive.Length > 0) Engine?.Handle(directive);
            return;
        }

        switch (norm)
        {
            case AcousticActions.ToggleMic: ToggleContinuousVoice(); break;
            case AcousticActions.ToggleSpatial: ToggleSpatialWorkspace(compactHud: false); break;
            case AcousticActions.ToggleMuteOthers: ToggleMuteOtherApps(); break;
            case AcousticActions.MediaPlayPause: Input.MediaKey(0xB3); break;
            case AcousticActions.MediaNext: Input.MediaKey(0xB0); break;
            case AcousticActions.MediaPrev: Input.MediaKey(0xB1); break;
            case AcousticActions.VolUp: SystemControls.AdjustVolumeStep(+6); break;
            case AcousticActions.VolDown: SystemControls.AdjustVolumeStep(-6); break;
            case AcousticActions.VolMute: SystemControls.ToggleMuteSystem(); break;
            case AcousticActions.Snip: OpenSnipLasso(); break;
            case AcousticActions.Radial: OpenRadialWheel(); break;
            case AcousticActions.AltTab: Input.Keys(new[] { "alt", "tab" }); break;
            case AcousticActions.ToggleLive: ToggleLiveStream(); break;
            case AcousticActions.CloseTab: Input.Keys(new[] { "ctrl", "w" }); break;
            case AcousticActions.DesktopLeft: Input.Keys(new[] { "win", "ctrl", "left" }); break;
            case AcousticActions.DesktopRight: Input.Keys(new[] { "win", "ctrl", "right" }); break;
        }
    }

    public void TestHighlight()
    {
        var cx = SystemParameters.PrimaryScreenWidth * 0.5;
        var cy = SystemParameters.PrimaryScreenHeight * 0.5;
        annotations?.AddBox(new RectD(cx - 180, cy - 70, 360, 140), "J.A.R.V.I.S. // HUD TARGET", "cyan", 6500);
        annotations?.AddSketch(new[] { new PointD(cx - 210, cy + 98), new PointD(cx - 60, cy + 108), new PointD(cx + 120, cy + 96), new PointD(cx + 210, cy + 102) }, "yellow", 22, true, 6500);
        annotations?.AddSketch(new[] { new PointD(cx - 290, cy - 130), new PointD(cx - 235, cy - 145), new PointD(cx - 185, cy - 75) }, "orange", 4.0, false, 6500);
        annotations?.AddText(new PointD(cx - 160, cy - 122), "orange", "Freehand sketch & highlighter active!", 6500);
    }

    public void StartWatch() => Engine?.StartWatchLastApp();
    public void StopWatch() => Engine?.StopWatch("Watch mode stopped.");

    public void ClearHighlights() => annotations?.ClearAll();

    public void TestVoice()
    {
        if (voiceOut is null) return;
        if (Settings.TtsMode == "off")
        {
            Engine?.Finish("Voice response is Off. Choose Cloud Neural or Windows Built-in.");
            return;
        }
        voiceOut.Mode = Settings.TtsMode;
        voiceOut.Voice = Settings.TtsVoice;
        voiceOut.UkrainianVoice = Settings.TtsUkrainianVoice;
        voiceOut.LanguageMode = Settings.Language;
        voiceOut.KokoroEnabled = Settings.KokoroEnabled;
        voiceOut.KokoroVoice = Settings.KokoroVoice;
        voiceOut.ElevenLabsVoiceId = Settings.ElevenLabsVoiceId;
        voiceOut.ElevenLabsModel = Settings.ElevenLabsModel;
        var sample = Settings.Language == "uk"
            ? "Усі системи в нормі. Джарвіс готовий до роботи."
            : "All systems online. Jarvis ready at your service.";
        voiceOut.Speak(sample);
    }

    /// <summary>Saves the selected Gemini models and swaps the Antigravity brains cleanly.</summary>
    public void ReloadModel()
    {
        Settings.Save();
        warnedBrain = false;
        _ = Engine.ReloadBrainsAsync();
        window?.Refresh();
    }

    public void OpenMemory()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            var memPath = Engine?.MemoryPath ?? Path.Combine(Settings.Folder, "memory.json");
            if (File.Exists(memPath))
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + memPath }, UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Settings.Folder }, UseShellExecute = false });
        }
        catch (Exception e) { Log("memory folder", e); }
    }

    public void ClearMemory()
    {
        Engine?.ClearMemory();
        Engine?.Finish("Memory cleared.");
        window?.Refresh();
    }

    public void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppLog.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { AppLog.Folder }, UseShellExecute = false });
        }
        catch (Exception e) { Log("open logs", e); }
    }

    public void LaunchProviderLogin()
    {
        try
        {
            switch (Settings.Model.Kind)
            {
                case ModelKind.Claude:
                {
                    var claude = ClaudeSession.Executable();
                    if (claude is null) { Apps.Shell("https://docs.anthropic.com/en/docs/claude-code/overview"); return; }
                    var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{claude}\" & pause\"") { UseShellExecute = true });
                    if (proc is not null) _ = Task.Run(async () => { try { await proc.WaitForExitAsync(); } catch { } _ = ui.BeginInvoke(() => _ = Engine?.CheckBrain()); });
                    break;
                }
                case ModelKind.ChatGpt:
                {
                    var codex = CodexSession.Executable();
                    if (codex is null) { Apps.Shell("https://github.com/openai/codex"); return; }
                    var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{codex}\" login & echo. & echo Sign-in finished. You can close this window. & pause\"") { UseShellExecute = true });
                    if (proc is not null) _ = Task.Run(async () => { try { await proc.WaitForExitAsync(); } catch { } _ = ui.BeginInvoke(() => _ = Engine?.CheckBrain()); });
                    break;
                }
                default:
                    LaunchAgyLogin();
                    break;
            }
        }
        catch (Exception e) { Log("provider login", e); }
    }

    public void SaveProviderKey(string keyName, string secret)
    {
        Secrets.Set(keyName, secret);
        ReloadModel();
    }

    public void DeleteProviderKey(string keyName)
    {
        Secrets.Delete(keyName);
        ReloadModel();
    }

    public void SaveLiveApiKey(string secret)
    {
        Secrets.Set(DpapiSecretStore.GeminiLiveKeyName, secret);
        window?.Refresh();
    }

    public void DeleteLiveApiKey()
    {
        Secrets.Delete(DpapiSecretStore.GeminiLiveKeyName);
        window?.Refresh();
    }

    public void SaveElevenLabsKey(string secret)
    {
        Secrets.Set(DpapiSecretStore.ElevenLabsKeyName, secret);
        window?.Refresh();
    }

    public void DeleteElevenLabsKey()
    {
        Secrets.Delete(DpapiSecretStore.ElevenLabsKeyName);
        window?.Refresh();
    }

    public async Task<IReadOnlyList<string>> FetchServerModelsAsync(CancellationToken ct = default)
    {
        var url = Settings.Model.Server();
        var key = Settings.Model.KeyName is { } kn ? Secrets.Get(kn) : null;
        return await ServerSession.Models(url, key, cancellationToken: ct);
    }

    public void ToggleLiveStream()
    {
        if (LiveStreamActive || LiveStreamConnecting) StopLiveStream();
        else _ = StartLiveStreamAsync();
    }

    public async Task StartLiveStreamAsync()
    {
        if (LiveStream is null || LiveStreamActive || LiveStreamConnecting) return;
        liveResumeActive = ContinuousActive;
        liveResumeStandby = StandbyActive;
        CancelTalk();
        speech.Stop();
        voiceOut?.Stop();
        if (openMic?.Active == true)
        {
            activeListening = false;
            openMic.SetStandbyMode(false);
            openMic.Stop();
            Engine?.SetContinuous(false);
        }
        if (Settings.AutoMuteMedia) audioFocus?.SetVoiceMute(true);
        UpdateTray();
        window?.Refresh();
        var ok = await LiveStream.StartAsync(Settings.MicDevice);
        if (!ok) RestoreMicAfterLiveStream(null);
    }

    public void StopLiveStream(string? reason = null)
    {
        if (LiveStream is null) return;
        _ = LiveStream.StopAsync(reason);
    }

    public void RestartLiveStreamIfActive()
    {
        if (!LiveStreamActive && !LiveStreamConnecting) return;
        _ = Task.Run(async () =>
        {
            if (LiveStream is not null)
                await LiveStream.StopAsync(null).ConfigureAwait(false);
            await Task.Delay(350).ConfigureAwait(false);
            await ui.InvokeAsync(() => _ = StartLiveStreamAsync());
        });
    }

    private void RestoreMicAfterLiveStream(string? reason)
    {
        audioFocus?.SetVoiceMute(false);
        if (liveResumeActive)
        {
            liveResumeActive = liveResumeStandby = false;
            StartContinuousVoice(quiet: true);
        }
        else if (liveResumeStandby && Settings.WakeOnWord && Settings.VoiceMode == "toggle")
        {
            liveResumeActive = liveResumeStandby = false;
            StartStandby(quiet: true);
        }
        else
        {
            liveResumeActive = liveResumeStandby = false;
        }
        if (!string.IsNullOrWhiteSpace(reason)) Engine?.Finish(reason, longer: true);
        UpdateTray();
        window?.Refresh();
    }

    public void LaunchAgyLogin()
    {
        try
        {
            var agy = AntigravitySession.Executable();
            if (agy is null)
            {
                OpenAntigravityInstallPage();
                return;
            }
            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{agy}\" login & echo. & echo Sign-in window finished. You can close this window. & pause\"")
            {
                UseShellExecute = true,
            };
            var proc = Process.Start(psi);
            if (proc is not null)
            {
                _ = Task.Run(async () =>
                {
                    try { await proc.WaitForExitAsync(); } catch { }
                    _ = ui.BeginInvoke(() => _ = Engine?.CheckBrain());
                });
            }
        }
        catch (Exception e) { Log("agy login", e); }
    }

    public void OpenAntigravityInstallPage() => Apps.Shell("https://antigravity.google/");

    // ---- continuous toggle voice & wake-on-word standby ------------------------------------------------------------

    public void ToggleContinuousVoice()
    {
        if (VisionLiveOwnsAudio) return;
        if (ContinuousActive)
        {
            if (Settings.WakeOnWord) EnterStandby("Standby — say \"Hey Jarvis\" to wake");
            else StopContinuousVoice("Stopped listening", forceOff: true);
        }
        else StartContinuousVoice();
    }

    private bool StartStandby(bool quiet = false)
    {
        if (VisionLiveOwnsAudio || openMic is null || !SpeechSetup.Status.Ready) return false;
        if (!openMic.Active && !openMic.Start())
        {
            UpdateTray();
            window?.Refresh();
            return false;
        }
        activeListening = false;
        openMic?.SetStandbyMode(true);
        SyncSharedLoopback();
        audioFocus?.SetVoiceMute(false);
        Engine?.SetContinuous(false);
        if (!quiet) Engine?.Finish(L.T("Standby — say \"Hey Jarvis\" to wake", "Очікування — скажіть «Привіт Джарвіс»"));
        UpdateTray();
        window?.Refresh();
        return true;
    }

    private void EnterStandby(string? message)
    {
        activeListening = false;
        openMic?.SetStandbyMode(true);
        SyncSharedLoopback();
        audioFocus?.SetVoiceMute(false);
        Engine?.SetContinuous(false);
        if (message is not null) Engine?.Finish(message);
        UpdateTray();
        window?.Refresh();
    }

    private bool StartContinuousVoice(bool quiet = false, bool fromWakeWord = false)
    {
        if (VisionLiveOwnsAudio || openMic is null) return false;
        if (!SpeechSetup.Status.Ready)
        {
            if (!quiet)
            {
                Engine.Finish(SpeechSetup.Status.Error ?? "Speech is not set up yet. Open JARVIS to set up Parakeet.", true);
                if (Settings.Welcomed) OpenSettings(); else OpenWelcome();
            }
            return false;
        }
        if (!quiet && !warnedBrain && !Engine.BrainReady && !Engine.BrainStatus.StartsWith("Checking", StringComparison.Ordinal))
        {
            warnedBrain = true;
            Engine.Finish(Engine.BrainStatus, true);
            return false;
        }
        if (!openMic.Active && !openMic.Start())
        {
            UpdateTray();
            window?.Refresh();
            return false;
        }
        activeListening = true;
        openMic?.SetStandbyMode(false);
        SyncSharedLoopback();
        if (Settings.AutoMuteMedia) audioFocus?.SetVoiceMute(true);
        Engine.SetContinuous(true, Settings.HotkeyName);
        UpdateTray();
        window?.Refresh();
        return true;
    }

    public void StopContinuousVoice(string? message, bool forceOff = false)
    {
        if (!forceOff && Settings.WakeOnWord && Settings.VoiceMode == "toggle" && openMic?.Active == true)
        {
            EnterStandby(message ?? L.T("Standby — say \"Hey Jarvis\" to wake", "Очікування — скажіть «Привіт Джарвіс»"));
            return;
        }
        activeListening = false;
        openMic?.SetStandbyMode(false);
        audioFocus?.SetVoiceMute(false);
        openMic?.Stop();
        SyncSharedLoopback();
        Engine?.SetContinuous(false);
        if (message is not null) Engine?.Finish(message);
        UpdateTray();
        window?.Refresh();
    }

    private async Task HandleContinuousUtterance(float[] audio)
    {
        if (VisionLiveOwnsAudio || openMic?.Active != true) return;
        var generation = Engine.Generation;
        try
        {
            var sttSw = System.Diagnostics.Stopwatch.StartNew();
            var text = await speech.Transcribe(audio, Settings.Speech, CancellationToken.None);
            sttSw.Stop();
            Engine.RecordSpeechTimings(openMic?.LastEndpointingPauseMs ?? 0, (int)sttSw.ElapsedMilliseconds);
            if (VisionLiveOwnsAudio || openMic?.Active != true || Engine.Generation != generation) return;
            if (string.IsNullOrWhiteSpace(text))
            {
                if (activeListening) Engine.EndListening(null);
                return;
            }
            // Filter out J.A.R.V.I.S. hearing its own speaker output.
            if (selfEcho.IsEcho(text, DateTimeOffset.UtcNow))
            {
                if (activeListening) Engine.EndListening(null);
                return;
            }
            AudioHub?.RecordUserSpoken(text);

            // Route spoken confirmation replies through OpenTalk.MatchConfirmation (EN+UA + ambient-audio safety guard)
            // BEFORE OpenTalk.Kind discards bare "yes"/"no"/"так"/"ні" as fillers!
            if (Engine.Question is not null)
            {
                bool ownerVerified = true;
                try
                {
                    if (openMic?.LastVerificationTask is { } verTask)
                    {
                        var ver = await verTask;
                        ownerVerified = ver.IsOwner;
                    }
                }
                catch { }

                bool ambientActive = openMic?.MediaPlaying == true || ActiveCallApp is not null;
                var confirm = OpenTalk.MatchConfirmation(text, ambientAudioActive: ambientActive, ownerVerified: ownerVerified);
                if (confirm == ConfirmationAnswer.Approve)
                {
                    voiceOut?.Stop();
                    Engine.Reply(true);
                    return;
                }
                if (confirm == ConfirmationAnswer.Deny)
                {
                    voiceOut?.Stop();
                    Engine.Reply(false);
                    return;
                }
                if (confirm == ConfirmationAnswer.NeedExplicit)
                {
                    var hint = EdgeTts.HasCyrillic(text) || Settings.Language == "uk"
                        ? "Скажіть «Джарвіс так» або «підтверджую»."
                        : "Say \"Jarvis yes\" or \"confirm\" to approve.";
                    voiceOut?.Speak(hint);
                    return;
                }
            }

            var direct = OpenTalk.Direct(text);
            var called = OpenTalk.Calls(text);
            var check = direct ?? text;
            var kind = OpenTalk.Kind(check);

            // While J.A.R.V.I.S. is actively speaking, ignore incidental speaker bleed so he never cuts himself off.
            // Only explicit stop/off phrases or an explicit wake-word call interrupt mid-sentence.
            if (voiceOut?.IsSpeaking == true)
            {
                var explicitInterrupt = kind is OpenTalkKind.Stop or OpenTalkKind.Off || called || direct is not null;
                if (!explicitInterrupt) return;
                voiceOut.Stop();
            }

            // Quiet Standby mode: ignore everything except the wake phrase ("Hey Jarvis" / "Привіт Джарвіс").
            if (!activeListening)
            {
                if (!called && direct is null) return;
                if (!StartContinuousVoice(quiet: true, fromWakeWord: true)) return;
                if (direct is not null)
                {
                    var dKind = OpenTalk.Kind(direct);
                    switch (dKind)
                    {
                        case OpenTalkKind.Off:
                            EnterStandby("Standby — say \"Hey Jarvis\" to wake");
                            return;
                        case OpenTalkKind.Stop:
                            voiceOut?.Stop();
                            if (Engine.Running) Engine.Halt();
                            return;
                        case OpenTalkKind.Ignore:
                            return;
                        default:
                            Engine.Heard(direct);
                            return;
                    }
                }
                if (Settings.TtsMode != "off")
                {
                    var reply = EdgeTts.HasCyrillic(text) || Settings.Language == "uk" ? "Слухаю." : "Yes?";
                    voiceOut?.Speak(reply);
                }
                return;
            }

            // Ambient / music / phone-call wake-word guard
            var callApp = Settings.CallAutoPause ? audioFocus?.ActiveExternalMicApp() : null;
            var requireWake = Settings.WakeWordGuard == "always"
                              || (Settings.WakeWordGuard == "auto" && openMic?.MediaPlaying == true)
                              || callApp is not null;
            if (requireWake && Engine.Question is null && direct is null && !called && kind is not (OpenTalkKind.Stop or OpenTalkKind.Off))
            {
                Engine.EndListening(null);
                return;
            }
            switch (kind)
            {
                case OpenTalkKind.Ignore:
                    Engine.EndListening(null);
                    return;
                case OpenTalkKind.Off:
                    StopContinuousVoice(Settings.WakeOnWord ? "Standby — say \"Hey Jarvis\" to wake" : "Stopped listening");
                    return;
                case OpenTalkKind.Stop:
                    voiceOut?.Stop();
                    if (Engine.Running) Engine.Halt();
                    else Engine.EndListening(null);
                    return;
                default:
                    Engine.Heard(direct ?? text);
                    return;
            }
        }
        catch (Exception e)
        {
            Log("continuous transcribe", e);
            if (openMic?.Active != true) return;
            if (activeListening) Engine.EndListening("Speech to text failed. Try again.");
        }
    }

    // ---- the talk key ----------------------------------------------------------------------------------------------

    private void TalkDown()
    {
        if (VisionLiveOwnsAudio || Settings.VoiceMode == "toggle") return;
        CancelTalk();
        // Recording starts now so no word is lost. Nothing shows yet: this may be right Ctrl+C.
        micOn = SpeechSetup.Status.Ready && speech.Start();
        if (micOn && Settings.AutoMuteMedia) audioFocus?.SetVoiceMute(true);
        talkTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(Desktop.TalkShowMs), DispatcherPriority.Input, (_, _) => ShowTalk(), ui);
        talkTimer.Start();
    }

    /// <summary>The key was held alone long enough: this is talk.</summary>
    private void ShowTalk()
    {
        talkTimer?.Stop(); talkTimer = null;
        if (!SpeechSetup.Status.Ready)
        {
            // The talk key never starts a download. Setup happens in the window.
            Engine.Finish(SpeechSetup.Status.Error ?? "Speech is not set up yet. Open JARVIS to set up Parakeet.", true);
            if (Settings.Welcomed) OpenSettings(); else OpenWelcome();
            return;
        }
        if (!micOn)
        {
            Engine.Finish("No microphone. Check Windows Settings, Privacy, Microphone, and let desktop apps use it.", true);
            return;
        }
        // Once, say plainly that Antigravity CLI is missing or signed out, instead of failing after the words.
        if (!warnedBrain && !Engine.BrainReady && !Engine.BrainStatus.StartsWith("Checking", StringComparison.Ordinal))
        {
            warnedBrain = true;
            speech.Stop(); micOn = false;
            Engine.Finish(Engine.BrainStatus, true);
            return;
        }
        talkShown = true;
        Engine.BeginListening();
    }

    /// <summary>Another key joined the talk key: a shortcut. Before the pill shows, drop it without a trace.</summary>
    private void TalkJoined()
    {
        if (talkShown) return;
        CancelTalk();
    }

    private void CancelTalk()
    {
        talkTimer?.Stop(); talkTimer = null;
        if (!talkShown && micOn) speech.Stop();
        if (!ContinuousActive) audioFocus?.SetVoiceMute(false);
        micOn = false;
    }

    private async Task TalkUp(bool alone)
    {
        if (Settings.VoiceMode == "toggle")
        {
            if (alone) ToggleContinuousVoice();
            return;
        }
        talkTimer?.Stop(); talkTimer = null;
        audioFocus?.SetVoiceMute(false);
        if (!talkShown)
        {
            // A tap or a shortcut: nothing showed, so nothing to undo.
            if (micOn) speech.Stop();
            micOn = false;
            return;
        }
        talkShown = false; micOn = false;
        // A stop already ended the listening and dropped the microphone.
        if (!speech.Recording) return;
        // Right Ctrl with another key is a shortcut, not talk.
        if (!alone) { speech.Stop(); Engine.EndListening(null); return; }
        // Read before any await: a Stop during the mic wait must also drop these words.
        var generation = Engine.Generation;
        if (await speech.Finish() is not { } got) { Engine.EndListening(null); return; }
        if (Engine.Generation != generation) return;
        if (got.Why is not null) { Engine.EndListening(got.Why); return; }
        Engine.Transcribing();
        try
        {
            var sttSw = System.Diagnostics.Stopwatch.StartNew();
            var text = await speech.Transcribe(got.Audio, Settings.Speech, CancellationToken.None);
            sttSw.Stop();
            Engine.RecordSpeechTimings(0, (int)sttSw.ElapsedMilliseconds);
            // Stop, the session lock and sleep all go through Engine.Stop: words heard before it must not run after it.
            if (Engine.Generation != generation) return;
            if (text.Length == 0) Engine.EndListening("I did not catch that. Try again.");
            else { AudioHub?.RecordUserSpoken(text); Engine.Heard(text); }
        }
        catch (Exception e)
        {
            Log("transcribe", e);
            if (Engine.Generation != generation) return;
            Engine.EndListening("Speech to text failed. Try the typed box: " + (typeCombo?.Name ?? "the tray menu") + ".");
        }
    }

    public void RemoveTray()
    {
        try { tray?.Dispose(); tray = null; } catch (Exception) { }
    }

    public void Dispose()
    {
        SystemActions.AppFeatureHandler = null;
        Input.ReleaseAllHeld();
        RestoreAudio();
        SpeechSetup.Changed -= OnSpeechSetupChanged;
        SpeechSetup.Cancel();
        Updater?.Dispose();
        Screen.RestoreAppAccessibility();
        try { WebViewFetcher.Shutdown(); } catch { }
        try { Browser?.Dispose(); } catch (Exception e) { Log("browser dispose", e); }
        try { SpatialWorkspace?.Dispose(); } catch (Exception e) { Log("spatial dispose", e); }
        try { MultiSeat?.Dispose(); } catch (Exception e) { Log("multiseat dispose", e); }
        try { Automations?.Dispose(); } catch (Exception e) { Log("automations dispose", e); }
        try { RemoteWeb?.Dispose(); } catch (Exception e) { Log("remoteweb dispose", e); }
        try { TelegramBridge?.Dispose(); } catch (Exception e) { Log("telegram dispose", e); }
        try { AudioHub?.Dispose(); } catch (Exception e) { Log("audiohub dispose", e); }
        try { Timeline?.Dispose(); } catch (Exception e) { Log("timeline dispose", e); }
        try { subtitleOverlay?.Close(); } catch { }
        try { snipOverlay?.Close(); } catch { }
        try { radialWheel?.Close(); } catch { }
        try { widgetOverlay?.Close(); } catch { }
        try { overlay?.Close(); } catch { }
        try { ask?.Close(); } catch { }
        try { window?.Close(); } catch { }
        try { LiveStream?.Dispose(); } catch (Exception e) { Log("live dispose", e); }
        try { Engine?.Shutdown(); } catch (Exception e) { Log("shutdown", e); }
        hooks?.Dispose();
        openMic?.Dispose();
        voiceOut?.Dispose();
        try { Biometrics?.Dispose(); } catch { }
        try { Embedder?.Dispose(); } catch { }
        try { captionTranslateGate.Dispose(); } catch { }
        audioFocus?.Dispose();
        annotations?.Close();
        speech?.Dispose();
        if (messages is not null)
        {
            UnregisterHotKey(messages.Handle, TypeHotkey);
            UnregisterHotKey(messages.Handle, MuteOthersHotkeyId);
            UnregisterHotKey(messages.Handle, StopHotkeyId);
            UnregisterHotKey(messages.Handle, SnipHotkeyId);
            UnregisterHotKey(messages.Handle, RadialHotkeyId);
            UnregisterHotKey(messages.Handle, SpatialHotkeyId);
            RemoveClipboardFormatListener(messages.Handle);
            WTSUnRegisterSessionNotification(messages.Handle);
            messages.Dispose();
        }
        RemoveTray();
        Usage.Finish();
    }
}
