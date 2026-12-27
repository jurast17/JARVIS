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
    public Settings Settings { get; } = Settings.Load();
    public DpapiSecretStore Secrets { get; } = new();
    public LiveBudgetStore LiveBudget { get; } = LiveBudgetStore.Load(Path.Combine(Settings.Folder, "live-usage.json"));
    public LiveStreamHost? LiveStream { get; private set; }
    public Engine Engine { get; private set; } = null!;
    private bool liveResumeActive, liveResumeStandby;
    public bool LiveStreamActive => LiveStream?.Active == true;
    public bool LiveStreamConnecting => LiveStream?.Connecting == true;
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
    private readonly SelfEcho selfEcho = new();
    private HwndSource? messages;
    private Desktop.Combo? typeCombo, muteCombo, stopCombo;
    private string? typeComboTaken, registeredTypeHotkeyId, muteComboTaken, registeredMuteHotkeyId, stopComboTaken, registeredStopHotkeyId;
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
            speech = new Speech { DeviceId = Settings.MicDevice };
            openMic = new OpenMic { DeviceId = Settings.MicDevice, UseUkrainianFallback = Settings.Language == "uk", HardwareAecEnabled = Settings.HardwareAec };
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
                if (activeListening || !Settings.WakeOnWord) return;
                if (!StartContinuousVoice(quiet: true, fromWakeWord: true)) return;
                if (Settings.TtsMode != "off")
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
            };
            voiceOut.SpeechStarted += text => selfEcho.Record(text, DateTimeOffset.UtcNow);
            voiceOut.SpeakingChanged += speaking =>
            {
                openMic?.SetPlaybackActive(speaking);
                ui.BeginInvoke(() => Engine?.SetSpeaking(speaking));
            };
        });
        speech ??= new Speech();
        Screen.EnableAppAccessibility();
        Try("audio focus", () =>
        {
            audioFocus = new AudioFocus();
            audioFocus.Changed += () => ui.BeginInvoke(() => { UpdateTray(); window?.Refresh(); });
        });
        // The tray comes first: whatever fails after it, the owner can still open settings, read the log or quit.
        Try("tray", () => tray = new Tray(() => ui.BeginInvoke(OpenAsk, DispatcherPriority.ApplicationIdle), () => ui.BeginInvoke(ToggleContinuousVoice), () => ui.BeginInvoke(ToggleLiveStream), () => ui.BeginInvoke(ToggleMuteOtherApps), () => ui.BeginInvoke(StopResponse), () => ui.BeginInvoke(StopWatch), () => ui.BeginInvoke(ToggleHudWidget), OpenSettings, OpenLogs, () => { RestoreAudio(); Application.Current.Shutdown(); }));
        Try("annotations", () => annotations = new AnnotationOverlay { AnimationsEnabled = Settings.UiAnimations });
        Try("clipboard", () =>
        {
            clipboardMonitor = new ClipboardMonitor(Settings, ui);
            clipboardMonitor.Changed += () => ui.BeginInvoke(() => window?.Refresh());
        });
        Try("engine", () =>
        {
            Engine = new Engine(Settings, Secrets);
            Engine.JarvisAppHandler = HandleJarvisAppToolAsync;
            Engine.ClipboardHandler = (act, args, ct) => clipboardMonitor is not null
                ? clipboardMonitor.RunToolAsync(act, args, ct)
                : Task.FromException<string>(new Miss("Clipboard history is unavailable."));
            Engine.Changed += () => { overlay?.Show(Engine); window?.Refresh(); };
            Engine.Halted += () => { CancelTalk(); speech.Stop(); voiceOut?.Stop(); annotations?.ClearAll(); };
            Engine.Spoken += text => voiceOut?.Speak(text);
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
            Engine.WidgetDataChanged += () => ui.BeginInvoke(() => widgetOverlay?.RefreshData());
            Engine.LiveNotificationArrived += n => ui.BeginInvoke(() =>
            {
                widgetOverlay?.RefreshData();
                if (!NotificationParser.ShouldAnnounce(n, Settings.LiveAlertsMode)) return;
                if (Engine.Running || voiceOut?.IsSpeaking == true || ActiveCallApp is not null) return;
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
                directive => ui.BeginInvoke(() => Engine?.Handle(directive)),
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
        Try("widget", () =>
        {
            widgetOverlay = new WidgetOverlay(this);
            if (Settings.ShowHudWidget) widgetOverlay.Show();
        });
        Try("overlay", () =>
        {
            overlay = new Overlay();
            overlay.ApplyAppearance(Settings.UiTransparency, Settings.UiAnimations, Settings.HudTheme);
            overlay.Answered += yes => Engine.Reply(yes);
        });
        Try("typed box", () =>
        {
            ask = new AskBox();
            ask.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
            ask.SentWithFile += (text, filePath, app) =>
            {
                // Give the request back to its app before the box goes, so the request never lands on JARVIS.
                if (app != 0) Raise(app);
                ask.Hide();
                Engine.StepAside();
                Engine.HandleWithAttachment(text, filePath);
            };
        });
        Try("hooks", () =>
        {
            hooks = new Hooks(ui, Settings.Hotkey);
            hooks.Talk += (down, alone) => { if (down) TalkDown(); else _ = TalkUp(alone); };
            hooks.TalkJoined += TalkJoined;
            hooks.Touched += escape =>
            {
                if (escape) { voiceOut?.Stop(); annotations?.ClearAll(); }
                Engine.Touched(escape);
            };
            hooks.Front += hwnd => Engine.LastApp = hwnd;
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
        ui.BeginInvoke(() =>
        {
            if (Settings.VoiceMode == "toggle" && Settings.WakeOnWord && !ContinuousActive && !StandbyActive)
                StartStandby(quiet: true);
        });
    }

    private async Task ArmMicOnLaunchAsync(bool autostart)
    {
        if (Settings.VoiceMode != "toggle") return;
        var wantsActive = autostart && Settings.AutoMicOnBoot;
        var wantsStandby = Settings.WakeOnWord;
        if (!wantsActive && !wantsStandby) return;

        var delays = wantsActive ? new[] { 0, 3, 8 } : new[] { 0, 2, 6 };
        foreach (var sec in delays)
        {
            if (sec > 0) await Task.Delay(TimeSpan.FromSeconds(sec));
            var started = false;
            await ui.InvokeAsync(() =>
            {
                if (!SpeechSetup.Status.Ready) return;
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
        UpdateTray();
    }

    private void UpdateTray() => tray?.SetText(Settings.HotkeyName, typeCombo?.Name, muteCombo?.Name, stopCombo?.Name, hooks?.Problem, Settings.VoiceMode == "toggle", ContinuousActive, StandbyActive, Engine?.Watching == true, MutingOthers, LiveStreamActive);

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_CLIPBOARDUPDATE: clipboardMonitor?.OnClipboardUpdate(); handled = true; break;
            case WM_HOTKEY when wParam == TypeHotkey: OpenAsk(); handled = true; break;
            case WM_HOTKEY when wParam == MuteOthersHotkeyId: ToggleMuteOtherApps(); handled = true; break;
            case WM_HOTKEY when wParam == StopHotkeyId: StopResponse(); handled = true; break;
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
            if (openMic.HardwareAecEnabled != Settings.HardwareAec)
            {
                openMic.HardwareAecEnabled = Settings.HardwareAec;
                RestartOpenMicForNewModels();
            }
        }
        if (voiceOut is not null)
        {
            voiceOut.Mode = Settings.TtsMode;
            voiceOut.Voice = Settings.TtsVoice;
            voiceOut.UkrainianVoice = Settings.TtsUkrainianVoice;
            voiceOut.LanguageMode = Settings.Language;
            if (Settings.TtsMode == "off") voiceOut.Stop();
        }
        if (Settings.VoiceMode == "hold") StopContinuousVoice(null, forceOff: true);
        else if (Settings.WakeOnWord && !ContinuousActive && !StandbyActive) StartStandby(quiet: true);
        else if (!Settings.WakeOnWord && StandbyActive) StopContinuousVoice(null, forceOff: true);
        if (!Settings.WatchModeEnabled && Engine?.Watching == true) Engine.StopWatch(L.T("Watch mode disabled.", "Режим спостереження вимкнено."));
        if (!Settings.AutoMuteMedia) audioFocus?.SetVoiceMute(false);
        else if (ContinuousActive) audioFocus?.SetVoiceMute(true);
        hooks?.SetKey(Settings.Hotkey);
        if (registeredTypeHotkeyId != Settings.TypeHotkey) RegisterTypeHotkey();
        if (registeredMuteHotkeyId != Settings.MuteOthersHotkey) RegisterMuteOthersHotkey();
        if (registeredStopHotkeyId != Settings.StopHotkey) RegisterStopHotkey();
        UpdateTray();
        window?.Refresh();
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
        if (openMic.Start())
            openMic.SetStandbyMode(!wasActive);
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
        if (LiveStreamActive || LiveStreamConnecting)
        {
            StopLiveStream(L.T("Gemini Live stopped.", "Gemini Live зупинено."));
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
                    else if (res.GeneralSaveNeeded)
                    {
                        Save();
                    }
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

                default:
                    return $"Unknown jarvis action '{act}'. Use status, set, open_settings, or action.";
            }
        });
    }

    public void ApplyAppearance()
    {
        window?.ApplyAppearance(Settings.UiTransparency, Settings.UiAnimations, Settings.HudTheme);
        overlay?.ApplyAppearance(Settings.UiTransparency, Settings.UiAnimations, Settings.HudTheme);
        ask?.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
        widgetOverlay?.ApplyAppearance(Settings.UiTransparency, Settings.HudTheme);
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
        if (ContinuousActive)
        {
            if (Settings.WakeOnWord) EnterStandby("Standby — say \"Hey Jarvis\" to wake");
            else StopContinuousVoice("Stopped listening", forceOff: true);
        }
        else StartContinuousVoice();
    }

    private bool StartStandby(bool quiet = false)
    {
        if (openMic is null || !SpeechSetup.Status.Ready) return false;
        if (!openMic.Active && !openMic.Start())
        {
            UpdateTray();
            window?.Refresh();
            return false;
        }
        activeListening = false;
        openMic?.SetStandbyMode(true);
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
        audioFocus?.SetVoiceMute(false);
        Engine?.SetContinuous(false);
        if (message is not null) Engine?.Finish(message);
        UpdateTray();
        window?.Refresh();
    }

    private bool StartContinuousVoice(bool quiet = false, bool fromWakeWord = false)
    {
        if (openMic is null) return false;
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
        Engine?.SetContinuous(false);
        if (message is not null) Engine?.Finish(message);
        UpdateTray();
        window?.Refresh();
    }

    private async Task HandleContinuousUtterance(float[] audio)
    {
        if (openMic?.Active != true) return;
        var generation = Engine.Generation;
        try
        {
            var text = await speech.Transcribe(audio, Settings.Speech, CancellationToken.None);
            if (openMic?.Active != true || Engine.Generation != generation) return;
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
        if (Settings.VoiceMode == "toggle") return;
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
            var text = await speech.Transcribe(got.Audio, Settings.Speech, CancellationToken.None);
            // Stop, the session lock and sleep all go through Engine.Stop: words heard before it must not run after it.
            if (Engine.Generation != generation) return;
            if (text.Length == 0) Engine.EndListening("I did not catch that. Try again.");
            else Engine.Heard(text);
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
        Input.ReleaseAllHeld();
        RestoreAudio();
        SpeechSetup.Changed -= OnSpeechSetupChanged;
        SpeechSetup.Cancel();
        Updater?.Dispose();
        Screen.RestoreAppAccessibility();
        try { LiveStream?.Dispose(); } catch (Exception e) { Log("live dispose", e); }
        try { Engine?.Shutdown(); } catch (Exception e) { Log("shutdown", e); }
        hooks?.Dispose();
        openMic?.Dispose();
        voiceOut?.Dispose();
        audioFocus?.Dispose();
        annotations?.Close();
        speech?.Dispose();
        if (messages is not null)
        {
            UnregisterHotKey(messages.Handle, TypeHotkey);
            UnregisterHotKey(messages.Handle, MuteOthersHotkeyId);
            UnregisterHotKey(messages.Handle, StopHotkeyId);
            RemoveClipboardFormatListener(messages.Handle);
            WTSUnRegisterSessionNotification(messages.Handle);
            messages.Dispose();
        }
        RemoveTray();
        Usage.Finish();
    }
}
