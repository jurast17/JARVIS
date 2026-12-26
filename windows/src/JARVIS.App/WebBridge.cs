using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Native Track 8 Browser &amp; Web Intelligence Bridge:
/// Structured metadata/JSON-LD, tracking-stripped links, HTML tables (-> Markdown/CSV),
/// heading outlines, RSS/Atom feeds, optional Chromium DevTools tab reader, Playwright MCP delegation,
/// and deep search (Tavily MCP if connected, API-keyless DuckDuckGo/Wikipedia fallback).
/// </summary>
internal static class WebBridge
{
    private const int MaxBodyBytes = 1024 * 1024;
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 4,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) JARVIS/2.0");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9,uk;q=0.8");
        return client;
    }

    public static Task<string> RunAsync(string action, string args, Front front, string? fastModelId, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        return act switch
        {
            "presets" => Task.FromResult("Web Actions: presets, meta, links, tables, outline, feed, cdp_tabs, playwright, deep_search"),
            "meta" => RunMetaAsync(args, ct),
            "links" => RunLinksAsync(args, ct),
            "tables" => RunTablesAsync(args, ct),
            "outline" => RunOutlineAsync(args, ct),
            "feed" => RunFeedAsync(args, ct),
            "cdp_tabs" => RunCdpTabsAsync(args, ct),
            "playwright" => RunPlaywrightAsync(args, fastModelId, ct),
            "deep_search" => RunDeepSearchAsync(args, fastModelId, ct),
            _ => throw new Miss($"Unknown web action '{act}'."),
        };
    }

    private static async Task<string> FetchPublicTextAsync(string url, CancellationToken ct)
    {
        if (!BackgroundBrowser.IsSafePublicUrl(url, out var uri) || uri is null)
            throw new Miss("Blocked non-public or invalid URL (only public http/https allowed).");
        using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + read > MaxBodyBytes)
            {
                ms.Write(buf, 0, Math.Max(0, MaxBodyBytes - (int)ms.Length));
                break;
            }
            ms.Write(buf, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task<string> RunMetaAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var url = RequireUrl(map, "meta");
        var html = await FetchPublicTextAsync(url, ct);
        var m = WebExtraction.ExtractMetadata(html, url);
        var lines = new List<string>
        {
            $"Title: {m.Title}",
            $"Site: {(m.SiteName.Length > 0 ? m.SiteName : "(none)")} | Canonical: {m.CanonicalUrl}",
        };
        if (m.Description.Length > 0) lines.Add($"Description: {m.Description}");
        if (m.JsonLdSummaries.Count > 0) lines.Add("Structured data: " + string.Join(" ; ", m.JsonLdSummaries));
        return string.Join("\n", lines);
    }

    private static async Task<string> RunLinksAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var url = RequireUrl(map, "links");
        var filter = map.GetValueOrDefault("filter");
        int max = Math.Clamp(GetInt(map, "max", 30), 1, 100);
        var html = await FetchPublicTextAsync(url, ct);
        var links = WebExtraction.ExtractLinks(html, url, filter, max);
        if (links.Count == 0) return "No matching links found.";
        return $"Links ({links.Count}):\n" + string.Join("\n", links.Select(l => $"- {(l.Text.Length > 0 ? l.Text : "(link)")}: {l.Url}"));
    }

    private static async Task<string> RunTablesAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var url = RequireUrl(map, "tables");
        var html = await FetchPublicTextAsync(url, ct);
        var tables = WebExtraction.ExtractTables(html, maxTables: 4);
        if (tables.Count == 0) return "No HTML tables found on page.";
        return string.Join("\n\n", tables.Select((t, i) => $"Table {i + 1}:\n{t}"));
    }

    private static async Task<string> RunOutlineAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var url = RequireUrl(map, "outline");
        var html = await FetchPublicTextAsync(url, ct);
        return WebExtraction.ExtractOutline(html);
    }

    private static async Task<string> RunFeedAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var url = RequireUrl(map, "feed");
        int limit = Math.Clamp(GetInt(map, "limit", 10), 1, 40);
        var xml = await FetchPublicTextAsync(url, ct);
        var items = WebExtraction.ExtractFeed(xml, limit);
        if (items.Count == 0) return "No RSS/Atom items found.";
        return $"Feed ({items.Count} items):\n" + string.Join("\n", items.Select(it =>
            $"- {it.Title}{(it.Published.Length > 0 ? $" [{it.Published}]" : "")}: {it.Link}"));
    }

    private static async Task<string> RunCdpTabsAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        int port = Math.Clamp(GetInt(map, "port", 9222), 1024, 65535);
        using var localHttp = new HttpClient { Timeout = TimeSpan.FromMilliseconds(400) };
        try
        {
            var json = await localHttp.GetStringAsync($"http://127.0.0.1:{port}/json/list", ct);
            using var doc = JsonDocument.Parse(json);
            var tabs = new List<string>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (tabs.Count >= 30) break;
                var type = el.TryGetProperty("type", out var tEl) ? tEl.GetString() : "";
                if (type != "page") continue;
                var title = el.TryGetProperty("title", out var ti) ? ti.GetString() ?? "" : "";
                var url = el.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                tabs.Add($"- {title} ({url})");
            }
            return tabs.Count > 0 ? $"CDP Tabs ({tabs.Count}):\n" + string.Join("\n", tabs) : "DevTools connected, no page tabs found.";
        }
        catch
        {
            return $"Chromium DevTools port {port} is not active. Start Chrome/Edge with --remote-debugging-port={port} or use NativeBridge / mcp \"playwright\".";
        }
    }

    private static async Task<string> RunPlaywrightAsync(string args, string? fastModelId, CancellationToken ct)
    {
        var map = ParseMap(args);
        var task = map.TryGetValue("task", out var t) ? t : map.GetValueOrDefault("value", args);
        if (string.IsNullOrWhiteSpace(task)) throw new Miss("playwright requires task=\"...\".");
        return await ConnectorBridge.RunAsync("playwright", task, fastModelId, ct);
    }

    private static async Task<string> RunDeepSearchAsync(string args, string? fastModelId, CancellationToken ct)
    {
        var map = ParseMap(args);
        var query = map.TryGetValue("query", out var q) ? q : map.GetValueOrDefault("value", args);
        if (string.IsNullOrWhiteSpace(query)) throw new Miss("deep_search requires query=\"...\".");

        var connectors = ConnectorCatalog.Discover();
        if (connectors.Any(c => c.Id == "tavily" && c.Status == ConnectorStatus.Connected))
        {
            try { return await ConnectorBridge.RunAsync("tavily", $"Search and summarize top factual results for: {query}", fastModelId, ct); }
            catch { }
        }
        var results = await BackgroundBrowser.SearchAsync(query, ct);
        if (results.Count == 0) return $"No search results found for '{query}'.";
        return $"Search '{query}':\n" + string.Join("\n", results.Select(r => $"- {r}"));
    }

    private static Dictionary<string, string> ParseMap(string args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in PhotoGradeSpec.Tokenize(args ?? ""))
        {
            var eq = tok.IndexOf('=');
            if (eq <= 0) { map.TryAdd("value", tok.Trim('"', '\'')); continue; }
            map[tok[..eq].Trim().ToLowerInvariant()] = tok[(eq + 1)..].Trim().Trim('"', '\'');
        }
        return map;
    }

    private static string RequireUrl(Dictionary<string, string> map, string action)
    {
        var url = map.TryGetValue("url", out var u) ? u : map.GetValueOrDefault("value", "");
        if (string.IsNullOrWhiteSpace(url)) throw new Miss($"{action} requires url=<https://...>.");
        return url;
    }

    private static int GetInt(Dictionary<string, string> map, string key, int fallback) =>
        map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
}
