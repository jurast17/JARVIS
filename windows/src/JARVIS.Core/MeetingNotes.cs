using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record TranscriptSegment(int Index, string Speaker, string Text, DateTimeOffset TimestampUtc);

/// <summary>
/// Thread-safe rolling transcript buffer for Meeting, Call &amp; Lecture Co-Pilot.
/// Merges consecutive utterances from the same speaker within 6 seconds (up to 400 chars),
/// and supports live speaker renaming across both past and future diarized segments.
/// </summary>
public sealed class MeetingSessionBuffer
{
    public const int MaxSegments = 600;
    private readonly object gate = new();
    private readonly List<TranscriptSegment> segments = new();
    private readonly Dictionary<string, string> speakerAliases = new(StringComparer.OrdinalIgnoreCase);
    private int nextIndex = 1;
    private int version;
    private bool isActive;
    private string title = "";
    private DateTimeOffset? startedUtc;

    public bool IsActive { get { lock (gate) return isActive; } }
    public string Title { get { lock (gate) return title; } }
    public DateTimeOffset? StartedUtc { get { lock (gate) return startedUtc; } }
    public int Version { get { lock (gate) return version; } }
    public int Count { get { lock (gate) return segments.Count; } }

    public void Start(string title = "")
    {
        lock (gate)
        {
            isActive = true;
            this.title = string.IsNullOrWhiteSpace(title)
                ? $"Session {DateTime.Now:yyyy-MM-dd HH:mm}"
                : Core.Text.Prefix(title.Trim(), 80);
            startedUtc = DateTimeOffset.UtcNow;
            version++;
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (!isActive) return;
            isActive = false;
            version++;
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            segments.Clear();
            speakerAliases.Clear();
            nextIndex = 1;
            title = "";
            startedUtc = null;
            version++;
        }
    }

    public TranscriptSegment? AddSegment(string speaker, string text, DateTimeOffset nowUtc)
    {
        var clean = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length < 2) return null;
        var rawSpk = string.IsNullOrWhiteSpace(speaker) ? "Speaker" : speaker.Trim();

        lock (gate)
        {
            var spk = speakerAliases.TryGetValue(rawSpk, out var mapped) ? mapped : rawSpk;

            if (segments.Count > 0)
            {
                var last = segments[^1];
                if (string.Equals(last.Speaker, spk, StringComparison.OrdinalIgnoreCase)
                    && (nowUtc - last.TimestampUtc).TotalSeconds <= 6.0
                    && last.Text.Length + 1 + clean.Length <= 400)
                {
                    var merged = last with
                    {
                        Text = $"{last.Text} {clean}",
                        TimestampUtc = nowUtc,
                    };
                    segments[^1] = merged;
                    version++;
                    return merged;
                }
            }

            var seg = new TranscriptSegment(nextIndex++, spk, Core.Text.Prefix(clean, 500), nowUtc);
            segments.Add(seg);
            if (segments.Count > MaxSegments) segments.RemoveAt(0);
            version++;
            return seg;
        }
    }

    /// <summary>
    /// Renames all segments matching <paramref name="oldLabel"/> (case-insensitive) to <paramref name="newName"/>
    /// and remembers the alias so subsequent utterances from that speaker use the new name too.
    /// Returns the number of existing segments updated.
    /// </summary>
    public int RenameSpeaker(string oldLabel, string newName)
    {
        var oldClean = (oldLabel ?? "").Trim();
        var newClean = Core.Text.Prefix((newName ?? "").Trim(), 40);
        if (oldClean.Length == 0 || newClean.Length == 0) return 0;

        lock (gate)
        {
            // Remap any earlier alias chain that pointed to oldClean as well.
            var keysToRepoint = speakerAliases
                .Where(kv => string.Equals(kv.Value, oldClean, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in keysToRepoint)
                speakerAliases[k] = newClean;
            speakerAliases[oldClean] = newClean;

            int updated = 0;
            for (int i = 0; i < segments.Count; i++)
            {
                if (string.Equals(segments[i].Speaker, oldClean, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(segments[i].Speaker, newClean, StringComparison.Ordinal))
                    {
                        segments[i] = segments[i] with { Speaker = newClean };
                    }
                    updated++;
                }
            }

            if (updated > 0 || keysToRepoint.Count > 0)
                version++;
            return updated;
        }
    }

    /// <summary>Returns distinct speaker names observed in this session, in order of first appearance.</summary>
    public IReadOnlyList<string> Speakers()
    {
        lock (gate)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            foreach (var s in segments)
            {
                if (seen.Add(s.Speaker))
                    list.Add(s.Speaker);
            }
            return list;
        }
    }

    public IReadOnlyList<TranscriptSegment> Snapshot()
    {
        lock (gate) return segments.ToList();
    }

    public IReadOnlyList<TranscriptSegment> Recent(int max = 12)
    {
        max = Math.Clamp(max, 1, MaxSegments);
        lock (gate) return segments.Skip(Math.Max(0, segments.Count - max)).ToList();
    }

    public IReadOnlyList<TranscriptSegment> Search(string? query, int max = 10)
    {
        if (string.IsNullOrWhiteSpace(query)) return Recent(max);
        var q = query.Trim();
        lock (gate)
        {
            return segments
                .Where(s => s.Text.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || s.Speaker.Contains(q, StringComparison.OrdinalIgnoreCase))
                .TakeLast(Math.Clamp(max, 1, MaxSegments))
                .ToList();
        }
    }

    public string FullTranscriptText(int maxChars = 14000)
    {
        lock (gate)
        {
            var sb = new StringBuilder();
            foreach (var s in segments)
            {
                var line = $"[{s.TimestampUtc.LocalDateTime:HH:mm:ss}] {s.Speaker}: {s.Text}";
                if (sb.Length + line.Length + 1 > maxChars) break;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(line);
            }
            return sb.ToString();
        }
    }
}

