using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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

/// <summary>A relevant fact or past turn retrieved by <see cref="MemoryStore.SearchRelevant"/>.</summary>
public sealed record MemorySearchHit(string Kind, string Text, DateTimeOffset At, double Score, bool FromArchive);

/// <summary>
/// Thread-safe persistent memory store combining:
/// 1) A fast hot working window (40 facts / 12 recent turns in <c>memory.json</c> for instant Turn-1 injection), and
/// 2) A searchable long-term local archive (<c>memory-archive.json</c>) that preserves evicted facts and turns
///    with optional compact FP16 semantic embeddings so JARVIS never suffers permanent FIFO amnesia.
/// </summary>
public sealed class MemoryStore
{
    public const int MaxFacts = 40;
    public const int MaxRecent = 12;
    public const int MaxFactChars = 160;
    public const int MaxArchivedFacts = 2000;
    public const int MaxArchivedTurns = 1000;
    private const int MaxStoredSteps = 8;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class Snapshot
    {
        public List<MemoryFact> Facts { get; set; } = new();
        public List<MemoryTurn> Recent { get; set; } = new();
    }

    private sealed class ArchivedFactEntry
    {
        public string Text { get; set; } = "";
        public DateTimeOffset SavedAt { get; set; }
        public string? EmbeddingBase64 { get; set; }
    }

    private sealed class ArchivedTurnEntry
    {
        public int Id { get; set; }
        public string Said { get; set; } = "";
        public string App { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Answer { get; set; }
        public string End { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public string? EmbeddingBase64 { get; set; }
    }

    private sealed class ArchiveSnapshot
    {
        public List<ArchivedFactEntry> Facts { get; set; } = new();
        public List<ArchivedTurnEntry> Turns { get; set; } = new();
    }

    private readonly object gate = new();
    private readonly List<MemoryFact> facts = new();
    private readonly List<MemoryTurn> recent = new();
    private readonly List<ArchivedFactEntry> archivedFacts = new();
    private readonly List<ArchivedTurnEntry> archivedTurns = new();
    private readonly Dictionary<string, byte[]> hotEmbeddings = new(StringComparer.OrdinalIgnoreCase);

    public string? FilePath { get; }
    public string? ArchivePath { get; }
    public IEmbeddingProvider? Embedder { get; set; }

    public int FactCount { get { lock (gate) return facts.Count; } }
    public int RecentCount { get { lock (gate) return recent.Count; } }
    public int ArchivedFactCount { get { lock (gate) return archivedFacts.Count; } }
    public int ArchivedTurnCount { get { lock (gate) return archivedTurns.Count; } }
    public int LastId
    {
        get
        {
            lock (gate)
            {
                int maxHot = recent.Count == 0 ? 0 : recent.Max(t => t.Id);
                int maxArc = archivedTurns.Count == 0 ? 0 : archivedTurns.Max(t => t.Id);
                return Math.Max(maxHot, maxArc);
            }
        }
    }

    public MemoryStore(string? path = null)
    {
        FilePath = path;
        if (!string.IsNullOrEmpty(path))
        {
            var dir = Path.GetDirectoryName(path);
            ArchivePath = string.IsNullOrEmpty(dir) ? "memory-archive.json" : Path.Combine(dir, "memory-archive.json");
        }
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
                        {
                            int overflow = store.facts.Count - MaxFacts;
                            for (int i = 0; i < overflow; i++)
                                store.ArchiveFactLocked(store.facts[i], null);
                            store.facts.RemoveRange(0, overflow);
                        }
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
                        {
                            int overflow = store.recent.Count - MaxRecent;
                            for (int i = 0; i < overflow; i++)
                                store.ArchiveTurnLocked(store.recent[i], null);
                            store.recent.RemoveRange(0, overflow);
                        }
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

        if (!string.IsNullOrEmpty(store.ArchivePath) && File.Exists(store.ArchivePath))
        {
            try
            {
                var arc = JsonSerializer.Deserialize<ArchiveSnapshot>(File.ReadAllText(store.ArchivePath), JsonOptions);
                if (arc is not null)
                {
                    if (arc.Facts is not null)
                    {
                        foreach (var f in arc.Facts)
                        {
                            var cleaned = Normalize(f.Text);
                            if (cleaned.Length > 0)
                                store.archivedFacts.Add(new ArchivedFactEntry { Text = cleaned, SavedAt = f.SavedAt, EmbeddingBase64 = f.EmbeddingBase64 });
                        }
                        if (store.archivedFacts.Count > MaxArchivedFacts)
                            store.archivedFacts.RemoveRange(0, store.archivedFacts.Count - MaxArchivedFacts);
                    }
                    if (arc.Turns is not null)
                    {
                        foreach (var t in arc.Turns)
                        {
                            if (t is not null && !string.IsNullOrWhiteSpace(t.Said))
                                store.archivedTurns.Add(t);
                        }
                        if (store.archivedTurns.Count > MaxArchivedTurns)
                            store.archivedTurns.RemoveRange(0, store.archivedTurns.Count - MaxArchivedTurns);
                    }
                }
            }
            catch
            {
                store.archivedFacts.Clear();
                store.archivedTurns.Clear();
            }
        }

        return store;
    }

    public bool Remember(string raw)
    {
        var cleaned = Normalize(raw);
        if (cleaned.Length == 0) return false;
        var vecBlob = TryEmbedPassageBlob(cleaned);

        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (vecBlob is not null) hotEmbeddings[cleaned] = vecBlob;
            bool archiveDirty = false;

            // Remove any older duplicate in the archive if re-remembered in hot window.
            if (archivedFacts.RemoveAll(f => string.Equals(f.Text, cleaned, StringComparison.OrdinalIgnoreCase)) > 0)
                archiveDirty = true;

            var existing = facts.FindIndex(f => string.Equals(f.Text, cleaned, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                facts[existing] = facts[existing] with { SavedAt = now };
            }
            else
            {
                facts.Add(new MemoryFact(cleaned, now));
                if (facts.Count > MaxFacts)
                {
                    int overflow = facts.Count - MaxFacts;
                    for (int i = 0; i < overflow; i++)
                    {
                        var evicted = facts[i];
                        hotEmbeddings.TryGetValue(evicted.Text, out var evictedBlob);
                        hotEmbeddings.Remove(evicted.Text);
                        ArchiveFactLocked(evicted, evictedBlob);
                        archiveDirty = true;
                    }
                    facts.RemoveRange(0, overflow);
                }
            }
            SaveLocked();
            if (archiveDirty) SaveArchiveLocked();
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
            bool Matches(string text) =>
                text.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || (qKey.Length > 0 && Router.Key(text).Contains(qKey, StringComparison.Ordinal));

            var removedHot = facts.RemoveAll(f =>
            {
                if (!Matches(f.Text)) return false;
                hotEmbeddings.Remove(f.Text);
                return true;
            });
            var removedArc = archivedFacts.RemoveAll(f => Matches(f.Text));

            if (removedHot > 0) SaveLocked();
            if (removedArc > 0) SaveArchiveLocked();
            return removedHot + removedArc;
        }
    }

    public void RecordTurn(Done done, DateTimeOffset at)
    {
        var steps = done.Steps
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => Prompt.Clean(s, 140))
            .TakeLast(MaxStoredSteps)
            .ToList();
        var turn = new MemoryTurn(
            done.Id,
            Prompt.Clean(done.Said, 240),
            Prompt.Clean(done.App, 60),
            Prompt.Clean(done.Title, 100),
            steps,
            done.Answer is null ? null : Prompt.Clean(done.Answer, 200),
            Prompt.Clean(done.End, 40),
            at);
        var turnKey = TurnSummaryText(turn.Said, turn.App, turn.Title, turn.Answer);
        var vecBlob = TryEmbedPassageBlob(turnKey);

        lock (gate)
        {
            if (vecBlob is not null) hotEmbeddings[$"turn:{turn.Id}"] = vecBlob;
            bool archiveDirty = false;
            recent.Add(turn);
            if (recent.Count > MaxRecent)
            {
                int overflow = recent.Count - MaxRecent;
                for (int i = 0; i < overflow; i++)
                {
                    var evicted = recent[i];
                    var key = $"turn:{evicted.Id}";
                    hotEmbeddings.TryGetValue(key, out var evictedBlob);
                    hotEmbeddings.Remove(key);
                    ArchiveTurnLocked(evicted, evictedBlob);
                    archiveDirty = true;
                }
                recent.RemoveRange(0, overflow);
            }
            SaveLocked();
            if (archiveDirty) SaveArchiveLocked();
        }
    }

