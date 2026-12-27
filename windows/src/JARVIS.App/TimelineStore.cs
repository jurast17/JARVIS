using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using JARVIS.Core;
using Microsoft.Data.Sqlite;

namespace JARVIS.App;

/// <summary>
/// Opt-in 100% local visual activity timeline ("Private Recall") backed by SQLite FTS5.
/// Uses WatchMath thumbnail diffing + WinRT OCR every 12 seconds ONLY when enabled,
/// strictly skips password apps &amp; incognito/private browser windows, and auto-prunes old entries.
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
        var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();
        return conn;
    }

    private void EnsureSchema()
    {
        try
        {
            lock (gate)
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE IF NOT EXISTS timeline_meta (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        captured_ticks INTEGER NOT NULL,
                        app TEXT NOT NULL,
                        title TEXT NOT NULL
                    );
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

        using var raw = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(raw))
            g.CopyFromScreen(frame.Left, frame.Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);

        var thumb = BuildGrayThumb(raw);
        var winKey = $"{front.Name}|{title}";
        bool changed = winKey != lastWindowKey || prevThumb is null || WatchMath.Significant(WatchMath.Compare(prevThumb, thumb));
        if (!changed) return;

        prevThumb = thumb;
        lastWindowKey = winKey;

        var scale = Math.Min(1.0, 1280.0 / Math.Max(w, h));
        var cw = Math.Max(32, (int)Math.Round(w * scale));
        var ch = Math.Max(32, (int)Math.Round(h * scale));
        using var scaled = cw == w && ch == h ? null : new Bitmap(raw, new Size(cw, ch));
        var ocrLines = OcrFallback.RecognizeBitmap(scaled ?? raw, new RectD(frame.Left, frame.Top, w, h))
            .Select(x => x.Text);
        var normalized = TimelinePrivacy.NormalizeOcr(ocrLines, 2200);
        if (normalized.Length < 8 && string.IsNullOrWhiteSpace(title)) return;

        lock (gate)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            long metaId;
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO timeline_meta(captured_ticks, app, title) VALUES($t, $a, $ti); SELECT last_insert_rowid();";
                ins.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.UtcTicks);
                ins.Parameters.AddWithValue("$a", front.Name);
                ins.Parameters.AddWithValue("$ti", Native.Prefix(title, 180));
                metaId = Convert.ToInt64(ins.ExecuteScalar());
            }
            using (var insFts = conn.CreateCommand())
            {
                insFts.Transaction = tx;
                insFts.CommandText = "INSERT INTO timeline_fts(meta_id, app, title, ocr_text) VALUES($id, $a, $ti, $o)";
                insFts.Parameters.AddWithValue("$id", metaId);
                insFts.Parameters.AddWithValue("$a", front.Name);
                insFts.Parameters.AddWithValue("$ti", Native.Prefix(title, 180));
                insFts.Parameters.AddWithValue("$o", normalized);
                insFts.ExecuteNonQuery();
            }

            var cutoff = (DateTimeOffset.UtcNow - TimelinePrivacy.RetentionSpan(settings.TimelineRetention)).UtcTicks;
            using (var prune = conn.CreateCommand())
            {
                prune.Transaction = tx;
                prune.CommandText = """
                    DELETE FROM timeline_fts WHERE meta_id IN (SELECT id FROM timeline_meta WHERE captured_ticks < $c);
                    DELETE FROM timeline_meta WHERE captured_ticks < $c;
                    """;
                prune.Parameters.AddWithValue("$c", cutoff);
                prune.ExecuteNonQuery();
            }
            tx.Commit();
        }
        Changed?.Invoke();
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
                    SELECT m.id, m.captured_ticks, m.app, m.title, COALESCE(f.ocr_text, '')
                    FROM timeline_meta m
                    LEFT JOIN timeline_fts f ON f.meta_id = m.id
                    ORDER BY m.captured_ticks DESC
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
                        SELECT m.id, m.captured_ticks, m.app, m.title, COALESCE(f.ocr_text, '')
                        FROM timeline_meta m
                        LEFT JOIN timeline_fts f ON f.meta_id = m.id
                        WHERE m.app LIKE $q OR m.title LIKE $q OR f.ocr_text LIKE $q
                        ORDER BY m.captured_ticks DESC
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
                var items = Search(q, 8);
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
            cmd.CommandText = """
                SELECT m.id, m.captured_ticks, m.app, m.title, snippet(timeline_fts, 3, '[', ']', '...', 22)
                FROM timeline_fts
                JOIN timeline_meta m ON m.id = timeline_fts.meta_id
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

    private static byte[] BuildGrayThumb(Bitmap src)
    {
        const int tw = WatchMath.ThumbWidth, th = WatchMath.ThumbHeight;
        var buf = new byte[tw * th];
        using var small = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(src, 0, 0, tw, th);
        }
        for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                var c = small.GetPixel(x, y);
                buf[y * tw + x] = (byte)((c.R * 77 + c.G * 150 + c.B * 29) >> 8);
            }
        return buf;
    }

    public void Dispose() => SetEnabled(false);
}
