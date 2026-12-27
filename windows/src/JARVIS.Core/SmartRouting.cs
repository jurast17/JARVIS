using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>Detailed result of the zero-latency weighted complexity, vision, and memory router.</summary>
public sealed record RoutingDecision(
    bool UseStrongModel,
    bool NeedsInitialScreenshot,
    bool NeedsSemanticMemory,
    int ComplexityScore,
    int VisionScore,
    IReadOnlyList<string> Reasons);

/// <summary>
/// Zero-latency local weighted complexity, vision-gating, and semantic-memory router.
/// Scores clause count, cross-app/connector entity count, anaphora/past-memory cues, UIA density,
/// creative/planning intent, and fast-path exclusions before Round 1.
/// </summary>
public static class SmartRouting
{
    private const RegexOptions RxOpts = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled;

    /// <summary>Complexity score threshold at or above which the Strong planner tier is selected immediately.</summary>
    public const int StrongComplexityThreshold = 5;

    private static readonly HashSet<string> CanvasApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "mspaint.exe", "krita.exe", "photoshop.exe", "figma.exe", "blender.exe", "gimp-2.10.exe",
    };

    private static readonly HashSet<string> VisualApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "mspaint.exe", "obs64.exe", "capcut.exe", "photoshop.exe", "krita.exe", "blender.exe", "figma.exe", "gimp-2.10.exe",
    };

    private static readonly Regex ExplicitEscalationRx = new(
        @"\b(use\s+all\s+models|best\s+model|strongest\s+model|think\s+hard|take\s+your\s+time|as\s+much\s+(?:detail|realism)|deep\s+analysis|step\s+by\s+step\s+plan)\b|використай\s+всі\s+моделі|найкращу\s+модель|подумай\s+добре|максимальн\w*\s+детал",
        RxOpts);

    private static readonly Regex HighCraftArtRx = new(
        @"\b(painting|portrait|realistic|hyperrealistic|anatomically|artwork|illustrate|oil\s+paint|watercolor|detailed\s+(?:diagram|drawing|illustration)|architecture\s+diagram)\b|реалістичн|портрет|анатомічн|картин[ау]|малюнок\s+(?:коня|портрет|пейзаж)|детальн\w*\s+(?:схем|малюн)",
        RxOpts);

    private static readonly Regex ComplexPlanningRx = new(
        @"\b(refactor|architect|compare\s+and\s+summarize|build\s+a\s+full|cross[- ]?check|reconcile|migrate|audit\s+(?:the|my)|synthesize|multi[- ]?step|workflow\s+across)\b|рефактор|архітектур|порівняй\s+і\s+|проаналізуй\s+і\s+|побудуй\s+повн",
        RxOpts);

    // Fast-path exclusion: quick on-screen annotations/highlights/sketches stay on the Fast tier!
    private static readonly Regex OnScreenOverlayFastRx = new(
        @"\b(annotate|highlight|underline|circle\s+(?:this|that|the)|marker|point\s+out|callout|sketch\s+(?:an?\s+)?(?:arrow|line|circle|box|under)|on[\s-]?screen)\b|підсвіт|підкресл|обвед|познач|на\s+екрані",
        RxOpts);

    // Sequencing conjunctions & multi-clause connectors (EN + UA).
    private static readonly Regex ClauseConjunctionRx = new(
        @"(?:\b(?:and\s+then|then|after\s+that|afterwards|after|before|while|also|finally|next|and)\b|(?:\s|^)(?:і\s+потім|а\s+потім|потім|після\s+цього|після|перед\s+тим|далі|також|а\s+також|і|та)(?=\s|$)|;\s*)",
        RxOpts);

    // Anaphora & cross-session memory cues -> triggers local semantic memory retrieval (A2).
    private static readonly Regex SemanticMemoryRx = new(
        @"\b(same\s+as\s+yesterday|like\s+yesterday|like\s+last\s+time|last\s+time|that\s+(?:file|doc|document|email|sheet|tab|folder|project|note|link|report|video|photo)|those\s+(?:files|notes|emails)|earlier\s+today|previously|what\s+we\s+(?:did|worked\s+on)|my\s+(?:usual|favorite|preferred|project|budget|notes|documents)|remember\s+(?:when|what|that)|from\s+yesterday)\b|як\s+вчора|як\s+минулого\s+разу|минулого\s+разу|той\s+(?:файл|документ|лист|проєкт|звіт|сайт|чат)|та\s+(?:папка|таблиця|нотатка)|ті\s+(?:файли|нотатки)|пам['’]?ятаєш|що\s+ми\s+робили|мої\s+(?:нотатки|документи|налаштування)|вчорашн",
        RxOpts);

    // Distinct desktop apps & connected services for cross-app/connector entity counting.
    private static readonly (string Entity, Regex Rx)[] ServiceEntityPatterns =
    {
        ("gmail", new Regex(@"\b(gmail|email|emails|inbox|mail)\b|пошт[ауі]|лист(?:и|ів)?", RxOpts)),
        ("calendar", new Regex(@"\b(calendar|gcalendar|schedule|meeting|meetings)\b|календар|зустріч", RxOpts)),
        ("telegram", new Regex(@"\b(telegram|tg)\b|телеграм", RxOpts)),
        ("slack", new Regex(@"\b(slack)\b|слак", RxOpts)),
        ("discord", new Regex(@"\b(discord)\b|д[іи]скорд", RxOpts)),
        ("notion", new Regex(@"\b(notion)\b|ноушн", RxOpts)),
        ("obsidian", new Regex(@"\b(obsidian|vault)\b|обсідіан", RxOpts)),
        ("gdrive", new Regex(@"\b(google\s*drive|gdrive)\b|гугл\s*диск", RxOpts)),
        ("word_docs", new Regex(@"\b(word|docx|google\s*docs|gdocs)\b|ворд", RxOpts)),
        ("excel_sheets", new Regex(@"\b(excel|xlsx|spreadsheet|google\s*sheets|gsheets)\b|ексель|таблиц", RxOpts)),
        ("powerpoint_slides", new Regex(@"\b(powerpoint|pptx|google\s*slides|gslides|slide\s*deck)\b|презентац", RxOpts)),
        ("github", new Regex(@"\b(github|pull\s*request|git\s+repo)\b|гітхаб", RxOpts)),
        ("photoshop", new Regex(@"\b(photoshop|lightroom|photopea)\b|фотошоп|лайтрум", RxOpts)),
        ("video_nle", new Regex(@"\b(capcut|premiere|after\s*effects|davinci|resolve)\b|капкат|прем['’]?єр", RxOpts)),
        ("3d_cad", new Regex(@"\b(blender|unity|unreal|kicad|solidworks|fusion\s*360|autocad)\b|блендер", RxOpts)),
        ("design", new Regex(@"\b(canva|figma|illustrator|inkscape|krita|mspaint)\b|канва|фігма|ілюстратор", RxOpts)),
        ("youtube", new Regex(@"\b(youtube)\b|ютуб", RxOpts)),
        ("spotify", new Regex(@"\b(spotify)\b|спотіфай", RxOpts)),
        ("obs", new Regex(@"\b(obs\s*studio|\bobs\b)\b", RxOpts)),
        ("browser", new Regex(@"\b(chrome|edge|firefox|brave|browser)\b|браузер|хром", RxOpts)),
        ("explorer_files", new Regex(@"\b(file\s*explorer|downloads\s*folder|desktop\s*folder|zip)\b|провідник|завантажен", RxOpts)),
        ("vscode_ide", new Regex(@"\b(vs\s*code|vscode|cursor|rider|pycharm|visual\s*studio)\b", RxOpts)),
        ("ai_gen", new Regex(@"\b(google\s*flow|veo|nano\s*banana|higgsfield|elevenlabs|kling|cardboard)\b", RxOpts)),
    };

    private static readonly string[] ScreenHints =
    {
        "screen", "window", "look", "see", "show", "this", "here", "that", "click", "tap", "press", "type",
        "open", "close", "scroll", "drag", "draw", "paint", "sketch", "highlight", "underline", "circle", "annotate", "on screen", "watch", "tab", "page", "button",
        "menu", "file", "folder", "image", "photo", "video", "color", "fingers", "holding", "camera", "webcam",
        "екран", "на екрані", "вікн", "подивись", "бачиш", "тут", "це", "цей", "натисни", "клік", "відкрий", "закрий",
        "введи", "прокрут", "намалюй", "підсвіт", "обведи", "підкресли", "виділи", "познач", "пальц", "камер",
    };

    private static readonly string[] ChatPrefixes =
    {
        "what is", "what are", "who is", "who was", "explain", "tell me about", "tell me a joke",
        "how does", "how do", "why does", "why do", "translate", "define", "convert", "calculate",
        "weather", "what's the weather", "what is the weather", "forecast", "is it going to rain", "will it rain",
        "exchange rate", "price of", "latest news", "score of",
        "хто такий", "що таке", "поясни", "розкажи", "переклади", "скільки буде", "як працює",
        "погода", "яка погода", "прогноз погоди", "курс",
    };

    private static bool ContainsAny(string lower, string[] terms)
    {
        foreach (var t in terms)
            if (lower.Contains(t, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool StartsWithAny(string lower, string[] prefixes)
    {
        foreach (var p in prefixes)
            if (lower.StartsWith(p, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string ExeName(string? exe) => string.IsNullOrEmpty(exe) ? "" : Desktop.FileName(exe);

    /// <summary>True when the request references past context/files/preferences and benefits from semantic memory pre-retrieval.</summary>
    public static bool NeedsSemanticMemory(string? request) =>
        !string.IsNullOrWhiteSpace(request) && SemanticMemoryRx.IsMatch(request);

    /// <summary>
    /// Full 0 ms weighted feature evaluation producing Strong-tier, Initial-Screenshot, and Semantic-Memory decisions.
    /// </summary>
    public static RoutingDecision Evaluate(
        string? request,
        string? frontExe,
        int uiaTargetCount = -1,
        IReadOnlyCollection<string>? connectedConnectors = null)
    {
        var req = (request ?? "").Trim();
        var lower = req.ToLowerInvariant();
        var exe = ExeName(frontExe);
        var reasons = new List<string>();

        int complexity = 0;
        int vision = 0;

        bool isVisualApp = VisualApps.Contains(exe);
        bool isCanvasApp = CanvasApps.Contains(exe);
        bool isOnScreenOverlay = req.Length > 0 && OnScreenOverlayFastRx.IsMatch(req);
        bool isExplicitEscalation = req.Length > 0 && ExplicitEscalationRx.IsMatch(req);
        bool isHighCraftArt = req.Length > 0 && HighCraftArtRx.IsMatch(req);
        bool isComplexPlan = req.Length > 0 && ComplexPlanningRx.IsMatch(req);
        bool needsMem = req.Length > 0 && SemanticMemoryRx.IsMatch(req);

        // 1. Explicit escalation & complex planning signals
        if (isExplicitEscalation)
        {
            complexity += 6;
            reasons.Add("explicit-escalation(+6)");
        }
        if (isHighCraftArt)
        {
            complexity += 5;
            reasons.Add("high-craft-art(+5)");
        }
        if (isComplexPlan)
        {
            complexity += 5;
            reasons.Add("complex-planning(+5)");
        }

        // 2. Clause / sequencing conjunction count (EN + UA, including comma-separated multi-step chains)
        int conjunctions = req.Length > 0 ? ClauseConjunctionRx.Matches(req).Count : 0;
        int commaClauses = req.Length >= 36 ? req.Count(c => c == ',') : 0;
        int clauseBreaks = conjunctions + (conjunctions > 0 ? Math.Min(commaClauses, 3) : Math.Max(0, commaClauses - 1));
        if (clauseBreaks >= 3)
        {
            complexity += 5;
            reasons.Add($"multi-clause:{clauseBreaks + 1}(+5)");
        }
        else if (clauseBreaks == 2)
        {
            int boost = req.Length >= 55 ? 4 : 3;
            complexity += boost;
            reasons.Add($"multi-clause:3(+{boost})");
        }
        else if (clauseBreaks == 1 && req.Length >= 48)
        {
            complexity += 1;
            reasons.Add("two-clause-long(+1)");
        }

        // 3. Cross-app / connector entity count (>= 2 distinct services -> Strong Planner on Round 1!)
        int entityCount = CountDistinctServices(req, connectedConnectors);
        if (entityCount >= 2)
        {
            complexity += 5;
            reasons.Add($"cross-service:{entityCount}(+5)");
        }

        // 4. Canvas app context & drawing intent (with fast-path exclusion for on-screen overlay annotations!)
        bool mentionsDrawOrPaint = req.Length > 0 && (lower.Contains("draw", StringComparison.Ordinal) || lower.Contains("paint", StringComparison.Ordinal) || lower.Contains("намалюй", StringComparison.Ordinal));
        if (isCanvasApp && req.Length >= 18 && !isOnScreenOverlay)
        {
            complexity += 5;
            reasons.Add("canvas-app(+5)");
        }
        else if (mentionsDrawOrPaint && !isOnScreenOverlay && req.Length >= 14)
        {
            complexity += 3;
            reasons.Add("in-app-draw(+3)");
        }

        // Fast-path exclusion: on-screen annotate/highlight/sketch stays Fast unless explicit escalation/high-craft/cross-service.
        if (isOnScreenOverlay && !isExplicitEscalation && !isHighCraftArt && entityCount < 2)
        {
            complexity = Math.Min(complexity, StrongComplexityThreshold - 2);
            reasons.Add("fast-path:on-screen-overlay");
        }

        // 5. Anaphora / semantic memory cue
        if (needsMem)
        {
            complexity += 1;
            reasons.Add("anaphora-memory(+1)");
        }

        // 6. Active app UIA density feature
        if (uiaTargetCount >= 0)
        {
            if (uiaTargetCount < 8 && req.Length > 0 && !StartsWithAny(lower, ChatPrefixes))
            {
                vision += 3;
                if (isCanvasApp || mentionsDrawOrPaint) complexity += 1;
                reasons.Add($"low-uia:{uiaTargetCount}");
            }
            else if (uiaTargetCount >= 20 && !isVisualApp && !isOnScreenOverlay && clauseBreaks == 0 && entityCount <= 1)
            {
                complexity = Math.Max(0, complexity - 1);
                reasons.Add($"high-uia:{uiaTargetCount}(-1)");
            }
        }

        // 7. Vision / Initial Screenshot gating
        bool needsShot;
        if (isVisualApp)
        {
            vision += 5;
            needsShot = true;
            reasons.Add("visual-app");
        }
        else if (req.Length == 0)
        {
            vision += 2;
            needsShot = true;
        }
        else if (isOnScreenOverlay || ContainsAny(lower, ScreenHints))
        {
            vision += 4;
            needsShot = true;
            reasons.Add("screen-cue");
        }
        else if (StartsWithAny(lower, ChatPrefixes))
        {
            vision -= 4;
            needsShot = false;
            reasons.Add("pure-chat-skip-shot");
        }
        else
        {
            vision += 1;
            needsShot = true;
        }

        bool useStrong = req.Length > 0 && complexity >= StrongComplexityThreshold;
        return new RoutingDecision(useStrong, needsShot, needsMem, complexity, vision, reasons);
    }

    /// <summary>True when a request should start immediately on the Strong model tier (0ms local check).</summary>
    public static bool NeedsStrongModel(string? request, string? frontExe) =>
        Evaluate(request, frontExe).UseStrongModel;

    /// <summary>
    /// True when Round 1 in <c>Pictures == "auto"</c> mode should attach a screenshot immediately.
    /// Returns false only for clearly pure chat/knowledge Q&amp;A with no screen/UI/action cues.
    /// </summary>
    public static bool NeedsInitialScreenshot(string? request, string? frontExe) =>
        Evaluate(request, frontExe).NeedsInitialScreenshot;

    internal static int CountDistinctServices(string request, IReadOnlyCollection<string>? connectedConnectors = null)
    {
        if (string.IsNullOrWhiteSpace(request)) return 0;
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (entity, rx) in ServiceEntityPatterns)
        {
            if (rx.IsMatch(request))
                matched.Add(entity);
        }

        if (connectedConnectors is { Count: > 0 })
        {
            var lower = request.ToLowerInvariant();
            foreach (var conn in connectedConnectors)
            {
                var id = (conn ?? "").Trim().ToLowerInvariant();
                if (id.Length < 3) continue;
                if (Regex.IsMatch(lower, $@"\b{Regex.Escape(id)}\b", RegexOptions.CultureInvariant))
                {
                    // Avoid double-counting connector IDs that already map to a built-in entity bucket.
                    var bucket = id switch
                    {
                        "gmail" => "gmail",
                        "gcalendar" => "calendar",
                        "telegram" => "telegram",
                        "slack" => "slack",
                        "discord" => "discord",
                        "notion" => "notion",
                        "obsidian" => "obsidian",
                        "gdrive" => "gdrive",
                        "gdocs" => "word_docs",
                        "gsheets" => "excel_sheets",
                        "gslides" => "powerpoint_slides",
                        "github" => "github",
                        "photoshop" => "photoshop",
                        "capcut" or "premiere-pro" or "after-effects" => "video_nle",
                        "blender" or "cad" or "tripo" => "3d_cad",
                        "canva" or "figma" => "design",
                        "youtube" => "youtube",
                        "google-flow" or "higgsfield" or "elevenlabs" or "kling-ai" or "cardboard" => "ai_gen",
                        _ => id,
                    };
                    matched.Add(bucket);
                }
            }
        }

        return matched.Count;
    }
}
