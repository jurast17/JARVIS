using System.Text.Json;
using System.Text.Json.Serialization;

namespace JARVIS.Core;

public enum UndoOpKind { Move, Overwrite, Create }

public sealed record UndoOp(UndoOpKind Kind, string SourcePath, string TargetPath, string? BackupPath);

public sealed record UndoTransaction(
    string Id,
    string Description,
    string Domain,
    DateTimeOffset CreatedUtc,
    IReadOnlyList<UndoOp> Ops,
    bool Reverted);

/// <summary>
/// Transactional undo journal for reversible file and Office operations.
/// Supports safe 2-pass reverse moves (handles A&lt;-&gt;B rename cycles), empty folder cleanup after organize,
/// byte-exact overwrite backups, and deleting newly created files.
/// </summary>
public sealed class UndoJournal
{
    public const int MaxTransactions = 25;
    public const long MaxSingleBackupBytes = 30L * 1024 * 1024;
    public const long MaxTotalBlobBytes = 250L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object gate = new();
    private readonly string rootFolder;
    private readonly string blobsFolder;
    private readonly string journalPath;
    private readonly List<UndoTransaction> items = new();
    private readonly HashSet<string> revertingIds = new(StringComparer.OrdinalIgnoreCase);
    private int version;

    public string RootFolder => rootFolder;
    public int Version { get { lock (gate) return version; } }

    public UndoJournal(string rootFolder)
    {
        this.rootFolder = Path.GetFullPath(rootFolder);
        blobsFolder = Path.Combine(this.rootFolder, "blobs");
        journalPath = Path.Combine(this.rootFolder, "journal.json");
        LoadLocked();
    }

    public UndoTransaction RecordMoveBatch(string domain, string description, IReadOnlyList<(string OldPath, string NewPath)> moves)
    {
        var ops = moves
            .Where(m => !string.IsNullOrWhiteSpace(m.OldPath) && !string.IsNullOrWhiteSpace(m.NewPath))
            .Select(m => new UndoOp(UndoOpKind.Move, Path.GetFullPath(m.OldPath), Path.GetFullPath(m.NewPath), null))
            .ToList();
        var tx = new UndoTransaction(NewId(), Core.Text.Prefix(description, 100), domain, DateTimeOffset.UtcNow, ops, Reverted: false);
        lock (gate)
        {
            items.Insert(0, tx);
            PruneAndSaveLocked();
        }
        return tx;
    }

    public UndoTransaction? SnapshotBeforeWrite(string domain, string description, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return null;
        var full = Path.GetFullPath(targetPath);
        var txId = NewId();
        UndoOp op;
        if (File.Exists(full))
        {
            try
            {
                var info = new FileInfo(full);
                if (info.Length > MaxSingleBackupBytes) return null;
                var dir = Path.Combine(blobsFolder, txId);
                Directory.CreateDirectory(dir);
                var bak = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".bak");
                File.Copy(full, bak, overwrite: true);
                op = new UndoOp(UndoOpKind.Overwrite, full, full, bak);
            }
            catch { return null; }
        }
        else
        {
            op = new UndoOp(UndoOpKind.Create, "", full, null);
        }

