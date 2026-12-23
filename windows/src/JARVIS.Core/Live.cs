using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>
/// What can already start while the owner is still talking. Only opening an app they name first:
/// it is easy to undo, and no later word can turn it into something else.
/// </summary>
public static class Live
{
    /// <param name="Name">The app name, lower case.</param>
    /// <param name="Closed">More words follow the name, so it cannot grow any longer.</param>
    public sealed record Lead(string Name, bool Closed);

    private static readonly HashSet<string> Verbs = new() { "play", "search", "find", "look", "click", "type", "make", "create", "show", "tell", "write", "send", "open", "work", "go", "start", "check" };

    /// <summary>The apps to open, in order, from the start of the sentence up to the first other kind of request.</summary>
    public static List<Lead> Opens(string text)
    {
        var joined = Regex.Replace(Router.Clean(text), @"[,.;!?]+(\s|$)", " and ", RegexOptions.CultureInvariant);
        // Punctuation at the very end of a partial sentence is a guess, not a pause.
        var words = Core.Text.Split(OpenTalk.Key(joined), ' ');
        var leads = new List<Lead>();
        int i = 0;
        while (i < words.Count)
        {
            while (i < words.Count && (words[i] == "and" || words[i] == "then")) i++;
            if (i < words.Count && (words[i] == "open" || words[i] == "launch")) i++; else return leads;
            if (i < words.Count && words[i] == "up") i++;
            if (i < words.Count && (words[i] == "the" || words[i] == "my")) i++;
            int from = i;
            while (i < words.Count && words[i] != "and" && words[i] != "then" && (i == from || !Verbs.Contains(words[i]))) i++;
            var name = words.GetRange(from, i - from);
            if (name.Count > 0 && name[^1] == "app") name.RemoveAt(name.Count - 1);
            if (name.Count == 0 || name.Count > 4) return leads;
            leads.Add(new Lead(string.Join(" ", name), i < words.Count));
        }
        return leads;
    }
}