/// <summary>
/// Extracts EN/UA action-item candidates locally and exports clean Markdown meeting notes.
/// </summary>
public static class MeetingNotesFormatter
{
    private static readonly Regex ActionItemRx = new(
        @"(?i)\b(todo|to[- ]do|action item|need to|we should|i['’]?ll send|will send|follow up|deadline|by tomorrow|by friday|by monday|remind me to|make sure to)\b|потрібно|треба|зробити|дедлайн|надіслати|відправити|перевірити|не\s+забути",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyList<string> ExtractActionItemCandidates(IReadOnlyList<TranscriptSegment> segments, int max = 10)
    {
        var items = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var seg in segments)
        {
            if (!ActionItemRx.IsMatch(seg.Text)) continue;
            var cleaned = Core.Text.Prefix(seg.Text.Trim(), 140);
            if (seen.Add(cleaned))
            {
                items.Add(cleaned);
                if (items.Count >= max) break;
            }
        }
        return items;
    }

    public static string BuildMarkdown(
        string title,
        DateTimeOffset startedLocal,
        IReadOnlyList<TranscriptSegment> segments,
        string? summary = null,
        IReadOnlyList<string>? actionItems = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {(string.IsNullOrWhiteSpace(title) ? "Meeting Notes" : title.Trim())}");
        sb.AppendLine();
        sb.AppendLine($"- **Date:** {startedLocal:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"- **Segments:** {segments.Count}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(summary))
        {
            sb.AppendLine("## Summary");
            sb.AppendLine();
            sb.AppendLine(summary.Trim());
            sb.AppendLine();
        }

        if (actionItems is { Count: > 0 })
        {
            sb.AppendLine("## Action Items");
            sb.AppendLine();
            foreach (var item in actionItems)
                sb.AppendLine($"- [ ] {item}");
            sb.AppendLine();
        }

        sb.AppendLine("## Transcript");
        sb.AppendLine();
        foreach (var s in segments)
            sb.AppendLine($"- `[{s.TimestampUtc.LocalDateTime:HH:mm:ss}]` **{s.Speaker}:** {s.Text}");

        return sb.ToString();
    }
}
