using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using JARVIS.Core;
using Microsoft.Data.Sqlite;

namespace JARVIS.App;

/// <summary>
/// Opt-in 100% local visual activity timeline ("Private Recall") backed by pooled WAL SQLite FTS5 +
/// optional FP16 semantic embeddings.
/// Uses fast 2 ms <c>StretchBlt</c> / <c>LockBits</c> thumbnail diffing (zero LOH churn when static),
/// O(log N) FTS5 <c>rowid == timeline_meta.id</c> indexed lookup &amp; deletion, strictly skips password apps
/// &amp; incognito/private browser windows, and supports bilingual hybrid search.
/// </summary>
internal sealed class TimelineStore : IDisposable
{
    private readonly string dbPath;
    private readonly Settings settings;
    private readonly object gate = new();
    private CancellationTokenSource? loopCts;
    private byte[]? prevThumb;
    private string lastWindowKey = "";

    public bool Active => loopCts is not null && !loopCts.IsCancellationRequested;
    public IEmbeddingProvider? Embedder { get; set; }
    public event Action? Changed;

    public TimelineStore(Settings settings, string? dbPath = null)
    {
        this.settings = settings;
        this.dbPath = dbPath ?? Path.Combine(Settings.LocalFolder, "timeline.db");
        EnsureSchema();
    }

