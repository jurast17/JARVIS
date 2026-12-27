using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using JARVIS.Core;
using Microsoft.Data.Sqlite;

namespace JARVIS.App;

/// <summary>
/// Local private PC Knowledge Index backed by pooled WAL SQLite FTS5 + optional FP16 semantic embeddings
/// (<c>%LOCALAPPDATA%\JARVIS\knowledge.db</c>).
/// Indexes opt-in user folders incrementally (.txt, .md, code, .docx, .xlsx, .pptx, .pdf, KiCad files)
/// without holding DB locks during filesystem traversal or file extraction, and supports hybrid
/// FTS5 BM25 + SIMD cosine Reciprocal Rank Fusion search.
/// </summary>
internal sealed class KnowledgeStore
{
    private const long MaxFileBytes = 4 * 1024 * 1024;
    private const int MaxFiles = 2500;
    private const int MaxDepth = 8;

    private static readonly Regex KvRx = new(@"([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|(\S+))", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly string dbPath;
    private readonly object gate = new();

    public string DbPath => dbPath;
    public bool Indexing { get; private set; }
    public IEmbeddingProvider? Embedder { get; set; }

    public KnowledgeStore(string? dbPath = null)
    {
        this.dbPath = dbPath ?? Path.Combine(Settings.LocalFolder, "knowledge.db");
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
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE IF NOT EXISTS files (
                        path TEXT PRIMARY KEY,
                        mtime_ticks INTEGER NOT NULL,
                        size INTEGER NOT NULL,
                        chunk_count INTEGER NOT NULL
                    );
                    CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts USING fts5(
                        path,
                        filename,
                        chunk_idx UNINDEXED,
                        content,
                        tokenize='unicode61'
                    );
                    CREATE TABLE IF NOT EXISTS chunk_vectors (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        path TEXT NOT NULL,
                        filename TEXT NOT NULL,
                        chunk_idx INTEGER NOT NULL,
                        snippet TEXT NOT NULL,
                        embedding BLOB
                    );
                    CREATE INDEX IF NOT EXISTS idx_chunk_vectors_path ON chunk_vectors(path);
                    CREATE TABLE IF NOT EXISTS meta (
                        key TEXT PRIMARY KEY,
                        value TEXT NOT NULL
                    );
                    """;
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception e) { Native.Log("knowledge schema", e); }
    }

    public KnowledgeStats Stats(IReadOnlyList<string> folders)
    {
        try
        {
            lock (gate)
            {
                using var conn = Open();
                int files = 0, chunks = 0;
                DateTimeOffset? last = null;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(chunk_count), 0) FROM files";
                    using var r = cmd.ExecuteReader();
                    if (r.Read()) { files = r.GetInt32(0); chunks = r.GetInt32(1); }
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT value FROM meta WHERE key='last_indexed'";
                    if (cmd.ExecuteScalar() is string s && DateTimeOffset.TryParse(s, out var dt)) last = dt;
                }
                return new KnowledgeStats(files, chunks, folders.ToList(), last);
            }
        }
        catch (Exception e)
        {
            Native.Log("knowledge stats", e);
            return new KnowledgeStats(0, 0, folders.ToList(), null);
        }
    }

    public void Clear()
    {
        try
        {
            lock (gate)
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM files; DELETE FROM chunks_fts; DELETE FROM chunk_vectors; DELETE FROM meta WHERE key='last_indexed';";
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception e) { Native.Log("knowledge clear", e); }
    }

    public Task<KnowledgeStats> IndexFoldersAsync(IReadOnlyList<string> folders, CancellationToken ct) =>
        Task.Run(() => IndexFolders(folders, ct), ct);

    private sealed record PreparedFile(
        string FullPath,
        string FileName,
        long MtimeTicks,
        long Size,
        IReadOnlyList<string> Chunks,
        IReadOnlyList<byte[]?> Embeddings);

    private KnowledgeStats IndexFolders(IReadOnlyList<string> folders, CancellationToken ct)
    {
        Indexing = true;
        try
        {
            // Step 1 (UNLOCKED): walk directories without holding gate so searches stay instantaneous.
            var discovered = new List<(string FullPath, long MtimeTicks, long Size)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var rawFolder in folders)
            {
                if (string.IsNullOrWhiteSpace(rawFolder)) continue;
                var root = rawFolder.Trim();
                if (!Directory.Exists(root)) continue;
                Walk(root, 0, discovered, seen, ct);
                if (discovered.Count >= MaxFiles) break;
            }

            // Step 2 (short read lock): snapshot existing file metadata from SQLite.
            var existing = new Dictionary<string, (long MtimeTicks, long Size)>(StringComparer.OrdinalIgnoreCase);
            lock (gate)
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT path, mtime_ticks, size FROM files";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    existing[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2));
            }

            var toDelete = existing.Keys.Where(oldPath => !seen.Contains(oldPath)).ToList();

            // Step 3 (UNLOCKED): extract text, chunk, and optionally compute FP16 embeddings outside the DB lock.
            var prepared = new List<PreparedFile>();
            var emptyFiles = new List<string>();
            var emb = Embedder is { IsReady: true } e ? e : null;

            foreach (var (fullPath, mtime, size) in discovered)
            {
                ct.ThrowIfCancellationRequested();
                if (existing.TryGetValue(fullPath, out var ex) && ex.MtimeTicks == mtime && ex.Size == size)
                    continue;

                var extracted = ExtractText(fullPath);
                var chunks = KnowledgeIndex.ChunkText(extracted);
                if (chunks.Count == 0)
                {
                    emptyFiles.Add(fullPath);
                    continue;
                }

                var fileName = Path.GetFileName(fullPath);
                var blobs = new List<byte[]?>(chunks.Count);
                for (int idx = 0; idx < chunks.Count; idx++)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[]? blob = null;
                    if (emb is not null)
                    {
                        try
                        {
                            var vec = emb.EmbedPassage($"{fileName}\n{chunks[idx]}");
                            if (vec is { Length: > 0 })
                                blob = Fp16VectorCodec.Pack(vec);
                        }
                        catch { }
                    }
                    blobs.Add(blob);
                }

                prepared.Add(new PreparedFile(fullPath, fileName, mtime, size, chunks, blobs));
            }

            // Step 4 (DB write lock ONLY): commit batched SQLite transaction cleanly.
            lock (gate)
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();

                foreach (var oldPath in toDelete)
                    DeleteFile(conn, tx, oldPath);
                foreach (var emptyPath in emptyFiles)
                    DeleteFile(conn, tx, emptyPath);

                foreach (var pf in prepared)
                {
                    DeleteFile(conn, tx, pf.FullPath);

                    using (var insFile = conn.CreateCommand())
                    {
                        insFile.Transaction = tx;
                        insFile.CommandText = "INSERT INTO files(path, mtime_ticks, size, chunk_count) VALUES($p, $m, $s, $c)";
                        insFile.Parameters.AddWithValue("$p", pf.FullPath);
                        insFile.Parameters.AddWithValue("$m", pf.MtimeTicks);
                        insFile.Parameters.AddWithValue("$s", pf.Size);
                        insFile.Parameters.AddWithValue("$c", pf.Chunks.Count);
                        insFile.ExecuteNonQuery();
                    }

                    using (var insChunk = conn.CreateCommand())
                    using (var insVec = conn.CreateCommand())
                    {
                        insChunk.Transaction = tx;
                        insChunk.CommandText = "INSERT INTO chunks_fts(path, filename, chunk_idx, content) VALUES($p, $f, $i, $c)";
                        var pParam = insChunk.Parameters.Add("$p", SqliteType.Text);
                        var fParam = insChunk.Parameters.Add("$f", SqliteType.Text);
                        var iParam = insChunk.Parameters.Add("$i", SqliteType.Integer);
                        var cParam = insChunk.Parameters.Add("$c", SqliteType.Text);
                        pParam.Value = pf.FullPath;
                        fParam.Value = pf.FileName;

                        insVec.Transaction = tx;
                        insVec.CommandText = "INSERT INTO chunk_vectors(path, filename, chunk_idx, snippet, embedding) VALUES($p, $f, $i, $sn, $e)";
                        var vpParam = insVec.Parameters.Add("$p", SqliteType.Text);
                        var vfParam = insVec.Parameters.Add("$f", SqliteType.Text);
                        var viParam = insVec.Parameters.Add("$i", SqliteType.Integer);
                        var vsParam = insVec.Parameters.Add("$sn", SqliteType.Text);
                        var veParam = insVec.Parameters.Add("$e", SqliteType.Blob);
                        vpParam.Value = pf.FullPath;
                        vfParam.Value = pf.FileName;

                        for (int idx = 0; idx < pf.Chunks.Count; idx++)
                        {
                            iParam.Value = idx;
                            cParam.Value = pf.Chunks[idx];
                            insChunk.ExecuteNonQuery();

                            viParam.Value = idx;
                            vsParam.Value = Native.Prefix(pf.Chunks[idx].Replace('\r', ' ').Replace('\n', ' '), 240);
                            veParam.Value = pf.Embeddings[idx] is { Length: > 0 } b ? b : DBNull.Value;
                            insVec.ExecuteNonQuery();
                        }
                    }
                }

                using (var meta = conn.CreateCommand())
                {
                    meta.Transaction = tx;
                    meta.CommandText = "INSERT OR REPLACE INTO meta(key, value) VALUES('last_indexed', $v)";
                    meta.Parameters.AddWithValue("$v", DateTimeOffset.UtcNow.ToString("O"));
                    meta.ExecuteNonQuery();
                }

                tx.Commit();
            }

            return Stats(folders);
        }
        finally
        {
            Indexing = false;
        }
    }

    public IReadOnlyList<KnowledgeHit> Search(string query, int limit = 6)
    {
        limit = Math.Clamp(limit, 1, 20);
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<KnowledgeHit>();

        var hits = new List<KnowledgeHit>();
        lock (gate)
        {
            try
            {
                using var conn = Open();
                var ftsAll = KnowledgeIndex.BuildFtsQuery(query, matchAny: false);
                if (ftsAll.Length > 0)
                {
                    RunFtsQuery(conn, ftsAll, limit, hits);
                    if (hits.Count == 0)
                    {
                        var ftsAny = KnowledgeIndex.BuildFtsQuery(query, matchAny: true);
                        if (ftsAny.Length > 0 && ftsAny != ftsAll)
                            RunFtsQuery(conn, ftsAny, limit, hits);
                    }
                }

                if (hits.Count == 0)
                {
                    var pattern = "%" + query.Trim() + "%";
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT path, filename, chunk_idx, substr(content, 1, 280) FROM chunks_fts WHERE filename LIKE $q OR content LIKE $q LIMIT $lim";
                    cmd.Parameters.AddWithValue("$q", pattern);
                    cmd.Parameters.AddWithValue("$lim", limit);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                        hits.Add(new KnowledgeHit(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3).Replace('\n', ' '), 0.0));
                }
            }
            catch (SqliteException e)
            {
                Native.Log("knowledge search", e);
            }
        }
        return hits;
    }

    /// <summary>
    /// Hybrid bilingual EN↔UA search fusing SQLite FTS5 BM25 rankings with dense FP16 SIMD cosine similarity
    /// via <see cref="ReciprocalRankFusion"/>. Gracefully falls back to pure FTS5 when no query vector or stored embeddings exist.
    /// </summary>
    public IReadOnlyList<KnowledgeHit> SearchHybrid(string query, float[]? queryVec, int limit = 8)
    {
        limit = Math.Clamp(limit, 1, 25);
        if (string.IsNullOrWhiteSpace(query) && (queryVec is null || queryVec.Length == 0))
            return Array.Empty<KnowledgeHit>();

        if (queryVec is null && !string.IsNullOrWhiteSpace(query) && Embedder is { IsReady: true } emb)
            queryVec = emb.EmbedQuery(query);

        var lexical = string.IsNullOrWhiteSpace(query) ? Array.Empty<KnowledgeHit>() : Search(query, Math.Max(limit * 3, 20));
        if (queryVec is null || queryVec.Length == 0)
            return lexical.Take(limit).ToList();

        var metaByKey = new Dictionary<string, KnowledgeHit>(StringComparer.OrdinalIgnoreCase);
        var lexKeys = new List<string>(lexical.Count);
        foreach (var h in lexical)
        {
            var key = $"{h.Path}#{h.ChunkIndex}";
            if (metaByKey.TryAdd(key, h))
                lexKeys.Add(key);
        }

        var vecCandidates = new List<(string Key, byte[]? Blob)>();
        lock (gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT path, filename, chunk_idx, snippet, embedding FROM chunk_vectors WHERE embedding IS NOT NULL";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var path = r.GetString(0);
                    var fileName = r.GetString(1);
                    var chunkIdx = r.GetInt32(2);
                    var snippet = r.GetString(3);
                    var blob = (byte[])r.GetValue(4);
                    var key = $"{path}#{chunkIdx}";
                    if (!metaByKey.ContainsKey(key))
                        metaByKey[key] = new KnowledgeHit(path, fileName, chunkIdx, snippet, 0.0);
                    vecCandidates.Add((key, blob));
                }
            }
            catch (SqliteException e)
            {
                Native.Log("knowledge hybrid vector scan", e);
            }
        }

        if (vecCandidates.Count == 0)
            return lexical.Take(limit).ToList();

        var semRanked = SemanticEngine.RankVectors(queryVec, vecCandidates, topK: Math.Max(limit * 3, 24), minSimilarity: 0.22f);
        var fused = ReciprocalRankFusion.Fuse(lexKeys, semRanked, limit: limit, minSemanticSimilarity: 0.22f);
        var results = new List<KnowledgeHit>(fused.Count);
        foreach (var f in fused)
        {
            if (metaByKey.TryGetValue(f.Key, out var hit))
                results.Add(hit with { Score = f.Score });
        }
        return results;
    }

    public async Task<string> RunToolAsync(string action, string args, Settings settings, Action saveSettings, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = ParseArgs(args);
        switch (act)
        {
            case "status":
            {
                var st = Stats(settings.KnowledgeFolders);
                var foldersText = st.Folders.Count == 0 ? "(none configured)" : string.Join("; ", st.Folders);
                var mode = Embedder is { IsReady: true } ? "hybrid FTS5+E5" : "FTS5";
                return $"Knowledge Index ({mode}): {st.FileCount} files, {st.ChunkCount} chunks | last={(st.LastIndexedUtc?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "never")} | folders={foldersText}";
            }
            case "add_folder":
            {
                var path = map.TryGetValue("path", out var p) ? p.Trim() : args.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                    throw new Miss($"Folder not found: {path}");
                var full = Path.GetFullPath(path);
                if (!settings.KnowledgeFolders.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase)))
                {
                    settings.KnowledgeFolders.Add(full);
                    saveSettings();
                }
                var st = await IndexFoldersAsync(settings.KnowledgeFolders, ct).ConfigureAwait(false);
                return $"Added and indexed '{full}'. Total: {st.FileCount} files, {st.ChunkCount} chunks.";
            }
            case "remove_folder":
            {
                var path = map.TryGetValue("path", out var p) ? p.Trim() : args.Trim().Trim('"');
                var removed = settings.KnowledgeFolders.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(f), path, StringComparison.OrdinalIgnoreCase));
                if (removed > 0) saveSettings();
                var st = await IndexFoldersAsync(settings.KnowledgeFolders, ct).ConfigureAwait(false);
                return removed > 0
                    ? $"Removed {removed} folder(s). Index now has {st.FileCount} files, {st.ChunkCount} chunks."
                    : $"No configured folder matched '{path}'.";
            }
            case "index":
            {
                if (settings.KnowledgeFolders.Count == 0)
                    return "No knowledge folders configured yet. Add one via Settings -> 04 Brain & Memory or apptool knowledge add_folder \"path=...\".";
                var st = await IndexFoldersAsync(settings.KnowledgeFolders, ct).ConfigureAwait(false);
                return $"Indexed {st.FileCount} files ({st.ChunkCount} chunks) across {st.Folders.Count} folder(s).";
            }
            case "search":
            {
                var query = map.TryGetValue("query", out var q) ? q : args.Trim().Trim('"');
                int limit = map.TryGetValue("limit", out var lStr) && int.TryParse(lStr, out var l) ? l : 6;
                var hits = Embedder is { IsReady: true } ? SearchHybrid(query, null, limit) : Search(query, limit);
                if (hits.Count == 0)
                    return $"No local knowledge matches for '{query}'.";
                var sb = new StringBuilder();
                foreach (var h in hits)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append($"- {h.FileName} ({h.Path}): {h.Snippet.Replace('\r', ' ').Replace('\n', ' ')}");
                }
                return Native.Prefix(sb.ToString(), 2200);
            }
            case "clear":
                Clear();
                return "Cleared local knowledge index.";
            default:
                throw new Miss($"Unknown knowledge action '{act}'. Use status, index, search, add_folder, remove_folder, or clear.");
        }
    }

    private static void RunFtsQuery(SqliteConnection conn, string ftsQuery, int limit, List<KnowledgeHit> hits)
    {
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT path, filename, chunk_idx, snippet(chunks_fts, 3, '[', ']', '...', 24), bm25(chunks_fts, 1.5, 4.0, 0.0, 1.0)
                FROM chunks_fts
                WHERE chunks_fts MATCH $q
                ORDER BY bm25(chunks_fts, 1.5, 4.0, 0.0, 1.0)
                LIMIT $lim
                """;
            cmd.Parameters.AddWithValue("$q", ftsQuery);
            cmd.Parameters.AddWithValue("$lim", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                hits.Add(new KnowledgeHit(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetDouble(4)));
        }
        catch (SqliteException) { }
    }

    private static void DeleteFile(SqliteConnection conn, SqliteTransaction tx, string path)
    {
        using var del = conn.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM files WHERE path=$p; DELETE FROM chunks_fts WHERE path=$p; DELETE FROM chunk_vectors WHERE path=$p;";
        del.Parameters.AddWithValue("$p", path);
        del.ExecuteNonQuery();
    }

    private static void Walk(string dir, int depth, List<(string, long, long)> output, HashSet<string> seen, CancellationToken ct)
    {
        if (depth > MaxDepth || output.Count >= MaxFiles) return;
        ct.ThrowIfCancellationRequested();
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (output.Count >= MaxFiles) return;
                if (!KnowledgeIndex.IsIndexableFile(file)) continue;
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length == 0 || fi.Length > MaxFileBytes) continue;
                    var full = fi.FullName;
                    if (seen.Add(full))
                        output.Add((full, fi.LastWriteTimeUtc.Ticks, fi.Length));
                }
                catch { }
            }
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (KnowledgeIndex.IsIgnoredDirectory(Path.GetFileName(sub))) continue;
                Walk(sub, depth + 1, output, seen, ct);
            }
        }
        catch { }
    }

    private static string ExtractText(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return ext switch
            {
                ".docx" => OfficeReader.ReadDocx(path, 40_000).Preview,
                ".xlsx" => OfficeReader.ReadXlsx(path, maxRows: 200).Preview,
                ".pptx" => OfficeReader.ReadPptx(path).Preview,
                ".pdf" => KnowledgeIndex.ExtractPdfTextLite(File.ReadAllBytes(path), 60_000),
                _ => File.ReadAllText(path),
            };
        }
        catch { return ""; }
    }

    private static Dictionary<string, string> ParseArgs(string? raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return map;
        foreach (Match m in KvRx.Matches(raw))
        {
            var val = m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[3].Success ? m.Groups[3].Value
                : m.Groups[4].Value;
            map[m.Groups[1].Value] = val;
        }
        return map;
    }
}
