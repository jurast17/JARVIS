using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>
/// Zero-latency EN+UA intent and active-process selector that injects compact schemas
/// for only the 0–2 relevant <c>apptool</c> domains (or specialist GUI cards) at the tail of each turn,
/// keeping the static system prompt cache-stable and slim.
/// </summary>
public static class IntentToolSelector
{
    private const RegexOptions RxOpts = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled;

    private sealed record DomainRule(
        string Key,
        string Card,
        Regex RequestRx,
        string[] Exes,
        Regex? TitleRx,
        bool IsSpecialist = false);

    /// <summary>All 24 native <c>apptool</c> domain identifiers.</summary>
    public static readonly IReadOnlyList<string> AllDomains = new[]
    {
        "photo", "video", "3d", "draw", "office", "ai", "game", "web", "audio", "dev", "files",
        "jarvis", "knowledge", "clipboard", "workflow", "browser", "undo", "meeting", "timeline",
        "translate", "subtitles", "system", "automation", "seat",
    };

    /// <summary>Specialist GUI cards injected only when visual drawing, overlay annotation, watch mode, or held inputs apply.</summary>
    public static readonly IReadOnlyList<string> SpecialistDomains = new[]
    {
        "canvas", "sketch", "watch", "holdkey",
    };

    /// <summary>Compact 1-line index embedded in the immutable Tier-1 system prompt.</summary>
    public const string DomainDirectoryLine =
        "Native domains (apptool <domain> <action> \"args\"; run apptool <domain> presets or discover_tools \"<query>\" for syntax): " +
        "photo, video, 3d, draw, office, ai, game, web, audio, dev, files, jarvis, knowledge, clipboard, workflow, browser, undo, meeting, timeline, translate, subtitles, system, automation, seat.";

    // Requests that are purely trivial OS/chat commands should NOT pull in active-app domain cards by exe alone.
    private static readonly Regex TrivialNoDomainRx = new(
        @"^(?:open\s+\S+|close\s+(?:tab|window)|what\s+time|what\s+date|weather|котра\s+година|яка\s+погода|відкрий\s+\S+|закрий\s+вікно|стоп|stop|mute|unmute)\b",
        RxOpts);

    // Explicit on-screen overlay cues that should prefer `sketch` over `draw` unless an art app/vector tool is requested.
    private static readonly Regex OnScreenOverlayRx = new(
        @"\b(on[\s-]?screen|overlay|highlight|underline|circle\s+(?:this|that|the)|annotate|callout|arrow\s+to|marker|point\s+out|clear\s+(?:highlights|annotations|sketches|drawings))\b|на\s+екран|підсвіт|підкресл|обвед|познач\s+на|стрілк[ую]\s+на|прибери\s+підсвітк",
        RxOpts);

    private static readonly Regex InAppArtExplicitRx = new(
        @"\b(paint|mspaint|photoshop|illustrator|inkscape|krita|canva|svg|vector|palette|swatch|brushstroke|oil\s+paint|watercolor|banner|logo|badge)\b|у\s+пейнт|в\s+пейнт|фотошоп|ілюстратор|вектор|палітр|банер|логотип",
        RxOpts);

    private static readonly DomainRule[] Rules = BuildRules();
    private static readonly Dictionary<string, DomainRule> ByKey = Rules.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the exact compact tool card for a single domain or specialist key, or null if unknown.</summary>
    public static string? GetDomainCard(string? domain) =>
        !string.IsNullOrWhiteSpace(domain) && ByKey.TryGetValue(domain.Trim(), out var rule) ? rule.Card : null;

    /// <summary>Returns the ordered keys (0..<paramref name="maxDomains"/>) matched for the request and active window.</summary>
    public static IReadOnlyList<string> MatchDomains(string? userRequest, string? activeExe, string? activeTitle, int maxDomains = 2)
    {
        if (maxDomains <= 0) return Array.Empty<string>();
        var req = (userRequest ?? "").Trim();
        var exe = Desktop.FileName(activeExe ?? "").ToLowerInvariant();
        var title = (activeTitle ?? "").Trim();

        bool hasReq = req.Length > 0;
        bool trivialReq = hasReq && TrivialNoDomainRx.IsMatch(req);
        bool onScreenOverlay = hasReq && OnScreenOverlayRx.IsMatch(req);
        bool explicitArtApp = hasReq && InAppArtExplicitRx.IsMatch(req);

        var scored = new List<(string Key, int Score, bool RequestMatched, int Order)>();

        for (int i = 0; i < Rules.Length; i++)
        {
            var r = Rules[i];
            int score = 0;
            bool reqHit = false;

            if (hasReq && r.RequestRx.IsMatch(req))
            {
                reqHit = true;
                var matches = r.RequestRx.Matches(req);
                score += 10 + Math.Min(matches.Count - 1, 3) * 3;
            }

            bool exeHit = exe.Length > 0 && MatchesExe(exe, r.Exes);
            bool titleHit = title.Length > 0 && r.TitleRx is not null && r.TitleRx.IsMatch(title);

            if (exeHit)
                score += reqHit ? 4 : (!trivialReq ? 4 : 0);
            if (titleHit)
                score += reqHit ? 3 : (!trivialReq ? 3 : 0);

            // Prevent on-screen overlay annotations from pulling in Paint/Illustrator (`draw`/`canvas`) unless explicitly requested.
            if (onScreenOverlay && !explicitArtApp && r.Key is "draw" or "canvas")
                score -= 10;
            if (onScreenOverlay && r.Key == "sketch")
                score += 6;

            if (score > 0)
                scored.Add((r.Key, score, reqHit, i));
        }

        if (scored.Count == 0) return Array.Empty<string>();

        // If any rule matched the user's explicit request text, prefer explicit matches over pure background-app context.
        bool anyReqHit = scored.Any(s => s.RequestMatched);
        if (anyReqHit)
        {
            return scored
                .Where(s => s.RequestMatched)
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.Order)
                .Take(maxDomains)
                .Select(s => s.Key)
                .ToList();
        }

