using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public enum OpenTalkKind { Ignore, Stop, Off, Request }

/// <summary>What to do with words from the always-on microphone, before any model sees them.</summary>
public static class OpenTalk
{
    private static readonly HashSet<string> Fillers = new() { "yeah", "yes", "yep", "no", "nope", "ok", "okay", "um", "uh", "hmm", "mm", "mhm", "mm hmm", "uh huh", "oh", "ah",
        "so", "and", "well", "right", "alright", "all right", "cool", "nice", "wow", "hello", "hi", "hey", "bye", "thanks", "thank you", "i", "you", "the",
        "так", "ні", "ок", "окей", "ага", "угу", "ну", "ем", "мм", "дякую", "привіт" };
    private static readonly HashSet<string> Stops = new() { "stop", "stop it", "stop now", "stop that", "cancel", "cancel that", "wait", "wait stop", "never mind", "nevermind", "please stop",
        "quiet", "shut up", "be quiet", "shush",
        "стоп", "зупинись", "зупини", "зачекай", "тихо", "скасуй", "відміна", "відміни", "досить" };
    private static readonly HashSet<string> Offs = new() { "stop listening", "go to sleep", "hands free off", "turn off hands free", "turn hands free off", "dive stop listening", "osmo dive stop listening", "jarvis stop listening", "stop hands free",
        "вимкни прослуховування", "не слухай", "перестань слухати", "джарвіс не слухай", "джарвіс стоп прослуховування" };
    /// <summary>Ending on one of these means the owner is only drawing breath.</summary>
    private static readonly HashSet<string> Unfinished = new() { "and", "then", "the", "a", "an", "to", "for", "of", "in", "on", "with", "my", "or", "um", "uh", "so", "also", "called", "from", "at", "into", "because", "but", "that",
        "і", "та", "або", "але", "щоб", "бо", "на", "в", "у", "до", "про", "для", "з", "із", "чи", "коли", "якщо" };

    private static Regex Rx(string p) => new(p, RegexOptions.CultureInvariant);

    internal static string Key(string s)
    {
        var sb = new StringBuilder();
        foreach (var r in s.ToLowerInvariant().EnumerateRunes()) sb.Append(Core.Text.Alnum(r) ? r.ToString() : " ");
        return string.Join(" ", Core.Text.Split(sb.ToString(), ' '));
    }

    public static OpenTalkKind Kind(string text)
    {
        var k = Key(text);
        if (k.Length == 0 || Fillers.Contains(k)) return OpenTalkKind.Ignore;
        if (Offs.Contains(k)) return OpenTalkKind.Off;
        return Stops.Contains(k) ? OpenTalkKind.Stop : OpenTalkKind.Request;
    }

    /// <summary>How speech recognition writes the name. "Osmo drive" and "Ozmo dive" are the same word misheard.</summary>
    private const string Name = @"(?i)^\s*(?:(?:hey|hi|okay|ok|yo|ей|привіт|окей|ок|слухай)[, ]+)?(?:(?:osmo|ozmo|asmo|osmos)[ -]?(?:dive|drive|dyve|dives|died)|jarvis|jarvas|jarves|j\.a\.r\.v\.i\.s\.?|джарвіс|джарвісе|джарвис|dive)";
    private static readonly Regex NameOnly = Rx(Name + @"[\s,.!?:]*$");
    private static readonly Regex NameThenWords = Rx(Name + @"\b[,.!?: ]+(?=\S)");
    private static readonly Regex Into = Rx(@"(?i)^(in|into|deep|deeper|bar|down)\b");

    /// <summary>Only the name, so the request comes next.</summary>
    public static bool Calls(string text) => NameOnly.IsMatch(text);

    /// <summary>The request after Dive's name. Then there is no doubt who the words are for.</summary>
    public static string? Direct(string text)
    {
        var m = NameThenWords.Match(text);
        if (!m.Success) return null;
        var rest = text[(m.Index + m.Length)..];
        // "Dive into the report" is ordinary speech.
        return Into.IsMatch(rest) ? null : rest;
    }

    /// <summary>The owner means the thing under the pointer.</summary>
    public static bool Points(string text) => Regex.IsMatch(text, @"(?i)\b(this|that|these|those|here|there|pointing|looking at)\b", RegexOptions.CultureInvariant);

    /// <summary>The owner is changing the work that is running, such as "no, the other one" or "stop, use Edge instead".</summary>
    public static bool Corrects(string text) => Regex.IsMatch(Key(text),
        @"^((oh|ok|okay|hey|sorry|please|and|but|ні|окей|ей|вибач|будь ласка|а) )*(no|nope|not|stop|wait|hold on|actually|cancel|don t|do not|never mind|nevermind|i mean|i meant|wrong|instead|rather|leave (it|that)|forget (it|that)|ні|стоп|не|зачекай|насправді|краще|замість|інш)\b|\binstead\b|\bnot (that|this)( one)?$|\bзамість\b",
        RegexOptions.CultureInvariant);

    /// <summary>The words only make sense after the work that is still running, such as "then send it".</summary>
    public static bool Follows(string text) => Regex.IsMatch(Key(text), @"^(and then|then|after (that|this)|next|when|once)\b", RegexOptions.CultureInvariant);

    /// <summary>Seconds of quiet that end a request.</summary>
    public static double Pause(string after)
    {
        var words = Core.Text.Split(Key(after), ' ');
        if (words.Count == 0) return 0.45;
        return Unfinished.Contains(words[^1]) ? 1.5 : 0.45;
    }

    /// <summary>An open microphone hears other people and videos, so it can refuse a risky step but never approve one.</summary>
    public static bool Refuses(string text) =>
        new[] { "no", "nope", "no thanks", "don t", "cancel", "ні", "скасуй", "не треба" }.Contains(Key(text)) || Kind(text) == OpenTalkKind.Stop;
}