    /// <summary>
    /// Searches both archived and (optionally) hot memory facts + turns using hybrid lexical + SIMD semantic RRF.
    /// Retrieves older memories that rolled past the 40-fact / 12-turn hot window without permanent amnesia.
    /// </summary>
    public IReadOnlyList<MemorySearchHit> SearchRelevant(string query, float[]? queryVec = null, int topK = 6, bool includeHot = true)
    {
        topK = Math.Clamp(topK, 1, 30);
        if (string.IsNullOrWhiteSpace(query) && (queryVec is null || queryVec.Length == 0))
            return Array.Empty<MemorySearchHit>();

        if (queryVec is null && !string.IsNullOrWhiteSpace(query) && Embedder is { IsReady: true } emb)
            queryVec = emb.EmbedQuery(query);

        var items = new List<(int Idx, string Kind, string Text, DateTimeOffset At, bool FromArchive, byte[]? Blob)>();
        lock (gate)
        {
            if (includeHot)
            {
                foreach (var f in facts)
                {
                    hotEmbeddings.TryGetValue(f.Text, out var blob);
                    items.Add((items.Count, "fact", f.Text, f.SavedAt, false, blob));
                }
                foreach (var t in recent)
                {
                    hotEmbeddings.TryGetValue($"turn:{t.Id}", out var blob);
                    items.Add((items.Count, "turn", TurnSummaryText(t.Said, t.App, t.Title, t.Answer), t.At, false, blob));
                }
            }
            foreach (var f in archivedFacts)
            {
                byte[]? blob = TryDecodeBase64(f.EmbeddingBase64);
                items.Add((items.Count, "fact", f.Text, f.SavedAt, true, blob));
            }
            foreach (var t in archivedTurns)
            {
                byte[]? blob = TryDecodeBase64(t.EmbeddingBase64);
                items.Add((items.Count, "turn", TurnSummaryText(t.Said, t.App, t.Title, t.Answer), t.At, true, blob));
            }
        }

        if (items.Count == 0) return Array.Empty<MemorySearchHit>();

        var lexScored = new List<(int Idx, double Score)>();
        if (!string.IsNullOrWhiteSpace(query))
        {
            foreach (var it in items)
            {
                var sc = SemanticEngine.HybridLexicalScore(query, it.Text);
                if (sc >= 0.14)
                    lexScored.Add((it.Idx, sc));
            }
            lexScored.Sort((a, b) => b.Score.CompareTo(a.Score));
        }

        IReadOnlyList<(int Key, float Similarity)> semScored = Array.Empty<(int, float)>();
        if (queryVec is { Length: > 0 })
        {
            semScored = SemanticEngine.RankVectors(
                queryVec,
                items.Select(x => (x.Idx, x.Blob)),
                topK: Math.Max(topK * 3, 24),
                minSimilarity: 0.22f);
        }

        if (lexScored.Count == 0 && semScored.Count == 0)
            return Array.Empty<MemorySearchHit>();

        var lexIds = lexScored.Take(Math.Max(topK * 3, 24)).Select(x => x.Idx).ToList();
        var fused = ReciprocalRankFusion.Fuse(lexIds, semScored, limit: topK, minSemanticSimilarity: 0.22f);
        var results = new List<MemorySearchHit>(fused.Count);
        foreach (var f in fused)
        {
            var it = items[f.Key];
            results.Add(new MemorySearchHit(it.Kind, it.Text, it.At, f.Score, it.FromArchive));
        }
        return results;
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
            archivedFacts.Clear();
            archivedTurns.Clear();
            hotEmbeddings.Clear();
            SaveLocked();
            SaveArchiveLocked();
        }
    }

