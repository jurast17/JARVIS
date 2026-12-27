using System.Globalization;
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
        sb.AppendLine($"  Voice: tts_mode={s.TtsMode} | voice={s.TtsVoice} | uk_voice={s.TtsUkrainianVoice} | comment_actions={s.CommentActions}");
        sb.AppendLine($"  Audio: auto_mute={s.AutoMuteMedia} | hardware_aec={s.HardwareAec} | wake_guard={s.WakeWordGuard} | call_auto_pause={s.CallAutoPause}");
        sb.AppendLine($"  Input/Lang: language={s.Language} | ui_language={s.UiLanguage} | voice_mode={s.VoiceMode} | wake_on_word={s.WakeOnWord} | auto_mic_on_boot={s.AutoMicOnBoot}");
        sb.AppendLine($"  Appearance: hud_theme={s.HudTheme} | transparency={s.UiTransparency}% | animations={s.UiAnimations} | hud_widget={s.ShowHudWidget}");
        sb.AppendLine($"  System: memory={s.MemoryEnabled} | clipboard_history={s.ClipboardHistoryEnabled} | timeline={s.TimelineEnabled} ({s.TimelineRetention}) | subtitle_translate={s.SubtitleTranslate} | remote_web={s.RemoteWebEnabled}:{s.RemoteWebPort} | widget_telemetry={s.WidgetShowTelemetry} | mcp={s.McpEnabled} | live_notifications={s.LiveNotifEnabled} ({s.LiveAlertsMode}) | boot_with_pc={s.BootWithPc} | asks={s.Asks}");
        sb.Append($"  Gemini Live: model={s.LiveModel} | voice={s.LiveVoice} | video={s.LiveVideoEnabled} | budget=${s.LiveMonthlyBudgetUsd:0.##}/mo");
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
                    if (low is "cloud" or "kokoro" or "piper" or "windows" or "off") { s.TtsMode = low; save = true; changed.Add($"tts_mode={low}"); }
                    else unknown.Add("tts_mode (use cloud|kokoro|piper|windows|off)");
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
                case "live_budget":
                    if (double.TryParse(low.TrimStart('$'), NumberStyles.Float, CultureInfo.InvariantCulture, out var lb))
                    { s.LiveMonthlyBudgetUsd = Math.Clamp(lb, 0.5, 500.0); save = true; changed.Add($"live_budget=${s.LiveMonthlyBudgetUsd:0.##}"); }
                    break;
                case "asks":
                    if (TryBool(low, out var ak)) { s.Asks = ak; save = true; changed.Add($"asks={ak}"); }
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
}
