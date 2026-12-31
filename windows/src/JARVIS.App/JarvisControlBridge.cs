using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Self-control bridge (<c>apptool jarvis status|set|open_settings|action</c>) so JARVIS can inspect
/// and configure its own settings, appearance, models, voice, language, and UI tabs directly.
/// </summary>
internal static class JarvisControlBridge
{
    private static readonly Regex KvRx = new(@"([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|(\S+))", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public sealed record ApplyResult(
        IReadOnlyList<string> Changed,
        IReadOnlyList<string> Unknown,
        bool AppearanceChanged,
        bool UiLangChanged,
        bool BootChanged,
        bool ModelChanged,
        bool WidgetChanged,
        bool LiveNotifChanged,
        bool GeneralSaveNeeded);

    public static Dictionary<string, string> ParseArgs(string? raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return map;
        foreach (Match m in KvRx.Matches(raw))
        {
            var val = m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[3].Success ? m.Groups[3].Value
                : m.Groups[4].Value;
            map[m.Groups[1].Value] = val;
        }
        return map;
    }

    public static int TabIndex(string? name) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "console" or "0" or "history" => 0,
        "core" or "vision" or "model" or "models" or "live" or "1" => 1,
        "voice" or "audio" or "tts" or "mic" or "2" => 2,
        "input" or "lang" or "language" or "hotkey" or "hotkeys" or "stt" or "3" => 3,
        "memory" or "brain" or "todo" or "instructions" or "4" => 4,
        "scheduler" or "schedule" or "timers" or "5" => 5,
        "connectors" or "mcp" or "plugins" or "notifications" or "6" => 6,
        "appearance" or "theme" or "ui" or "glass" or "7" => 7,
        "system" or "updates" or "boot" or "8" => 8,
        _ => 1,
    };

    public static string BuildStatus(Settings s, bool micActive, bool liveActive, bool mutingOthers, int connectedConnectors)
    {
        var sb = new StringBuilder();
        sb.AppendLine("J.A.R.V.I.S Settings & Live State:");
        sb.AppendLine($"  Active: mic={(micActive ? "on" : "off")} | live={(liveActive ? "on" : "off")} | mute_others={(mutingOthers ? "on" : "off")} | connectors={connectedConnectors}");
        sb.AppendLine($"  Provider: {s.Model.Kind} | fast={s.Model.Model} | strong={s.Model.Strong}");
        sb.AppendLine($"  Vision: pictures={s.Pictures} | visual_critic={s.VisualCritic} | watch_mode={s.WatchModeEnabled} ({s.WatchIntervalMs}ms)");
        sb.AppendLine($"  Voice: tts_mode={s.TtsMode} | voice={s.TtsVoice} | uk_voice={s.TtsUkrainianVoice} | supertonic=v{s.SupertonicVoice}/s{s.SupertonicSteps} | speed={s.SpeechSpeed:0.00}x | mic_denoise={s.MicDenoiseEnabled} | comment_actions={s.CommentActions}");
        sb.AppendLine($"  Audio: auto_mute={s.AutoMuteMedia} | hardware_aec={s.HardwareAec} | wake_guard={s.WakeWordGuard} | call_auto_pause={s.CallAutoPause}");
        sb.AppendLine($"  Input/Lang: language={s.Language} | ui_language={s.UiLanguage} | voice_mode={s.VoiceMode} | wake_on_word={s.WakeOnWord} | auto_mic_on_boot={s.AutoMicOnBoot}");
        sb.AppendLine($"  Appearance: hud_theme={s.HudTheme} | transparency={s.UiTransparency}% | animations={s.UiAnimations} | hud_widget={s.ShowHudWidget}");
        sb.AppendLine($"  System: memory={s.MemoryEnabled} | clipboard_history={s.ClipboardHistoryEnabled} | timeline={s.TimelineEnabled} ({s.TimelineRetention}) | subtitle_translate={s.SubtitleTranslate} | remote_web={s.RemoteWebEnabled}:{s.RemoteWebPort} | widget_telemetry={s.WidgetShowTelemetry} | mcp={s.McpEnabled} | live_notifications={s.LiveNotifEnabled} ({s.LiveAlertsMode}) | boot_with_pc={s.BootWithPc} | asks={s.Asks}");
        sb.AppendLine($"  Gemini Live: model={s.LiveModel} | voice={s.LiveVoice} | video={s.LiveVideoEnabled} | budget=${s.LiveMonthlyBudgetUsd:0.##}/mo");
        sb.AppendLine($"  Multi-Seat: enabled={s.MultiSeatEnabled} | mode={s.MultiSeatMode} | pip={s.MultiSeatShowPip}");
        sb.Append($"  Spatial/Acoustic: os_control={s.SpatialOsControlEnabled} | eye_track={s.SpatialEyeTrackingEnabled} | acoustic={s.AcousticTriggersEnabled} (clap={s.AcousticDoubleClapAction}, snap={s.AcousticFingerSnapAction})");
        return sb.ToString();
    }