    private void ArchiveFactLocked(MemoryFact fact, byte[]? blob)
    {
        var idx = archivedFacts.FindIndex(f => string.Equals(f.Text, fact.Text, StringComparison.OrdinalIgnoreCase));
        var b64 = blob is { Length: > 0 } ? Convert.ToBase64String(blob) : null;
        if (idx >= 0)
        {
            archivedFacts[idx].SavedAt = fact.SavedAt;
            if (b64 is not null) archivedFacts[idx].EmbeddingBase64 = b64;
        }
        else
        {
            archivedFacts.Add(new ArchivedFactEntry { Text = fact.Text, SavedAt = fact.SavedAt, EmbeddingBase64 = b64 });
            if (archivedFacts.Count > MaxArchivedFacts)
                archivedFacts.RemoveRange(0, archivedFacts.Count - MaxArchivedFacts);
        }
    }

    private void ArchiveTurnLocked(MemoryTurn turn, byte[]? blob)
    {
        var b64 = blob is { Length: > 0 } ? Convert.ToBase64String(blob) : null;
        archivedTurns.Add(new ArchivedTurnEntry
        {
            Id = turn.Id,
            Said = turn.Said,
            App = turn.App,
            Title = turn.Title,
            Answer = turn.Answer,
            End = turn.End,
            At = turn.At,
            EmbeddingBase64 = b64,
        });
        if (archivedTurns.Count > MaxArchivedTurns)
            archivedTurns.RemoveRange(0, archivedTurns.Count - MaxArchivedTurns);
    }

    private byte[]? TryEmbedPassageBlob(string text)
    {
        try
        {
            var emb = Embedder;
            if (emb is null || !emb.IsReady) return null;
            var vec = emb.EmbedPassage(text);
            return vec is { Length: > 0 } ? Fp16VectorCodec.Pack(vec) : null;
        }
        catch { return null; }
    }

    private static byte[]? TryDecodeBase64(string? b64)
    {
        if (string.IsNullOrEmpty(b64)) return null;
        try { return Convert.FromBase64String(b64); }
        catch { return null; }
    }

    private static string TurnSummaryText(string said, string app, string title, string? answer)
    {
        var sb = new StringBuilder();
        sb.Append(said);
        if (!string.IsNullOrWhiteSpace(app)) sb.Append(" [").Append(app).Append(']');
        if (!string.IsNullOrWhiteSpace(title)) sb.Append(" — ").Append(title);
        if (!string.IsNullOrWhiteSpace(answer)) sb.Append(" => ").Append(answer);
        return sb.ToString();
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

    private void SaveArchiveLocked()
    {
        if (string.IsNullOrEmpty(ArchivePath)) return;
        try
        {
            var dir = Path.GetDirectoryName(ArchivePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var snap = new ArchiveSnapshot { Facts = archivedFacts.ToList(), Turns = archivedTurns.ToList() };
            var temp = ArchivePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snap, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, ArchivePath, true);
        }
        catch
        {
            // Keep in-memory archive working even if disk write fails temporarily.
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
