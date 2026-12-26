using System.Globalization;
using System.Text;
using System.Text.Json;

namespace JARVIS.Core;

public sealed record GameAction(
    string Kind,
    string Target = "",
    int DurationMs = 0,
    int Dx = 0,
    int Dy = 0);

public sealed record GameMacroEntry(string Name, string Game, string Sequence);

/// <summary>
/// Safe, validated game combo/macro sequence parser and duration estimator.
/// Blocks dangerous OS shortcuts (Win+R, Win+X, Ctrl+Alt+Delete, Ctrl+Shift+Escape, Alt+F4).
/// </summary>
public static class GameMacroEngine
{
    public const int MaxActions = 64;
    public const int MaxTotalMs = 20000;

    private static readonly HashSet<string> BlockedCombos = new(StringComparer.OrdinalIgnoreCase)
    {
        "win+r", "win+x", "ctrl+alt+delete", "ctrl+shift+escape", "alt+f4",
    };

    public static IReadOnlyList<GameAction> Parse(string? sequence, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(sequence))
        {
            error = "Macro sequence is empty.";
            return Array.Empty<GameAction>();
        }

        var parts = sequence.Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > MaxActions)
        {
            error = $"Macro exceeds max {MaxActions} actions (got {parts.Length}).";
            return Array.Empty<GameAction>();
        }

        var actions = new List<GameAction>(parts.Length);
        int totalMs = 0;

        foreach (var raw in parts)
        {
            var tok = raw.Trim();
            if (tok.Length == 0) continue;
            var segs = tok.Split(':');
            var verb = segs[0].Trim().ToLowerInvariant();

            switch (verb)
            {
                case "tap":
                case "down":
                case "up":
                {
                    if (segs.Length < 2) { error = $"'{tok}' requires a key name."; return Array.Empty<GameAction>(); }
                    var keySpec = segs[1].Trim().ToLowerInvariant();
                    if (!ValidateKey(keySpec, out var norm, out error)) return Array.Empty<GameAction>();
                    actions.Add(new GameAction(verb, norm, verb == "tap" ? 30 : 0));
                    if (verb == "tap") totalMs += 30;
                    break;
                }
                case "hold":
                {
                    if (segs.Length < 2) { error = $"'{tok}' requires a key name."; return Array.Empty<GameAction>(); }
                    var keySpec = segs[1].Trim().ToLowerInvariant();
                    if (!ValidateKey(keySpec, out var norm, out error)) return Array.Empty<GameAction>();
                    int ms = segs.Length >= 3 && int.TryParse(segs[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        ? Math.Clamp(parsed, 20, 10000)
                        : 250;
                    actions.Add(new GameAction("hold", norm, ms));
                    totalMs += ms;
                    break;
                }
                case "wait":
                {
                    int ms = segs.Length >= 2 && int.TryParse(segs[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        ? Math.Clamp(parsed, 20, 10000)
                        : 100;
                    actions.Add(new GameAction("wait", "", ms));
                    totalMs += ms;
                    break;
                }
                case "mclick":
                case "mdown":
                case "mup":
                {
                    var btn = segs.Length >= 2 ? segs[1].Trim().ToLowerInvariant() : "left";
                    if (btn is not ("left" or "right" or "middle")) { error = $"Unknown mouse button '{btn}'."; return Array.Empty<GameAction>(); }
                    actions.Add(new GameAction(verb, btn, verb == "mclick" ? 25 : 0));
                    if (verb == "mclick") totalMs += 25;
                    break;
                }
                case "mhold":
                {
                    var btn = segs.Length >= 2 ? segs[1].Trim().ToLowerInvariant() : "left";
                    if (btn is not ("left" or "right" or "middle")) { error = $"Unknown mouse button '{btn}'."; return Array.Empty<GameAction>(); }
                    int ms = segs.Length >= 3 && int.TryParse(segs[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        ? Math.Clamp(parsed, 20, 10000)
                        : 250;
                    actions.Add(new GameAction("mhold", btn, ms));
                    totalMs += ms;
                    break;
                }
                case "look":
                {
                    if (segs.Length < 2) { error = $"'{tok}' requires dx,dy[,ms]."; return Array.Empty<GameAction>(); }
                    var coords = segs[1].Split(',');
                    if (coords.Length < 2
                        || !int.TryParse(coords[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var dx)
                        || !int.TryParse(coords[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var dy))
                    {
                        error = $"Invalid look coordinates in '{tok}'.";
                        return Array.Empty<GameAction>();
                    }
                    int ms = coords.Length >= 3 && int.TryParse(coords[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        ? Math.Clamp(parsed, 20, 5000)
                        : 120;
                    actions.Add(new GameAction("look", "", ms, Math.Clamp(dx, -6000, 6000), Math.Clamp(dy, -6000, 6000)));
                    totalMs += ms;
                    break;
                }
                default:
                    error = $"Unknown macro action '{verb}'. Use tap, hold, down, up, wait, mclick, mhold, mdown, mup, or look.";
                    return Array.Empty<GameAction>();
            }

            if (totalMs > MaxTotalMs)
            {
                error = $"Macro total duration exceeds {MaxTotalMs / 1000}s limit.";
                return Array.Empty<GameAction>();
            }
        }

        if (actions.Count == 0)
        {
            error = "Macro sequence contained no valid actions.";
            return Array.Empty<GameAction>();
        }
        return actions;
    }

    public static int EstimateDurationMs(IReadOnlyList<GameAction> actions) =>
        actions.Sum(a => Math.Max(0, a.DurationMs));

    private static bool ValidateKey(string raw, out string normalized, out string? error)
    {
        error = null;
        normalized = "";
        var keys = Keys.ParseHold(raw);
        if (keys is null || keys.Count == 0)
        {
            error = $"Unknown key '{raw}'.";
            return false;
        }
        var combo = string.Join("+", Keys.Modifiers.Where(keys.Contains).Concat(keys.Where(k => !Keys.Modifiers.Contains(k))));
        if (BlockedCombos.Contains(combo))
        {
            error = $"Blocked unsafe system combo '{combo}' inside game macro.";
            return false;
        }
        normalized = combo;
        return true;
    }
}

/// <summary>
/// Persistent per-game macro library stored in <c>%AppData%\JARVIS\game-macros.json</c>.
/// </summary>
public static class GameMacroStore
{
    public static string DefaultPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JARVIS", "game-macros.json");

    public static IReadOnlyList<GameMacroEntry> List(string? filePath = null)
    {
        var path = string.IsNullOrWhiteSpace(filePath) ? DefaultPath() : filePath;
        try
        {
            if (!File.Exists(path)) return Array.Empty<GameMacroEntry>();
            return JsonSerializer.Deserialize<List<GameMacroEntry>>(File.ReadAllText(path)) ?? new List<GameMacroEntry>();
        }
        catch { return Array.Empty<GameMacroEntry>(); }
    }

    public static GameMacroEntry? Get(string name, string? filePath = null) =>
        List(filePath).FirstOrDefault(m => m.Name.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Save(GameMacroEntry entry, string? filePath = null)
    {
        var path = string.IsNullOrWhiteSpace(filePath) ? DefaultPath() : filePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var items = List(path).Where(m => !m.Name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        items.Add(entry);
        var json = JsonSerializer.Serialize(items.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList(), new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    public static bool Delete(string name, string? filePath = null)
    {
        var path = string.IsNullOrWhiteSpace(filePath) ? DefaultPath() : filePath;
        var all = List(path).ToList();
        int removed = all.RemoveAll(m => m.Name.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return false;
        var json = JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json, new UTF8Encoding(false));
        return true;
    }
}
