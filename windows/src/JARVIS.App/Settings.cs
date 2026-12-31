using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>The owner's choices, in %AppData%\JARVIS\settings.json. No keys, no text the owner said.</summary>
internal sealed class Settings
{
    /// <summary>True: risky steps ask first. False: nothing asks. Password fields and dangerous shell text stay refused in both.</summary>
    [JsonPropertyName("asks")] public bool Asks { get; set; } = true;
    /// <summary>The talk key: an id from <see cref="Desktop.TalkKeys"/>. Right Alt is AltGr on many layouts, so right Ctrl is the default.</summary>
    [JsonPropertyName("hotkey")] public string Hotkey { get; set; } = Desktop.DefaultTalkKey;
    /// <summary>The typed-box hotkey: an id from <see cref="Desktop.TypeCombos"/>.</summary>
    [JsonPropertyName("typeHotkey")] public string TypeHotkey { get; set; } = Desktop.TypeCombos[0].Id;
    /// <summary>The welcome window was closed with Done once.</summary>
    [JsonPropertyName("welcomed")] public bool Welcomed { get; set; }
    /// <summary>"base.en", "small.en", "base" (multilingual), or "small" (multilingual).</summary>
    [JsonPropertyName("speech")] public string Speech { get; set; } = "base";
    /// <summary>"parakeet-v3" (multilingual EN+UA, recommended), "parakeet" (EN), or "whisper".</summary>
    [JsonPropertyName("engine")] public string Engine { get; set; } = "parakeet-v3";
    /// <summary>Language mode: "auto" (EN + UA), "en", or "uk".</summary>
    [JsonPropertyName("language")] public string Language { get; set; } = "auto";
    /// <summary>Interface language: "en" (English) or "uk" (Українська).</summary>
    [JsonPropertyName("uiLanguage")] public string UiLanguage { get; set; } = "en";
    /// <summary>True: run a fresh-eyes clean-screenshot critic pass (with automatic zoom) before finishing complex visual tasks.</summary>
    [JsonPropertyName("visualCritic")] public bool VisualCritic { get; set; } = true;
    /// <summary>The microphone's device id, or null for the Windows default.</summary>
    [JsonPropertyName("micDevice")] public string? MicDevice { get; set; }
    /// <summary>"toggle" (default: press once to keep listening until pressed again) or "hold".</summary>
    [JsonPropertyName("voiceMode")] public string VoiceMode { get; set; } = "toggle";
    /// <summary>"auto" (default: look at screen first to reduce hallucinations), "on" (only when AI asks), or "off".</summary>
    [JsonPropertyName("pictures")] public string Pictures { get; set; } = "auto";
    /// <summary>"cloud" (default: Edge Neural TTS), "supertonic" (EN+UA), "pocket" (local voice clone), "kokoro" (offline Kokoro-82M), "piper" (offline neural VITS), "elevenlabs", "windows" (built-in offline), or "off".</summary>
    [JsonPropertyName("ttsMode")] public string TtsMode { get; set; } = "cloud";
    /// <summary>Supertonic 3 speaker ID (0..9, default 6 = M2 Butler).</summary>
    [JsonPropertyName("supertonicVoice")] public int SupertonicVoice { get; set; } = LocalVoiceProtocol.DefaultSupertonicVoice;
    /// <summary>Supertonic 3 diffusion steps (2..8, default 5 = balanced quality/speed).</summary>
    [JsonPropertyName("supertonicSteps")] public int SupertonicSteps { get; set; } = LocalVoiceProtocol.DefaultSupertonicSteps;
    /// <summary>Local neural TTS speech speed multiplier (0.75..1.50, default 1.0).</summary>
    [JsonPropertyName("speechSpeed")] public float SpeechSpeed { get; set; } = LocalVoiceProtocol.DefaultSpeechSpeed;
    /// <summary>Optional custom WAV reference clip path for Kyutai Pocket TTS zero-shot local voice cloning.</summary>
    [JsonPropertyName("pocketRefWav")] public string? PocketRefWav { get; set; }
    /// <summary>True: apply local GTCRN neural speech denoising (535 KB ONNX) before STT transcription.</summary>
    [JsonPropertyName("micDenoise")] public bool MicDenoiseEnabled { get; set; } = false;
    /// <summary>Cloud neural voice ID for Edge TTS (English).</summary>
    [JsonPropertyName("ttsVoice")] public string TtsVoice { get; set; } = EdgeTts.DefaultVoice;
    /// <summary>Cloud neural voice ID for Edge TTS (Ukrainian).</summary>
    [JsonPropertyName("ttsUkrainianVoice")] public string TtsUkrainianVoice { get; set; } = EdgeTts.DefaultUkrainianVoice;
    /// <summary>True: prefer local Kokoro-82M INT8 neural voice for English when installed.</summary>
    [JsonPropertyName("kokoroEnabled")] public bool KokoroEnabled { get; set; } = false;
    /// <summary>Kokoro-82M voice ID (e.g. bm_george, bm_lewis, bf_emma).</summary>
    [JsonPropertyName("kokoroVoice")] public string KokoroVoice { get; set; } = PiperTts.DefaultKokoroVoice;
    /// <summary>True: verify owner voiceprint biometrics ("Voice Lock") on spoken commands and confirmations.</summary>
    [JsonPropertyName("voiceLockEnabled")] public bool VoiceLockEnabled { get; set; } = false;
    /// <summary>Cosine similarity threshold for Owner Voice Lock (0.25..0.95, default 0.52).</summary>
    [JsonPropertyName("voiceLockThreshold")] public float VoiceLockThreshold { get; set; } = VoiceBiometrics.DefaultThreshold;
    /// <summary>True: speak short real-time commentary while performing actions.</summary>
    [JsonPropertyName("commentActions")] public bool CommentActions { get; set; } = false;
    /// <summary>Wake-word guard against music/phone calls: "off", "auto" (when speaker media plays), or "always".</summary>
    [JsonPropertyName("wakeWordGuard")] public string WakeWordGuard { get; set; } = "auto";
    /// <summary>True: automatically pause open-mic listening (require wake word) during active external calls/meetings.</summary>
    [JsonPropertyName("callAutoPause")] public bool CallAutoPause { get; set; } = true;
    /// <summary>True: allow JARVIS to delegate scoped tasks to connected AGY MCP servers and plugins.</summary>
    [JsonPropertyName("mcpEnabled")] public bool McpEnabled { get; set; } = true;
    /// <summary>True: monitor Windows toast notifications locally (zero API keys) for live app tracking.</summary>
    [JsonPropertyName("liveNotifEnabled")] public bool LiveNotifEnabled { get; set; } = true;
    /// <summary>Spoken notification alerts: "off", "messages" (Telegram/Gmail/Discord/etc.), or "all".</summary>
    [JsonPropertyName("liveAlertsMode")] public string LiveAlertsMode { get; set; } = "messages";
    /// <summary>True: show the draggable Liquid-Glass desktop HUD status widget.</summary>
    [JsonPropertyName("showHudWidget")] public bool ShowHudWidget { get; set; } = false;
    [JsonPropertyName("widgetX")] public double WidgetX { get; set; } = double.NaN;
    [JsonPropertyName("widgetY")] public double WidgetY { get; set; } = double.NaN;
    /// <summary>True: launch JARVIS automatically when Windows starts.</summary>
    [JsonPropertyName("bootWithPc")] public bool BootWithPc { get; set; } = false;
    /// <summary>True: keep mic in quiet low-noise Standby listening for "Hey Jarvis" / "Привіт Джарвіс".</summary>
    [JsonPropertyName("wakeOnWord")] public bool WakeOnWord { get; set; } = true;
    /// <summary>True: activate continuous microphone automatically when JARVIS boots with Windows.</summary>
    [JsonPropertyName("autoMicOnBoot")] public bool AutoMicOnBoot { get; set; } = true;
    /// <summary>True: allow optional local pixel-diff Watch Mode for monitoring live windows (OBS, renders, downloads).</summary>
    [JsonPropertyName("watchMode")] public bool WatchModeEnabled { get; set; } = true;
    /// <summary>Local pixel-diff sampling interval for Watch Mode in milliseconds (800..5000).</summary>
    [JsonPropertyName("watchIntervalMs")] public int WatchIntervalMs { get; set; } = 1200;
    /// <summary>True: persist durable facts and recent conversation turns in memory.json.</summary>
    [JsonPropertyName("memory")] public bool MemoryEnabled { get; set; } = true;
    /// <summary>True: keep a private local ring of the last 30 clipboard items (skips password apps).</summary>
    [JsonPropertyName("clipboardHistory")] public bool ClipboardHistoryEnabled { get; set; } = true;
    /// <summary>Opt-in folders indexed by the local SQLite FTS5 Knowledge Index (private PC RAG).</summary>
    [JsonPropertyName("knowledgeFolders")] public List<string> KnowledgeFolders { get; set; } = new();
    /// <summary>Liquid-glass window transparency: 0 (completely opaque) to 100 (maximum transparent).</summary>
    [JsonPropertyName("uiTransparency")] public int UiTransparency { get; set; } = 55;
    /// <summary>True: subtle J.A.R.V.I.S. circuit jolts and Arc-Reactor breathing animations.</summary>
    [JsonPropertyName("uiAnimations")] public bool UiAnimations { get; set; } = true;
    /// <summary>Holographic HUD color profile: "stark" (cyan + gold voice), "gold" (MCU classic), "cyan", or "emerald".</summary>
    [JsonPropertyName("hudTheme")] public string HudTheme { get; set; } = "stark";
    /// <summary>True: automatically mute other PC audio apps while a voice session is active (Whispr-style), keeping JARVIS audible.</summary>
    [JsonPropertyName("autoMuteMedia")] public bool AutoMuteMedia { get; set; } = true;
    /// <summary>True: use Windows 11 22H2+ WASAPI Hardware Acoustic Echo Cancellation when available (automatically skipped on Windows 10).</summary>
    [JsonPropertyName("hardwareAec")] public bool HardwareAec { get; set; } = true;
    /// <summary>Global hotkey to mute all other PC apps while keeping JARVIS audible: an id from <see cref="Desktop.MuteOthersCombos"/>.</summary>
    [JsonPropertyName("muteOthersHotkey")] public string MuteOthersHotkey { get; set; } = Desktop.MuteOthersCombos[0].Id;
    /// <summary>Global hotkey to stop JARVIS's spoken reply or active task: an id from <see cref="Desktop.StopCombos"/>.</summary>
    [JsonPropertyName("stopHotkey")] public string StopHotkey { get; set; } = Desktop.StopCombos[0].Id;
    /// <summary>Global hotkey to open the Snip &amp; Ask visual region lasso.</summary>
    [JsonPropertyName("snipHotkey")] public string SnipHotkey { get; set; } = Desktop.SnipCombos[0].Id;
    /// <summary>Global hotkey to open the cursor-centered Stark Radial Command Wheel.</summary>
    [JsonPropertyName("radialHotkey")] public string RadialHotkey { get; set; } = Desktop.RadialCombos[0].Id;
    /// <summary>Opt-in 100% local SQLite FTS5 visual activity timeline ("Private Recall"). Off by default.</summary>
    [JsonPropertyName("timelineEnabled")] public bool TimelineEnabled { get; set; } = false;
    /// <summary>Retention window for the local visual timeline ("24h", "72h", or "7d").</summary>
    [JsonPropertyName("timelineRetention")] public string TimelineRetention { get; set; } = "24h";
    /// <summary>Live floating subtitle translation mode: "off", "to_uk", or "to_en".</summary>
    [JsonPropertyName("subtitleTranslate")] public string SubtitleTranslate { get; set; } = "off";
    /// <summary>Persisted floating subtitle bar horizontal position (null = default center-bottom; supports negative multi-monitor DIPs).</summary>
    [JsonPropertyName("subtitleLeft")] public double? SubtitleLeft { get; set; }
    /// <summary>Persisted floating subtitle bar vertical position (null = default center-bottom; supports negative multi-monitor DIPs).</summary>
    [JsonPropertyName("subtitleTop")] public double? SubtitleTop { get; set; }
    /// <summary>True: floating live subtitles stay click-through (mouse passes through to videos/games).</summary>
    [JsonPropertyName("subtitleClickThrough")] public bool SubtitleClickThrough { get; set; } = false;
    /// <summary>Opt-in LAN/Tailscale Stark Mobile Web PWA companion server. Off by default.</summary>
    [JsonPropertyName("remoteWebEnabled")] public bool RemoteWebEnabled { get; set; } = false;
    /// <summary>Port for the Stark Mobile Web PWA companion server.</summary>
    [JsonPropertyName("remoteWebPort")] public int RemoteWebPort { get; set; } = 8787;
    /// <summary>True: expose Stark Mobile Companion over Tailscale Serve HTTPS for live 2-way Stark Intercom phone calls.</summary>
    [JsonPropertyName("tailscaleHttpsEnabled")] public bool TailscaleHttpsEnabled { get; set; } = false;
    /// <summary>True: use local bilingual EN&lt;-&gt;UA ONNX semantic embeddings for memory, timeline, and PC knowledge search.</summary>
    [JsonPropertyName("semanticSearchEnabled")] public bool SemanticSearchEnabled { get; set; } = true;
    /// <summary>Opt-in Telegram Bot remote control bridge (token stored in DPAPI). Off by default.</summary>
    [JsonPropertyName("telegramRemoteEnabled")] public bool TelegramRemoteEnabled { get; set; } = false;
    /// <summary>Single authorized Telegram owner Chat ID (0 = unpaired).</summary>
    [JsonPropertyName("telegramChatId")] public long TelegramChatId { get; set; } = 0;
    /// <summary>Show compact CPU / RAM / Battery telemetry bar on the desktop HUD widget.</summary>
    [JsonPropertyName("widgetShowTelemetry")] public bool WidgetShowTelemetry { get; set; } = true;
    /// <summary>Selected AI provider. Defaults to cloud-only Antigravity (Gemini) with zero API keys.</summary>
    [JsonPropertyName("model")] public ModelChoice Model { get; set; } = new(ModelKind.Antigravity, "", AntigravitySession.DefaultFastModel, AntigravitySession.DefaultStrongModel);
    /// <summary>Optional Gemini Live API model ("gemini-live-1" or "gemini-live-duplex-1").</summary>
    [JsonPropertyName("liveModel")] public string LiveModel { get; set; } = GeminiLiveClient.Live1Model;
    /// <summary>Preset voice for Gemini Live API (default "Fola").</summary>
    [JsonPropertyName("liveVoice")] public string LiveVoice { get; set; } = GeminiLiveClient.DefaultVoice;
    /// <summary>True: send pixel-diff gated 1 FPS screen frames during Gemini Live sessions.</summary>
    [JsonPropertyName("liveVideo")] public bool LiveVideoEnabled { get; set; } = true;
    /// <summary>True: use optional gemini-decision-2 (~200ms, $0.10/1M in, $0 out) sidecar for Live safety/privacy gating, Watch Mode change filtering, and fast visual verification.</summary>
    [JsonPropertyName("liveDecisionSidecar")] public bool LiveDecisionSidecar { get; set; } = true;
    /// <summary>Duplex personality preset: "calm" (low BC + low INT), "active" (high BC + low INT), or "sparring" (high BC + high INT).</summary>
    [JsonPropertyName("liveDuplexStyle")] public string LiveDuplexStyle { get; set; } = GeminiLiveClient.DuplexStyleCalm;
    /// <summary>True: stream crisp 1280x720 WebSocket JPEG frames in Vision Live mode (false = compact 640x360).</summary>
    [JsonPropertyName("liveHighResVideo")] public bool LiveHighResVideo { get; set; } = true;
    /// <summary>Optional ElevenLabs streaming TTS model ("eleven_v4_turbo", "eleven_v4", or "eleven_v3").</summary>
    [JsonPropertyName("elevenLabsModel")] public string ElevenLabsModel { get; set; } = ElevenLabsTts.DefaultModel;
    /// <summary>Optional ElevenLabs voice ID (default George).</summary>
    [JsonPropertyName("elevenLabsVoiceId")] public string ElevenLabsVoiceId { get; set; } = ElevenLabsTts.DefaultVoiceId;
    /// <summary>Display name of the selected ElevenLabs voice.</summary>
    [JsonPropertyName("elevenLabsVoiceName")] public string ElevenLabsVoiceName { get; set; } = ElevenLabsTts.DefaultVoiceName;
    /// <summary>Global shortcut to toggle the Stark Spatial Lab (hand-gesture HUD &amp; mind-map workspace).</summary>
    [JsonPropertyName("spatialHotkey")] public string SpatialHotkey { get; set; } = "alt+shift+h";
    /// <summary>Allow Spatial Lab hand gestures to scroll/zoom/swipe the active desktop app.</summary>
    [JsonPropertyName("spatialOsControl")] public bool SpatialOsControlEnabled { get; set; } = true;
    /// <summary>Enable optional FaceLandmarker eye/attention tracking inside Spatial Lab.</summary>
    [JsonPropertyName("spatialEyeTracking")] public bool SpatialEyeTrackingEnabled { get; set; } = false;
    /// <summary>Pause/resume media automatically when looking away from screen (requires Eye Tracking).</summary>
    [JsonPropertyName("spatialEyeAutoPauseMedia")] public bool SpatialEyeAutoPauseMedia { get; set; } = false;
    /// <summary>Listen locally on the open mic for hands-free Double-Clap and Finger-Snap triggers.</summary>
    [JsonPropertyName("acousticTriggersEnabled")] public bool AcousticTriggersEnabled { get; set; } = false;
    /// <summary>Action ID triggered by a double-clap.</summary>
    [JsonPropertyName("acousticDoubleClapAction")] public string AcousticDoubleClapAction { get; set; } = AcousticActions.ToggleMic;
    /// <summary>Action ID triggered by a crisp finger snap.</summary>
    [JsonPropertyName("acousticFingerSnapAction")] public string AcousticFingerSnapAction { get; set; } = AcousticActions.ToggleSpatial;
    /// <summary>Configurable posture macro bindings (8 built-in gestures, supporting keys: / say: actions).</summary>
    [JsonPropertyName("spatialGestureMacros")] public Dictionary<string, string> SpatialGestureMacros { get; set; } = SpatialWorkspaceProtocol.DefaultGestureBindings();
    [JsonPropertyName("spatialFullLeft")] public double SpatialFullLeft { get; set; } = double.NaN;
    [JsonPropertyName("spatialFullTop")] public double SpatialFullTop { get; set; } = double.NaN;
    [JsonPropertyName("spatialFullWidth")] public double SpatialFullWidth { get; set; } = double.NaN;
    [JsonPropertyName("spatialFullHeight")] public double SpatialFullHeight { get; set; } = double.NaN;
    [JsonPropertyName("spatialMiniLeft")] public double SpatialMiniLeft { get; set; } = double.NaN;
    [JsonPropertyName("spatialMiniTop")] public double SpatialMiniTop { get; set; } = double.NaN;
    [JsonPropertyName("spatialMiniWidth")] public double SpatialMiniWidth { get; set; } = double.NaN;
    [JsonPropertyName("spatialMiniHeight")] public double SpatialMiniHeight { get; set; } = double.NaN;
    /// <summary>Monthly spend cap in USD for optional Gemini Live API sessions.</summary>
    [JsonPropertyName("liveBudgetUsd")] public double LiveMonthlyBudgetUsd { get; set; } = 8.0;
    /// <summary>Auto-stop idle Gemini Live sessions after this many seconds (60..1800).</summary>
    [JsonPropertyName("liveIdleSec")] public int LiveIdleTimeoutSec { get; set; } = 180;
    /// <summary>Enable Stark Multi-Seat Hybrid (Tier 1 background windows + Tier 2 Windows Child Session seat). Off by default.</summary>
    [JsonPropertyName("multiSeatEnabled")] public bool MultiSeatEnabled { get; set; } = false;
    /// <summary>Multi-Seat routing mode: "auto" (Child Seat + Bg UIA), "background" (Tier 1 UIA only), or "child" (Child Seat only).</summary>
    [JsonPropertyName("multiSeatMode")] public string MultiSeatMode { get; set; } = MultiSeatProtocol.ModeAuto;
    /// <summary>Show the floating dark Arc-Reactor Seat 1 PiP preview window when connected.</summary>
    [JsonPropertyName("multiSeatShowPip")] public bool MultiSeatShowPip { get; set; } = true;
    /// <summary>Checks GitHub Releases (jurast17/JARVIS) once a day for newer versions.</summary>
    [JsonPropertyName("checkUpdates")] public bool CheckUpdates { get; set; } = true;
    /// <summary>Disabled in this fork so it never sends telemetry to upstream PostHog.</summary>
    [JsonPropertyName("analytics")] public bool Analytics { get; set; } = false;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JARVIS");
    public static string LocalFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JARVIS");
    private static string File => Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    [JsonIgnore] public string HotkeyName => Desktop.Talk(Hotkey).Name;

