using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record KnowledgeHit(string Path, string FileName, int ChunkIndex, string Snippet, double Score);

public sealed record KnowledgeStats(int FileCount, int ChunkCount, IReadOnlyList<string> Folders, DateTimeOffset? LastIndexedUtc);

/// <summary>
/// Pure indexing helpers for the local private PC knowledge index (SQLite FTS5 RAG):
/// supported extensions, ignored build/dependency folders, overlapping text chunking,
/// FTS5 query sanitizer (EN + UA Unicode safe), and zero-dependency Unicode PDF text extraction.
/// </summary>
public static class KnowledgeIndex
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".rst", ".csv", ".tsv", ".log",
        ".json", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".xml",
        ".cs", ".csproj", ".slnx", ".py", ".js", ".ts", ".jsx", ".tsx",
        ".html", ".css", ".scss", ".sql", ".sh", ".ps1", ".cmd", ".bat",
        ".c", ".h", ".cpp", ".hpp", ".rs", ".go", ".java", ".kt", ".swift",
        ".docx", ".xlsx", ".pptx", ".pdf",
        ".kicad_sch", ".kicad_pcb", ".kicad_pro",
    };

    public static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".hg", ".svn", "bin", "obj", ".vs", ".vscode", ".idea",
        ".venv", "venv", "__pycache__", "dist", "build", "target", ".next", ".cache",
        "packages", "TestResults",
    };

    private static readonly Regex TokenRx = new(@"[\p{L}\p{N}_]{2,}", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PdfStreamRx = new(@"stream\r?\n", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PdfEndStream = new(@"endstream", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PdfStringOrHexRx = new(@"\((?:\\.|[^\\()])*\)|<([0-9A-Fa-f\s]{2,})>", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PdfBfCharSectionRx = new(@"beginbfchar\s*(?<body>[\s\S]*?)\s*endbfchar", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PdfBfRangeSectionRx = new(@"beginbfrange\s*(?<body>[\s\S]*?)\s*endbfrange", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PdfBfCharEntryRx = new(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex PdfBfRangeEntryRx = new(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Windows-1251 upper half (0x80..0xFF) for zero-dependency Cyrillic/Ukrainian PDF fallback.
    private static readonly char[] Cp1251Upper =
    {
        '\u0402', '\u0403', '\u201A', '\u0453', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u20AC', '\u2030', '\u0409', '\u2039', '\u040A', '\u040C', '\u040B', '\u040F',
        '\u0452', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u0020', '\u2122', '\u0459', '\u203A', '\u045A', '\u045C', '\u045B', '\u045F',
        '\u00A0', '\u040E', '\u045E', '\u0408', '\u00A4', '\u0490', '\u00A6', '\u00A7',
        '\u0401', '\u00A9', '\u0404', '\u00AB', '\u00AC', '\u00AD', '\u00AE', '\u0407',
        '\u00B0', '\u00B1', '\u0406', '\u0456', '\u0491', '\u00B5', '\u00B6', '\u00B7',
        '\u0451', '\u2116', '\u0454', '\u00BB', '\u0458', '\u0405', '\u0455', '\u0457',
        '\u0410', '\u0411', '\u0412', '\u0413', '\u0414', '\u0415', '\u0416', '\u0417',
        '\u0418', '\u0419', '\u041A', '\u041B', '\u041C', '\u041D', '\u041E', '\u041F',
        '\u0420', '\u0421', '\u0422', '\u0423', '\u0424', '\u0425', '\u0426', '\u0427',
        '\u0428', '\u0429', '\u042A', '\u042B', '\u042C', '\u042D', '\u042E', '\u042F',
        '\u0430', '\u0431', '\u0432', '\u0433', '\u0434', '\u0435', '\u0436', '\u0437',
        '\u0438', '\u0439', '\u043A', '\u043B', '\u043C', '\u043D', '\u043E', '\u043F',
        '\u0440', '\u0441', '\u0442', '\u0443', '\u0444', '\u0445', '\u0446', '\u0447',
        '\u0448', '\u0449', '\u044A', '\u044B', '\u044C', '\u044D', '\u044E', '\u044F',
    };

    public static bool IsIgnoredDirectory(string? dirName) =>
        !string.IsNullOrWhiteSpace(dirName) && IgnoredDirectories.Contains(dirName.Trim());

    public static bool IsIndexableFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = System.IO.Path.GetExtension(path);
        return ext.Length > 0 && SupportedExtensions.Contains(ext);
    }

    public static IReadOnlyList<string> ChunkText(string? text, int maxChars = 900, int overlap = 120)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (normalized.Length == 0) return Array.Empty<string>();

        maxChars = Math.Clamp(maxChars, 100, 4000);
        overlap = Math.Clamp(overlap, 0, maxChars / 2);

        if (normalized.Length <= maxChars)
            return new[] { normalized };

        var chunks = new List<string>();
        int start = 0;
        while (start < normalized.Length)
        {
            int len = Math.Min(maxChars, normalized.Length - start);
            int end = start + len;
            if (end < normalized.Length)
            {
                // Prefer breaking cleanly at paragraph, newline, or whitespace boundary.
                int brk = normalized.LastIndexOf('\n', end - 1, Math.Min(len, maxChars / 3));
                if (brk <= start + maxChars / 3)
                    brk = normalized.LastIndexOf(' ', end - 1, Math.Min(len, maxChars / 4));
                if (brk > start + maxChars / 3)
                    end = brk;
            }
            var slice = normalized[start..end].Trim();
            if (slice.Length > 0) chunks.Add(slice);
            if (end >= normalized.Length) break;
            start = Math.Max(start + 1, end - overlap);
        }
        return chunks;
    }

    /// <summary>
    /// Converts free-form user input (EN/UA/punctuation) into a safe SQLite FTS5 MATCH expression.
    /// Returns empty string when there are no searchable tokens.
    /// </summary>
    public static string BuildFtsQuery(string? rawQuery, bool matchAny = false)
    {
        if (string.IsNullOrWhiteSpace(rawQuery)) return "";
        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in TokenRx.Matches(rawQuery))
        {
            var tok = m.Value.Trim();
            if (tok.Length >= 2 && seen.Add(tok))
            {
                tokens.Add($"\"{tok.Replace("\"", "")}\"*");
                if (tokens.Count >= 12) break;
            }
        }
        if (tokens.Count == 0) return "";
        return string.Join(matchAny ? " OR " : " ", tokens);
    }

    /// <summary>
    /// Lightweight zero-dependency Unicode PDF text extractor.
    /// Decompresses FlateDecode streams via ZLibStream/DeflateStream, parses ToUnicode CMaps,
    /// and decodes literal + hex PDF strings across UTF-16BE/LE, UTF-8, CP1251 Cyrillic/Ukrainian, and ASCII.
    /// Gracefully returns "" on scanned/encrypted PDFs.
    /// </summary>
    public static string ExtractPdfTextLite(byte[] data, int maxChars = 60_000)
    {
        if (data is null || data.Length < 16) return "";
        var ascii = Encoding.Latin1.GetString(data);
        if (ascii.Contains("/Encrypt", StringComparison.Ordinal)) return "";

        var streams = new List<string>();
        Dictionary<int, string>? toUnicode = null;

        var matches = PdfStreamRx.Matches(ascii);
        foreach (Match m in matches)
        {
            int dataStart = m.Index + m.Length;
            var endMatch = PdfEndStream.Match(ascii, dataStart);
            if (!endMatch.Success) continue;
            int dataEnd = endMatch.Index;
            while (dataEnd > dataStart && (data[dataEnd - 1] == '\r' || data[dataEnd - 1] == '\n')) dataEnd--;
            int len = dataEnd - dataStart;
            if (len <= 0 || len > 4_000_000) continue;

            int dictStart = Math.Max(0, m.Index - 320);
            var header = ascii.AsSpan(dictStart, m.Index - dictStart);
            string? streamText = null;
            if (header.Contains("/FlateDecode".AsSpan(), StringComparison.Ordinal))
            {
                streamText = TryDecompressFlate(data, dataStart, len);
            }
            else
            {
                var probeLen = Math.Min(len, 1024);
                var probe = ascii.AsSpan(dataStart, probeLen);
                if (header.Contains("/BT".AsSpan(), StringComparison.Ordinal)
                    || probe.Contains("BT".AsSpan(), StringComparison.Ordinal)
                    || probe.Contains("Tj".AsSpan(), StringComparison.Ordinal)
                    || probe.Contains("TJ".AsSpan(), StringComparison.Ordinal)
                    || probe.Contains("beginbfchar".AsSpan(), StringComparison.Ordinal)
                    || probe.Contains("beginbfrange".AsSpan(), StringComparison.Ordinal))
                {
                    streamText = Encoding.Latin1.GetString(data, dataStart, len);
                }
            }

            if (string.IsNullOrEmpty(streamText)) continue;
            if (streamText.Contains("beginbfchar", StringComparison.Ordinal) || streamText.Contains("beginbfrange", StringComparison.Ordinal))
            {
                toUnicode ??= new Dictionary<int, string>();
                ParseToUnicodeCMap(streamText, toUnicode);
            }
            if (streamText.Contains("Tj", StringComparison.Ordinal) || streamText.Contains("TJ", StringComparison.Ordinal))
            {
                streams.Add(streamText);
            }
        }

        var sb = new StringBuilder();
        foreach (var content in streams)
        {
            if (sb.Length >= maxChars) break;
            ExtractTextOperators(content, toUnicode, sb, maxChars);
        }
        return sb.ToString().Trim();
    }

    private static string? TryDecompressFlate(byte[] data, int offset, int length)
    {
        try
        {
            using var ms = new MemoryStream(data, offset, length, writable: false);
            using var z = new ZLibStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            z.CopyTo(outMs);
            return Encoding.Latin1.GetString(outMs.ToArray());
        }
        catch { }
        try
        {
            using var ms = new MemoryStream(data, offset, length, writable: false);
            using var d = new DeflateStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            d.CopyTo(outMs);
            return Encoding.Latin1.GetString(outMs.ToArray());
        }
        catch { return null; }
    }

    private static void ParseToUnicodeCMap(string cmap, Dictionary<int, string> map)
    {
        foreach (Match sec in PdfBfCharSectionRx.Matches(cmap))
        {
            foreach (Match entry in PdfBfCharEntryRx.Matches(sec.Groups["body"].Value))
            {
                if (int.TryParse(entry.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out var src))
                {
                    var dst = DecodeHexToUnicodeString(entry.Groups[2].Value);
                    if (dst.Length > 0) map[src] = dst;
                }
            }
        }
        foreach (Match sec in PdfBfRangeSectionRx.Matches(cmap))
        {
            foreach (Match entry in PdfBfRangeEntryRx.Matches(sec.Groups["body"].Value))
            {
                if (int.TryParse(entry.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out var lo)
                    && int.TryParse(entry.Groups[2].Value, System.Globalization.NumberStyles.HexNumber, null, out var hi)
                    && int.TryParse(entry.Groups[3].Value, System.Globalization.NumberStyles.HexNumber, null, out var dstStart)
                    && hi >= lo && (hi - lo) <= 4096)
                {
                    for (int code = lo; code <= hi; code++)
                    {
                        var cp = dstStart + (code - lo);
                        if (cp is >= 0x20 and <= 0x10FFFF && (cp < 0xD800 || cp > 0xDFFF))
                            map[code] = char.ConvertFromUtf32(cp);
                    }
                }
            }
        }
    }

    private static string DecodeHexToUnicodeString(string hex)
    {
        var bytes = ParseHexBytes(hex);
        if (bytes.Length == 0) return "";
        if (bytes.Length % 2 == 0)
            return Encoding.BigEndianUnicode.GetString(bytes);
        return Encoding.Latin1.GetString(bytes);
    }

    private static void ExtractTextOperators(string content, Dictionary<int, string>? toUnicode, StringBuilder sb, int maxChars)
    {
        if (!content.Contains("Tj", StringComparison.Ordinal) && !content.Contains("TJ", StringComparison.Ordinal))
            return;

        foreach (Match m in PdfStringOrHexRx.Matches(content))
        {
            if (sb.Length >= maxChars) break;
            string decoded;
            if (m.Groups[1].Success)
            {
                // Ignore PDF dictionary delimiters <<...>>
                if (m.Index > 0 && content[m.Index - 1] == '<') continue;
                if (m.Index + m.Length < content.Length && content[m.Index + m.Length] == '>') continue;
                var rawBytes = ParseHexBytes(m.Groups[1].Value);
                if (rawBytes.Length == 0) continue;
                decoded = DecodePdfBytes(rawBytes, isHex: true, toUnicode);
            }
            else
            {
                var raw = m.Value;
                if (raw.Length <= 2) continue;
                var rawBytes = UnescapePdfLiteralBytes(raw.AsSpan(1, raw.Length - 2));
                if (rawBytes.Length == 0) continue;
                decoded = DecodePdfBytes(rawBytes, isHex: false, toUnicode);
            }

            if (decoded.Length > 0)
            {
                var cleaned = SanitizeDecodedText(decoded);
                if (cleaned.Length > 0)
                {
                    sb.Append(cleaned);
                    if (!cleaned.EndsWith(' ') && !cleaned.EndsWith('\n')) sb.Append(' ');
                }
            }
        }
        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
    }

    private static byte[] ParseHexBytes(string hex)
    {
        var nibbles = new List<byte>(hex.Length);
        foreach (var ch in hex)
        {
            int v = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'a' and <= 'f' => ch - 'a' + 10,
                >= 'A' and <= 'F' => ch - 'A' + 10,
                _ => -1,
            };
            if (v >= 0) nibbles.Add((byte)v);
        }
        if (nibbles.Count == 0) return Array.Empty<byte>();
        if ((nibbles.Count & 1) == 1) nibbles.Add(0);
        var bytes = new byte[nibbles.Count / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)((nibbles[i * 2] << 4) | nibbles[i * 2 + 1]);
        return bytes;
    }

    private static byte[] UnescapePdfLiteralBytes(ReadOnlySpan<char> s)
    {
        var bytes = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                i++;
                var next = s[i];
                switch (next)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add(0x08); break;
                    case 'f': bytes.Add(0x0C); break;
                    case '(' or ')' or '\\': bytes.Add((byte)next); break;
                    case '\r':
                        if (i + 1 < s.Length && s[i + 1] == '\n') i++;
                        break;
                    case '\n': break;
                    default:
                        if (next is >= '0' and <= '7')
                        {
                            int val = next - '0';
                            if (i + 1 < s.Length && s[i + 1] is >= '0' and <= '7') { val = val * 8 + (s[++i] - '0'); }
                            if (i + 1 < s.Length && s[i + 1] is >= '0' and <= '7') { val = val * 8 + (s[++i] - '0'); }
                            bytes.Add((byte)(val & 0xFF));
                        }
                        else
                        {
                            bytes.Add((byte)(next & 0xFF));
                        }
                        break;
                }
            }
            else
            {
                bytes.Add((byte)(c & 0xFF));
            }
        }
        return bytes.ToArray();
    }

    private static string DecodePdfBytes(byte[] bytes, bool isHex, Dictionary<int, string>? toUnicode)
    {
        if (bytes.Length == 0) return "";

        // 1. Explicit UTF-16BE BOM (\xFE\xFF)
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        // 2. Explicit UTF-16LE BOM (\xFF\xFE)
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

        // 3. Explicit UTF-8 BOM (\xEF\xBB\xBF)
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        // 4. ToUnicode CMap lookup (2-byte CID first for hex strings, then 1-byte fallback)
        if (toUnicode is { Count: > 0 } && isHex)
        {
            if (bytes.Length >= 2 && (bytes.Length & 1) == 0)
            {
                int hits = 0, total = bytes.Length / 2;
                var mapped = new StringBuilder(total);
                for (int i = 0; i < bytes.Length; i += 2)
                {
                    int code = (bytes[i] << 8) | bytes[i + 1];
                    if (toUnicode.TryGetValue(code, out var ch)) { mapped.Append(ch); hits++; }
                }
                if (hits > 0 && hits * 2 >= total) return mapped.ToString();
            }
            {
                int hits = 0;
                var mapped = new StringBuilder(bytes.Length);
                foreach (var b in bytes)
                {
                    if (toUnicode.TryGetValue(b, out var ch)) { mapped.Append(ch); hits++; }
                }
                if (hits > 0 && hits * 2 >= bytes.Length) return mapped.ToString();
            }
        }

        // 5. BOM-less UTF-16BE hex string (common in CID/Identity-H Cyrillic & Unicode PDFs: 041F 0440 ... or 0048 0065 ...)
        if (isHex && bytes.Length >= 2 && (bytes.Length & 1) == 0 && LooksLikeUtf16Be(bytes))
            return Encoding.BigEndianUnicode.GetString(bytes);

        // 6. Valid UTF-8 (preserves multi-byte Cyrillic/Ukrainian/Unicode text)
        bool hasHigh = false;
        foreach (var b in bytes)
        {
            if (b >= 0x80) { hasHigh = true; break; }
        }
        if (hasHigh)
        {
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // Not valid UTF-8: check for Windows-1251 Cyrillic (Ukrainian/Russian legacy PDFs).
                if (LooksLikeCp1251(bytes))
                    return DecodeCp1251(bytes);
            }
        }

        // 7. Plain ASCII / Latin-1 fallback (keep all printable characters)
        return Encoding.Latin1.GetString(bytes);
    }

    private static bool LooksLikeUtf16Be(byte[] bytes)
    {
        int pairs = bytes.Length / 2;
        int valid = 0, unicodeLead = 0;
        for (int i = 0; i < bytes.Length; i += 2)
        {
            int cp = (bytes[i] << 8) | bytes[i + 1];
            if (cp is 0x09 or 0x0A or 0x0D or (>= 0x20 and <= 0x7E) or (>= 0x0400 and <= 0x04FF) or (>= 0x2000 and <= 0x206F) or (>= 0x00A0 and <= 0x024F))
            {
                valid++;
                if (bytes[i] is 0x00 or 0x04 or 0x20) unicodeLead++;
            }
        }
        return valid * 4 >= pairs * 3 && unicodeLead > 0;
    }

    private static bool LooksLikeCp1251(byte[] bytes)
    {
        int high = 0, cyr = 0;
        foreach (var b in bytes)
        {
            if (b < 0x80) continue;
            high++;
            var ch = Cp1251Upper[b - 0x80];
            if (ch is >= '\u0400' and <= '\u04FF') cyr++;
        }
        return high > 0 && cyr * 5 >= high * 2;
    }

    private static string DecodeCp1251(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
            sb.Append(b < 0x80 ? (char)b : Cp1251Upper[b - 0x80]);
        return sb.ToString();
    }

    private static string SanitizeDecodedText(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is '\n' or '\r' or '\t')
                sb.Append(c == '\n' ? '\n' : ' ');
            else if (!char.IsControl(c) && c != '\uFFFD')
                sb.Append(c);
        }
        return sb.ToString();
    }
}
