using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record KnowledgeHit(string Path, string FileName, int ChunkIndex, string Snippet, double Score);

public sealed record KnowledgeStats(int FileCount, int ChunkCount, IReadOnlyList<string> Folders, DateTimeOffset? LastIndexedUtc);

/// <summary>
/// Pure indexing helpers for the local private PC knowledge index (SQLite FTS5 RAG):
/// supported extensions, ignored build/dependency folders, overlapping text chunking,
/// FTS5 query sanitizer (EN + UA Unicode safe), and zero-dependency PDF text extraction.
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
    private static readonly Regex PdfLiteralRx = new(@"\((?:\\.|[^\\()])*\)", RegexOptions.CultureInvariant | RegexOptions.Compiled);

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
    /// Lightweight zero-dependency PDF text extractor. Decompresses FlateDecode streams via ZLibStream/DeflateStream
    /// and pulls literal text operands inside BT..ET blocks. Gracefully returns "" on scanned/encrypted PDFs.
    /// </summary>
    public static string ExtractPdfTextLite(byte[] data, int maxChars = 60_000)
    {
        if (data is null || data.Length < 16) return "";
        var ascii = Encoding.Latin1.GetString(data);
        if (ascii.Contains("/Encrypt", StringComparison.Ordinal)) return "";

        var sb = new StringBuilder();
        var matches = PdfStreamRx.Matches(ascii);
        foreach (Match m in matches)
        {
            if (sb.Length >= maxChars) break;
            int dataStart = m.Index + m.Length;
            var endMatch = PdfEndStream.Match(ascii, dataStart);
            if (!endMatch.Success) continue;
            int dataEnd = endMatch.Index;
            while (dataEnd > dataStart && (data[dataEnd - 1] == '\r' || data[dataEnd - 1] == '\n')) dataEnd--;
            int len = dataEnd - dataStart;
            if (len <= 0 || len > 4_000_000) continue;

            // Check the dictionary just before stream for /FlateDecode
            int dictStart = Math.Max(0, m.Index - 320);
            var header = ascii.AsSpan(dictStart, m.Index - dictStart);
            string? streamText = null;
            if (header.Contains("/FlateDecode".AsSpan(), StringComparison.Ordinal))
            {
                streamText = TryDecompressFlate(data, dataStart, len);
            }
            else if (header.Contains("/BT".AsSpan(), StringComparison.Ordinal) || ascii.AsSpan(dataStart, Math.Min(len, 512)).Contains("BT".AsSpan(), StringComparison.Ordinal))
            {
                streamText = Encoding.Latin1.GetString(data, dataStart, len);
            }

            if (string.IsNullOrEmpty(streamText)) continue;
            ExtractTextOperators(streamText, sb, maxChars);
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

    private static void ExtractTextOperators(string content, StringBuilder sb, int maxChars)
    {
        if (!content.Contains("Tj", StringComparison.Ordinal) && !content.Contains("TJ", StringComparison.Ordinal))
            return;
        foreach (Match m in PdfLiteralRx.Matches(content))
        {
            if (sb.Length >= maxChars) break;
            var raw = m.Value;
            if (raw.Length <= 2) continue;
            var decoded = UnescapePdfLiteral(raw.AsSpan(1, raw.Length - 2));
            if (decoded.Length > 0)
            {
                sb.Append(decoded);
                if (!decoded.EndsWith(' ') && !decoded.EndsWith('\n')) sb.Append(' ');
            }
        }
        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
    }

    private static string UnescapePdfLiteral(ReadOnlySpan<char> s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                i++;
                var next = s[i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append(' '); break;
                    case 't': sb.Append(' '); break;
                    case 'b':
                    case 'f': break;
                    case '(' or ')' or '\\': sb.Append(next); break;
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
                            if (val >= 32 && val <= 126) sb.Append((char)val);
                        }
                        else sb.Append(next);
                        break;
                }
            }
            else if (c >= 32 && c <= 126)
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