    public static Settings Load()
    {
        try
        {
            if (System.IO.File.Exists(File) && JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File), Options) is { } s)
            {
                if (!Desktop.TalkKeys.Any(k => k.Id == s.Hotkey)) s.Hotkey = Desktop.DefaultTalkKey;
                if (!Desktop.TypeCombos.Any(c => c.Id == s.TypeHotkey)) s.TypeHotkey = Desktop.TypeCombos[0].Id;
                if (!Desktop.MuteOthersCombos.Any(c => c.Id == s.MuteOthersHotkey)) s.MuteOthersHotkey = Desktop.MuteOthersCombos[0].Id;
                if (!Desktop.StopCombos.Any(c => c.Id == s.StopHotkey)) s.StopHotkey = Desktop.StopCombos[0].Id;
                if (!Desktop.SnipCombos.Any(c => c.Id == s.SnipHotkey)) s.SnipHotkey = Desktop.SnipCombos[0].Id;
                if (!Desktop.RadialCombos.Any(c => c.Id == s.RadialHotkey)) s.RadialHotkey = Desktop.RadialCombos[0].Id;
                if (!Desktop.SpatialCombos.Any(c => c.Id == s.SpatialHotkey)) s.SpatialHotkey = Desktop.SpatialCombos[0].Id;
                if (s.TimelineRetention is not ("24h" or "72h" or "7d")) s.TimelineRetention = "24h";
                if (s.SubtitleTranslate is not ("off" or "to_uk" or "to_en")) s.SubtitleTranslate = "off";
                if (s.SubtitleLeft is { } sl && !double.IsFinite(sl)) s.SubtitleLeft = null;
                if (s.SubtitleTop is { } st && !double.IsFinite(st)) s.SubtitleTop = null;
                if (s.WidgetX == -1 && s.WidgetY == -1) { s.WidgetX = double.NaN; s.WidgetY = double.NaN; }
                s.RemoteWebPort = Math.Clamp(s.RemoteWebPort, 1024, 65535);
                if (s.Engine is not ("parakeet-v3" or "parakeet" or "whisper")) s.Engine = "parakeet-v3";
                if (s.Speech is not ("base.en" or "small.en" or "base" or "small" or "large-v3-turbo")) s.Speech = "base";
                if (s.Language is not ("auto" or "en" or "uk")) s.Language = "auto";
                if (s.UiLanguage is not ("en" or "uk")) s.UiLanguage = "en";
                if (s.VoiceMode is not ("toggle" or "hold")) s.VoiceMode = "toggle";
                if (s.Pictures is not ("auto" or "on" or "off")) s.Pictures = "auto";
                s.TtsMode = LocalVoiceProtocol.NormalizeTtsMode(s.TtsMode);
                s.SupertonicVoice = LocalVoiceProtocol.NormalizeSupertonicVoice(s.SupertonicVoice);
                s.SupertonicSteps = LocalVoiceProtocol.NormalizeSupertonicSteps(s.SupertonicSteps);
                s.SpeechSpeed = LocalVoiceProtocol.NormalizeSpeechSpeed(s.SpeechSpeed);
                if (string.IsNullOrWhiteSpace(s.ElevenLabsModel)) s.ElevenLabsModel = ElevenLabsTts.DefaultModel;
                if (string.IsNullOrWhiteSpace(s.ElevenLabsVoiceId)) s.ElevenLabsVoiceId = ElevenLabsTts.DefaultVoiceId;
                if (string.IsNullOrWhiteSpace(s.ElevenLabsVoiceName)) s.ElevenLabsVoiceName = ElevenLabsTts.DefaultVoiceName;
                if (s.LiveDuplexStyle is not (GeminiLiveClient.DuplexStyleCalm or GeminiLiveClient.DuplexStyleActive or GeminiLiveClient.DuplexStyleSparring))
                    s.LiveDuplexStyle = GeminiLiveClient.DuplexStyleCalm;
                s.AcousticDoubleClapAction = AcousticActions.Normalize(s.AcousticDoubleClapAction, AcousticActions.ToggleMic);
                s.AcousticFingerSnapAction = AcousticActions.Normalize(s.AcousticFingerSnapAction, AcousticActions.ToggleSpatial);
                s.SpatialGestureMacros = SpatialWorkspaceProtocol.NormalizeBindings(s.SpatialGestureMacros);
                if (!double.IsFinite(s.SpatialFullLeft)) s.SpatialFullLeft = double.NaN;
                if (!double.IsFinite(s.SpatialFullTop)) s.SpatialFullTop = double.NaN;
                if (!double.IsFinite(s.SpatialFullWidth) || s.SpatialFullWidth < 500) s.SpatialFullWidth = double.NaN;
                if (!double.IsFinite(s.SpatialFullHeight) || s.SpatialFullHeight < 400) s.SpatialFullHeight = double.NaN;
                if (!double.IsFinite(s.SpatialMiniLeft)) s.SpatialMiniLeft = double.NaN;
                if (!double.IsFinite(s.SpatialMiniTop)) s.SpatialMiniTop = double.NaN;
                if (!double.IsFinite(s.SpatialMiniWidth) || s.SpatialMiniWidth < 260) s.SpatialMiniWidth = double.NaN;
                if (!double.IsFinite(s.SpatialMiniHeight) || s.SpatialMiniHeight < 200) s.SpatialMiniHeight = double.NaN;
                if (string.IsNullOrWhiteSpace(s.KokoroVoice)) s.KokoroVoice = PiperTts.DefaultKokoroVoice;
                s.VoiceLockThreshold = Math.Clamp(float.IsFinite(s.VoiceLockThreshold) ? s.VoiceLockThreshold : VoiceBiometrics.DefaultThreshold, 0.25f, 0.95f);
                if (s.WakeWordGuard is not ("off" or "auto" or "always")) s.WakeWordGuard = "auto";
                if (s.LiveAlertsMode is not ("off" or "messages" or "all")) s.LiveAlertsMode = "messages";
                if (s.HudTheme is not ("stark" or "gold" or "cyan" or "emerald")) s.HudTheme = "stark";
                s.WatchIntervalMs = Math.Clamp(s.WatchIntervalMs, 800, 5000);
                s.UiTransparency = Math.Clamp(s.UiTransparency, 0, 100);
                if (string.IsNullOrWhiteSpace(s.TtsVoice)) s.TtsVoice = EdgeTts.DefaultVoice;
                if (string.IsNullOrWhiteSpace(s.TtsUkrainianVoice)) s.TtsUkrainianVoice = EdgeTts.DefaultUkrainianVoice;
                if (s.LiveModel is not (GeminiLiveClient.Live1Model or GeminiLiveClient.Duplex1Model))
                    s.LiveModel = GeminiLiveClient.Live1Model;
                if (string.IsNullOrWhiteSpace(s.LiveVoice)) s.LiveVoice = GeminiLiveClient.DefaultVoice;
                s.LiveMonthlyBudgetUsd = Math.Clamp(double.IsFinite(s.LiveMonthlyBudgetUsd) ? s.LiveMonthlyBudgetUsd : 8.0, 0.5, 500.0);
                s.LiveIdleTimeoutSec = Math.Clamp(s.LiveIdleTimeoutSec, 60, 1800);
                s.MultiSeatMode = MultiSeatProtocol.NormalizeMode(s.MultiSeatMode);
                s.KnowledgeFolders ??= new List<string>();
                s.Model ??= new ModelChoice(ModelKind.Antigravity, "", AntigravitySession.DefaultFastModel, AntigravitySession.DefaultStrongModel);
                switch (s.Model.Kind)
                {
                    case ModelKind.Antigravity:
                        if (string.IsNullOrWhiteSpace(s.Model.Model)) s.Model.Model = AntigravitySession.DefaultFastModel;
                        if (string.IsNullOrWhiteSpace(s.Model.Strong)) s.Model.Strong = AntigravitySession.DefaultStrongModel;
                        break;
                    case ModelKind.ChatGpt:
                        if (string.IsNullOrWhiteSpace(s.Model.Model) || s.Model.Model is "gpt-5.4-mini" or "gpt-5.3-codex")
                            s.Model.Model = CodexSession.DefaultFastModel;
                        if (string.IsNullOrWhiteSpace(s.Model.Strong) || s.Model.Strong is "gpt-5.4-mini" or "gpt-5.3-codex")
                            s.Model.Strong = CodexSession.DefaultStrongModel;
                        break;
                    case ModelKind.Claude:
                        if (string.IsNullOrWhiteSpace(s.Model.Model)) s.Model.Model = "claude-sonnet-5-5";
                        if (string.IsNullOrWhiteSpace(s.Model.Strong)) s.Model.Strong = "claude-opus-5-5";
                        break;
                    case ModelKind.Local:
                        if (string.IsNullOrWhiteSpace(s.Model.Address)) s.Model.Address = "http://localhost:1234/v1";
                        break;
                    case ModelKind.Api:
                        if (string.IsNullOrWhiteSpace(s.Model.Address)) s.Model.Address = "https://generativelanguage.googleapis.com/v1beta/openai";
                        break;
                }
                return s;
            }
        }
        catch (Exception e) { Native.Log("settings", e); }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = File + ".tmp";
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            System.IO.File.Move(temp, File, true);
        }
        catch (Exception e) { Native.Log("save settings", e); }
        Usage.Saved(this);
    }
}
