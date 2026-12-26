using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace JARVIS.Core;

public sealed record PageMetadata(
    string Title,
    string Description,
    string SiteName,
    string CanonicalUrl,
    string OgImage,
    IReadOnlyList<string> JsonLdSummaries);

public sealed record PageLink(string Text, string Url);
public sealed record FeedItem(string Title, string Link, string Published, string Summary);

/// <summary>
/// Pure zero-dependency structured HTML/XML extractor for web intelligence:
/// metadata &amp; JSON-LD, tracking-stripped links, HTML tables -> Markdown,
/// heading outlines with reading time, and RSS 2.0 / Atom feeds.
/// </summary>
public static class WebExtraction
{
    private static readonly Regex TitleRx = new(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex MetaRx = new(@"<meta\b([^>]*?)/?>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex LinkTagRx = new(@"<link\b([^>]*?)/?>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex AttrRx = new(@"([a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex JsonLdRx = new(@"<script[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex AnchorRx = new(@"<a\b[^>]*href\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TableRx = new(@"<table\b[^>]*>(.*?)</table>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TrRx = new(@"<tr\b[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex CellRx = new(@"<(td|th)\b[^>]*>(.*?)</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex HeadingRx = new(@"<h([1-3])\b[^>]*>(.*?)</h\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex StripScriptStyleRx = new(@"<(script|style|noscript)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TagRx = new(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex WsRx = new(@"\s+", RegexOptions.Compiled);

    private static readonly HashSet<string> TrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "mc_cid", "mc_eid", "ref", "yclid",
    };

    public static PageMetadata ExtractMetadata(string html, string pageUrl = "")
    {
        if (string.IsNullOrWhiteSpace(html))
            return new PageMetadata("", "", "", "", "", Array.Empty<string>());

        var title = CleanText(TitleRx.Match(html).Groups[1].Value);
        string desc = "", site = "", ogImage = "", ogTitle = "", canonical = "";

        foreach (Match m in MetaRx.Matches(html))
        {
            var attrs = ParseAttrs(m.Groups[1].Value);
            var key = (attrs.GetValueOrDefault("property") ?? attrs.GetValueOrDefault("name") ?? "").ToLowerInvariant();
            var content = CleanText(attrs.GetValueOrDefault("content") ?? "");
            if (content.Length == 0) continue;
            switch (key)
            {
                case "description": if (desc.Length == 0) desc = content; break;
                case "og:description": desc = content; break;
                case "og:title": ogTitle = content; break;
                case "og:site_name": site = content; break;
                case "og:image": ogImage = content; break;
            }
        }
        if (title.Length == 0) title = ogTitle;

        foreach (Match m in LinkTagRx.Matches(html))
        {
            var attrs = ParseAttrs(m.Groups[1].Value);
            if (string.Equals(attrs.GetValueOrDefault("rel"), "canonical", StringComparison.OrdinalIgnoreCase))
            {
                canonical = attrs.GetValueOrDefault("href") ?? "";
                break;
            }
        }

        var jsonLd = new List<string>();
        foreach (Match m in JsonLdRx.Matches(html))
        {
            if (jsonLd.Count >= 4) break;
            try
            {
                using var doc = JsonDocument.Parse(m.Groups[1].Value.Trim());
                var summary = SummarizeJsonLd(doc.RootElement);
                if (!string.IsNullOrWhiteSpace(summary)) jsonLd.Add(summary);
            }
            catch { }
        }

        return new PageMetadata(title, desc, site, canonical.Length > 0 ? canonical : pageUrl, ogImage, jsonLd);
    }

    public static IReadOnlyList<PageLink> ExtractLinks(string html, string baseUrl, string? filter = null, int max = 40)
    {
        if (string.IsNullOrWhiteSpace(html)) return Array.Empty<PageLink>();
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<PageLink>();
        var flt = filter?.Trim();

        foreach (Match m in AnchorRx.Matches(html))
        {
            if (list.Count >= max) break;
            var href = WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
            if (href.Length == 0 || href.StartsWith('#') || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                continue;

            Uri? resolved = null;
            if (Uri.TryCreate(href, UriKind.Absolute, out var abs)) resolved = abs;
            else if (baseUri is not null && Uri.TryCreate(baseUri, href, out var rel)) resolved = rel;
            if (resolved is null || resolved.Scheme is not ("http" or "https")) continue;

            var cleaned = StripTrackingParams(resolved);
            var text = CleanText(m.Groups[4].Value);
            if (!string.IsNullOrWhiteSpace(flt)
                && !cleaned.Contains(flt, StringComparison.OrdinalIgnoreCase)
                && !text.Contains(flt, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!seen.Add(cleaned)) continue;
            list.Add(new PageLink(text.Length > 80 ? text[..80] + "..." : text, cleaned));
        }
        return list;
    }

    public static IReadOnlyList<string> ExtractTables(string html, int maxTables = 5)
    {
        if (string.IsNullOrWhiteSpace(html)) return Array.Empty<string>();
        var results = new List<string>();
        foreach (Match tm in TableRx.Matches(html))
        {
            if (results.Count >= maxTables) break;
            var rows = new List<IReadOnlyList<string>>();
            foreach (Match tr in TrRx.Matches(tm.Groups[1].Value))
            {
                var cells = new List<string>();
                foreach (Match cell in CellRx.Matches(tr.Groups[1].Value))
                    cells.Add(CleanText(cell.Groups[2].Value));
                if (cells.Count > 0) rows.Add(cells);
            }
            if (rows.Count > 0) results.Add(TableConverter.ToMarkdownTable(rows));
        }
        return results;
    }

    public static string ExtractOutline(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "(empty page)";
        var noScripts = StripScriptStyleRx.Replace(html, " ");
        var plain = CleanText(noScripts);
        int words = plain.Length == 0 ? 0 : plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        int minutes = Math.Max(1, (int)Math.Ceiling(words / 200.0));

        var sb = new StringBuilder();
        sb.AppendLine($"Words: ~{words} (~{minutes} min read)");
        int headings = 0;
        foreach (Match m in HeadingRx.Matches(noScripts))
        {
            if (headings >= 40) break;
            int level = int.Parse(m.Groups[1].Value);
            var text = CleanText(m.Groups[2].Value);
            if (text.Length == 0) continue;
            sb.Append(new string(' ', (level - 1) * 2)).Append("H").Append(level).Append(": ").AppendLine(text);
            headings++;
        }
        if (headings == 0) sb.AppendLine("(no H1-H3 headings found)");
        return sb.ToString().TrimEnd();
    }

    public static IReadOnlyList<FeedItem> ExtractFeed(string xml, int maxItems = 15)
    {
        if (string.IsNullOrWhiteSpace(xml)) return Array.Empty<FeedItem>();
        var doc = XDocument.Parse(xml);
        var items = new List<FeedItem>();

        // RSS 2.0 <item>
        foreach (var el in doc.Descendants().Where(e => e.Name.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase)))
        {
            if (items.Count >= maxItems) break;
            var title = CleanText(el.Elements().FirstOrDefault(x => x.Name.LocalName == "title")?.Value ?? "");
            var link = el.Elements().FirstOrDefault(x => x.Name.LocalName == "link")?.Value?.Trim() ?? "";
            var pub = el.Elements().FirstOrDefault(x => x.Name.LocalName is "pubDate" or "date")?.Value?.Trim() ?? "";
            var desc = CleanText(el.Elements().FirstOrDefault(x => x.Name.LocalName == "description")?.Value ?? "");
            if (desc.Length > 180) desc = desc[..180] + "...";
            items.Add(new FeedItem(title, link, pub, desc));
        }

        // Atom 1.0 <entry>
        if (items.Count == 0)
        {
            foreach (var el in doc.Descendants().Where(e => e.Name.LocalName.Equals("entry", StringComparison.OrdinalIgnoreCase)))
            {
                if (items.Count >= maxItems) break;
                var title = CleanText(el.Elements().FirstOrDefault(x => x.Name.LocalName == "title")?.Value ?? "");
                var linkEl = el.Elements().FirstOrDefault(x => x.Name.LocalName == "link");
                var link = linkEl?.Attribute("href")?.Value?.Trim() ?? linkEl?.Value?.Trim() ?? "";
                var pub = el.Elements().FirstOrDefault(x => x.Name.LocalName is "updated" or "published")?.Value?.Trim() ?? "";
                var desc = CleanText(el.Elements().FirstOrDefault(x => x.Name.LocalName is "summary" or "content")?.Value ?? "");
                if (desc.Length > 180) desc = desc[..180] + "...";
                items.Add(new FeedItem(title, link, pub, desc));
            }
        }
        return items;
    }

    private static string SummarizeJsonLd(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() > 0)
            return SummarizeJsonLd(el[0]);
        if (el.ValueKind != JsonValueKind.Object) return "";

        var parts = new List<string>();
        if (el.TryGetProperty("@type", out var t)) parts.Add($"type={t.GetString()}");
        if (el.TryGetProperty("name", out var n)) parts.Add($"name={n.GetString()}");
        if (el.TryGetProperty("offers", out var offers) && offers.ValueKind == JsonValueKind.Object)
        {
            var price = offers.TryGetProperty("price", out var p) ? p.ToString() : "";
            var cur = offers.TryGetProperty("priceCurrency", out var c) ? c.GetString() : "";
            if (price.Length > 0) parts.Add($"price={price} {cur}".Trim());
        }
        if (el.TryGetProperty("aggregateRating", out var ar) && ar.ValueKind == JsonValueKind.Object
            && ar.TryGetProperty("ratingValue", out var rv))
            parts.Add($"rating={rv}");
        return string.Join(", ", parts);
    }

    private static string StripTrackingParams(Uri uri)
    {
        if (string.IsNullOrEmpty(uri.Query)) return uri.ToString();
        var raw = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var kept = raw.Where(p =>
        {
            var key = p.Split('=', 2)[0];
            return !key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) && !TrackingParams.Contains(key);
        }).ToList();
        var builder = new UriBuilder(uri) { Query = string.Join("&", kept) };
        return builder.Uri.ToString();
    }

    private static Dictionary<string, string> ParseAttrs(string raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in AttrRx.Matches(raw))
        {
            var k = m.Groups[1].Value;
            var v = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value;
            map[k] = WebUtility.HtmlDecode(v);
        }
        return map;
    }

    private static string CleanText(string htmlFragment)
    {
        if (string.IsNullOrEmpty(htmlFragment)) return "";
        var noTags = TagRx.Replace(htmlFragment, " ");
        var decoded = WebUtility.HtmlDecode(noTags);
        return WsRx.Replace(decoded, " ").Trim();
    }
}