    private SqliteConnection Open()
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var conn = new SqliteConnection($"Data Source={dbPath};Pooling=True");
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-4000; PRAGMA busy_timeout=3000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void EnsureSchema()
    {
        try
        {
            lock (gate)
            {
                using var conn = Open();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = """
                        PRAGMA journal_mode=WAL;
                        CREATE TABLE IF NOT EXISTS timeline_meta (
                            id INTEGER PRIMARY KEY AUTOINCREMENT,
                            captured_ticks INTEGER NOT NULL,
                            app TEXT NOT NULL,
                            title TEXT NOT NULL,
                            ocr_text TEXT NOT NULL DEFAULT '',
                            embedding BLOB
                        );
                        CREATE INDEX IF NOT EXISTS idx_timeline_meta_captured ON timeline_meta(captured_ticks DESC);
                        CREATE VIRTUAL TABLE IF NOT EXISTS timeline_fts USING fts5(
                            meta_id UNINDEXED,
                            app,
                            title,
                            ocr_text,
                            tokenize='unicode61'
                        );
                        """;
                    cmd.ExecuteNonQuery();
                }

                // Idempotent migration for pre-v4 timeline.db schemas lacking ocr_text / embedding or rowid-aligned FTS.
                var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var info = conn.CreateCommand())
                {
                    info.CommandText = "PRAGMA table_info(timeline_meta)";
                    using var r = info.ExecuteReader();
                    while (r.Read()) cols.Add(r.GetString(1));
                }

                bool migratedOcr = false;
                if (!cols.Contains("ocr_text"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE timeline_meta ADD COLUMN ocr_text TEXT NOT NULL DEFAULT ''";
                    alter.ExecuteNonQuery();
                    migratedOcr = true;
                }
                if (!cols.Contains("embedding"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE timeline_meta ADD COLUMN embedding BLOB";
                    alter.ExecuteNonQuery();
                }

                if (migratedOcr)
                {
                    // Backfill timeline_meta.ocr_text and align timeline_fts.rowid = timeline_meta.id once so all future lookups/deletes are O(log N).
                    using var tx = conn.BeginTransaction();
                    using (var backfill = conn.CreateCommand())
                    {
                        backfill.Transaction = tx;
                        backfill.CommandText = """
                            UPDATE timeline_meta
                            SET ocr_text = COALESCE((SELECT ocr_text FROM timeline_fts WHERE timeline_fts.meta_id = timeline_meta.id LIMIT 1), '');
                            DELETE FROM timeline_fts;
                            INSERT INTO timeline_fts(rowid, meta_id, app, title, ocr_text)
                            SELECT id, id, app, title, ocr_text FROM timeline_meta;
                            """;
                        backfill.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
            }
        }
        catch (Exception e) { Native.Log("timeline schema", e); }
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled && loopCts is null)
        {
            loopCts = new CancellationTokenSource();
            var ct = loopCts.Token;
            _ = Task.Run(() => CaptureLoopAsync(ct), ct);
            Changed?.Invoke();
        }
        else if (!enabled && loopCts is not null)
        {
            try { loopCts.Cancel(); } catch { }
            loopCts.Dispose();
            loopCts = null;
            prevThumb = null;
            lastWindowKey = "";
            Changed?.Invoke();
        }
    }

    private async Task CaptureLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(12));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!settings.TimelineEnabled) continue;
                try { CaptureOnce(); }
                catch (Exception e) { Native.Log("timeline capture", e); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void CaptureOnce()
    {
        var front = Front.Current();
        if (front is null || front.Hwnd == 0) return;
        var title = front.Title;
        if (TimelinePrivacy.IsSensitiveWindow(front.Exe, title)) return;

        var frame = Native.FrameRect(front.Hwnd);
        var w = frame.Right - frame.Left;
        var h = frame.Bottom - frame.Top;
        if (w < 64 || h < 64) return;

        // Fast 2 ms 64x36 thumbnail diff BEFORE allocating/capturing full window pixels (zero LOH churn while idle!).
        var thumb = ScreenLook.CaptureGrayThumbFast(front.Hwnd);
        if (thumb is null) return;

        var winKey = $"{front.Name}|{title}";
        bool changed = winKey != lastWindowKey || prevThumb is null || WatchMath.Significant(WatchMath.Compare(prevThumb, thumb));
        if (!changed) return;

        prevThumb = thumb;
        lastWindowKey = winKey;

        using var pooled = ScreenLook.CaptureRegionBitBltPooled(frame.Left, frame.Top, w, h);
        if (pooled is null) return;

        List<(string Text, RectD Rect)> ocrRaw;
        if (Math.Max(w, h) <= 1280)
        {
            ocrRaw = OcrFallback.RecognizePooledFrame(pooled);
        }
        else
        {
            var scale = 1280.0 / Math.Max(w, h);
            var cw = Math.Max(32, (int)Math.Round(w * scale));
            var ch = Math.Max(32, (int)Math.Round(h * scale));
            using var scaled = pooled.ToScaledBitmap(cw, ch, fastScale: true, drawCursor: false);
            ocrRaw = OcrFallback.RecognizeBitmap(scaled, pooled.DesktopArea);
        }

        var normalized = TimelinePrivacy.NormalizeOcr(ocrRaw.Select(x => x.Text), 2200);
        if (normalized.Length < 8 && string.IsNullOrWhiteSpace(title)) return;

        // Compute optional FP16 embedding OUTSIDE the DB lock.
        byte[]? embeddingBlob = null;
        if (Embedder is { IsReady: true } emb)
        {
            try
            {
                var vec = emb.EmbedPassage($"{front.Name} — {title}\n{normalized}");
                if (vec is { Length: > 0 })
                    embeddingBlob = Fp16VectorCodec.Pack(vec);
            }
            catch { }
        }

        var shortTitle = Native.Prefix(title, 180);
        lock (gate)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            long metaId;
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO timeline_meta(captured_ticks, app, title, ocr_text, embedding) VALUES($t, $a, $ti, $o, $e); SELECT last_insert_rowid();";
                ins.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.UtcTicks);
                ins.Parameters.AddWithValue("$a", front.Name);
                ins.Parameters.AddWithValue("$ti", shortTitle);
                ins.Parameters.AddWithValue("$o", normalized);
                ins.Parameters.Add("$e", SqliteType.Blob).Value = embeddingBlob is { Length: > 0 } ? embeddingBlob : DBNull.Value;
                metaId = Convert.ToInt64(ins.ExecuteScalar());
            }
            using (var insFts = conn.CreateCommand())
            {
                insFts.Transaction = tx;
                // Explicit rowid = metaId gives O(log N) indexed FTS5 lookup and deletion!
                insFts.CommandText = "INSERT INTO timeline_fts(rowid, meta_id, app, title, ocr_text) VALUES($id, $id, $a, $ti, $o)";
                insFts.Parameters.AddWithValue("$id", metaId);
                insFts.Parameters.AddWithValue("$a", front.Name);
                insFts.Parameters.AddWithValue("$ti", shortTitle);
                insFts.Parameters.AddWithValue("$o", normalized);
                insFts.ExecuteNonQuery();
            }

            var cutoff = (DateTimeOffset.UtcNow - TimelinePrivacy.RetentionSpan(settings.TimelineRetention)).UtcTicks;
            using (var prune = conn.CreateCommand())
            {
                prune.Transaction = tx;
                prune.CommandText = """
                    DELETE FROM timeline_fts WHERE rowid IN (SELECT id FROM timeline_meta WHERE captured_ticks < $c);
                    DELETE FROM timeline_meta WHERE captured_ticks < $c;
                    """;
                prune.Parameters.AddWithValue("$c", cutoff);
                prune.ExecuteNonQuery();
            }
            tx.Commit();
        }
        Changed?.Invoke();
    }

    /// <summary>Deletes a single timeline entry by its indexed <paramref name="metaId"/> in O(log N) time.</summary>
    public bool Delete(long metaId)
    {
        if (metaId <= 0) return false;
        int affected = 0;
        lock (gate)
        {
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var delFts = conn.CreateCommand())
                {
                    delFts.Transaction = tx;
                    delFts.CommandText = "DELETE FROM timeline_fts WHERE rowid = $id";
                    delFts.Parameters.AddWithValue("$id", metaId);
                    delFts.ExecuteNonQuery();
                }
                using (var delMeta = conn.CreateCommand())
                {
                    delMeta.Transaction = tx;
                    delMeta.CommandText = "DELETE FROM timeline_meta WHERE id = $id";
                    delMeta.Parameters.AddWithValue("$id", metaId);
                    affected = delMeta.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception e) { Native.Log("timeline delete", e); }
        }
        if (affected > 0) Changed?.Invoke();
        return affected > 0;
    }

    public int Count()
    {
        lock (gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM timeline_meta";
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
            catch { return 0; }
        }
    }

    public IReadOnlyList<TimelineEntry> Recent(int limit = 8)
    {
        var list = new List<TimelineEntry>();
        lock (gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT id, captured_ticks, app, title, ocr_text
                    FROM timeline_meta
                    ORDER BY captured_ticks DESC
                    LIMIT $lim
                    """;
                cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 30));
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var ocr = r.GetString(4);
                    list.Add(new TimelineEntry(
                        r.GetInt64(0),
                        new DateTimeOffset(r.GetInt64(1), TimeSpan.Zero),
                        r.GetString(2),
                        r.GetString(3),
                        ocr,
                        Native.Prefix(ocr.Replace('\n', ' '), 160)));
                }
            }
            catch { }
        }
        return list;
    }

    public IReadOnlyList<TimelineEntry> Search(string query, int limit = 8)
    {
        if (string.IsNullOrWhiteSpace(query)) return Recent(limit);
        var list = new List<TimelineEntry>();
        lock (gate)
        {
            try
            {
                using var conn = Open();
                var ftsQ = KnowledgeIndex.BuildFtsQuery(query, matchAny: false);
                if (ftsQ.Length > 0)
                {
                    RunFts(conn, ftsQ, limit, list);
                    if (list.Count == 0)
                    {
                        var ftsAny = KnowledgeIndex.BuildFtsQuery(query, matchAny: true);
                        if (ftsAny.Length > 0 && ftsAny != ftsQ) RunFts(conn, ftsAny, limit, list);
                    }
                }
                if (list.Count == 0)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = """
                        SELECT id, captured_ticks, app, title, ocr_text
                        FROM timeline_meta
                        WHERE app LIKE $q OR title LIKE $q OR ocr_text LIKE $q
                        ORDER BY captured_ticks DESC
                        LIMIT $lim
                        """;
                    cmd.Parameters.AddWithValue("$q", "%" + query.Trim() + "%");
                    cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 30));
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var ocr = r.GetString(4);
                        list.Add(new TimelineEntry(r.GetInt64(0), new DateTimeOffset(r.GetInt64(1), TimeSpan.Zero), r.GetString(2), r.GetString(3), ocr, Native.Prefix(ocr.Replace('\n', ' '), 160)));
                    }
                }
            }
            catch { }
        }
        return list;
    }

    /// <summary>
    /// Hybrid bilingual EN↔UA search over timeline activity fusing FTS5 lexical hits with dense FP16 SIMD
    /// semantic vectors via <see cref="ReciprocalRankFusion"/>.
    /// </summary>
    public IReadOnlyList<TimelineEntry> SearchHybrid(string query, float[]? queryVec, int limit = 8)
    {
        limit = Math.Clamp(limit, 1, 30);
        if (string.IsNullOrWhiteSpace(query) && (queryVec is null || queryVec.Length == 0))
            return Recent(limit);

        if (queryVec is null && !string.IsNullOrWhiteSpace(query) && Embedder is { IsReady: true } emb)
            queryVec = emb.EmbedQuery(query);

        var lexical = string.IsNullOrWhiteSpace(query) ? Array.Empty<TimelineEntry>() : Search(query, Math.Max(limit * 3, 20));
        if (queryVec is null || queryVec.Length == 0)
            return lexical.Take(limit).ToList();

        var byId = new Dictionary<long, TimelineEntry>();
        var lexIds = new List<long>(lexical.Count);
        foreach (var e in lexical)
        {
            if (byId.TryAdd(e.Id, e))
                lexIds.Add(e.Id);
        }

        var vecCandidates = new List<(long Id, byte[]? Blob)>();
        lock (gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT id, captured_ticks, app, title, ocr_text, embedding FROM timeline_meta WHERE embedding IS NOT NULL";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetInt64(0);
                    var blob = (byte[])r.GetValue(5);
                    if (!byId.ContainsKey(id))
                    {
                        var ocr = r.GetString(4);
                        byId[id] = new TimelineEntry(
                            id,
                            new DateTimeOffset(r.GetInt64(1), TimeSpan.Zero),
                            r.GetString(2),
                            r.GetString(3),
                            ocr,
                            Native.Prefix(ocr.Replace('\n', ' '), 160));
                    }
                    vecCandidates.Add((id, blob));
                }
            }
            catch (SqliteException e)
            {
                Native.Log("timeline hybrid scan", e);
            }
        }

        if (vecCandidates.Count == 0)
            return lexical.Take(limit).ToList();

        var semRanked = SemanticEngine.RankVectors(queryVec, vecCandidates, topK: Math.Max(limit * 3, 24), minSimilarity: 0.22f);
        var fused = ReciprocalRankFusion.Fuse(lexIds, semRanked, limit: limit, minSemanticSimilarity: 0.22f);
        var results = new List<TimelineEntry>(fused.Count);
        foreach (var f in fused)
            if (byId.TryGetValue(f.Key, out var entry))
                results.Add(entry);
        return results;
    }

    public void Clear()
    {
        lock (gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM timeline_fts; DELETE FROM timeline_meta;";
                cmd.ExecuteNonQuery();
            }
            catch { }
        }
        Changed?.Invoke();
    }

    public Task<string> RunToolAsync(string action, string args, Settings s, Action saveSettings, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);
        switch (act)
        {
            case "status":
                return Task.FromResult($"Local Visual Timeline: {(Active ? "ACTIVE" : "paused (opt-in)")} | entries={Count()} | retention={s.TimelineRetention}");
            case "start":
                s.TimelineEnabled = true;
                saveSettings();
                SetEnabled(true);
                return Task.FromResult($"Local Visual Timeline started (retention={s.TimelineRetention}, password/incognito windows skipped).");
            case "stop":
                s.TimelineEnabled = false;
                saveSettings();
                SetEnabled(false);
                return Task.FromResult("Local Visual Timeline paused.");
            case "recent":
            {
                var lim = map.TryGetValue("limit", out var ls) && int.TryParse(ls, out var n) ? n : 8;
                var items = Recent(lim);
                if (items.Count == 0) return Task.FromResult("Timeline is empty.");
                return Task.FromResult(FormatEntries(items));
            }
            case "search":
            {
                var q = map.TryGetValue("query", out var qv) ? qv : args.Trim().Trim('"');
                var items = Embedder is { IsReady: true } ? SearchHybrid(q, null, 8) : Search(q, 8);
                if (items.Count == 0) return Task.FromResult($"No timeline entries matched '{q}'.");
                return Task.FromResult(FormatEntries(items));
            }
            case "clear":
                Clear();
                return Task.FromResult("Cleared local visual activity timeline.");
            default:
                throw new Miss($"Unknown timeline action '{act}'. Use status, search, recent, start, stop, or clear.");
        }
    }

    private static void RunFts(SqliteConnection conn, string ftsQ, int limit, List<TimelineEntry> list)
    {
        try
        {
            using var cmd = conn.CreateCommand();
            // Joins on indexed FTS5 rowid == timeline_meta.id (O(log N) B-tree join, zero full-table FTS scan!).
            cmd.CommandText = """
                SELECT m.id, m.captured_ticks, m.app, m.title, snippet(timeline_fts, 3, '[', ']', '...', 22)
                FROM timeline_fts
                JOIN timeline_meta m ON m.id = timeline_fts.rowid
                WHERE timeline_fts MATCH $q
                ORDER BY m.captured_ticks DESC
                LIMIT $lim
                """;
            cmd.Parameters.AddWithValue("$q", ftsQ);
            cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 30));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new TimelineEntry(r.GetInt64(0), new DateTimeOffset(r.GetInt64(1), TimeSpan.Zero), r.GetString(2), r.GetString(3), "", r.GetString(4).Replace('\n', ' ')));
        }
        catch (SqliteException) { }
    }

    private static string FormatEntries(IReadOnlyList<TimelineEntry> items)
    {
        var sb = new StringBuilder();
        foreach (var e in items)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append($"- [{e.CapturedUtc.LocalDateTime:HH:mm}] {e.App} — {Native.Prefix(e.Title, 50)}: {e.Snippet}");
        }
        return Native.Prefix(sb.ToString(), 2200);
    }

    /// <summary>Fast LockBits grayscale thumbnail builder (replaces slow per-pixel GetPixel loops).</summary>
    internal static byte[] BuildGrayThumb(Bitmap src)
    {
        const int tw = WatchMath.ThumbWidth, th = WatchMath.ThumbHeight;
        var buf = new byte[tw * th];
        using var small = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
            g.DrawImage(src, 0, 0, tw, th);
        }

        var rect = new Rectangle(0, 0, tw, th);
        var data = small.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        const int rowBytes = tw * 4;
        var raw = ArrayPool<byte>.Shared.Rent(rowBytes * th);
        try
        {
            if (data.Stride == rowBytes)
            {
                Marshal.Copy(data.Scan0, raw, 0, rowBytes * th);
            }
            else
            {
                for (int y = 0; y < th; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, raw, y * rowBytes, rowBytes);
            }
            for (int i = 0, p = 0; i < buf.Length; i++, p += 4)
                buf[i] = (byte)((raw[p + 2] * 77 + raw[p + 1] * 150 + raw[p] * 29) >> 8);
        }
        finally
        {
            small.UnlockBits(data);
            ArrayPool<byte>.Shared.Return(raw);
        }
        return buf;
    }

    public void Dispose() => SetEnabled(false);
}
