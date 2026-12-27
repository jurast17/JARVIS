using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public enum LoopAction
{
    Continue,
    Reflexion,
    Escalate,
    Abort,
}

public sealed record LoopVerdict(LoopAction Action, int CycleLength, string? Hint);

public sealed record TrajectoryEntry(string StepKind, string TargetKey, ulong ScreenHash, ulong CombinedHash);

/// <summary>
/// Sliding-window k-step cycle detector (1-, 2-, and 3-step loops) that ignores volatile
/// clocks, percentages, spinners, and 1-word transient labels when hashing screen state.
/// Emits a concise 1-turn Reflexion hint on first detection, then signals Escalate and Abort if the loop persists.
/// </summary>
public sealed class TrajectoryGuard
{
    public const int WindowSize = 12;

    private static readonly Regex ClockOrPercentRx = new(
        @"\b\d{1,2}:\d{2}(?::\d{2})?\s*(?:am|pm)?\b|\b\d{1,3}(?:\.\d+)?%|\b\d+\s*(?:ms|sec|s|mb|kb|gb|fps|hz)\b|[⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏◐◓◑◒⏳⌛]+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SpinnerWordRx = new(
        @"\b(loading|syncing|updating|saving|buffering|connecting|spinner|elapsed|remaining)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WhitespaceRx = new(@"\s+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly List<TrajectoryEntry> window = new(WindowSize);
    private int detections;

    public int Count => window.Count;
    public int Detections => detections;

    public void Reset()
    {
        window.Clear();
        detections = 0;
    }

    /// <summary>Computes a volatile-resistant FNV-1a 64-bit hash over screen state (app, title, visible labels).</summary>
    public static ulong ComputeScreenHash(string? screenSignature)
    {
        var norm = NormalizeScreenSignature(screenSignature);
        return Fnv1a64(norm);
    }

    /// <summary>Builds a normalized screen signature from app name, window title, and target labels.</summary>
    public static string BuildScreenSignature(string? app, string? title, IReadOnlyList<Target>? targets = null)
    {
        var sb = new StringBuilder();
        sb.Append(NormalizeScreenSignature(app));
        sb.Append('|');
        sb.Append(NormalizeScreenSignature(title));
        if (targets is { Count: > 0 })
        {
            int taken = 0;
            foreach (var t in targets)
            {
                var lbl = NormalizeScreenSignature(t.Label);
                // Ignore 1-word volatile labels (clocks/counters/spinners) when other structural labels exist.
                if (lbl.Length == 0) continue;
                sb.Append('|').Append(t.Role).Append(':').Append(lbl);
                if (++taken >= 24) break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Strips clocks, percentages, spinners, and empty pipe segments so identical screens hash identically.</summary>
    public static string NormalizeScreenSignature(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = ClockOrPercentRx.Replace(raw, " ");
        s = SpinnerWordRx.Replace(s, " ");
        if (s.IndexOf('|') >= 0)
        {
            var parts = s.Split('|');
            var kept = new List<string>(parts.Length);
            foreach (var part in parts)
            {
                var cleaned = WhitespaceRx.Replace(part, " ").Trim().ToLowerInvariant();
                if (cleaned.Length > 0) kept.Add(cleaned);
            }
            return Core.Text.Prefix(string.Join("|", kept), 400);
        }
        s = WhitespaceRx.Replace(s, " ").Trim().ToLowerInvariant();
        return Core.Text.Prefix(s, 400);
    }

    /// <summary>Extracts normalized (StepKind, TargetKey) from a parsed <see cref="Step"/>.</summary>
    public static (string StepKind, string TargetKey) DescribeStep(Step step) => step switch
    {
        Step.Click c => ("click", c.N.ToString()),
        Step.Type t => ("type", $"{t.N?.ToString() ?? "focus"}:{NormalizeKey(t.Text)}"),
        Step.Key k => ("key", string.Join("+", k.Keys)),
        Step.Scroll s => ("scroll", s.Lines > 0 ? "down" : "up"),
        Step.Glide g => ("glide", $"{(g.Down ? "down" : "up")}:{(g.ToEnd ? "end" : "slow")}"),
        Step.Point p => ("point", $"{(p.X / 24) * 24},{(p.Y / 24) * 24}:{NormalizeKey(p.Name)}"),
        Step.RightPoint p => ("rightpoint", $"{(p.X / 24) * 24},{(p.Y / 24) * 24}:{NormalizeKey(p.Name)}"),
        Step.DoublePoint p => ("dblpoint", $"{(p.X / 24) * 24},{(p.Y / 24) * 24}:{NormalizeKey(p.Name)}"),
        Step.Drag d => ("drag", $"{(d.X1 / 24) * 24},{(d.Y1 / 24) * 24}->{(d.X2 / 24) * 24},{(d.Y2 / 24) * 24}:{NormalizeKey(d.Name)}"),
        Step.Open o => ("open", NormalizeKey(o.Name)),
        Step.OpenBackground ob => ("openbg", NormalizeKey(ob.Name)),
        Step.Web w => ("web", $"{w.Site}:{NormalizeKey(w.Query)}"),
        Step.Window w => ("window", w.N.ToString()),
        Step.Mcp m => ("mcp", $"{m.Connector}:{NormalizeKey(m.Task)}"),
        Step.AppTool a => ("apptool", $"{a.Domain}:{a.Action}:{NormalizeKey(a.Args)}"),
        Step.SetSlider sl => ("set", $"{sl.N}:{Math.Round(sl.Value, 1)}"),
        Step.Lookup l => ("lookup", NormalizeKey(l.Query)),
        Step.Fetch f => ("fetch", NormalizeKey(f.Url)),
        Step.DiscoverTools dt => ("discover_tools", NormalizeKey(dt.Query)),
        _ => (step.GetType().Name.ToLowerInvariant(), ""),
    };

    /// <summary>Records a parsed <see cref="Step"/> and checks for 1-, 2-, or 3-step cycles.</summary>
    public LoopVerdict Record(Step step, string? screenSignature)
    {
        var (kind, target) = DescribeStep(step);
        return Record(kind, target, screenSignature);
    }

    /// <summary>Records one normalized action + screen signature and returns loop action/Reflexion hint.</summary>
    public LoopVerdict Record(string stepKind, string targetKey, string? screenSignature)
    {
        var normKind = NormalizeKey(stepKind);
        var normTarget = NormalizeKey(targetKey);
        var screenHash = ComputeScreenHash(screenSignature);
        var combined = Fnv1a64($"{normKind}|{normTarget}|{screenHash:X16}");

        window.Add(new TrajectoryEntry(normKind, normTarget, screenHash, combined));
        if (window.Count > WindowSize)
            window.RemoveAt(0);

        int cycleLen = DetectCycleLength(normKind);
        if (cycleLen == 0)
            return new LoopVerdict(LoopAction.Continue, 0, null);

        detections++;
        var summary = DescribeRecentCycle(cycleLen);

        if (detections == 1)
        {
            var hint = $"Reflexion: detected a {cycleLen}-step loop ({summary}) with no screen progress. " +
                       "Do NOT repeat the same sequence; try an alternative (keyboard shortcut, apptool/mcp, scroll/zoom, or ask the owner).";
            return new LoopVerdict(LoopAction.Reflexion, cycleLen, hint);
        }

        if (detections == 2)
        {
            var hint = $"Escalating: {cycleLen}-step loop persisted ({summary}). Re-evaluate goal from scratch and pick a fundamentally different method.";
            return new LoopVerdict(LoopAction.Escalate, cycleLen, hint);
        }

        return new LoopVerdict(LoopAction.Abort, cycleLen, $"Loop persisted ({summary}) after reflexion and escalation.");
    }

    private int DetectCycleLength(string latestKind)
    {
        int n = window.Count;

        // 1-step cycle: A -> A (allow 2 repeats for intentional paging/scroll/navigation keys; trigger on 3rd).
        bool repeatableKind = latestKind is "scroll" or "glide" or "look" or "read" or "key";
        if (repeatableKind)
        {
            if (n >= 3 && window[n - 1].CombinedHash == window[n - 2].CombinedHash
                       && window[n - 2].CombinedHash == window[n - 3].CombinedHash)
                return 1;
        }
        else if (n >= 2 && window[n - 1].CombinedHash == window[n - 2].CombinedHash)
        {
            return 1;
        }

        // 2-step cycle: A -> B -> A -> B (with A != B).
        if (n >= 4
            && window[n - 1].CombinedHash == window[n - 3].CombinedHash
            && window[n - 2].CombinedHash == window[n - 4].CombinedHash
            && window[n - 1].CombinedHash != window[n - 2].CombinedHash)
        {
            return 2;
        }

        // 3-step cycle: A -> B -> C -> A -> B -> C.
        if (n >= 6
            && window[n - 1].CombinedHash == window[n - 4].CombinedHash
            && window[n - 2].CombinedHash == window[n - 5].CombinedHash
            && window[n - 3].CombinedHash == window[n - 6].CombinedHash
            && !(window[n - 1].CombinedHash == window[n - 2].CombinedHash && window[n - 2].CombinedHash == window[n - 3].CombinedHash))
        {
            return 3;
        }

        return 0;
    }

    private string DescribeRecentCycle(int k)
    {
        int start = Math.Max(0, window.Count - k);
        var parts = new List<string>(k);
        for (int i = start; i < window.Count; i++)
        {
            var e = window[i];
            parts.Add(string.IsNullOrEmpty(e.TargetKey) ? e.StepKind : $"{e.StepKind}({Core.Text.Prefix(e.TargetKey, 24)})");
        }
        return string.Join(" -> ", parts);
    }

    private static string NormalizeKey(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        return Core.Text.Prefix(WhitespaceRx.Replace(s.Trim(), " ").ToLowerInvariant(), 80);
    }

    private static ulong Fnv1a64(string text)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offset;
        foreach (char c in text)
        {
            hash ^= (byte)(c & 0xFF);
            hash *= prime;
            if (c > 0xFF)
            {
                hash ^= (byte)(c >> 8);
                hash *= prime;
            }
        }
        return hash;
    }
}

/// <summary>
/// Compact (~150-token) persistent task state that survives 12-picture ACP session rotations
/// and formats cleanly into at most 4 dense lines for <see cref="Prompt.Turn"/>.
/// </summary>
public sealed class TaskLedger
{
    public const int MaxMilestones = 6;
    public const int MaxFailures = 4;
    public const int MaxFacts = 6;

    private readonly List<string> completedMilestones = new();
    private readonly List<string> failedApproaches = new();
    private readonly List<string> keyFacts = new();

    public string Goal { get; set; } = "";
    public string CurrentSubgoal { get; set; } = "";
    public IReadOnlyList<string> CompletedMilestones => completedMilestones;
    public IReadOnlyList<string> FailedApproaches => failedApproaches;
    public IReadOnlyList<string> KeyFacts => keyFacts;

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Goal)
        && completedMilestones.Count == 0
        && string.IsNullOrWhiteSpace(CurrentSubgoal)
        && failedApproaches.Count == 0
        && keyFacts.Count == 0;

    public void SetGoal(string? goal) => Goal = CleanItem(goal, 120);

    public void SetCurrentSubgoal(string? subgoal) => CurrentSubgoal = CleanItem(subgoal, 90);

    public void AddMilestone(string? milestone) => AddBounded(completedMilestones, milestone, MaxMilestones, 70);

    public void AddFailedApproach(string? failure) => AddBounded(failedApproaches, failure, MaxFailures, 80);

    public void AddKeyFact(string? fact) => AddBounded(keyFacts, fact, MaxFacts, 80);

    public void Clear()
    {
        Goal = "";
        CurrentSubgoal = "";
        completedMilestones.Clear();
        failedApproaches.Clear();
        keyFacts.Clear();
    }

    /// <summary>Formats the ledger into at most 4 compact lines (~150 tokens) for tail prompt injection.</summary>
    public string ToPromptBlock()
    {
        if (IsEmpty) return "";
        var lines = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(Goal))
            lines.Add($"Goal: {CleanItem(Goal, 120)}");

        if (completedMilestones.Count > 0 || !string.IsNullOrWhiteSpace(CurrentSubgoal))
        {
            var sb = new StringBuilder();
            if (completedMilestones.Count > 0)
                sb.Append("Done: ").Append(string.Join("; ", completedMilestones));
            if (!string.IsNullOrWhiteSpace(CurrentSubgoal))
            {
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append("Next: ").Append(CleanItem(CurrentSubgoal, 90));
            }
            lines.Add(Core.Text.Prefix(sb.ToString(), 220));
        }

        if (failedApproaches.Count > 0)
            lines.Add(Core.Text.Prefix("Avoid (failed): " + string.Join("; ", failedApproaches), 180));

        if (keyFacts.Count > 0)
            lines.Add(Core.Text.Prefix("Facts: " + string.Join("; ", keyFacts), 180));

        return string.Join("\n", lines);
    }

    public string ToJson() => JsonSerializer.Serialize(new Snapshot(
        Goal,
        CurrentSubgoal,
        completedMilestones.ToList(),
        failedApproaches.ToList(),
        keyFacts.ToList()));

    public static TaskLedger FromJson(string? json)
    {
        var ledger = new TaskLedger();
        if (string.IsNullOrWhiteSpace(json)) return ledger;
        try
        {
            var snap = JsonSerializer.Deserialize<Snapshot>(json);
            if (snap is null) return ledger;
            ledger.SetGoal(snap.Goal);
            ledger.SetCurrentSubgoal(snap.CurrentSubgoal);
            if (snap.CompletedMilestones is not null)
                foreach (var m in snap.CompletedMilestones) ledger.AddMilestone(m);
            if (snap.FailedApproaches is not null)
                foreach (var f in snap.FailedApproaches) ledger.AddFailedApproach(f);
            if (snap.KeyFacts is not null)
                foreach (var k in snap.KeyFacts) ledger.AddKeyFact(k);
        }
        catch { }
        return ledger;
    }

    private sealed record Snapshot(
        string Goal,
        string CurrentSubgoal,
        List<string>? CompletedMilestones,
        List<string>? FailedApproaches,
        List<string>? KeyFacts);

    private static void AddBounded(List<string> list, string? raw, int max, int itemMaxLen)
    {
        var clean = CleanItem(raw, itemMaxLen);
        if (clean.Length == 0) return;
        list.RemoveAll(x => x.Equals(clean, StringComparison.OrdinalIgnoreCase));
        list.Add(clean);
        while (list.Count > max) list.RemoveAt(0);
    }

    private static string CleanItem(string? raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var flat = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return Core.Text.Prefix(flat, maxLen);
    }
}