    public static ApplyResult ApplySettings(Settings s, Dictionary<string, string> map)
    {
        var changed = new List<string>();
        var unknown = new List<string>();
        bool appearance = false, uiLang = false, boot = false, model = false, widget = false, liveNotif = false, save = false;

        foreach (var (rawKey, val) in map)
        {
            var key = rawKey.Trim().ToLowerInvariant();
            var low = val.Trim().ToLowerInvariant();
            switch (key)
            {
                case "pictures":
                    if (low is "auto" or "on" or "off") { s.Pictures = low; save = true; changed.Add($"pictures={low}"); }
                    else unknown.Add($"pictures (use auto|on|off)");
                    break;
                case "visual_critic":
                    if (TryBool(low, out var vc)) { s.VisualCritic = vc; save = true; changed.Add($"visual_critic={vc}"); }
                    break;
                case "provider":
                    var kind = low switch
                    {
                        "antigravity" or "agy" or "gemini" => ModelKind.Antigravity,
                        "claude" or "claudecode" => ModelKind.Claude,
                        "codex" or "chatgpt" or "gpt" => ModelKind.ChatGpt,
                        "local" or "ollama" or "lmstudio" => ModelKind.Local,
                        "api" or "apikey" => ModelKind.Api,
                        _ => (ModelKind?)null,
                    };
                    if (kind is { } mk) { s.Model.Kind = mk; model = true; save = true; changed.Add($"provider={mk}"); }
                    else unknown.Add("provider (use antigravity|claude|codex|local|api)");
                    break;
                case "fast_model":
                    s.Model.Model = val.Trim(); model = true; save = true; changed.Add($"fast_model={s.Model.Model}");
                    break;
                case "strong_model":
                    s.Model.Strong = val.Trim(); model = true; save = true; changed.Add($"strong_model={s.Model.Strong}");
                    break;
                case "tts_mode":
                    if (low is "cloud" or "supertonic" or "pocket" or "kokoro" or "piper" or "elevenlabs" or "windows" or "off") { s.TtsMode = low; save = true; changed.Add($"tts_mode={low}"); }
                    else unknown.Add("tts_mode (use cloud|supertonic|pocket|kokoro|piper|elevenlabs|windows|off)");
                    break;
                case "supertonic_voice":
                    if (int.TryParse(low, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sv))
                    { s.SupertonicVoice = LocalVoiceProtocol.NormalizeSupertonicVoice(sv); save = true; changed.Add($"supertonic_voice={s.SupertonicVoice}"); }
                    break;
                case "supertonic_steps":
                    if (int.TryParse(low, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ss))
                    { s.SupertonicSteps = LocalVoiceProtocol.NormalizeSupertonicSteps(ss); save = true; changed.Add($"supertonic_steps={s.SupertonicSteps}"); }
                    break;
                case "speech_speed":
                    if (float.TryParse(low.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out var spd))
                    { s.SpeechSpeed = LocalVoiceProtocol.NormalizeSpeechSpeed(spd); save = true; changed.Add($"speech_speed={s.SpeechSpeed:0.00}x"); }
                    break;
                case "mic_denoise":
                    if (TryBool(low, out var md)) { s.MicDenoiseEnabled = md; save = true; changed.Add($"mic_denoise={md}"); }
                    break;
                case "kokoro":
                case "kokoro_enabled":
                    if (TryBool(low, out var ke)) { s.KokoroEnabled = ke; save = true; changed.Add($"kokoro={ke}"); }
                    break;
                case "kokoro_voice":
                    s.KokoroVoice = val.Trim(); save = true; changed.Add($"kokoro_voice={s.KokoroVoice}");
                    break;
                case "voice_lock":
                    if (TryBool(low, out var vl)) { s.VoiceLockEnabled = vl; save = true; changed.Add($"voice_lock={vl}"); }
                    break;
                case "tts_voice":
                    s.TtsVoice = val.Trim(); save = true; changed.Add($"tts_voice={s.TtsVoice}");
                    break;
                case "tts_uk_voice":
                    s.TtsUkrainianVoice = val.Trim(); save = true; changed.Add($"tts_uk_voice={s.TtsUkrainianVoice}");
                    break;
                case "comment_actions":
                    if (TryBool(low, out var ca)) { s.CommentActions = ca; save = true; changed.Add($"comment_actions={ca}"); }
                    break;
                case "auto_mute":
                    if (TryBool(low, out var am)) { s.AutoMuteMedia = am; save = true; changed.Add($"auto_mute={am}"); }
                    break;
                case "hardware_aec":
                    if (TryBool(low, out var ha)) { s.HardwareAec = ha; save = true; changed.Add($"hardware_aec={ha}"); }
                    break;
                case "wake_guard":
                    if (low is "auto" or "always" or "off") { s.WakeWordGuard = low; save = true; changed.Add($"wake_guard={low}"); }
                    else unknown.Add("wake_guard (use auto|always|off)");
                    break;
                case "call_auto_pause":
                    if (TryBool(low, out var cp)) { s.CallAutoPause = cp; save = true; changed.Add($"call_auto_pause={cp}"); }
                    break;
                case "language":
                    if (low is "auto" or "en" or "uk") { s.Language = low; save = true; changed.Add($"language={low}"); }
                    else unknown.Add("language (use auto|en|uk)");
                    break;
                case "ui_language":
                    if (low is "en" or "uk") { s.UiLanguage = low; uiLang = true; save = true; changed.Add($"ui_language={low}"); }
                    else unknown.Add("ui_language (use en|uk)");
                    break;
                case "voice_mode":
                    if (low is "toggle" or "hold") { s.VoiceMode = low; save = true; changed.Add($"voice_mode={low}"); }
                    else unknown.Add("voice_mode (use toggle|hold)");
                    break;
                case "wake_on_word":
                    if (TryBool(low, out var ww)) { s.WakeOnWord = ww; save = true; changed.Add($"wake_on_word={ww}"); }
                    break;
                case "auto_mic_on_boot":
                    if (TryBool(low, out var amb)) { s.AutoMicOnBoot = amb; save = true; changed.Add($"auto_mic_on_boot={amb}"); }
                    break;
                case "watch_mode":
                    if (TryBool(low, out var wm)) { s.WatchModeEnabled = wm; save = true; changed.Add($"watch_mode={wm}"); }
                    break;
                case "watch_interval":
                    if (int.TryParse(low, NumberStyles.Integer, CultureInfo.InvariantCulture, out var wi))
                    { s.WatchIntervalMs = Math.Clamp(wi, 800, 5000); save = true; changed.Add($"watch_interval={s.WatchIntervalMs}"); }
                    break;
                case "memory":
                    if (TryBool(low, out var mem)) { s.MemoryEnabled = mem; save = true; changed.Add($"memory={mem}"); }
                    break;
                case "clipboard_history":
                    if (TryBool(low, out var ch)) { s.ClipboardHistoryEnabled = ch; save = true; changed.Add($"clipboard_history={ch}"); }
                    break;
                case "timeline":
                    if (TryBool(low, out var tl)) { s.TimelineEnabled = tl; save = true; changed.Add($"timeline={tl}"); }
                    break;
                case "timeline_retention":
                    if (low is "24h" or "72h" or "7d") { s.TimelineRetention = low; save = true; changed.Add($"timeline_retention={low}"); }
                    else unknown.Add("timeline_retention (use 24h|72h|7d)");
                    break;
                case "subtitle_translate":
                    if (low is "off" or "to_uk" or "to_en") { s.SubtitleTranslate = low; save = true; changed.Add($"subtitle_translate={low}"); }
                    else unknown.Add("subtitle_translate (use off|to_uk|to_en)");
                    break;
                case "remote_web":
                    if (TryBool(low, out var rw)) { s.RemoteWebEnabled = rw; save = true; changed.Add($"remote_web={rw}"); }
                    break;
                case "widget_telemetry":
                    if (TryBool(low, out var wt)) { s.WidgetShowTelemetry = wt; widget = true; save = true; changed.Add($"widget_telemetry={wt}"); }
                    break;
                case "transparency":
                    if (int.TryParse(low.TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tr))
                    { s.UiTransparency = Math.Clamp(tr, 0, 100); appearance = true; save = true; changed.Add($"transparency={s.UiTransparency}%"); }
                    break;
                case "animations":
                    if (TryBool(low, out var an)) { s.UiAnimations = an; appearance = true; save = true; changed.Add($"animations={an}"); }
                    break;
                case "hud_theme":
                    if (low is "stark" or "gold" or "cyan" or "emerald") { s.HudTheme = low; appearance = true; save = true; changed.Add($"hud_theme={low}"); }
                    else unknown.Add("hud_theme (use stark|gold|cyan|emerald)");
                    break;
                case "boot_with_pc":
                    if (TryBool(low, out var bw)) { s.BootWithPc = bw; boot = true; save = true; changed.Add($"boot_with_pc={bw}"); }
                    break;
                case "mcp":
                    if (TryBool(low, out var mc)) { s.McpEnabled = mc; save = true; changed.Add($"mcp={mc}"); }
                    break;
                case "live_notifications":
                    if (TryBool(low, out var ln)) { s.LiveNotifEnabled = ln; liveNotif = true; save = true; changed.Add($"live_notifications={ln}"); }
                    break;
                case "live_alerts":
                    if (low is "off" or "messages" or "all") { s.LiveAlertsMode = low; save = true; changed.Add($"live_alerts={low}"); }
                    else unknown.Add("live_alerts (use off|messages|all)");
                    break;
                case "hud_widget":
                    if (TryBool(low, out var hw)) { s.ShowHudWidget = hw; widget = true; save = true; changed.Add($"hud_widget={hw}"); }
                    break;
                case "live_model":
                    if (low is GeminiLiveClient.Live1Model or GeminiLiveClient.Duplex1Model) { s.LiveModel = low; save = true; changed.Add($"live_model={low}"); }
                    else unknown.Add($"live_model (use {GeminiLiveClient.Live1Model}|{GeminiLiveClient.Duplex1Model})");
                    break;
                case "live_voice":
                    s.LiveVoice = val.Trim(); save = true; changed.Add($"live_voice={s.LiveVoice}");
                    break;
                case "live_video":
                    if (TryBool(low, out var lv)) { s.LiveVideoEnabled = lv; save = true; changed.Add($"live_video={lv}"); }
                    break;
                case "live_duplex_style":
                    if (low is GeminiLiveClient.DuplexStyleCalm or GeminiLiveClient.DuplexStyleActive or GeminiLiveClient.DuplexStyleSparring)
                    { s.LiveDuplexStyle = low; save = true; changed.Add($"live_duplex_style={low}"); }
                    else unknown.Add("live_duplex_style (use calm|active|sparring)");
                    break;
                case "live_high_res_video":
                    if (TryBool(low, out var lhr)) { s.LiveHighResVideo = lhr; save = true; changed.Add($"live_high_res_video={lhr}"); }
                    break;
                case "spatial_os_control":
                    if (TryBool(low, out var soc)) { s.SpatialOsControlEnabled = soc; appearance = true; save = true; changed.Add($"spatial_os_control={soc}"); }
                    break;
                case "spatial_eye_tracking":
                    if (TryBool(low, out var setr)) { s.SpatialEyeTrackingEnabled = setr; appearance = true; save = true; changed.Add($"spatial_eye_tracking={setr}"); }
                    break;
                case "acoustic_triggers":
                    if (TryBool(low, out var actr)) { s.AcousticTriggersEnabled = actr; save = true; changed.Add($"acoustic_triggers={actr}"); }
                    break;
                case "double_clap_action":
                    s.AcousticDoubleClapAction = AcousticActions.Normalize(low, s.AcousticDoubleClapAction);
                    save = true;
                    changed.Add($"double_clap_action={s.AcousticDoubleClapAction}");
                    break;
                case "finger_snap_action":
                    s.AcousticFingerSnapAction = AcousticActions.Normalize(low, s.AcousticFingerSnapAction);
                    save = true;
                    changed.Add($"finger_snap_action={s.AcousticFingerSnapAction}");
                    break;
                case "live_budget":
                    if (double.TryParse(low.TrimStart('$'), NumberStyles.Float, CultureInfo.InvariantCulture, out var lb))
                    { s.LiveMonthlyBudgetUsd = Math.Clamp(lb, 0.5, 500.0); save = true; changed.Add($"live_budget=${s.LiveMonthlyBudgetUsd:0.##}"); }
                    break;
                case "asks":
                    if (TryBool(low, out var ak)) { s.Asks = ak; save = true; changed.Add($"asks={ak}"); }
                    break;
                case "multi_seat":
                    if (TryBool(low, out var ms)) { s.MultiSeatEnabled = ms; save = true; changed.Add($"multi_seat={ms}"); }
                    break;
                case "multi_seat_mode":
                    if (low is "auto" or "background" or "bg" or "uia" or "child" or "seat" or "rdp")
                    {
                        s.MultiSeatMode = MultiSeatProtocol.NormalizeMode(low);
                        save = true;
                        changed.Add($"multi_seat_mode={s.MultiSeatMode}");
                    }
                    else unknown.Add("multi_seat_mode (use auto|background|child)");
                    break;
                case "multi_seat_pip":
                    if (TryBool(low, out var msp)) { s.MultiSeatShowPip = msp; save = true; changed.Add($"multi_seat_pip={msp}"); }
                    break;
                default:
                    unknown.Add(rawKey);
                    break;
            }
        }

        return new ApplyResult(changed, unknown, appearance, uiLang, boot, model, widget, liveNotif, save);
    }

