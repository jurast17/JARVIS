namespace JARVIS.Core;

/// <summary>
/// Zero-latency local complexity & vision-gating router.
/// Picks the right model tier before Round 1 and avoids wasteful Round-1 screenshots on pure chat/Q&amp;A.
/// </summary>
public static class SmartRouting
{
    private static readonly HashSet<string> CanvasApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "mspaint.exe", "krita.exe", "photoshop.exe", "figma.exe", "blender.exe", "gimp-2.10.exe",
    };

    private static readonly HashSet<string> VisualApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "mspaint.exe", "obs64.exe", "capcut.exe", "photoshop.exe", "krita.exe", "blender.exe", "figma.exe", "gimp-2.10.exe",
    };

    private static readonly string[] StrongHints =
    {
        // Creative / drawing / art
        "draw", "paint", "sketch", "illustrate", "portrait", "realistic", "hyperrealistic", "anatomically", "artwork", "diagram",
        "намалюй", "малюнок", "реалістичн", "портрет", "анатомічн", "намалюй на екрані",
        // Explicit escalation
        "use all models", "best model", "strongest model", "think hard", "take your time", "as much detail",
        "використай всі моделі", "найкращу модель", "подумай добре",
        // Complex multi-step planning / coding
        "refactor", "architect", "compare and summarize", "build a full", "step by step plan",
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

    /// <summary>True when a request should start immediately on the Strong model tier (0ms local check).</summary>
    public static bool NeedsStrongModel(string? request, string? frontExe)
    {
        if (string.IsNullOrWhiteSpace(request)) return false;
        var lower = request.Trim().ToLowerInvariant();
        if (ContainsAny(lower, StrongHints)) return true;
        var name = ExeName(frontExe);
        if (CanvasApps.Contains(name) && lower.Length >= 18) return true;
        return false;
    }

    /// <summary>
    /// True when Round 1 in <c>Pictures == "auto"</c> mode should attach a screenshot immediately.
    /// Returns false only for clearly pure chat/knowledge Q&amp;A with no screen/UI/action cues.
    /// </summary>
    public static bool NeedsInitialScreenshot(string? request, string? frontExe)
    {
        var name = ExeName(frontExe);
        if (VisualApps.Contains(name)) return true;
        if (string.IsNullOrWhiteSpace(request)) return true;
        var lower = request.Trim().ToLowerInvariant();
        if (ContainsAny(lower, ScreenHints)) return true;
        if (StartsWithAny(lower, ChatPrefixes)) return false;
        return true;
    }
}
