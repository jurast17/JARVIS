using System.Text.Json;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record TodoItem(
    string Id,
    string Text,
    bool Done,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc);

public abstract record TodoIntent
{
    public sealed record Add(string Text) : TodoIntent;
    public sealed record Complete(string Query) : TodoIntent;
    public sealed record Remove(string Query) : TodoIntent;
    public sealed record List : TodoIntent;
}

/// <summary>Zero-LLM EN + UA parser for quick to-do list commands.</summary>
public static class TodoParser
{
    private const RegexOptions RxOpts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private static readonly Regex ListRx = new(
        @"^(?:what(?:'s| is) on my to[- ]?do(?: list)?|show(?: me)? my (?:to[- ]?do(?: list)?|tasks?)|my (?:to[- ]?do(?: list)?|tasks?)|list (?:to[- ]?dos?|tasks?)|(?:які в мене справи|список справ|мої задачі|мої справи|покажи (?:список справ|задачі)))$",
        RxOpts);

    private static readonly Regex AddToListRx = new(
        @"^(?:add|put)\s+(.+?)\s+(?:to|on)\s+(?:my\s+|the\s+)?(?:to[- ]?do(?: list)?|tasks?(?: list)?)$|^(?:додай)\s+(.+?)\s+(?:в|у|до)\s+(?:список справ|задачі|список задач)$",
        RxOpts);

    private static readonly Regex AddPrefixRx = new(
        @"^(?:to[- ]?do(?:\s+add)?\s*[:\-]?\s+|add\s+(?:to[- ]?do|task)\s*[:\-]?\s+|додай\s+(?:у|в|до)\s+(?:список справ|задачі|список задач)\s*[:\-]?\s+)(.+)$",
        RxOpts);

    private static readonly Regex CompleteRx = new(
        @"^(?:mark|check off|complete|finish)\s+(?:task\s+|to[- ]?do\s+)?(.+?)(?:\s+as\s+done|\s+done|\s+completed?)?$|^to[- ]?do\s+done\s+(.+)$|^(?:виконано|познач(?:\s+виконаним)?)\s+(.+)$",
        RxOpts);

    private static readonly Regex RemoveRx = new(
        @"^(?:remove|delete)\s+(.+?)\s+from\s+(?:my\s+|the\s+)?(?:to[- ]?do(?: list)?|tasks?(?: list)?)$|^(?:remove|delete)\s+(?:task|to[- ]?do)\s+(.+)$|^(?:видали)\s+(.+?)\s+(?:зі|з)\s+(?:списку справ|задач|списку задач)$",
        RxOpts);

    public static TodoIntent? TryParse(string raw)
    {
        var text = Utterance.Core(raw).Trim();
        if (text.Length == 0) return null;

        if (ListRx.IsMatch(text))
            return new TodoIntent.List();

        var addTo = AddToListRx.Match(text);
        if (addTo.Success)
        {
            var body = (addTo.Groups[1].Success ? addTo.Groups[1].Value : addTo.Groups[2].Value).Trim();
            if (body.Length > 0) return new TodoIntent.Add(body);
        }

        var addPre = AddPrefixRx.Match(text);
        if (addPre.Success)
        {
            var body = addPre.Groups[1].Value.Trim();
            if (body.Length > 0) return new TodoIntent.Add(body);
        }

        var rem = RemoveRx.Match(text);
        if (rem.Success)
        {
            var q = (rem.Groups[1].Success ? rem.Groups[1].Value : rem.Groups[2].Success ? rem.Groups[2].Value : rem.Groups[3].Value).Trim();
            if (q.Length > 0) return new TodoIntent.Remove(q);
        }

        var comp = CompleteRx.Match(text);
        if (comp.Success)
        {
            var q = (comp.Groups[1].Success ? comp.Groups[1].Value : comp.Groups[2].Success ? comp.Groups[2].Value : comp.Groups[3].Value).Trim();
            if (q.Length > 0 && !q.Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                // Avoid hijacking "finish painting the horse" — require explicit task wording or "mark/check off/todo done".
                var low = text.ToLowerInvariant();
                var explicitVerb = low.StartsWith("mark ", StringComparison.Ordinal)
                    || low.StartsWith("check off ", StringComparison.Ordinal)
                    || low.StartsWith("complete task", StringComparison.Ordinal)
                    || low.StartsWith("todo done", StringComparison.Ordinal)
                    || low.StartsWith("to-do done", StringComparison.Ordinal)
                    || low.StartsWith("виконано ", StringComparison.Ordinal)
                    || low.StartsWith("познач", StringComparison.Ordinal)
                    || low.EndsWith(" done", StringComparison.Ordinal)
                    || low.EndsWith(" as done", StringComparison.Ordinal);
                if (explicitVerb)
                    return new TodoIntent.Complete(q);
            }
        }

        return null;
    }
}

