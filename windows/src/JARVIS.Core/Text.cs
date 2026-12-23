using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>Small string helpers that match the Swift Foundation behaviour DiveCore relies on.</summary>
internal static class Text
{
    public static Regex Rx(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    /// <summary>Swift split(separator:" ", maxSplits:) with empty pieces left out. The last piece is the rest.</summary>
    public static List<string> Split(string s, char sep, int maxSplits = int.MaxValue)
    {
        var parts = new List<string>();
        int i = 0, n = s.Length;
        while (i < n && s[i] == sep) i++;
        while (i < n)
        {
            if (parts.Count == maxSplits) { parts.Add(s[i..]); return parts; }
            int j = s.IndexOf(sep, i);
            if (j < 0) { parts.Add(s[i..]); return parts; }
            parts.Add(s[i..j]);
            i = j + 1;
            if (parts.Count < maxSplits) while (i < n && s[i] == sep) i++;
        }
        return parts;
    }

    /// <summary>Foundation .whitespaces: spaces and tabs, not line breaks.</summary>
    public static string TrimSpaces(string s)
    {
        static bool Sp(char c) => c == '\t' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
        int a = 0, b = s.Length;
        while (a < b && Sp(s[a])) a++;
        while (b > a && Sp(s[b - 1])) b--;
        return s[a..b];
    }

    /// <summary>Swift Int(String): optional sign and ASCII digits only.</summary>
    public static int? Int(string s)
    {
        if (s.Length == 0) return null;
        int i = s[0] is '+' or '-' ? 1 : 0;
        if (i == s.Length) return null;
        for (int k = i; k < s.Length; k++) if (s[k] < '0' || s[k] > '9') return null;
        return int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static int Count(string s) => new StringInfo(s).LengthInTextElements;

    /// <summary>Swift String.prefix(n): n characters, never half a character.</summary>
    public static string Prefix(string s, int n)
    {
        if (n <= 0) return "";
        var e = StringInfo.GetTextElementEnumerator(s);
        int k = 0, end = s.Length;
        while (e.MoveNext())
        {
            if (k == n) { end = e.ElementIndex; break; }
            k++;
        }
        return s[..end];
    }

    public static bool IsNewline(char c) => c is '\n' or '\r' or '\u000B' or '\u000C' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>CharacterSet.alphanumerics: letters, marks and numbers.</summary>
    public static bool Alnum(Rune r)
    {
        switch (Rune.GetUnicodeCategory(r))
        {
            case UnicodeCategory.UppercaseLetter: case UnicodeCategory.LowercaseLetter: case UnicodeCategory.TitlecaseLetter:
            case UnicodeCategory.ModifierLetter: case UnicodeCategory.OtherLetter:
            case UnicodeCategory.NonSpacingMark: case UnicodeCategory.SpacingCombiningMark: case UnicodeCategory.EnclosingMark:
            case UnicodeCategory.DecimalDigitNumber: case UnicodeCategory.LetterNumber: case UnicodeCategory.OtherNumber:
                return true;
            default: return false;
        }
    }

    public static bool SeqEq<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) => a.SequenceEqual(b);

    public static int SeqHash<T>(IReadOnlyList<T> a)
    {
        var h = new HashCode();
        foreach (var x in a) h.Add(x);
        return h.ToHashCode();
    }
}
