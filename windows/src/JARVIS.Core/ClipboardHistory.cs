namespace JARVIS.Core;

public enum ClipboardKind { Text, Url, FilePaths, Image }

public sealed record ClipboardEntry(
    int Id,
    ClipboardKind Kind,
    string Preview,
    string FullText,
    string? ImagePath,
    string SourceApp,
    DateTimeOffset CopiedUtc);

/// <summary>
/// Thread-safe private local ring buffer holding the last N clipboard items (text, URLs, file lists, images).
/// Deduplicates consecutive identical entries and reports evicted image paths for cleanup.
/// </summary>
public sealed class ClipboardRing
{
    private readonly object gate = new();
    private readonly int capacity;
    private readonly List<ClipboardEntry> entries = new();
    private int nextId = 1;

    public ClipboardRing(int capacity = 30) => this.capacity = Math.Clamp(capacity, 5, 200);

    public int Count { get { lock (gate) return entries.Count; } }

    /// <summary>Adds an item to the ring. Returns the ImagePath of any evicted entry so the caller can delete its temp PNG.</summary>
    public (ClipboardEntry Entry, string? EvictedImagePath) Add(
        ClipboardKind kind,
        string fullText,
        string? imagePath,
        string sourceApp,
        DateTimeOffset nowUtc)
    {
        var text = fullText ?? "";
        var preview = BuildPreview(kind, text, imagePath);
        lock (gate)
        {
            if (kind != ClipboardKind.Image && entries.Count > 0)
            {
                var top = entries[0];
                if (top.Kind == kind && string.Equals(top.FullText, text, StringComparison.Ordinal))
                {
                    var refreshed = top with { CopiedUtc = nowUtc, SourceApp = sourceApp };
                    entries[0] = refreshed;
                    return (refreshed, null);
                }
            }

            var entry = new ClipboardEntry(nextId++, kind, preview, text, imagePath, sourceApp, nowUtc);
            entries.Insert(0, entry);
            string? evicted = null;
            if (entries.Count > capacity)
            {
                evicted = entries[^1].ImagePath;
                entries.RemoveAt(entries.Count - 1);
            }
            return (entry, evicted);
        }
    }

    public IReadOnlyList<ClipboardEntry> List(int max = 15)
    {
        lock (gate) return entries.Take(Math.Clamp(max, 1, capacity)).ToList();
    }

    public IReadOnlyList<ClipboardEntry> Search(string? query, int max = 10)
    {
        if (string.IsNullOrWhiteSpace(query)) return List(max);
        var q = query.Trim();
        lock (gate)
        {
            return entries
                .Where(e => e.FullText.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || e.Preview.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || e.SourceApp.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Take(Math.Clamp(max, 1, capacity))
                .ToList();
        }
    }

    public ClipboardEntry? Get(int id)
    {
        lock (gate) return entries.FirstOrDefault(e => e.Id == id);
    }

    public IReadOnlyList<string> Clear()
    {
        lock (gate)
        {
            var images = entries.Select(e => e.ImagePath).Where(p => !string.IsNullOrEmpty(p)).Cast<string>().ToList();
            entries.Clear();
            return images;
        }
    }

    public static ClipboardKind ClassifyText(string text)
    {
        var t = (text ?? "").Trim();
        if ((t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            && !t.Contains('\n') && !t.Contains(' ')
            && Uri.TryCreate(t, UriKind.Absolute, out _))
            return ClipboardKind.Url;
        return ClipboardKind.Text;
    }

    private static string BuildPreview(ClipboardKind kind, string text, string? imagePath)
    {
        if (kind == ClipboardKind.Image)
            return string.IsNullOrWhiteSpace(imagePath) ? "[image]" : $"[image] {Path.GetFileName(imagePath)}";
        var flat = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (kind == ClipboardKind.FilePaths)
        {
            var files = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return files.Length == 1 ? Path.GetFileName(files[0]) : $"{files.Length} files: {Path.GetFileName(files[0])}...";
        }
        return Core.Text.Prefix(flat, 90);
    }
}
