using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record OcrTextBlock(int Index, string Text, RectD Box);
public sealed record TranslatedBlock(int Index, string Original, string Translated, RectD Box);

/// <summary>
/// Pure EN/UA/multilingual translation filtering, compact prompt generation, and output parser
/// for in-place screen translation and live floating subtitle translation.
/// </summary>
public static class ScreenTranslation
{
    private static readonly Regex LineRx = new(@"^\s*(\d{1,3})\s*\|\s*(.+?)\s*$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool NeedsTranslation(string? text, string targetLang)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.Length < 2) return false;

        int letters = 0, latin = 0, cyrillic = 0, otherLetters = 0;
        foreach (var ch in s)
        {
            if (!char.IsLetter(ch)) continue;
            letters++;
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')) latin++;
            else if (ch >= '\u0400' && ch <= '\u04FF') cyrillic++;
            else otherLetters++;
        }
        if (letters < 2) return false;

        var target = (targetLang ?? "uk").Trim().ToLowerInvariant();
        return target switch
        {
            "uk" or "ua" or "ukrainian" or "to_uk" => (latin + otherLetters) > cyrillic,
            "en" or "english" or "to_en" => (cyrillic + otherLetters) > 0,
            _ => true,
        };
    }

    public static string BuildTranslationPrompt(IReadOnlyList<OcrTextBlock> blocks, string targetLang)
    {
        var langName = (targetLang ?? "uk").Trim().ToLowerInvariant() switch
        {
            "uk" or "ua" or "to_uk" => "Ukrainian",
            "en" or "to_en" => "English",
            var other => other,
        };
        var sb = new StringBuilder();
        sb.AppendLine($"Translate each numbered UI/screen text line into concise natural {langName}.");
        sb.AppendLine("Output ONLY lines in the exact format: N|translated text");
        sb.AppendLine("No explanations, no markdown, no code fences.");
        foreach (var b in blocks)
            sb.AppendLine($"{b.Index}|{b.Text.Replace('\r', ' ').Replace('\n', ' ').Trim()}");
        return sb.ToString();
    }

    public static IReadOnlyList<TranslatedBlock> ParseTranslationLines(string? rawReply, IReadOnlyList<OcrTextBlock> blocks)
    {
        if (string.IsNullOrWhiteSpace(rawReply) || blocks.Count == 0) return Array.Empty<TranslatedBlock>();
        var byIndex = blocks.ToDictionary(b => b.Index);
        var result = new List<TranslatedBlock>();
        var seen = new HashSet<int>();

        foreach (var rawLine in rawReply.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal)) continue;
            var m = LineRx.Match(line);
            if (!m.Success) continue;
            if (!int.TryParse(m.Groups[1].Value, out var idx)) continue;
            if (!seen.Add(idx) || !byIndex.TryGetValue(idx, out var src)) continue;
            var translated = m.Groups[2].Value.Trim();
            if (translated.Length == 0) continue;
            result.Add(new TranslatedBlock(idx, src.Text, translated, src.Box));
        }
        return result;
    }
}