        // Pure active-window fallback: inject at most 1 contextual card so idle/generic windows never bloat turns.
        int fallbackCap = Math.Min(1, maxDomains);
        return scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Order)
            .Take(fallbackCap)
            .Select(s => s.Key)
            .ToList();
    }

    /// <summary>
    /// Selects compact command schemas ONLY for the 0–2 matching domains (~150–350 tokens).
    /// Returns empty string when no specialized domain card is needed.
    /// </summary>
    public static string SelectToolCards(string userRequest, string activeExe, string activeTitle, int maxDomains = 2)
    {
        var keys = MatchDomains(userRequest, activeExe, activeTitle, maxDomains);
        if (keys.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var k in keys)
        {
            if (!ByKey.TryGetValue(k, out var rule)) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(rule.Card);
        }
        return sb.ToString();
    }

    /// <summary>Zero-latency local search across all 23 domain cards + 4 specialist cards (used by <c>discover_tools</c>).</summary>
    public static string SearchCards(string? query, int maxDomains = 3)
    {
        if (string.IsNullOrWhiteSpace(query) || maxDomains <= 0) return "";
        var q = query.Trim();

        // Direct exact domain match first (e.g. discover_tools "photo" or discover_tools "video").
        if (ByKey.TryGetValue(q, out var exact))
            return exact.Card;

        var matched = MatchDomains(q, "", "", maxDomains);
        if (matched.Count > 0)
            return string.Join("\n", matched.Select(k => ByKey[k].Card));

        // Token fallback against domain keys and card contents.
        var tokens = Regex.Matches(q.ToLowerInvariant(), @"[\p{L}\p{N}_-]{2,}")
            .Select(m => m.Value)
            .Distinct()
            .ToList();
        if (tokens.Count == 0) return "";

        var ranked = Rules
            .Select(r =>
            {
                int hits = 0;
                foreach (var t in tokens)
                {
                    if (r.Key.Contains(t, StringComparison.OrdinalIgnoreCase)) hits += 4;
                    if (r.Card.Contains(t, StringComparison.OrdinalIgnoreCase)) hits += 1;
                }
                return (r, hits);
            })
            .Where(x => x.hits > 0)
            .OrderByDescending(x => x.hits)
            .Take(maxDomains)
            .Select(x => x.r.Card)
            .ToList();

        return ranked.Count == 0 ? "" : string.Join("\n", ranked);
    }

    private static bool MatchesExe(string exe, string[] patterns)
    {
        foreach (var p in patterns)
        {
            if (p.EndsWith('*'))
            {
                var prefix = p[..^1];
                if (exe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (exe.Equals(p, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static DomainRule[] BuildRules() => new[]
    {
        new DomainRule(
            "photo",
            "[photo] Prefer apptool photo <action> \"args\" (instant COM/XMP/pixel, single undo) or mcp \"photoshop\" over manual sliders. " +
            "Syntax: apptool photo info | camera_raw \"exposure=0.3 contrast=15\" | freq_sep \"radius=5\" | dodge_burn | " +
            "grade \"portrait|cinematic|editorial|vivid|matte_film|bw_dramatic|clean_studio\" | adjust \"curves|levels|hue_sat|color_balance|vibrance|bw\" | " +
            "layer \"new|duplicate|stamp_visible|smart_object|mask|invert_mask|opacity|blend|select|toggle|delete\" | export | " +
            "xmp \"path=C:\\photo.dng preset=cinematic\" | retouch \"path=C:\\photo.jpg preset=portrait\" | presets | jsx.",
            new Regex(@"\b(photo|photos|photoshop|lightroom|photopea|gimp|affinity\s*photo|retouch|camera\s*raw|freq_?sep|frequency\s*separation|dodge\s*(?:and|&)?\s*burn|color\s*grade|grading|exposure|contrast|vibrance|saturation|curves|levels|hue|xmp|dng|raw\s+photo|psd|skin\s*retouch|layer\s*mask|smart\s*object)\b|фотошоп|лайтрум|ретуш|фотограф|кольорокорекц|експозиц|контраст|шар\s+фото|маск[ау]\s+шар", RxOpts),
            new[] { "photoshop.exe", "photoshopbeta.exe", "lightroom.exe", "lightroomcc.exe", "affinityphoto*", "gimp*", "paintdotnet.exe", "darktable.exe", "rawtherapee.exe" },
            new Regex(@"\b(photoshop|lightroom|photopea|affinity\s*photo|gimp)\b", RxOpts)),

        new DomainRule(
            "video",
            "[video] Prefer mcp \"capcut\"|\"after-effects\"|\"premiere-pro\" for live NLE edits and apptool video <action> \"args\" for instant FFmpeg/timeline workflows. " +
            "Syntax: apptool video probe \"path=C:\\clip.mp4\" | trim | cut_silence \"path=... mode=video\" | scene_detect | reframe \"path=... aspect=9:16\" | " +
            "proxy | normalize | extract_audio | thumbnail | gif | concat | srt | edl | capcut_drafts | capcut_info | ae_expr \"bounce\" | ae_render | resolve_info | resolve_markers | resolve_render.",
            new Regex(@"\b(video|capcut|premiere|after\s*effects|afterfx|davinci|resolve|ffmpeg|cut\s*silence|reframe|9:16|16:9|timeline\s*clip|scene\s*detect|extract\s*audio|video\s*proxy|ae\s*expr|expression|edl|srt\s*file|concat\s*video|make\s+a?\s*gif|trim\s*video|compress\s*video|convert\s*video|clip\.mp4|\.mp4|\.mov|\.mkv)\b|відео|капкат|прем['’]?єр|афтер\s*ефект|давінчі|виріж\s+тиш|обріж\s+відео|стисн[иі]\s+відео|конвертуй\s+відео|переформатуй\s+відео|монтаж", RxOpts),
            new[] { "capcut.exe", "afterfx.exe", "adobe premiere pro.exe", "resolve.exe", "kdenlive.exe", "shotcut.exe", "clipchamp.exe" },
            new Regex(@"\b(capcut|after\s*effects|premiere\s*pro|davinci\s*resolve)\b", RxOpts)),

        new DomainRule(
            "3d",
            "[3d] Prefer mcp \"blender\"|\"cad\"|\"tripo\" for live 3D/CAD/AI-3D and apptool 3d <action> \"args\" for instant mesh/headless/engine tasks. " +
            "Syntax: apptool 3d inspect \"path=C:\\part.stl\" | blender_convert \"path=C:\\a.blend to=glb\" | blender_render | blender_py | blender_recipes | " +
            "openscad | cad_template | unity_info \"path=C:\\MyGame\" | unity_package | unity_script | unity_batch | unreal_info \"path=C:\\MyUE\" | unreal_py | presets.",
            new Regex(@"\b(3d|blender|bpy|\.blend|\.stl|\.obj|\.glb|\.gltf|\.step|\.stp|openscad|cad|solidworks|fusion\s*360|autocad|freecad|kicad|pcb|schematic|tripo|unity|unreal|ue5|mesh|viewport|uproject)\b|блендер|3д|меш|кресленн|сапр|юніті|анріал|схем[ау]\s+kicad|плат[ау]\s+kicad", RxOpts),
            new[] { "blender.exe", "unity.exe", "unrealeditor.exe", "ue4editor.exe", "kicad.exe", "eeschema.exe", "pcbnew.exe", "openscad.exe", "freecad.exe", "fusion360.exe", "sldworks.exe", "acad.exe", "rhino.exe" },
            new Regex(@"\b(blender|unity|unreal|kicad|openscad|freecad)\b|редактор\s+(?:схем|плат)", RxOpts)),

        new DomainRule(
            "draw",
            "[draw] Prefer mcp \"canva\" for Canva and apptool draw <action> \"args\" for Illustrator COM, SVG, palettes, raster art & brushstroke painting. " +
            "Syntax: apptool draw palette_swatch \"color=#00D4FF harmony=triadic\" | svg_info | svg_recolor | svg_clean | svg_create \"template=badge title=JARVIS\" | " +
            "canvas_render \"width=1280 height=720 bg=#0B1020 title=Banner\" | paint_image \"path=C:\\ref.jpg style=oil clipboard=true\" | " +
            "paint_live \"path=C:\\ref.jpg style=sketch strokes=220\" | inkscape_export | ai_info | ai_shape | ai_trace | ai_export | ai_jsx | presets.",
            new Regex(@"\b(svg|vector|illustrator|inkscape|canva|figma|krita|mspaint|paint\s+(?:a|an|the|in|image|picture|oil|watercolor|portrait)|draw\s+(?:a|an|the|in\s+paint)|brushstroke|palette|color\s*harmony|swatch|banner|poster|badge|logo|artcraft|canvas_render|paint_image|paint_live)\b|вектор|ілюстратор|канва|фігма|палітр|намалюй\s+(?:в|у)\s+пейнт|намалюй\s+(?:портрет|картин|коня|кішку|пейзаж|лого|банер)|олійн|акварел|пензл", RxOpts),
            new[] { "mspaint.exe", "illustrator.exe", "inkscape.exe", "krita.exe", "canva.exe", "figma.exe", "artcraft*", "affinitydesigner*" },
            new Regex(@"\b(paint|illustrator|inkscape|krita|canva|figma|artcraft)\b", RxOpts)),

        new DomainRule(
            "office",
            "[office] Prefer mcp \"notion\"|\"gdocs\"|\"gsheets\"|\"gslides\"|\"gdrive\"|\"obsidian\" for cloud docs and apptool office <action> \"args\" for local OpenXML/COM/PDF/Obsidian. " +
            "Syntax: apptool office docx_read \"path=C:\\doc.docx\" | docx_create | xlsx_read | xlsx_create \"out=C:\\budget.xlsx rows=\\\"Item,Cost;A,10;Total,=SUM(B2:B2)\\\"\" | " +
            "pptx_read | pptx_create | csv_to_md | csv_to_xlsx | vault_search | vault_daily | word_read | word_insert | word_replace | word_export_pdf | " +
            "excel_info | excel_read \"range=A1:E20\" | excel_write | excel_export_pdf | ppt_info | ppt_add_slide \"title=Summary bullets=Point 1;Point 2\" | ppt_export_pdf | office_pdf | presets.",
            new Regex(@"\b(docx|xlsx|pptx|word\s+doc|microsoft\s+word|excel|spreadsheet|powerpoint|slide\s*deck|presentation|csv\s+to|export\s+(?:to\s+)?pdf|obsidian|vault|daily\s*note|notion|google\s*(?:docs|sheets|slides)|table\s+in\s+excel|budget\.xlsx)\b|документ|ворд|ексель|таблиц[яюі]|презентац|слайд|обсідіан|ноушн|експорт\s+в\s+pdf|пдф", RxOpts),
            new[] { "winword.exe", "excel.exe", "powerpnt.exe", "obsidian.exe", "soffice.bin", "soffice.exe", "swriter.exe", "scalc.exe", "simpress.exe" },
            new Regex(@"\b(word|excel|powerpoint|obsidian|notion|google\s*(?:docs|sheets|slides))\b", RxOpts)),

        new DomainRule(
            "ai",
            "[ai] Prefer apptool ai <action> \"args\" or mcp \"google-flow\"|\"higgsfield\"|\"elevenlabs\"|\"kling-ai\"|\"cardboard\" over web UIs; chain saved JARVIS Studio files into creative apps. " +
            "Syntax: apptool ai status | route \"modality=video\" | craft_prompt \"kind=video subject=...\" | generate \"provider=auto kind=video prompt=...\" | recent | download.",
            new Regex(@"\b(generate\s+(?:an?\s+)?(?:ai\s+)?(?:image|video|voice|voiceover|music|sfx|song|track)|google\s*flow|nano\s*banana|veo\s*3|omni\s*flash|higgsfield|genjutsu|elevenlabs|eleven\s*labs|kling\s*ai|cardboard|lyria|ai\s+studio|craft\s*prompt|voice\s*clone|text\s+to\s+(?:image|video|speech))\b|згенеруй\s+(?:відео|картинк|зображен|музик|озвуч|голос|трек)|нано\s*банан|вео|хігсфілд|клінг|озвучк", RxOpts),
            Array.Empty<string>(),
            new Regex(@"\b(google\s*flow|higgsfield|elevenlabs|kling\s*ai|ai\s*studio)\b", RxOpts)),

        new DomainRule(
            "game",
            "[game] Use apptool game <action> \"args\" alongside holdkey/keydown/keyup (held inputs auto-release on Stop). " +
            "For 3D games (Minecraft mining/attacking), ALWAYS use coordinate-free apptool game mhold \"button=left ms=3500\" or combo \"seq=mhold:left:3500\" — NEVER pass X Y coordinates in cursor-locked 3D games. " +
            "Syntax: apptool game mhold \"button=left ms=3500\" | look \"dx=240 dy=0 ms=200\" | combo \"seq=down:shift;hold:w:500;tap:space;up:shift\" | repeat_key | sample_pixel | " +
            "wait_pixel \"x=500 y=400 mode=change timeout=8000\" | save_macro | run_macro | list_macros | game_info.",
            new Regex(@"\b(game\s*macro|save\s*macro|run\s*macro|list\s*macros|combo\s*macro|camera\s*look|turn\s*camera|wait\s*pixel|sample\s*pixel|repeat\s*key|in\s+game|minecraft|valorant|cs2|dota|elden\s*ring|cyberpunk|factorio|genshin|steam\s*game)\b|макрос|комбо|в\s+грі|поверни\s+камер|піксель\s+тригер|автоклік", RxOpts),
            new[] { "steam.exe", "robloxplayerbeta.exe", "minecraft.windows.exe", "javaw.exe", "cs2.exe", "dota2.exe", "eldenring.exe", "cyberpunk2077.exe", "gta5.exe", "factorio.exe", "terraria.exe", "genshinimpact.exe", "valorant*" },
            new Regex(@"\b(minecraft|valorant|counter-strike|dota\s*2|elden\s*ring)\b", RxOpts)),

        new DomainRule(
            "web",
            "[web] For structured webpage extraction without opening a tab use apptool web <action> \"args\" (or mcp \"playwright\" for JS sites). " +
            "Syntax: apptool web meta | links | tables \"url=https://...\" | outline | feed | deep_search \"query=...\" | cdp_tabs | playwright.",
            new Regex(@"\b(extract\s+(?:tables|links|meta|outline|feed)|scrape|web\s+tables|web\s+links|rss\s+feed|deep\s+search|cdp\s+tabs|devtools\s+tabs|playwright|webpage\s+tables|pull\s+links\s+from)\b|витягни\s+(?:таблиц|посилан|посилання|структур)|глибок(?:ий|ого)\s+пошук|парс(?:инг|ити)|rss\s*стрічк", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "audio",
            "[audio] Prefer apptool audio <action> \"args\" for FFmpeg voice/stem processing and live OBS Studio WebSocket v5 (127.0.0.1:4455). " +
            "Syntax: apptool audio probe | clean \"path=C:\\voice.wav\" | normalize | convert | trim | fade | tempo | obs_status | obs_scene | obs_record | obs_stream.",
            new Regex(@"\b(obs\s*(?:studio|scene|record|stream|status)?|switch\s+scene|start\s+(?:recording|streaming)\s+in\s+obs|clean\s+audio|denoise|normalize\s+audio|lufs|audio\s+stem|convert\s+(?:wav|mp3|flac|ogg)|audio\s+fade|audio\s+tempo|fl\s*studio|ableton|audacity|reaper|\.wav|\.mp3|\.flac)\b|обс\s*(?:сцен|запис|стрім)?|почист[иі]\s+(?:звук|аудіо|голос)|нормалізуй\s+звук|конвертуй\s+аудіо|стеми", RxOpts),
            new[] { "obs64.exe", "fl64.exe", "fl.exe", "audacity.exe", "reaper.exe", "ableton live*" },
            new Regex(@"\b(obs\s*\d*|fl\s*studio|ableton|audacity|reaper)\b", RxOpts)),

        new DomainRule(
            "dev",
            "[dev] Use read-only apptool dev <action> \"args\" (plus mcp \"github\"|\"telegram\"|\"discord\"|\"slack\"|\"gmail\" when connected). " +
            "Syntax: apptool dev presets | git_status \"path=C:\\repo\" | git_diff | git_log | project_info.",
            new Regex(@"\b(git\s*(?:status|diff|log)|commit\s*history|uncommitted|branch\s*status|project\s*info|repo\s*status|repository|pull\s*request|github\s*issue|codebase\s*info)\b|гіт\s*(?:статус|діф|лог)|статус\s+git|історі[яю]\s+коміт|репозитор|гітхаб", RxOpts),
            new[] { "code.exe", "cursor.exe", "windsurf.exe", "vscodium.exe", "rider64.exe", "pycharm64.exe", "idea64.exe", "webstorm64.exe", "devenv.exe" },
            new Regex(@"\b(visual\s*studio|cursor|windsurf|rider|pycharm|intellij)\b", RxOpts)),

        new DomainRule(
            "files",
            "[files] Use apptool files <action> \"args\" (bulk_rename & organize default to dry-run preview; pass apply=true only after confirmation). " +
            "Syntax: apptool files presets | folder_summary \"path=C:\\Downloads\" | find_duplicates | zip_create | zip_extract | bulk_rename | organize \"path=C:\\Downloads\".",
            new Regex(@"\b(folder\s*summary|summarize\s+(?:my\s+)?(?:folder|downloads|desktop)|find\s*duplicates|duplicate\s*files|bulk\s*rename|batch\s*rename|rename\s+all\s+files|organize\s+(?:my\s+)?(?:downloads|desktop|folder|files)|tidy\s+(?:my\s+)?(?:downloads|desktop|folder)|zip\s*(?:up|folder|create|extract)|unzip|extract\s+zip|archive\s+folder)\b|дублікат|організуй\s+(?:завантажен|робочий\s+стіл|папк|файл)|масов[ое]\s+переймен|запакуй|розпакуй|архів|звіт\s+по\s+папц", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "jarvis",
            "[jarvis] To read/change JARVIS settings, troubleshoot itself, or run JARVIS actions, ALWAYS use apptool jarvis <action> \"args\" instead of clicking JARVIS UI. " +
            "Syntax: apptool jarvis status | logs \"lines=80 filter=error\" | diagnose | source \"file=LiveStreamHost.cs lines=160-220\" (or \"query=...\") | " +
            "set \"transparency=70 hud_theme=gold\" (theme, transparency, animations, language, ui_language, voice, tts_mode=cloud|kokoro|piper|elevenlabs|windows|off, mic, aec, watch, memory, clipboard_history, mcp, notifications, widget, model, provider, live_duplex_style, live_high_res_video, spatial_os_control, spatial_eye_tracking, acoustic_triggers, double_clap_action, finger_snap_action) | " +
            "open_settings \"tab=voice\" | action \"name=toggle_mic|toggle_mute_others|test_voice|preview_hud|auth_connector|check_update|open_logs|return_focus|toggle_spatial|open_spatial|close_spatial|spatial_compact\" | spatial_spawn \"topic=...\".",
            new Regex(@"\b(jarvis\s+(?:settings?|theme|transparency|voice|model|provider|logs?|code|source|diagnos\w*|update|hud|mic|status|language)|hud\s+theme|change\s+(?:your|jarvis)\s+(?:theme|voice|transparency|model|language|settings)|open\s+(?:jarvis\s+)?settings\s+tab|check\s+(?:for\s+)?updates|check\s+your\s+logs|diagnose\s+yourself|inspect\s+your\s+(?:code|source)|test\s+voice|preview\s+hud|gemini\s+live|vision\s+live|eleven\s*labs|hardware\s+aec|auth\s+connector|spatial(?:\s+lab|\s+workspace|\s+hud)?|gesture(?:s|\s+hud)?|hand\s+tracking|mind\s+map|second\s+brain|hologram\s+board|double\s*clap|finger\s*snap)\b|налаштуванн[яі]\s+джарвіс|тему\s+(?:джарвіс|hud|хад)|прозорість\s+(?:джарвіс|hud)|зміни\s+(?:свій\s+)?(?:голос|модель|тему|мову)|перевір\s+(?:оновлен|свої\s+логи)|діагност\w*\s+себе|подивись\s+свій\s+код|логи\s+джарвіс|просторов\w*|жест\w*|діаграм\w*|карт[аиу]\s+думок", RxOpts),
            new[] { "jarvis.exe" },
            new Regex(@"\bJ\.?A\.?R\.?V\.?I\.?S\.?\b", RxOpts)),

        new DomainRule(
            "knowledge",
            "[knowledge] Local PC Knowledge Index (SQLite FTS5 RAG across indexed Documents/Desktop/vault/code folders). " +
            "Syntax: apptool knowledge search \"query=...\" | status | index | add_folder \"path=...\" | remove_folder \"path=...\" | clear.",
            new Regex(@"\b(knowledge\s*(?:index|base|search|folder)?|rag|search\s+my\s+(?:documents|notes|files|vault|pc|computer|pdfs|docs)|find\s+in\s+my\s+(?:documents|notes|files|pdfs)|index\s+(?:my\s+)?(?:folder|documents|files)|reindex)\b|баз[ауі]\s+знань|пошукай\s+у\s+(?:моїх\s+)?(?:документ|файл|нотатк)|знайди\s+в\s+(?:моїх\s+)?(?:документ|файл)|проіндексуй", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "clipboard",
            "[clipboard] Clipboard History Ring (last 30 text/URL/file/image items; password apps skipped automatically). " +
            "Syntax: apptool clipboard list | search | get | paste | save_image | clear (or bare clipboard to read current clipboard).",
            new Regex(@"\b(clipboard\s*(?:history|ring|list|search|item|image|clear)?|what\s+(?:did\s+i|have\s+i)\s+cop(?:y|ied)|earlier\s+copied|copied\s+earlier|paste\s+(?:from|item)\s+clipboard|save\s+clipboard\s+image)\b|історі[яю]\s+буфер|буфер\s+обміну|що\s+я\s+копіював|збережи\s+картинку\s+з\s+буфер", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "workflow",
            "[workflow] Saved Workflows (\"Watch Me Once\" semantic UI routines). " +
            "Syntax: apptool workflow list | record | stop | run \"name=...\" | delete.",
            new Regex(@"\b(workflow|workflows|routine|routines|watch\s+me\s+once|watch\s+how\s+i\s+do|record\s+(?:a\s+)?(?:workflow|routine)|stop\s+recording\s+(?:workflow|routine)|replay\s+(?:workflow|routine)|run\s+(?:my\s+)?(?:workflow|routine))\b|сценарі[йїв]|рутин[ауи]|запиши\s+(?:сценарій|рутину|дії)|повтори\s+(?:сценарій|рутину)|подивись\s+як\s+я\s+роблю", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "browser",
            "[browser] Autonomous Invisible Browser (persistent off-screen Chromium with saved logins; never steals cursor/focus). " +
            "Syntax: apptool browser open \"url=https://...\" | state | click \"id=N\" | type \"id=N text=... submit=true\" | select \"id=N value=...\" | scroll \"dir=down amount=650\" | extract \"selector=... max=2400\" | screenshot \"out=...\" | back | forward | reload | show | hide | close.",
            new Regex(@"\b(invisible\s*browser|headless\s*browser|background\s*browser|off[- ]?screen\s*browser|autonomous\s*browser|without\s+stealing\s+focus|in\s+the\s+background\s+(?:open|browse|check|fill|log)|pop\s*out\s+browser|show\s+(?:the\s+)?(?:hidden|background)\s+browser)\b|фонов(?:ий|ому)\s+браузер|невидим(?:ий|ому)\s+браузер|прихован(?:ий|ому)\s+браузер|не\s+забираючи\s+фокус", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "undo",
            "[undo] Transactional Undo Journal for reversible JARVIS file/Office ops (bulk_rename, organize, zip_create, docx/xlsx/pptx create). " +
            "Syntax: apptool undo list | revert \"id=...\" | clear.",
            new Regex(@"\b(undo\s+(?:last|journal|file|rename|organize|jarvis)|revert\s+(?:last|file|rename|organize|change)|rollback|undo\s+history|what\s+can\s+(?:i|you)\s+undo)\b|скасуй\s+(?:останн|переймен|організ|дію\s+джарвіс)|відкоти|журнал\s+скасуван|поверни\s+файли\s+назад", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "meeting",
            "[meeting] Meeting & Lecture Co-Pilot (local dual-stream loopback + mic notes via Parakeet v3). " +
            "Syntax: apptool meeting start \"title=...\" | stop | status | transcript \"limit=20\" | search \"query=...\" | export \"format=md|docx add_todos=true\" | clear.",
            new Regex(@"\b(meeting\s*(?:notes?|transcript|co-?pilot|start|stop|export|summary)?|lecture\s*(?:notes?|transcript)?|record\s+(?:the\s+|this\s+)?(?:meeting|call|lecture)|take\s+meeting\s+notes|transcribe\s+(?:this\s+)?(?:meeting|call|lecture)|action\s+items\s+from\s+(?:the\s+)?meeting)\b|зустріч|конспект\s+(?:зустріч|лекц)|запиши\s+(?:зустріч|дзвінок|лекцію)|транскрипт\s+(?:зустріч|лекц)|нотатки\s+зустріч", RxOpts),
            new[] { "zoom.exe", "ms-teams.exe", "teams.exe" },
            new Regex(@"\b(zoom\s+meeting|microsoft\s+teams|google\s+meet)\b", RxOpts)),

        new DomainRule(
            "timeline",
            "[timeline] Opt-In Local Visual Timeline (private SQLite FTS5 screen recall; skips password/incognito windows). " +
            "Syntax: apptool timeline status | search \"query=...\" | recent \"limit=8\" | start | stop | clear.",
            new Regex(@"\b(visual\s*timeline|screen\s*recall|timeline\s*(?:search|recent|status|start|stop|clear)|what\s+was\s+on\s+my\s+screen|what\s+was\s+i\s+(?:looking\s+at|reading|working\s+on)\s+(?:earlier|before|yesterday|an\s+hour\s+ago)|recall\s+screen)\b|таймлайн|що\s+було\s+на\s+екрані|на\s+що\s+я\s+дивився|пригадай\s+екран|історі[яю]\s+екран", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "translate",
            "[translate] On-Screen Translator rendering translated Glass pills directly over foreign OCR text. " +
            "Syntax: apptool translate window \"target=uk|en\" | clear.",
            new Regex(@"\b(translate\s+(?:this\s+|the\s+)?(?:window|screen|page|on\s+screen)|on[- ]?screen\s+translat|clear\s+translation)\b|переклади\s+(?:(?:це|цей|цю)\s+)?(?:вікно|екран|сторінку|текст\s+на\s+екрані)|переклади\s+на\s+екрані|переклад\s+(?:вікн|екран)|прибери\s+переклад", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "subtitles",
            "[subtitles] Floating Live Subtitles / Captions overlay. " +
            "Syntax: apptool subtitles start | stop | mode \"mode=off|to_uk|to_en\" | status.",
            new Regex(@"\b(subtitles?|live\s+captions?|closed\s+captions?|caption\s+this|turn\s+(?:on|off)\s+(?:subtitles|captions))\b|субтитр|живі\s+субтитр|титри", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "system",
            "[system] System Telemetry & Diagnostics (critical Windows processes protected; kill_process always confirms). " +
            "Syntax: apptool system status | processes | disks | network | battery | kill_process \"name=...\".",
            new Regex(@"\b(cpu\s*(?:usage|load)?|ram\s*(?:usage|memory)?|memory\s+usage|disk\s*(?:space|usage)|free\s+space|top\s+processes|running\s+processes|kill\s+(?:process|app)|terminate\s+process|network\s*(?:status|speed|ip)|system\s+(?:telemetry|diagnostics|health|stats)|battery\s+(?:health|status|level))\b|процес(?:и|ів)|вбий\s+процес|заверши\s+процес|диск(?:и|у|овий)|вільн\w*\s+місц|навантажен\w*\s+(?:цп|cpu|пам['’]?ят)|телеметрі|діагностик", RxOpts),
            new[] { "taskmgr.exe" },
            new Regex(@"\b(task\s+manager)\b|диспетчер\s+завдань", RxOpts)),

        new DomainRule(
            "automation",
            "[automation] Event-Driven Automations. " +
            "Syntax: apptool automation list | presets | add \"name=... trigger=app_open|folder_drop|notification|battery_low|high_ram match=... action=directive|announce|mute_others|reindex_knowledge payload=...\" | remove \"name=...\" | toggle \"name=... enabled=true|false\".",
            new Regex(@"\b(automation|automations|automate\s+when|trigger\s+when|whenever\s+(?:i\s+open|a\s+file|battery|ram|notification)|if\s+battery\s+(?:drops|is\s+low)|when\s+i\s+open\s+\w+\s+(?:always|automatically|mute|run)|folder\s+drop\s+rule)\b|автоматизац|правил[оа]\s+автомат|кожного\s+разу\s+коли|щоразу\s+як|автоматично\s+(?:приглуш|запускай|сповіщай)", RxOpts),
            Array.Empty<string>(),
            null),

        new DomainRule(
            "seat",
            "[seat] Stark Multi-Seat parallel background control (never steals user's mouse/focus). " +
            "Use window=<title|exe|hwnd> for Tier 1 background windows (all PCs) or seat=1 for isolated Windows Child Session desktop. " +
            "Syntax: apptool seat status | windows | inspect \"window=Spotify query=Play\" | screenshot \"window=Spotify\" (or \"seat=1\") | " +
            "click \"window=Spotify element=Play\" (or \"x=320 y=180\") | type \"window=Notepad text=Hello submit=true\" | key \"seat=1 key=enter\" | " +
            "scroll \"window=Chrome lines=-4\" | start | stop | show_pip | hide_pip.",
            new Regex(@"\b(multi[- ]?seat|child\s*session|seat\s*1|second\s+(?:cursor|desktop|seat)|background\s+(?:window|click|type|scroll|app)|don'?t\s+steal\s+(?:my\s+)?(?:mouse|cursor|focus)|without\s+(?:stealing|moving)\s+(?:my\s+)?(?:mouse|cursor|focus)|parallel\s+(?:cursor|desktop|app))\b|у\s+фоні\s+(?:клікн|натисн|напиш|відкрий|прокрут)|другий\s+курсор|не\s+забирай\s+(?:миш|курсор|фокус)|паралельн\w*\s+(?:курсор|сесі|робоч)", RxOpts),
            Array.Empty<string>(),
            null),

        // ---- Specialist GUI cards (moved out of Tier-1 static prompt) ----------------------------------------

        new DomainRule(
            "canvas",
            "[canvas] In-app drawing/editing: drag X1 Y1 X2 Y2 \"label\" | stroke x1,y1 x2,y2 ... \"label\" (2-128 pts) | curve x1,y1 x2,y2 ... \"label\" (smooth, 3-128 pts) | zoom X Y W H | set N V. " +
            "Follow Plan -> Execute -> Visually Verify & Undo: write note \"plan: 1 ..., 2 ...\", batch cohesive strokes/curves/points then look (fresh picture auto-attaches), and undo misaligned work with key ctrl+z. Keep going until complete.",
            new Regex(@"\b(draw\s+(?:a|an|the|me|in\s+paint)|paint\s+(?:a|an|the)|illustrate|portrait|artwork|sketch\s+(?:a|an)\s+(?:cat|dog|horse|house|car|face|tree|portrait|landscape)|stroke|curve|zoom\s+in|slider)\b|намалюй\s+(?!на\s+екран)|малюнок|портрет|пензл|повзунок|наблизь\s+область", RxOpts),
            new[] { "mspaint.exe", "krita.exe", "photoshop.exe", "gimp*", "paintdotnet.exe", "artcraft*" },
            new Regex(@"\b(paint|krita|photoshop|photopea)\b", RxOpts),
            IsSpecialist: true),

        new DomainRule(
            "sketch",
            "[sketch] On-screen overlay (NEVER open Paint unless explicitly asked): " +
            "sketch [color] [width 1-40] x1,y1 x2,y2 ... (freehand ink) | marker [color] [width] x1,y1 x2,y2 ... (translucent highlighter, default yellow 22) | " +
            "highlight [color] X Y W H \"label\" | highlight N \"label\" | annotate arrow|line|circle|rect|text [color] ... | clear highlights (or clear sketches). " +
            "Colors: red, orange, yellow, green, cyan, blue, purple, pink, white, black, gray, #RRGGBB. Batch many overlay lines in one turn.",
            OnScreenOverlayRx,
            Array.Empty<string>(),
            null,
            IsSpecialist: true),

        new DomainRule(
            "watch",
            "[watch] Live Watch Mode on front window: watch \"what to monitor\" samples locally every second and sends a fresh picture when pixels change (webcam gestures, renders, downloads); unwatch stops Watch Mode.",
            new Regex(@"\b(watch\s+(?:this|my|the|for|until|when|camera|webcam|render|download|progress)|keep\s+watching|monitor\s+(?:this|the)\s+(?:window|screen|render|progress)|stop\s+watching|unwatch)\b|стеж\s+за|спостерігай|зупини\s+спостережен|відстежуй\s+(?:вікно|екран|рендер|прогрес)", RxOpts),
            Array.Empty<string>(),
            null,
            IsSpecialist: true),

        new DomainRule(
            "holdkey",
            "[holdkey] Held inputs & alternate pointer: holdkey <key> <ms> (50-15000ms hardware scan codes) | keydown/keyup <key> | " +
            "rightpoint X Y \"label\" | dblpoint X Y \"label\" | holdmouse <left|right|middle> [X Y] <ms> \"label\" | mousedown/mouseup <btn> | " +
            "wheel [ctrl|shift|alt] X Y <up|down> [N] | rightdrag/middledrag/moddrag <mods> <btn> X1 Y1 X2 Y2 \"label\".",
            new Regex(@"\b(hold\s+(?:down\s+)?(?:key|button|left|right|middle|mouse|w|a|s|d|shift|ctrl|space)|holdkey|keydown|keyup|right[- ]?click|double[- ]?click|middle[- ]?drag|right[- ]?drag|orbit\s+camera|pan\s+canvas|ctrl[\s+]+scroll|wheel\s+zoom)\b|затисн[иі]|утримуй|правою\s+кнопк|подвійн(?:ий|им)\s+клік|середньою\s+кнопк|обертай\s+камер", RxOpts),
            Array.Empty<string>(),
            null,
            IsSpecialist: true),
    };
}
