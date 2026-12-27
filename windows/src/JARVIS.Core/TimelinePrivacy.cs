using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record TimelineEntry(long Id, DateTimeOffset CapturedUtc, string App, string Title, string OcrText, string? Snippet);

/// <summary>
/// Privacy gates, OCR normalization, and retention rules for the opt-in Local Visual Activity Timeline.
/// Strictly excludes password managers, private/incognito browsing windows, and OS security prompts.
/// </summary>
public static class TimelinePrivacy
{
    private static readonly Regex SensitiveTitleRx = new(
        @"(?i)\b(inprivate|incognito|private browsing|tor browser|windows security|credential manager|uac|user account control|sign in to|log in to|enter password)\b|приватний\s+перегляд|анонімний\s+перегляд|інкогніто|вхід\s+в\s+обліковий|безпека\s+windows",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsSensitiveWindow(string? exe, string? title)
    {
        if (!string.IsNullOrWhiteSpace(exe) && Safety.IsPasswordApp(exe)) return true;
        if (!string.IsNullOrWhiteSpace(title) && Safety.IsPasswordApp(title)) return true;
        if (!string.IsNullOrWhiteSpace(title) && SensitiveTitleRx.IsMatch(title)) return true;
        if (!string.IsNullOrWhiteSpace(exe) && SensitiveTitleRx.IsMatch(exe)) return true;
        return false;
    }

    public static string NormalizeOcr(IEnumerable<string> lines, int maxChars = 2200)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>();
        int totalLen = 0;
        foreach (var raw in lines)
        {
            var line = (raw ?? "").Trim();
            if (line.Length < 2 || !seen.Add(line)) continue;
            if (totalLen + line.Length + 1 > maxChars) break;
            kept.Add(line);
            totalLen += line.Length + 1;
        }
        return string.Join("\n", kept);
    }

    public static TimeSpan RetentionSpan(string? mode) => (mode ?? "24h").Trim().ToLowerInvariant() switch
    {
        "72h" or "3d" => TimeSpan.FromHours(72),
        "7d" or "168h" => TimeSpan.FromDays(7),
        _ => TimeSpan.FromHours(24),
    };
}