/// <summary>Thread-safe persistent owner to-do list.</summary>
public sealed class TodoStore
{
    public const int MaxItems = 100;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object gate = new();
    private readonly List<TodoItem> items = new();

    public string? FilePath { get; }
    public int Version { get; private set; }
    public int Count { get { lock (gate) return items.Count; } }

    public TodoStore(string? path = null)
    {
        FilePath = path;
    }

    public static TodoStore Load(string path)
    {
        var store = new TodoStore(path);
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<List<TodoItem>>(File.ReadAllText(path), JsonOptions);
                if (loaded is not null)
                {
                    foreach (var it in loaded)
                        if (it is not null && !string.IsNullOrWhiteSpace(it.Text))
                            store.items.Add(it);
                }
            }
        }
        catch
        {
            store.items.Clear();
        }
        return store;
    }

    public TodoItem? Add(string rawText)
    {
        var cleaned = Text.Prefix((rawText ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(), 180);
        if (cleaned.Length == 0) return null;
        lock (gate)
        {
            var item = new TodoItem(Guid.NewGuid().ToString("N")[..10], cleaned, false, DateTimeOffset.UtcNow, null);
            items.Add(item);
            if (items.Count > MaxItems)
                items.RemoveAt(0);
            Version++;
            SaveLocked();
            return item;
        }
    }

    public bool SetDone(string id, bool done)
    {
        lock (gate)
        {
            var idx = items.FindIndex(i => string.Equals(i.Id, id, StringComparison.Ordinal));
            if (idx < 0) return false;
            items[idx] = items[idx] with { Done = done, CompletedAtUtc = done ? DateTimeOffset.UtcNow : null };
            Version++;
            SaveLocked();
            return true;
        }
    }

    public int CompleteMatching(string query)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return 0;
        var qKey = Router.Key(q);
        lock (gate)
        {
            int count = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it.Done) continue;
                if (it.Text.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (qKey.Length > 0 && Router.Key(it.Text).Contains(qKey, StringComparison.Ordinal)))
                {
                    items[i] = it with { Done = true, CompletedAtUtc = DateTimeOffset.UtcNow };
                    count++;
                }
            }
            if (count > 0) { Version++; SaveLocked(); }
            return count;
        }
    }

    public bool Remove(string id)
    {
        lock (gate)
        {
            var removed = items.RemoveAll(i => string.Equals(i.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) { Version++; SaveLocked(); }
            return removed;
        }
    }

    public int RemoveMatching(string query)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return 0;
        var qKey = Router.Key(q);
        lock (gate)
        {
            var removed = items.RemoveAll(it =>
                it.Text.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (qKey.Length > 0 && Router.Key(it.Text).Contains(qKey, StringComparison.Ordinal)));
            if (removed > 0) { Version++; SaveLocked(); }
            return removed;
        }
    }

    public int ClearCompleted()
    {
        lock (gate)
        {
            var removed = items.RemoveAll(i => i.Done);
            if (removed > 0) { Version++; SaveLocked(); }
            return removed;
        }
    }

    public IReadOnlyList<TodoItem> Snapshot()
    {
        lock (gate)
            return items.OrderBy(i => i.Done).ThenByDescending(i => i.CreatedAtUtc).ToList();
    }

    public IReadOnlyList<string> OpenItemsForPrompt(int max = 12)
    {
        lock (gate)
            return items.Where(i => !i.Done).Take(max).Select(i => i.Text).ToList();
    }

    private void SaveLocked()
    {
        if (string.IsNullOrWhiteSpace(FilePath)) return;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOptions));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}

/// <summary>Persistent plain-text custom instructions injected into the planner context (capped at 2000 chars).</summary>
public sealed class InstructionsStore
{
    public const int MaxChars = 2000;
    private readonly object gate = new();
    private string text = "";

    public string? FilePath { get; }

    public InstructionsStore(string? path = null)
    {
        FilePath = path;
    }

    public static InstructionsStore Load(string path)
    {
        var store = new InstructionsStore(path);
        try
        {
            if (File.Exists(path))
                store.text = Text.Prefix(File.ReadAllText(path).Trim(), MaxChars);
        }
        catch
        {
            store.text = "";
        }
        return store;
    }

    public string Get()
    {
        lock (gate) return text;
    }

    public void Save(string raw)
    {
        var cleaned = Text.Prefix((raw ?? "").Trim(), MaxChars);
        lock (gate)
        {
            text = cleaned;
            if (string.IsNullOrWhiteSpace(FilePath)) return;
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, text);
                File.Move(tmp, FilePath, true);
            }
            catch { }
        }
    }
}
