using System.Text.Json;
using System.Text.Json.Serialization;

namespace JARVIS.Core;

public sealed record WorkflowAction(
    string Kind,
    string App,
    string TargetRole,
    string TargetLabel,
    string Keys,
    string Text,
    int DelayMs,
    UiAnchor? Anchor = null);

public sealed record SavedWorkflow(
    string Id,
    string Name,
    string Description,
    string App,
    IReadOnlyList<WorkflowAction> Actions,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Compresses raw recorded user events into clean semantic routines while stripping
/// password fields/apps, merging consecutive keystrokes, and collapsing redundant app switches.
/// </summary>
public static class WorkflowDistiller
{
    public const int MaxActions = 40;

    public static IReadOnlyList<WorkflowAction> Compress(IReadOnlyList<WorkflowAction> raw)
    {
        var result = new List<WorkflowAction>();
        foreach (var act in raw)
        {
            if (act.TargetRole.Equals("password", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(act.App) && Safety.IsPasswordApp(act.App)) continue;
            var kind = (act.Kind ?? "").Trim().ToLowerInvariant();
            if (kind is not ("focus" or "click" or "key" or "type")) continue;

            if (kind == "focus" && result.Count > 0 && result[^1].Kind == "focus"
                && string.Equals(result[^1].App, act.App, StringComparison.OrdinalIgnoreCase))
                continue;

            if (kind == "type" && string.IsNullOrEmpty(act.Text)) continue;

            if (kind == "type" && result.Count > 0 && result[^1].Kind == "type"
                && string.Equals(result[^1].App, act.App, StringComparison.OrdinalIgnoreCase)
                && string.Equals(result[^1].TargetLabel, act.TargetLabel, StringComparison.Ordinal))
            {
                var prev = result[^1];
                result[^1] = prev with { Text = Core.Text.Prefix(prev.Text + act.Text, 300) };
                continue;
            }

            result.Add(act with { Kind = kind, DelayMs = Math.Clamp(act.DelayMs, 0, 5000) });
            if (result.Count >= MaxActions) break;
        }
        return result;
    }
}

/// <summary>
/// Persistent store for user-recorded "Watch Me Once" semantic routines in <c>%AppData%\JARVIS\workflows.json</c>.
/// </summary>
public sealed class WorkflowStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object gate = new();
    private readonly string path;
    private readonly List<SavedWorkflow> items = new();
    private int version;

    public string FilePath => path;
    public int Version { get { lock (gate) return version; } }
    public int Count { get { lock (gate) return items.Count; } }

    public WorkflowStore(string path) => this.path = path;

    public static WorkflowStore Load(string path)
    {
        var store = new WorkflowStore(path);
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<List<SavedWorkflow>>(File.ReadAllText(path), JsonOpts);
                if (loaded is not null) store.items.AddRange(loaded);
            }
        }
        catch { }
        return store;
    }

    public IReadOnlyList<SavedWorkflow> Snapshot()
    {
        lock (gate) return items.ToList();
    }

    public SavedWorkflow AddOrUpdate(string name, string description, string app, IReadOnlyList<WorkflowAction> actions)
    {
        var cleanName = Core.Text.Prefix((name ?? "").Trim(), 60);
        if (cleanName.Length == 0) cleanName = "Routine " + (Count + 1);
        var cleanDesc = Core.Text.Prefix((description ?? "").Trim(), 160);
        var compressed = WorkflowDistiller.Compress(actions);

        SavedWorkflow saved;
        lock (gate)
        {
            var idx = items.FindIndex(w => w.Name.Equals(cleanName, StringComparison.OrdinalIgnoreCase));
            var id = idx >= 0 ? items[idx].Id : Guid.NewGuid().ToString("N")[..8];
            saved = new SavedWorkflow(id, cleanName, cleanDesc, app ?? "", compressed, DateTimeOffset.UtcNow);
            if (idx >= 0) items[idx] = saved;
            else items.Add(saved);
            version++;
            SaveLocked();
        }
        return saved;
    }

    public SavedWorkflow? Find(string? nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId)) return null;
        var q = nameOrId.Trim();
        lock (gate)
        {
            return items.FirstOrDefault(w => w.Id.Equals(q, StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault(w => w.Name.Equals(q, StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault(w => w.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool Delete(string? nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId)) return false;
        var q = nameOrId.Trim();
        lock (gate)
        {
            var n = items.RemoveAll(w =>
                w.Id.Equals(q, StringComparison.OrdinalIgnoreCase)
                || w.Name.Equals(q, StringComparison.OrdinalIgnoreCase));
            if (n > 0) { version++; SaveLocked(); return true; }
            return false;
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            if (items.Count == 0) return;
            items.Clear();
            version++;
            SaveLocked();
        }
    }

    public string? PromptSummary(int max = 10)
    {
        lock (gate)
        {
            if (items.Count == 0) return null;
            return string.Join("; ", items.Take(max).Select(w =>
                string.IsNullOrWhiteSpace(w.App) ? w.Name : $"{w.Name} ({w.App}, {w.Actions.Count} steps)"));
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOpts));
            File.Move(tmp, path, true);
        }
        catch { }
    }
}
