using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>Result of scoring a live partial prompt draft for zero-LLM speculative pre-warming.</summary>
public sealed record PreemptiveScore(double Confidence, bool ShouldPrewarm, string Reason);

/// <summary>
/// Heuristic draft-completion scorer inspired by preemptive prompting.
/// Triggers zero-cost local pre-warming (UIA tree scan, NativeBridge context read, MCP index prime,
/// and semantic memory archive lookup) before the user presses Enter — spending zero LLM tokens.
/// </summary>
public static class PreemptivePredictor
{
    public const double PrewarmThreshold = 0.62;
    public const int MinChars = 6;

    private static readonly Regex StarterRegex = new(
        @"^(open|find|search|show|close|click|type|write|send|play|pause|stop|set|make|create|summarize|check|read|list|fix|run|start|tell|ask|get|give|what|who|where|when|why|how|can|could|would|please|відкрий|знайди|пошукай|покажи|закрий|натисни|напиши|відправ|надішли|увімкни|вимкни|постав|зроби|створи|підсумуй|перевір|прочитай|запусти|скажи|дай|що|хто|де|коли|чому|як|можеш|будь\s+ласка)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TerminalPunctRegex = new(
        @"[.?!;]\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static PreemptiveScore ScoreDraft(string? rawDraft, double idleMs)
    {
        if (string.IsNullOrWhiteSpace(rawDraft))
            return new PreemptiveScore(0.0, false, "empty");

        var trimmed = rawDraft.Trim();
        if (trimmed.StartsWith('/'))
            return new PreemptiveScore(0.0, false, "slash_command");

        if (trimmed.Length < MinChars)
            return new PreemptiveScore(0.0, false, "too_short");

        var words = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        double score = 0.0;
        var reasons = new List<string>(5);

        if (words.Length >= 2)
        {
            score += 0.20;
            reasons.Add("words>=2");
        }
        if (words.Length >= 4)
        {
            score += 0.12;
            reasons.Add("words>=4");
        }
        if (trimmed.Length >= 18)
        {
            score += 0.08;
            reasons.Add("len>=18");
        }

        if (idleMs >= 240)
        {
            score += 0.22;
            reasons.Add("idle>=240ms");
        }
        if (idleMs >= 450)
        {
            score += 0.14;
            reasons.Add("idle>=450ms");
        }

        if (TerminalPunctRegex.IsMatch(rawDraft))
        {
            score += 0.25;
            reasons.Add("punct");
        }
        else if (rawDraft.Length > 0 && char.IsWhiteSpace(rawDraft[^1]))
        {
            score += 0.08;
            reasons.Add("trailing_space");
        }

        if (StarterRegex.IsMatch(trimmed))
        {
            score += 0.18;
            reasons.Add("starter");
        }

        var clamped = Math.Clamp(score, 0.0, 1.0);
        var rounded = Math.Round(clamped, 3);
        var prewarm = clamped >= PrewarmThreshold;
        var reason = reasons.Count == 0 ? "low_signal" : string.Join("+", reasons);
        return new PreemptiveScore(rounded, prewarm, reason);
    }
}
