namespace JARVIS.Core;

/// <summary>One finished request: what the owner asked, where it ended and how. Enough to go back to it later.</summary>
public sealed class Done
{
    public int Id { get; }
    public string Said { get; }
    public string App { get; }
    public string End { get; }
    public IReadOnlyList<string> Steps { get; }
    public string Title { get; set; } = "";
    /// <summary>What the owner was told at the end.</summary>
    public string? Answer { get; }

    public Done(int id, string said, string app, IReadOnlyList<string> steps, string? answer, string end)
    {
        Id = id; Said = said; App = app; Steps = steps; Answer = answer; End = end;
    }

    /// <summary>The newest three keep their steps. Older ones are one short line, so eight of them cost little.</summary>
    public static List<string> Lines(IReadOnlyList<(Done Done, int Minutes)> all)
    {
        var result = new List<string>();
        for (int n = 0; n < all.Count; n++)
        {
            var (d, minutes) = all[n];
            var isNew = n >= all.Count - 3;
            var isMid = !isNew && n >= all.Count - 5;
            var age = minutes < 1 ? "just now" : minutes < 60 ? $"{minutes} min ago" : $"{minutes / 60} h ago";
            var place = d.App.Length == 0 ? "" : $" in {Prompt.Quote(d.App, 30)}" + (d.Title.Length == 0 ? "" : $", window {Prompt.Quote(d.Title, isNew ? 60 : 40)}");
            var did = isNew && d.Steps.Count > 0 ? " | You: " + string.Join("; ", d.Steps.Skip(Math.Max(0, d.Steps.Count - 6)).Select(s => Prompt.Cut(s, 90)))
                : isMid && d.Steps.Count > 0 ? " | You: " + string.Join("; ", d.Steps.Skip(Math.Max(0, d.Steps.Count - 2)).Select(s => Prompt.Cut(s, 60)))
                : "";
            var said = Text.Prefix(d.Said, isNew ? 200 : 110);
            var answer = d.Answer is null ? "" : $" | You said: {Prompt.Quote(d.Answer, isNew ? 160 : 100)}";
            result.Add($"#{d.Id} {age}{place} | Owner: {said}{did}{answer} ({d.End})");
        }
        return result;
    }
}
