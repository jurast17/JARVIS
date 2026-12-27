using System.Text.Json;
using System.Text.Json.Serialization;

namespace JARVIS.Core;

public enum AutomationTriggerKind { AppOpen, FolderDrop, Notification, BatteryLow, HighRam }
public enum AutomationActionKind { Directive, Announce, MuteOthers, ReindexKnowledge }

public sealed record AutomationRule(
    string Id,
    string Name,
    AutomationTriggerKind Trigger,
    string Match,
    AutomationActionKind Action,
    string Payload,
    int CooldownSeconds,
    bool Enabled,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Pure trigger matching helpers for event-driven PC automations.
/// </summary>
public static class AutomationMatcher
{
    public static bool MatchesApp(AutomationRule r, string appName, string exeName)
    {
        if (!r.Enabled || r.Trigger != AutomationTriggerKind.AppOpen) return false;
        var needle = (r.Match ?? "").Trim();
        if (needle.Length == 0) return false;
        return appName.Contains(needle, StringComparison.OrdinalIgnoreCase)
               || exeName.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesNotification(AutomationRule r, string appName, string title, string body)
    {
        if (!r.Enabled || r.Trigger != AutomationTriggerKind.Notification) return false;
        var needle = (r.Match ?? "").Trim();
        if (needle.Length == 0) return true;
        return appName.Contains(needle, StringComparison.OrdinalIgnoreCase)
               || title.Contains(needle, StringComparison.OrdinalIgnoreCase)
               || body.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesFileFilter(string? filter, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        var raw = (filter ?? "*").Trim();
        if (raw.Length == 0 || raw == "*" || raw == "*.*") return true;

        var parts = raw.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in parts)
        {
            var tok = p.Trim();
            if (tok.Length == 0) continue;
            if (tok == "*" || tok == "*.*") return true;
            if (tok.StartsWith("*.", StringComparison.Ordinal))
            {
                var ext = tok[1..];
                if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (fileName.Contains(tok, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool MatchesThreshold(AutomationRule r, double currentValue)
    {
        if (!r.Enabled) return false;
        if (!double.TryParse((r.Match ?? "").Trim().TrimEnd('%'), out var threshold)) return false;
        return r.Trigger switch
        {
            AutomationTriggerKind.BatteryLow => currentValue <= threshold,
            AutomationTriggerKind.HighRam => currentValue >= threshold,
            _ => false,
        };
    }

    public static string ExpandPayload(string template, string? app = null, string? file = null, string? title = null, string? value = null) =>
        (template ?? "")
            .Replace("{app}", app ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{file}", file ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", title ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{value}", value ?? "", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Thread-safe JSON store for event-driven PC automation rules (<c>%AppData%\JARVIS\automations.json</c>).
/// </summary>
public sealed class AutomationStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object gate = new();
    private readonly string path;
    private readonly List<AutomationRule> rules = new();
    private int version;

    public int Version { get { lock (gate) return version; } }
    public int Count { get { lock (gate) return rules.Count; } }

    public AutomationStore(string path) => this.path = path;

    public static AutomationStore Load(string path)
    {
        var store = new AutomationStore(path);
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<List<AutomationRule>>(File.ReadAllText(path), JsonOpts);
                if (loaded is not null) store.rules.AddRange(loaded);
            }
        }
        catch { }
        return store;
    }

    public IReadOnlyList<AutomationRule> Snapshot()
    {
        lock (gate) return rules.ToList();
    }

    public AutomationRule Add(AutomationRule rule)
    {
        var withId = string.IsNullOrWhiteSpace(rule.Id)
            ? rule with { Id = Guid.NewGuid().ToString("N")[..8], CooldownSeconds = Math.Clamp(rule.CooldownSeconds, 5, 86400) }
            : rule with { CooldownSeconds = Math.Clamp(rule.CooldownSeconds, 5, 86400) };
        lock (gate)
        {
            rules.Add(withId);
            version++;
            SaveLocked();
        }
        return withId;
    }

    public bool Remove(string nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId)) return false;
        var q = nameOrId.Trim();
        lock (gate)
        {
            var n = rules.RemoveAll(r =>
                r.Id.Equals(q, StringComparison.OrdinalIgnoreCase)
                || r.Name.Equals(q, StringComparison.OrdinalIgnoreCase));
            if (n > 0) { version++; SaveLocked(); return true; }
            return false;
        }
    }

    public bool SetEnabled(string nameOrId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(nameOrId)) return false;
        var q = nameOrId.Trim();
        lock (gate)
        {
            var idx = rules.FindIndex(r =>
                r.Id.Equals(q, StringComparison.OrdinalIgnoreCase)
                || r.Name.Equals(q, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            rules[idx] = rules[idx] with { Enabled = enabled };
            version++;
            SaveLocked();
            return true;
        }
    }

    public static IReadOnlyList<AutomationRule> BuiltInPresets(string documentsFolder) => new[]
    {
        new AutomationRule(
            "preset-docs-rag",
            "Auto-reindex Knowledge (Documents)",
            AutomationTriggerKind.FolderDrop,
            $"{documentsFolder}|*.md;*.txt;*.pdf;*.docx",
            AutomationActionKind.ReindexKnowledge,
            "",
            CooldownSeconds: 45,
            Enabled: true,
            DateTimeOffset.UtcNow),
        new AutomationRule(
            "preset-bat-20",
            "Low Battery Alert (<20%)",
            AutomationTriggerKind.BatteryLow,
            "20",
            AutomationActionKind.Announce,
            "Battery is down to {value}%. Plug in your charger.",
            CooldownSeconds: 600,
            Enabled: true,
            DateTimeOffset.UtcNow),
        new AutomationRule(
            "preset-ram-90",
            "High RAM Warning (>90%)",
            AutomationTriggerKind.HighRam,
            "90",
            AutomationActionKind.Announce,
            "Memory usage is high at {value}%. Ask me to check top processes.",
            CooldownSeconds: 300,
            Enabled: true,
            DateTimeOffset.UtcNow),
    };

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(rules, JsonOpts));
            File.Move(tmp, path, true);
        }
        catch { }
    }
}