        var tx = new UndoTransaction(txId, Core.Text.Prefix(description, 100), domain, DateTimeOffset.UtcNow, new[] { op }, Reverted: false);
        lock (gate)
        {
            items.Insert(0, tx);
            PruneAndSaveLocked();
        }
        return tx;
    }

    public IReadOnlyList<UndoTransaction> Snapshot(int max = 10)
    {
        lock (gate) return items.Take(Math.Clamp(max, 1, MaxTransactions)).ToList();
    }

    public (bool Ok, string Summary) Revert(string? txId = null)
    {
        UndoTransaction target;
        lock (gate)
        {
            int idx;
            if (string.IsNullOrWhiteSpace(txId))
                idx = items.FindIndex(t => !t.Reverted);
            else
                idx = items.FindIndex(t => !t.Reverted && t.Id.Equals(txId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                return (false, string.IsNullOrWhiteSpace(txId)
                    ? "No reversible JARVIS file actions available."
                    : $"Transaction '{txId}' not found or already reverted.");
            target = items[idx];
            if (!revertingIds.Add(target.Id))
                return (false, $"Transaction '{target.Id}' is already being reverted.");
        }

        try
        {
            int restored = 0, skipped = 0;
            var moves = target.Ops.Where(o => o.Kind == UndoOpKind.Move).ToList();
            var touchedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Safe 2-pass reverse move so swap cycles (A <-> B) never collide.
            if (moves.Count > 0)
            {
                var staged = new List<(string TempPath, string DestPath, string OrigCurrent)>();
                foreach (var op in moves)
                {
                    try
                    {
                        if (!File.Exists(op.TargetPath)) { skipped++; continue; }
                        var curDir = Path.GetDirectoryName(op.TargetPath);
                        if (!string.IsNullOrEmpty(curDir)) touchedDirs.Add(curDir);
                        var tmp = Path.Combine(curDir ?? ".", $".jarvis_undo_{Guid.NewGuid():N}.tmp");
                        File.Move(op.TargetPath, tmp);
                        staged.Add((tmp, op.SourcePath, op.TargetPath));
                    }
                    catch { skipped++; }
                }
                foreach (var st in staged)
                {
                    try
                    {
                        var destDir = Path.GetDirectoryName(st.DestPath);
                        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                        if (File.Exists(st.DestPath))
                        {
                            // Avoid clobbering a file that appeared after the original operation.
                            File.Move(st.TempPath, st.OrigCurrent);
                            skipped++;
                            continue;
                        }
                        File.Move(st.TempPath, st.DestPath);
                        restored++;
                    }
                    catch
                    {
                        skipped++;
                        try { if (File.Exists(st.TempPath)) File.Move(st.TempPath, st.OrigCurrent); } catch { }
                    }
                }
            }

            foreach (var op in target.Ops.Where(o => o.Kind != UndoOpKind.Move))
            {
                try
                {
                    if (op.Kind == UndoOpKind.Overwrite)
                    {
                        if (string.IsNullOrEmpty(op.BackupPath) || !File.Exists(op.BackupPath)) { skipped++; continue; }
                        var dir = Path.GetDirectoryName(op.TargetPath);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        File.Copy(op.BackupPath, op.TargetPath, overwrite: true);
                        restored++;
                    }
                    else if (op.Kind == UndoOpKind.Create)
                    {
                        if (!File.Exists(op.TargetPath)) { skipped++; continue; }
                        File.Delete(op.TargetPath);
                        restored++;
                    }
                }
                catch { skipped++; }
            }

            // Remove category folders left empty after reverting an organize batch.
            var sourceParents = new HashSet<string>(
                moves.Select(m => Path.GetDirectoryName(m.SourcePath) ?? "").Where(p => p.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            foreach (var dir in touchedDirs)
            {
                if (sourceParents.Contains(dir) || FileAutomation.IsProtectedDirectory(dir)) continue;
                try
                {
                    if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir, recursive: false);
                }
                catch { }
            }

            if (restored == 0 && skipped > 0)
            {
                return (false, $"Could not revert '{target.Description}': 0 restored, {skipped} skipped (files may be locked, moved, or missing).");
            }

            lock (gate)
            {
                var curIdx = items.FindIndex(t => t.Id == target.Id);
                if (curIdx >= 0) items[curIdx] = items[curIdx] with { Reverted = true };
                SaveLocked();
                version++;
            }

            return (true, $"Reverted '{target.Description}': {restored} restored{(skipped > 0 ? $", {skipped} skipped" : "")}.");
        }
        finally
        {
            lock (gate) revertingIds.Remove(target.Id);
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            var removedIds = items.Select(t => t.Id).ToList();
            items.Clear();
            if (revertingIds.Count == 0)
            {
                try { if (Directory.Exists(blobsFolder)) Directory.Delete(blobsFolder, recursive: true); } catch { }
            }
            else
            {
                foreach (var id in removedIds)
                {
                    if (!revertingIds.Contains(id))
                        DeleteTxBlobs(id);
                }
            }
            SaveLocked();
            version++;
        }
    }

    private void LoadLocked()
    {
        try
        {
            if (!File.Exists(journalPath)) return;
            var loaded = JsonSerializer.Deserialize<List<UndoTransaction>>(File.ReadAllText(journalPath), JsonOpts);
            if (loaded is not null) items.AddRange(loaded);
        }
        catch { }
    }

    private void PruneAndSaveLocked()
    {
        while (items.Count > MaxTransactions)
        {
            var removed = items[^1];
            items.RemoveAt(items.Count - 1);
            DeleteTxBlobs(removed.Id);
        }

        // Enforce total blob budget by evicting oldest backups first.
        long total = GetBlobBytes();
        for (int i = items.Count - 1; i >= 0 && total > MaxTotalBlobBytes; i--)
        {
            var txDir = Path.Combine(blobsFolder, items[i].Id);
            if (!Directory.Exists(txDir)) continue;
            total -= DeleteTxBlobs(items[i].Id);
        }

        SaveLocked();
        version++;
    }

    private long GetBlobBytes()
    {
        try
        {
            if (!Directory.Exists(blobsFolder)) return 0;
            return Directory.EnumerateFiles(blobsFolder, "*", SearchOption.AllDirectories)
                .Sum(p => { try { return new FileInfo(p).Length; } catch { return 0L; } });
        }
        catch { return 0; }
    }

    private long DeleteTxBlobs(string txId)
    {
        long freed = 0;
        try
        {
            var dir = Path.Combine(blobsFolder, txId);
            if (!Directory.Exists(dir)) return 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                try { freed += new FileInfo(f).Length; } catch { }
            Directory.Delete(dir, recursive: true);
        }
        catch { }
        return freed;
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(rootFolder);
            var tmp = journalPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOpts));
            File.Move(tmp, journalPath, true);
        }
        catch { }
    }

    private static string NewId() => DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];
}
