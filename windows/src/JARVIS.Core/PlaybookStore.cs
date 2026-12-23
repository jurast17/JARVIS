using System.Text;
using System.Text.Json;

namespace JARVIS.Core;

public sealed record PlaybookEntry(string App, string Rule, DateTimeOffset SavedAt);

/// <summary>
/// Tiny app-scoped procedural playbooks stored as <c>&lt;folder&gt;/&lt;app&gt;.json</c>.
/// Remembers verified shortcuts and workflows the owner teaches JARVIS (e.g. "in CapCut, Ctrl+B splits a clip")
/// and injects only the rules relevant to the currently focused app so prompts stay lean.
/// </summary>
public sealed class PlaybookStore
{
    public const int MaxRulesPerApp = 24;
    public const int MaxRuleLength = 200;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private sealed class AppBook
    {
        public string AppName { get; set; } = "";
        public List<BookRule> Rules { get; set; } = new();
    }

    private sealed class BookRule
    {
        public string Rule { get; set; } = "";
        public DateTimeOffset SavedAt { get; set; }
    }

    private readonly object gate = new();
    private readonly string folder;
    private readonly Dictionary<string, AppBook> books = new(StringComparer.OrdinalIgnoreCase);

    public string Folder => folder;

    public int TotalRuleCount
    {
        get { lock (gate) return books.Values.Sum(b => b.Rules.Count); }
    }

    public int AppCount
    {
        get { lock (gate) return books.Values.Count(b => b.Rules.Count > 0); }
    }

    public PlaybookStore(string folder)
    {
        this.folder = folder;
        LoadAll();
    }

    public static string NormalizeKey(string? nameOrExe)
    {
        if (string.IsNullOrWhiteSpace(nameOrExe)) return "";
        var s = Path.GetFileNameWithoutExtension(nameOrExe.Trim());
        if (s.Length == 0) s = nameOrExe.Trim();
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var key = sb.ToString().Trim('-');
        return key.Length > 48 ? key[..48] : key;
    }

    public bool Learn(string app, string rule)
    {
        var key = NormalizeKey(app);
        var cleanRule = Text.Prefix((rule ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(), MaxRuleLength);
        if (key.Length == 0 || cleanRule.Length < 3) return false;

        lock (gate)
        {
            if (!books.TryGetValue(key, out var book))
            {
                book = new AppBook { AppName = app.Trim() };
                books[key] = book;
            }
            if (string.IsNullOrWhiteSpace(book.AppName)) book.AppName = app.Trim();

            var existing = book.Rules.FindIndex(r => string.Equals(r.Rule, cleanRule, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) book.Rules.RemoveAt(existing);

            book.Rules.Add(new BookRule { Rule = cleanRule, SavedAt = DateTimeOffset.UtcNow });
            while (book.Rules.Count > MaxRulesPerApp)
                book.Rules.RemoveAt(0);

            SaveBook(key, book);
            return true;
        }
    }

    public int Forget(string app, string query)
    {
        var key = NormalizeKey(app);
        var q = (query ?? "").Trim();
        if (key.Length == 0 || q.Length == 0) return 0;

        lock (gate)
        {
            if (!books.TryGetValue(key, out var book)) return 0;
            var removed = book.Rules.RemoveAll(r => r.Rule.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) SaveBook(key, book);
            return removed;
        }
    }

    public IReadOnlyList<string> RulesFor(string? app, string? exe = null)
    {
        var k1 = NormalizeKey(app);
        var k2 = NormalizeKey(exe);
        lock (gate)
        {
            var found = new List<string>();
            if (k1.Length > 0 && books.TryGetValue(k1, out var b1))
                found.AddRange(b1.Rules.Select(r => r.Rule));
            if (k2.Length > 0 && !string.Equals(k2, k1, StringComparison.OrdinalIgnoreCase) && books.TryGetValue(k2, out var b2))
            {
                foreach (var r in b2.Rules)
                    if (!found.Contains(r.Rule, StringComparer.OrdinalIgnoreCase))
                        found.Add(r.Rule);
            }
            return found;
        }
    }

    public IReadOnlyList<PlaybookEntry> AllEntries()
    {
        lock (gate)
        {
            return books.Values
                .SelectMany(b => b.Rules.Select(r => new PlaybookEntry(b.AppName, r.Rule, r.SavedAt)))
                .OrderByDescending(e => e.SavedAt)
                .ToList();
        }
    }

    public void ClearAll()
    {
        lock (gate)
        {
            books.Clear();
            try
            {
                if (Directory.Exists(folder))
                {
                    foreach (var f in Directory.GetFiles(folder, "*.json"))
                        try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }
    }

    private void LoadAll()
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder, "*.json"))
            {
                try
                {
                    var key = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    var book = JsonSerializer.Deserialize<AppBook>(File.ReadAllText(file), JsonOpts);
                    if (book is { Rules.Count: > 0 })
                    {
                        if (string.IsNullOrWhiteSpace(book.AppName)) book.AppName = key;
                        books[key] = book;
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private void SaveBook(string key, AppBook book)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, key + ".json");
            if (book.Rules.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(book, JsonOpts));
            File.Move(tmp, path, true);
        }
        catch { }
    }
}
