using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>Commands that run with no model call. Grammar ported from Freefall (instant.py) and OpenSky (commands.js), both MIT.</summary>
public abstract record Local
{
    public sealed record Steps(IReadOnlyList<Step> Items) : Local
    {
        public bool Equals(Steps? other) => other is not null && Core.Text.SeqEq(Items, other.Items);
        public override int GetHashCode() => Core.Text.SeqHash(Items);
    }
    public sealed record ClickLabel(string Label) : Local;
    public sealed record ClickPointer(int Count, bool Right) : Local;
    public sealed record Stop : Local;

    internal static Local One(Step s) => new Steps(new[] { s });
}

public sealed class Router
{
    private (double At, int Lines)? lastScroll;

    private static string Strip(string s, string pattern) => Regex.Replace(s, pattern, "", RegexOptions.CultureInvariant);
    private static bool Hit(string s, string pattern) => Regex.IsMatch(s, pattern, RegexOptions.CultureInvariant);

    public static string Clean(string raw)
    {
        var s = raw.Trim().Replace("’", "'");
        return Utterance.Core(s);
    }

    /// <summary>Words that mark a longer task, which belongs to the model.</summary>
    private static bool Tasky(string s) =>
        Hit(s, @"(?i)\b(and|then|in|into|on|onto|to|with|for|from|at|about|after|before|until|so|that|which|if)\b|[,;:!?]");

    private static readonly HashSet<string> AppFeatureCommands = new(StringComparer.Ordinal)
    {
        "snip",
        "radial",
        "translate_screen",
        "subtitles_toggle",
        "subtitles_on",
        "subtitles_off",
        "meeting_start",
        "meeting_stop",
        "meeting_export",
        "meeting_toggle",
        "undo_jarvis",
        "browser_show",
        "browser_hide",
        "workflow_record",
        "workflow_stop",
    };

    /// <summary>Returns true when <paramref name="command"/> is a canonical v3.0/v4.0 instant 0-LLM app command.</summary>
    public static bool IsAppFeatureCommand(string? command) =>
        !string.IsNullOrEmpty(command) && AppFeatureCommands.Contains(command);

    // Mac original: cmd shortcuts. Windows uses ctrl, and redo is ctrl+y.
    private static readonly Dictionary<string, string[]> Fixed = new()
    {
        ["next tab"] = new[] { "ctrl", "tab" }, ["previous tab"] = new[] { "ctrl", "shift", "tab" }, ["new tab"] = new[] { "ctrl", "t" },
        ["zoom in"] = new[] { "ctrl", "=" }, ["zoom out"] = new[] { "ctrl", "-" }, ["copy"] = new[] { "ctrl", "c" }, ["paste"] = new[] { "ctrl", "v" },
        ["undo"] = new[] { "ctrl", "z" }, ["redo"] = new[] { "ctrl", "y" }, ["select all"] = new[] { "ctrl", "a" },
        ["page down"] = new[] { "pagedown" }, ["page up"] = new[] { "pageup" },
        ["close tab"] = new[] { "ctrl", "w" }, ["reopen tab"] = new[] { "ctrl", "shift", "t" }, ["restore tab"] = new[] { "ctrl", "shift", "t" },
        ["refresh"] = new[] { "f5" }, ["reload"] = new[] { "f5" }, ["reload page"] = new[] { "f5" }, ["refresh page"] = new[] { "f5" },
        ["switch window"] = new[] { "alt", "tab" }, ["alt tab"] = new[] { "alt", "tab" },
        ["show desktop"] = new[] { "win", "d" },
        ["save"] = new[] { "ctrl", "s" }, ["save file"] = new[] { "ctrl", "s" },
        ["go back"] = new[] { "alt", "left" }, ["back"] = new[] { "alt", "left" },
        ["go forward"] = new[] { "alt", "right" }, ["forward"] = new[] { "alt", "right" },
        ["find on page"] = new[] { "ctrl", "f" },
        ["take screenshot"] = new[] { "win", "shift", "s" }, ["snipping tool"] = new[] { "win", "shift", "s" },
        // Ukrainian instant keyboard shortcuts
        ["наступна вкладка"] = new[] { "ctrl", "tab" }, ["попередня вкладка"] = new[] { "ctrl", "shift", "tab" }, ["нова вкладка"] = new[] { "ctrl", "t" },
        ["закрий вкладку"] = new[] { "ctrl", "w" }, ["віднови вкладку"] = new[] { "ctrl", "shift", "t" },
        ["онови сторінку"] = new[] { "f5" }, ["перезавантаж"] = new[] { "f5" },
        ["перемкни вікно"] = new[] { "alt", "tab" }, ["покажи робочий стіл"] = new[] { "win", "d" },
        ["збережи"] = new[] { "ctrl", "s" }, ["збережи файл"] = new[] { "ctrl", "s" },
        ["назад"] = new[] { "alt", "left" }, ["вперед"] = new[] { "alt", "right" },
        ["пошук на сторінці"] = new[] { "ctrl", "f" }, ["зроби скріншот"] = new[] { "win", "shift", "s" },
        ["наблизь"] = new[] { "ctrl", "=" }, ["віддали"] = new[] { "ctrl", "-" }, ["копіюй"] = new[] { "ctrl", "c" }, ["скопіюй"] = new[] { "ctrl", "c" },
        ["встав"] = new[] { "ctrl", "v" }, ["виділи все"] = new[] { "ctrl", "a" },
    };