    private static bool TryBool(string low, out bool value)
    {
        if (low is "true" or "on" or "yes" or "1" or "enable" or "enabled") { value = true; return true; }
        if (low is "false" or "off" or "no" or "0" or "disable" or "disabled") { value = false; return true; }
        value = false;
        return false;
    }

    private static readonly Regex SecretPatterns = new(
        @"(AIza[0-9A-Za-z\-_]{20,}|sk-[0-9A-Za-z\-_]{16,}|(xi-api-key|x-goog-api-key|authorization)\s*[:=]\s*\S+|bearer\s+[0-9A-Za-z\.\-_]+|([?&](?:pair|token|auth_token|key)=)[^&\s""']+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string RedactSecrets(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return SecretPatterns.Replace(text, m =>
        {
            if (m.Groups[4].Success) return m.Groups[4].Value + "[redacted]";
            if (m.Groups[2].Success) return m.Groups[2].Value + ": [redacted]";
            return "[redacted]";
        });
    }

    public static string BuildLogsReport(int lines = 80, string? filter = null)
    {
        var take = Math.Clamp(lines, 10, 200);
        var logPath = Path.Combine(Settings.LocalFolder, "logs", "app.log");
        if (!File.Exists(logPath))
            return $"No log file found at {logPath}.";

        try
        {
            var collected = ReadTailLines(logPath, 600);
            IEnumerable<string> seq = collected;
            if (!string.IsNullOrWhiteSpace(filter))
            {
                var flt = filter.Trim();
                seq = seq.Where(l => l.Contains(flt, StringComparison.OrdinalIgnoreCase));
            }
            var finalLines = seq.TakeLast(take).ToList();
            if (finalLines.Count == 0)
                return string.IsNullOrWhiteSpace(filter) ? "Log file is empty." : $"No log lines matched '{filter}'.";

            var output = RedactSecrets(string.Join("\n", finalLines));
            if (output.Length > 5500)
                output = "...(truncated)\n" + output[^5480..];
            return $"app.log ({finalLines.Count} line(s)):\n{output}";
        }
        catch (Exception e)
        {
            return $"Failed reading app.log: {e.Message}";
        }
    }

    public static string BuildDiagnosticsReport(
        Settings s,
        bool micActive,
        bool liveActive,
        int connectedConnectors,
        string brainStatus,
        string? activeCallApp,
        string? hooksProblem,
        string? latencySummary = null)
    {
        var ver = typeof(JarvisControlBridge).Assembly.GetName().Version?.ToString() ?? "unknown";
        var sb = new StringBuilder();
        sb.AppendLine($"J.A.R.V.I.S v{ver} Diagnostics");
        sb.AppendLine($"OS: {Environment.OSVersion} | X64={Environment.Is64BitOperatingSystem} | Cores={Environment.ProcessorCount}");
        sb.AppendLine($"Core: {s.Model.Kind} ({s.Model.Model} / {s.Model.Strong}) | {brainStatus}");
        sb.AppendLine($"Mic: active={micActive} | mode={s.VoiceMode} | aec={s.HardwareAec} | wake={s.WakeOnWord} | callApp={activeCallApp ?? "none"}");
        sb.AppendLine($"Hooks: {hooksProblem ?? "OK"}");
        sb.AppendLine($"Voice: tts={s.TtsMode} | kokoro={s.KokoroEnabled} ({s.KokoroVoice}) | supertonic=v{s.SupertonicVoice}/s{s.SupertonicSteps} | speed={s.SpeechSpeed:0.00}x | denoise={s.MicDenoiseEnabled} | elevenlabs_model={s.ElevenLabsModel} | voice_lock={s.VoiceLockEnabled}");
        sb.AppendLine($"Vision Live: active={liveActive} | model={s.LiveModel} | voice={s.LiveVoice} | duplex={s.LiveDuplexStyle} | hd720={s.LiveHighResVideo} | decision_sidecar={s.LiveDecisionSidecar}");
        sb.AppendLine($"Spatial/Acoustic: os_control={s.SpatialOsControlEnabled} | eye_track={s.SpatialEyeTrackingEnabled} | acoustic={s.AcousticTriggersEnabled} (clap={s.AcousticDoubleClapAction}, snap={s.AcousticFingerSnapAction})");
        sb.AppendLine($"Multi-Seat: enabled={s.MultiSeatEnabled} | mode={s.MultiSeatMode} | pip={s.MultiSeatShowPip}");
        sb.AppendLine($"Connectors: {connectedConnectors} | RemoteWeb={s.RemoteWebEnabled}:{s.RemoteWebPort} | Tailscale={s.TailscaleHttpsEnabled} | Timeline={s.TimelineEnabled} | Semantic={s.SemanticSearchEnabled}");
        if (!string.IsNullOrWhiteSpace(latencySummary))
            sb.AppendLine($"Latency: {latencySummary}");

        var logPath = Path.Combine(Settings.LocalFolder, "logs", "app.log");
        if (File.Exists(logPath))
        {
            var errs = ReadTailLines(logPath, 500)
                .Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("fail", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("exception", StringComparison.OrdinalIgnoreCase))
                .TakeLast(15)
                .ToList();
            sb.AppendLine(errs.Count == 0
                ? "Recent Errors: none found in last 500 log lines."
                : "Recent Errors:\n" + RedactSecrets(string.Join("\n", errs)));
        }
        return sb.ToString();
    }

    public static string ReadSourceSafe(string? file, string? query, int startLine = 1, int maxLines = 120)
    {
        var root = FindRepoRoot();
        if (root is null)
            return "JARVIS source directory was not found on this machine (install runs as a packaged binary).";

        var allowedDirs = new[]
        {
            Path.GetFullPath(Path.Combine(root, "windows", "src")),
            Path.GetFullPath(Path.Combine(root, "macos", "Sources")),
        }.Where(Directory.Exists).ToArray();

        if (!string.IsNullOrWhiteSpace(query))
        {
            var hits = new List<string>();
            var q = query.Trim();
            foreach (var dir in allowedDirs)
            {
                foreach (var path in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                {
                    if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                        && !path.EndsWith(".swift", StringComparison.OrdinalIgnoreCase)
                        && !path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (IsBlockedSourceFile(path)) continue;
                    string[] rows;
                    try { rows = File.ReadAllLines(path); } catch { continue; }
                    for (int i = 0; i < rows.Length; i++)
                    {
                        if (rows[i].Contains(q, StringComparison.OrdinalIgnoreCase))
                        {
                            var rel = Path.GetRelativePath(root, path);
                            hits.Add($"{rel}:{i + 1}: {rows[i].Trim()}");
                            if (hits.Count >= 40) break;
                        }
                    }
                    if (hits.Count >= 40) break;
                }
                if (hits.Count >= 40) break;
            }
            if (hits.Count == 0) return $"No source matches for '{q}'.";
            var res = RedactSecrets(string.Join("\n", hits));
            return res.Length > 5800 ? res[..5800] + "\n...(truncated)" : res;
        }

        if (string.IsNullOrWhiteSpace(file))
            return "Specify file=<name or relative path> (optional lines=start-end) OR query=<keyword>.";

        var reqFile = file.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (reqFile.Contains("..", StringComparison.Ordinal) || IsBlockedSourceFile(reqFile))
            return "Blocked invalid or sensitive file path.";

        string? matched = null;
        var rootFull = Path.GetFullPath(root);
        var direct = Path.GetFullPath(Path.Combine(rootFull, reqFile));
        if (File.Exists(direct) && allowedDirs.Any(d => direct.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            matched = direct;
        }
        else
        {
            var leaf = Path.GetFileName(reqFile);
            foreach (var dir in allowedDirs)
            {
                matched = Directory.EnumerateFiles(dir, leaf, SearchOption.AllDirectories)
                    .FirstOrDefault(p => !IsBlockedSourceFile(p));
                if (matched is not null) break;
            }
        }

        if (matched is null || IsBlockedSourceFile(matched))
            return $"Source file '{file}' not found under windows/src or macos/Sources.";

        var allLines = File.ReadAllLines(matched);
        var start = Math.Clamp(startLine, 1, Math.Max(1, allLines.Length));
        var count = Math.Clamp(maxLines, 1, 120);
        var end = Math.Min(allLines.Length, start + count - 1);
        var relPath = Path.GetRelativePath(rootFull, matched);
        var sb = new StringBuilder();
        sb.AppendLine($"{relPath} (lines {start}-{end} of {allLines.Length}):");
        for (int i = start - 1; i < end; i++)
        {
            sb.AppendLine($"{i + 1,4}: {allLines[i]}");
            if (sb.Length > 5800) { sb.AppendLine("...(truncated)"); break; }
        }
        return RedactSecrets(sb.ToString());
    }

    private static bool IsBlockedSourceFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".env", StringComparison.OrdinalIgnoreCase)
               || name.Contains("secret", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "JARVIS.Windows.slnx"))
                || Directory.Exists(Path.Combine(dir.FullName, "windows", "src")))
                return dir.FullName;
            dir = dir.Parent;
        }
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "scratch", "JARVIS");
        return Directory.Exists(Path.Combine(fallback, "windows", "src")) ? fallback : null;
    }

    private static List<string> ReadTailLines(string path, int maxLines)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var readLen = (int)Math.Min(fs.Length, 192 * 1024);
        if (fs.Length > readLen) fs.Seek(-readLen, SeekOrigin.End);
        using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var lines = new List<string>();
        while (sr.ReadLine() is { } line)
            lines.Add(line);
        if (lines.Count > maxLines)
            return lines.GetRange(lines.Count - maxLines, maxLines);
        return lines;
    }
}
