using System.IO;
using System.Text;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Shared app-wide transactional Undo Journal wrapper exposed via <c>apptool undo</c>
/// and the Console Undo card.
/// </summary>
internal static class UndoBridge
{
    public static UndoJournal Journal { get; } = new(Path.Combine(Settings.LocalFolder, "undo"));
    public static event Action? Changed;

    public static void RecordMoveBatch(string domain, string description, IReadOnlyList<(string OldPath, string NewPath)> moves)
    {
        if (moves.Count == 0) return;
        Journal.RecordMoveBatch(domain, description, moves);
        Changed?.Invoke();
    }

    public static void SnapshotBeforeWrite(string domain, string description, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return;
        Journal.SnapshotBeforeWrite(domain, description, targetPath);
        Changed?.Invoke();
    }

    public static (bool Ok, string Summary) Revert(string? txId = null)
    {
        var res = Journal.Revert(txId);
        Changed?.Invoke();
        return res;
    }

    public static void Clear()
    {
        Journal.Clear();
        Changed?.Invoke();
    }

    public static Task<string> RunToolAsync(string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);

        switch (act)
        {
            case "list":
            {
                var list = Journal.Snapshot(10);
                if (list.Count == 0) return Task.FromResult("Undo journal is empty.");
                var sb = new StringBuilder();
                foreach (var tx in list)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    var status = tx.Reverted ? "[reverted]" : "[reversible]";
                    sb.Append($"- {tx.Id} {status} ({tx.Domain}, {tx.Ops.Count} op(s)): {tx.Description}");
                }
                return Task.FromResult(sb.ToString());
            }
            case "revert":
            {
                var id = map.TryGetValue("id", out var v) ? v : (args.Trim().Length > 0 ? args.Trim().Trim('"') : null);
                var (_, summary) = Revert(id);
                return Task.FromResult(summary);
            }
            case "clear":
                Clear();
                return Task.FromResult("Cleared undo journal and backups.");
            default:
                throw new Miss($"Unknown undo action '{act}'. Use list, revert, or clear.");
        }
    }
}