    private static readonly Regex InstantTimerEn = new(
        @"^(?:(?:set|start)\s+(?:a\s+)?)?(?:timer(?:\s+(?:for|of))?\s+(\d{1,5})\s*(s|sec|secs|second|seconds|m|min|mins|minute|minutes|h|hr|hrs|hour|hours)(?:\s+(?:for|named|called)\s+(.+)|\s+(.+))?|(\d{1,5})\s*(s|sec|secs|second|seconds|m|min|mins|minute|minutes|h|hr|hrs|hour|hours)\s+timer(?:\s+(?:for|named|called)\s+(.+))?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex InstantTimerUk = new(
        @"^(?:(?:постав|запусти|увімкни|встанови)\s+)?таймер(?:\s+на)?\s+(\d{1,5})\s*(с|сек|секунд|секунди|секунду|хв|хвилин|хвилини|хвилину|год|годин|години|годину)(?:\s+(?:для|на)\s+(.+)|\s+(.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static Local? TryMatchTimer(string low, string text)
    {
        var en = InstantTimerEn.Match(low);
        if (en.Success)
        {
            var numStr = en.Groups[1].Success ? en.Groups[1].Value : en.Groups[5].Value;
            var unitStr = en.Groups[2].Success ? en.Groups[2].Value : en.Groups[6].Value;
            var labelRaw = en.Groups[3].Success ? en.Groups[3].Value
                : en.Groups[4].Success ? en.Groups[4].Value
                : en.Groups[7].Success ? en.Groups[7].Value : "";
            return BuildTimerStep(numStr, unitStr, labelRaw);
        }

        var uk = InstantTimerUk.Match(low);
        if (uk.Success)
        {
            var labelRaw = uk.Groups[3].Success ? uk.Groups[3].Value
                : uk.Groups[4].Success ? uk.Groups[4].Value : "";
            return BuildTimerStep(uk.Groups[1].Value, uk.Groups[2].Value, labelRaw);
        }
        _ = text;
        return null;
    }

    private static Local? BuildTimerStep(string numStr, string unitStr, string labelRaw)
    {
        if (!int.TryParse(numStr, out var amount) || amount <= 0) return null;
        var unit = unitStr.ToLowerInvariant();
        int mult = unit switch
        {
            "s" or "sec" or "secs" or "second" or "seconds" or "с" or "сек" or "секунд" or "секунди" or "секунду" => 1,
            "m" or "min" or "mins" or "minute" or "minutes" or "хв" or "хвилин" or "хвилини" or "хвилину" => 60,
            "h" or "hr" or "hrs" or "hour" or "hours" or "год" or "годин" or "години" or "годину" => 3600,
            _ => 0,
        };
        if (mult == 0) return null;
        long total = (long)amount * mult;
        if (total < 1 || total > 86400) return null;
        var label = Core.Text.TrimSpaces(labelRaw);
        return Local.One(new Step.Timer((int)total, label));
    }

    private static string? TryMatchTimeDate(string low)
    {
        if (Hit(low, @"^(?:time|what(?:'s| is)? the time|what time is it|current time|час|котра година|який зараз час|скільки часу)$"))
            return "time";
        if (Hit(low, @"^(?:date|what(?:'s| is)? the date|what date is it|today(?:'s)? date|дата|яка дата|яке сьогодні число|який сьогодні день)$"))
            return "date";
        return null;
    }

    private static readonly string[] Gliding =
    {
        "keep scrolling", "start scrolling", "scroll slowly", "scroll down slowly", "slowly scroll down", "auto scroll", "autoscroll", "scroll continuously",
        "keep scrolling down", "start scrolling down", "scroll through this", "scroll through the page", "scroll through this page", "continue scrolling",
    };

    public Local? Match(string raw, double now)
    {
        var text = Clean(raw); var low = text.ToLowerInvariant();
        if (text.Length == 0) return null;
        if (new[] { "stop", "cancel", "stop it", "never mind", "nevermind", "стоп", "зупинись", "скасуй", "відміна" }.Contains(low)) return new Local.Stop();
        if (Utterance.SystemCommand(text) is { } sysCmd) return Local.One(new Step.SystemControl(sysCmd));
        if (TryMatchTimeDate(low) is { } tdCmd) return Local.One(new Step.SystemControl(tdCmd));
        if (TryMatchTimer(low, text) is { } timerHit) return timerHit;
        string? Rest(string verb) => low.StartsWith(verb + " ", StringComparison.Ordinal) ? Core.Text.TrimSpaces(text[(verb.Length + 1)..]) : null;

        if (lastScroll is { } last && now - last.At < 15)
        {
            var half = new[] { "a little more", "a bit more", "little more", "ще трохи", "трохи більше" }.Contains(low);
            if (half || new[] { "again", "more", "scroll more", "ще", "прокрути ще" }.Contains(low))
            {
                lastScroll = (now, last.Lines);
                return Local.One(new Step.Scroll(half && Math.Abs(last.Lines) > 1 ? last.Lines / 2 : last.Lines));
            }
        }
        if (Gliding.Contains(low) || (low == "keep going" && lastScroll is { } l2 && now - l2.At < 15)) return Local.One(new Step.Glide(true, false));
        if (new[] { "keep scrolling up", "start scrolling up", "scroll up slowly" }.Contains(low)) return Local.One(new Step.Glide(false, false));
        if (Hit(low, @"^(scroll|go) (all the way )?(down )?to the (very )?(bottom|end)( of (the|this) page)?$|^scroll all the way down$")) return Local.One(new Step.Glide(true, true));
        if (Hit(low, @"^(scroll|go) (all the way )?(back )?(up )?to the (very )?top( of (the|this) page)?$|^scroll all the way up$")) return Local.One(new Step.Glide(false, true));
        if (Hit(low, @"^(open|show)( me)?( the| my)? notifications?( cent(er|re))?$")) return Local.One(new Step.Notifications());
        if (Rest("scroll")?.ToLowerInvariant() is { } what)
        {
            var words = Core.Text.Split(what, ' ');
            var amounts = new Dictionary<string, int> { [""] = 12, ["more"] = 12, ["a little"] = 4, ["a bit"] = 4, ["a little bit"] = 4, ["a lot"] = 40 };
            if (words.Count == 0 || (words[0] != "up" && words[0] != "down")) return null;
            if (!amounts.TryGetValue(string.Join(" ", words.Skip(1)), out var amount)) return null;
            var lines = words[0] == "down" ? amount : -amount;
            lastScroll = (now, lines);
            return Local.One(new Step.Scroll(lines));
        }
        if (Rest("прокрути")?.ToLowerInvariant() is { } ukWhat)
        {
            var words = Core.Text.Split(ukWhat, ' ');
            var amounts = new Dictionary<string, int> { [""] = 12, ["ще"] = 12, ["трохи"] = 4, ["трішки"] = 4, ["сильно"] = 40, ["багато"] = 40 };
            if (words.Count == 0) return null;
            var dir = words[0];
            if (dir is not ("вниз" or "донизу" or "вгору" or "догори" or "нагору")) return null;
            if (!amounts.TryGetValue(string.Join(" ", words.Skip(1)), out var amount)) return null;
            var lines = dir is "вниз" or "донизу" ? amount : -amount;
            lastScroll = (now, lines);
            return Local.One(new Step.Scroll(lines));
        }
        lastScroll = null;
        if (Fixed.TryGetValue(low, out var keys)) return Local.One(new Step.Key(keys));
        if (Rest("press") is { } key && Keys.Parse(Strip(key, "(?i)^the ")) is { } pressed) return Local.One(new Step.Key(pressed));
        if (Sites.Match(text) is { } web) return Local.One(web);
        if ((Rest("open") ?? Rest("відкрий")) is { } name)
        {
            var app = Strip(name, @"(?i)^(the|my) | (app|application|програму|додаток)$");
            if (Core.Text.Split(app, ' ').Count > 4 || Tasky(app) ||
                new[] { "it", "this", "tab", "window", "new tab", "a new tab" }.Contains(app.ToLowerInvariant())) return null;
            return Local.One(new Step.Open(app));
        }
        if (Rest("type") is { } body)
        {
            if (Step.Unquote(body) is { } quoted) return Local.One(new Step.Type(null, quoted));
            var article = Hit(body, @"(?i)^(a|an|the|my|some|this|that)\b");
            return article || Tasky(body) ? null : Local.One(new Step.Type(null, body));
        }
        switch (low)
        {
            case "click": case "click here": case "click it": case "click that": case "click this": case "click on this": case "click on that": case "click there":
                return new Local.ClickPointer(1, false);
            case "double click": case "double-click": return new Local.ClickPointer(2, false);
            case "right click": case "right-click": return new Local.ClickPointer(1, true);
        }
        foreach (var verb in new[] { "click on", "click", "tap", "press", "hit", "choose", "select", "натисни на", "натисни", "клікни на", "клікни" })
            if (Rest(verb) is { } label) return new Local.ClickLabel(label);
        return null;
    }

    /// <summary>Lower case letters and digits only, with digit words turned into digits.</summary>
    public static string Key(string s)
    {
        var sb = new StringBuilder();
        foreach (var r in s.ToLowerInvariant().EnumerateRunes()) sb.Append(Core.Text.Alnum(r) ? r.ToString() : " ");
        return string.Join(" ", Core.Text.Split(sb.ToString(), ' ').Select(w => Digits.TryGetValue(w, out var d) ? d : w));
    }

    /// <summary>Speech writes "seven" where a button may be named "7".</summary>
    private static readonly Dictionary<string, string> Digits = new()
    {
        ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5",
        ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9", ["ten"] = "10",
    };

    /// <summary>Only a single exact match clicks locally. Two matches go to the model. Returns the index or null.</summary>
    public static int? Find(string spoken, IReadOnlyList<Target> targets)
    {
        var full = Key(spoken); var noArticle = Strip(full, "^the ");
        var bare = Strip(noArticle, " (button|link|tab|checkbox|box|icon|menu|field)$");
        foreach (var wanted in new[] { full, noArticle, bare })
        {
            if (wanted.Length == 0) continue;
            var hits = Enumerable.Range(0, targets.Count).Where(i => Key(targets[i].Label) == wanted).ToList();
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1) return null;
        }
        return null;
    }
}
