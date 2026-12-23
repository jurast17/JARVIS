using System.Text;
using System.Text.Json;

namespace JARVIS.Core;

/// <summary>A durable fact or preference saved about the owner across sessions.</summary>
public sealed record MemoryFact(string Text, DateTimeOffset SavedAt);

/// <summary>A persisted record of a finished request for short-term continuity across restarts.</summary>
public sealed record MemoryTurn(
    int Id,
    string Said,
    string App,
    string Title,
    List<string> Steps,
    string? Answer,
    string End,
    DateTimeOffset At);

/// <summary>
/// Thread-safe persistent memory store combining durable owner facts and recent conversation turns.
/// Writes atomically to disk when a file path is provided.
/// </summary>
public sealed class MemoryStore
{
    public const int MaxFacts = 40;
    public const int MaxRecent = 12;
    public const int MaxFactChars = 160;
    private const int MaxStoredSteps = 8;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed class Snapshot
    {
        public List<MemoryFact> Facts { get; set; } = new();
        public List<MemoryTurn> Recent { get; set; } = new();
    }

    private readonly object gate = new();
    private readonly List<MemoryFact> facts = new();
    private readonly List<MemoryTurn> recent = new();

    public string? FilePath { get; }

    public int FactCount { get { lock (gate) return facts.Count; } }
    public int RecentCount { get { lock (gate) return recent.Count; } }
    public int LastId { get { lock (gate) return recent.Count == 0 ? 0 : recent.Max(t => t.Id); } }

    public MemoryStore(string? path = null)
    {
        FilePath = path;
    }

    public static MemoryStore Load(string path)
    {
        var store = new MemoryStore(path);
        try
        {
            if (File.Exists(path))
            {
                var snap = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path), JsonOptions);
                if (snap is not null)
                {
                    if (snap.Facts is not null)
                    {
                        foreach (var f in snap.Facts)
                        {
                            var cleaned = Normalize(f.Text);
                            if (cleaned.Length > 0) store.facts.Add(new MemoryFact(cleaned, f.SavedAt));
                        }
                        if (store.facts.Count > MaxFacts)
                            store.facts.RemoveRange(0, store.facts.Count - MaxFacts);
                    }
                    if (snap.Recent is not null)
                    {
                        foreach (var t in snap.Recent)
                        {
                            if (t is null) continue;
                            var steps = t.Steps?.Where(s => !string.IsNullOrWhiteSpace(s))
                                .TakeLast(MaxStoredSteps).ToList() ?? new List<string>();
                            store.recent.Add(t with { Steps = steps });
                        }
                        if (store.recent.Count > MaxRecent)
                            store.recent.RemoveRange(0, store.recent.Count - MaxRecent);
                    }
                }
            }
        }
        catch
        {
            // Corrupt or unreadable memory file: start clean without crashing the app.
            store.facts.Clear();
            store.recent.Clear();
        }
        return store;
    }

    public bool Remember(string raw)
    {
        var cleaned = Normalize(raw);
        if (cleaned.Length == 0) return false;
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            var existing = facts.FindIndex(f => string.Equals(f.Text, cleaned, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                facts[existing] = facts[existing] with { SavedAt = now };
            }
            else
            {
                facts.Add(new MemoryFact(cleaned, now));
                if (facts.Count > MaxFacts)
                    facts.RemoveRange(0, facts.Count - MaxFacts);
            }
            SaveLocked();
        }
        return true;
    }

    public int ForgetFact(string query)
    {
        var trimmed = Normalize(query);
        if (trimmed.Length == 0) return 0;
        var qKey = Router.Key(trimmed);
        lock (gate)
        {
            var removed = facts.RemoveAll(f =>
                f.Text.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || (qKey.Length > 0 && Router.Key(f.Text).Contains(qKey, StringComparison.Ordinal)));
            if (removed > 0) SaveLocked();
            return removed;
        }
    }

    public void RecordTurn(Done done, DateTimeOffset at)
    {
        lock (gate)
        {
            var steps = done.Steps
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => Prompt.Clean(s, 140))
                .TakeLast(MaxStoredSteps)
                .ToList();
            recent.Add(new MemoryTurn(
                done.Id,
                Prompt.Clean(done.Said, 240),
                Prompt.Clean(done.App, 60),
                Prompt.Clean(done.Title, 100),
                steps,
                done.Answer is null ? null : Prompt.Clean(done.Answer, 200),
                Prompt.Clean(done.End, 40),
                at));
            if (recent.Count > MaxRecent)
                recent.RemoveRange(0, recent.Count - MaxRecent);
            SaveLocked();
        }
    }

    public IReadOnlyList<string> FactsForPrompt()
    {
        lock (gate)
            return facts.Select(f => Prompt.Clean(f.Text, MaxFactChars)).ToList();
    }

    public List<(Done Done, int Minutes)> RecentForPrompt(DateTimeOffset now)
    {
        lock (gate)
        {
            var list = new List<(Done, int)>(recent.Count);
            foreach (var t in recent)
            {
                var d = new Done(t.Id, t.Said, t.App, t.Steps.ToList(), t.Answer, t.End) { Title = t.Title };
                var mins = Math.Max(0, (int)((now - t.At).TotalMinutes));
                list.Add((d, mins));
            }
            return list;
        }
    }

    public IReadOnlyList<MemoryFact> SnapshotFacts()
    {
        lock (gate) return facts.ToList();
    }

    public void ClearAll()
    {
        lock (gate)
        {
            facts.Clear();
            recent.Clear();
            SaveLocked();
        }
    }

    private void SaveLocked()
    {
        if (string.IsNullOrEmpty(FilePath)) return;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var snap = new Snapshot { Facts = facts.ToList(), Recent = recent.ToList() };
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snap, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, FilePath, true);
        }
        catch
        {
            // Keep in-memory state working even if disk write fails temporarily.
        }
    }

    private static string Normalize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        var lastSpace = false;
        foreach (var ch in raw.Trim())
        {
            var isWs = Core.Text.IsNewline(ch) || char.IsWhiteSpace(ch);
            if (isWs)
            {
                if (!lastSpace) { sb.Append(' '); lastSpace = true; }
            }
            else
            {
                sb.Append(ch);
                lastSpace = false;
            }
        }
        return Core.Text.Prefix(sb.ToString().Trim(), MaxFactChars);
    }
}
