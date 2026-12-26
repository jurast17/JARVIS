using System.Text.Json;

namespace JARVIS.Core;

/// <summary>One completed assistant request and optional reply for the Console / History panel.</summary>
public sealed record HistoryEntry(
    int Id,
    string Request,
    string? Answer,
    string App,
    string End,
    int Steps,
    DateTimeOffset AtUtc);

/// <summary>
/// Thread-safe persistent transcript &amp; answer history (independent of MemoryEnabled so the Console panel
/// always supports "repeat last answer", "copy last answer", and one-click re-run).
/// </summary>
public sealed class HistoryStore
{
    public const int MaxEntries = 80;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object gate = new();
    private readonly List<HistoryEntry> entries = new();

    public string? FilePath { get; }
    public int Version { get; private set; }
    public int Count { get { lock (gate) return entries.Count; } }

    public HistoryStore(string? path = null)
    {
        FilePath = path;
    }

    public static HistoryStore Load(string path)
    {
        var store = new HistoryStore(path);
        try
        {
            if (File.Exists(path))
            {
                var items = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path), JsonOptions);
                if (items is not null)
                {
                    foreach (var item in items)
                    {
                        if (item is null || string.IsNullOrWhiteSpace(item.Request)) continue;
                        store.entries.Add(item);
                    }
                    if (store.entries.Count > MaxEntries)
                        store.entries.RemoveRange(0, store.entries.Count - MaxEntries);
                }
            }
        }
        catch
        {
            store.entries.Clear();
        }
        return store;
    }

    public void Add(HistoryEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Request)) return;
        lock (gate)
        {
            var cleaned = entry with
            {
                Request = Text.Prefix(entry.Request.Trim(), 320),
                Answer = string.IsNullOrWhiteSpace(entry.Answer) ? null : Text.Prefix(entry.Answer.Trim(), 1200),
                App = Text.Prefix((entry.App ?? "").Trim(), 60),
                End = Text.Prefix((entry.End ?? "").Trim(), 40),
            };
            entries.Add(cleaned);
            if (entries.Count > MaxEntries)
                entries.RemoveRange(0, entries.Count - MaxEntries);
            Version++;
            SaveLocked();
        }
    }

    public IReadOnlyList<HistoryEntry> Snapshot(int max = MaxEntries)
    {
        lock (gate)
        {
            return entries
                .AsEnumerable()
                .Reverse()
                .Take(Math.Max(0, max))
                .ToList();
        }
    }

    public string? LatestAnswer()
    {
        lock (gate)
        {
            for (int i = entries.Count - 1; i >= 0; i--)
                if (!string.IsNullOrWhiteSpace(entries[i].Answer))
                    return entries[i].Answer;
            return null;
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
            Version++;
            SaveLocked();
        }
    }

    private void SaveLocked()
    {
        if (string.IsNullOrWhiteSpace(FilePath)) return;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entries, JsonOptions));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}
