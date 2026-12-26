using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record WebResult(string Title, string Snippet, string Url);

/// <summary>
/// Silent, zero-API-key background web lookup &amp; weather engine.
/// Fetches forecasts (Open-Meteo), web search snippets (DuckDuckGo + Wikipedia fallback),
/// and readable page text in memory without ever opening or disturbing the desktop browser.
/// </summary>
public static class BackgroundBrowser
{
    public const int MaxResponseBytes = 512 * 1024;
    public const int TimeoutSeconds = 8;

    private static readonly HttpClient DefaultHttp = CreateClient();
    private static readonly object GeoGate = new();
    private static (string Label, double Lat, double Lon, DateTimeOffset Expires)? cachedGeo;

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 4,
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(TimeoutSeconds),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) JARVIS/1.0");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9,uk;q=0.8");
        return client;
    }

    // ---- SSRF-safe public URL validation -----------------------------------------------------------------------

    /// <summary>Allows only public http/https URLs; blocks loopback, private LAN, link-local, and local hostnames.</summary>
    public static bool IsSafePublicUrl(string? raw, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https")) return false;
        var host = parsed.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host)) return false;

        var low = host.ToLowerInvariant();
        if (low is "localhost" || low.EndsWith(".localhost", StringComparison.Ordinal)
            || low.EndsWith(".local", StringComparison.Ordinal) || low.EndsWith(".internal", StringComparison.Ordinal))
            return false;

        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            if (IsPrivateOrLocalIp(ip)) return false;
        }

        uri = parsed;
        return true;
    }

    private static bool IsPrivateOrLocalIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var bytes = ip.GetAddressBytes();
        if (bytes.Length == 4)
        {
            if (bytes[0] == 10) return true;
            if (bytes[0] == 127) return true;
            if (bytes[0] == 0) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            return false;
        }
        if (bytes.Length == 16)
        {
            // fc00::/7 unique local, fe80::/10 link-local
            if ((bytes[0] & 0xFE) == 0xFC) return true;
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) return true;
        }
        return false;
    }

    // ---- Weather (Open-Meteo + automatic IP geolocation) ------------------------------------------------------

    public static async Task<IReadOnlyList<string>> GetWeatherAsync(string? location, CancellationToken ct = default, HttpMessageHandler? handler = null)
    {
        using var owned = handler is null ? null : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(TimeoutSeconds) };
        var http = owned ?? DefaultHttp;
        try
        {
            string label;
            double lat, lon;

            if (string.IsNullOrWhiteSpace(location))
            {
                var geo = await DetectLocationAsync(http, ct).ConfigureAwait(false);
                if (geo is null)
                    return new[] { "Weather lookup could not determine your city automatically. Ask again with a city name." };
                (label, lat, lon) = geo.Value;
            }
            else
            {
                var geo = await GeocodeCityAsync(http, location.Trim(), ct).ConfigureAwait(false);
                if (geo is null)
                    return new[] { $"Could not find location \"{location.Trim()}\"." };
                (label, lat, lon) = geo.Value;
            }

            var latStr = lat.ToString("0.####", CultureInfo.InvariantCulture);
            var lonStr = lon.ToString("0.####", CultureInfo.InvariantCulture);
            var url = $"https://api.open-meteo.com/v1/forecast?latitude={latStr}&longitude={lonStr}" +
                      "&current=temperature_2m,apparent_temperature,relative_humidity_2m,precipitation,weather_code,wind_speed_10m" +
                      "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,wind_speed_10m_max" +
                      "&forecast_days=5&timezone=auto";

            var json = await DownloadStringAsync(http, url, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                return new[] { "Weather service returned an empty response." };
            return FormatWeatherJson(label, json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            return new[] { $"Weather lookup failed: {Text.Prefix(e.Message, 120)}" };
        }
    }

    private static async Task<(string Label, double Lat, double Lon)?> DetectLocationAsync(HttpClient http, CancellationToken ct)
    {
        lock (GeoGate)
        {
            if (cachedGeo is { } c && c.Expires > DateTimeOffset.UtcNow)
                return (c.Label, c.Lat, c.Lon);
        }

        // Primary: ipwho.is
        try
        {
            var json = await DownloadStringAsync(http, "https://ipwho.is/", ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(json))
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if ((!root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.False)
                    && root.TryGetProperty("latitude", out var latEl) && latEl.TryGetDouble(out var lat)
                    && root.TryGetProperty("longitude", out var lonEl) && lonEl.TryGetDouble(out var lon))
                {
                    var city = root.TryGetProperty("city", out var cEl) ? cEl.GetString() : null;
                    var country = root.TryGetProperty("country", out var coEl) ? coEl.GetString() : null;
                    var label = string.Join(", ", new[] { city, country }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    if (label.Length == 0) label = "Current location";
                    lock (GeoGate) cachedGeo = (label, lat, lon, DateTimeOffset.UtcNow.AddMinutes(30));
                    return (label, lat, lon);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        // Fallback: geojs.io
        try
        {
            var json = await DownloadStringAsync(http, "https://get.geojs.io/v1/ip/geo.json", ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(json))
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("latitude", out var latEl)
                    && root.TryGetProperty("longitude", out var lonEl)
                    && double.TryParse(latEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                    && double.TryParse(lonEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
                {
                    var city = root.TryGetProperty("city", out var cEl) ? cEl.GetString() : null;
                    var country = root.TryGetProperty("country", out var coEl) ? coEl.GetString() : null;
                    var label = string.Join(", ", new[] { city, country }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    if (label.Length == 0) label = "Current location";
                    lock (GeoGate) cachedGeo = (label, lat, lon, DateTimeOffset.UtcNow.AddMinutes(30));
                    return (label, lat, lon);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        return null;
    }

    private static async Task<(string Label, double Lat, double Lon)?> GeocodeCityAsync(HttpClient http, string city, CancellationToken ct)
    {
        var url = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(city) + "&count=1&format=json";
        var json = await DownloadStringAsync(http, url, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            return null;
        var first = results[0];
        var lat = first.GetProperty("latitude").GetDouble();
        var lon = first.GetProperty("longitude").GetDouble();
        var name = first.TryGetProperty("name", out var nEl) ? nEl.GetString() : city;
        var country = first.TryGetProperty("country", out var cEl) ? cEl.GetString() : null;
        var label = string.Join(", ", new[] { name, country }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return (label, lat, lon);
    }

    public static IReadOnlyList<string> FormatWeatherJson(string locationLabel, string forecastJson)
    {
        var lines = new List<string>();
        using var doc = JsonDocument.Parse(forecastJson);
        var root = doc.RootElement;
        var tz = root.TryGetProperty("timezone", out var tzEl) ? tzEl.GetString() : "";
        lines.Add($"Weather for {locationLabel}" + (string.IsNullOrWhiteSpace(tz) ? "" : $" ({tz})") + ":");

        if (root.TryGetProperty("current", out var cur))
        {
            var temp = cur.TryGetProperty("temperature_2m", out var t) ? t.GetDouble() : double.NaN;
            var feels = cur.TryGetProperty("apparent_temperature", out var f) ? f.GetDouble() : double.NaN;
            var hum = cur.TryGetProperty("relative_humidity_2m", out var h) ? h.GetDouble() : double.NaN;
            var wind = cur.TryGetProperty("wind_speed_10m", out var w) ? w.GetDouble() : double.NaN;
            var code = cur.TryGetProperty("weather_code", out var c) ? c.GetInt32() : -1;
            lines.Add(string.Format(
                CultureInfo.InvariantCulture,
                "Now: {0:0.#}°C (feels {1:0.#}°C), {2}, humidity {3:0}%, wind {4:0.#} km/h",
                temp, feels, WmoDescription(code), hum, wind));
        }

        if (root.TryGetProperty("daily", out var daily)
            && daily.TryGetProperty("time", out var dates)
            && daily.TryGetProperty("temperature_2m_min", out var mins)
            && daily.TryGetProperty("temperature_2m_max", out var maxs))
        {
            var codes = daily.TryGetProperty("weather_code", out var dc) ? dc : default;
            var probs = daily.TryGetProperty("precipitation_probability_max", out var dp) ? dp : default;
            var winds = daily.TryGetProperty("wind_speed_10m_max", out var dw) ? dw : default;
            var count = dates.GetArrayLength();
            for (int i = 0; i < count; i++)
            {
                var dateStr = dates[i].GetString() ?? "";
                var dayName = DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                    ? dt.ToString("ddd", CultureInfo.InvariantCulture)
                    : "";
                var lo = mins[i].GetDouble();
                var hi = maxs[i].GetDouble();
                var cond = codes.ValueKind == JsonValueKind.Array && i < codes.GetArrayLength() ? WmoDescription(codes[i].GetInt32()) : "";
                var rain = probs.ValueKind == JsonValueKind.Array && i < probs.GetArrayLength() && probs[i].ValueKind == JsonValueKind.Number
                    ? $", rain {probs[i].GetInt32()}%"
                    : "";
                var wmax = winds.ValueKind == JsonValueKind.Array && i < winds.GetArrayLength() && winds[i].ValueKind == JsonValueKind.Number
                    ? string.Format(CultureInfo.InvariantCulture, ", wind {0:0.#} km/h", winds[i].GetDouble())
                    : "";
                lines.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} ({1}): {2:0.#}..{3:0.#}°C, {4}{5}{6}",
                    dateStr, dayName, lo, hi, cond, rain, wmax));
            }
        }

        return lines;
    }

    public static string WmoDescription(int code) => code switch
    {
        0 => "Clear sky",
        1 => "Mainly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Light rain",
        63 => "Moderate rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 => "Light snow",
        73 => "Moderate snow",
        75 => "Heavy snow",
        77 => "Snow grains",
        80 or 81 or 82 => "Rain showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm with hail",
        _ => $"Weather code {code}",
    };

    // ---- Silent background web search (DuckDuckGo HTML + Instant Answer + Wikipedia fallback) -----------------

    public static async Task<IReadOnlyList<string>> SearchAsync(string query, CancellationToken ct = default, HttpMessageHandler? handler = null)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return new[] { "Empty search query." };

        using var owned = handler is null ? null : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(TimeoutSeconds) };
        var http = owned ?? DefaultHttp;
        var lines = new List<string>();

        // 1. DuckDuckGo HTML (no API key, clean snippets)
        try
        {
            var html = await DownloadStringAsync(http, "https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(q), ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(html))
            {
                var results = ParseDuckDuckGoHtml(html, 5);
                foreach (var r in results)
                    lines.Add($"{r.Title}: {r.Snippet} ({r.Url})");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        // 2. Fallback: DuckDuckGo Instant Answer JSON
        if (lines.Count == 0)
        {
            try
            {
                var json = await DownloadStringAsync(http, "https://api.duckduckgo.com/?q=" + Uri.EscapeDataString(q) + "&format=json&no_html=1&skip_disambig=1", ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    var abs = root.TryGetProperty("AbstractText", out var aEl) ? aEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(abs))
                        lines.Add(Text.Prefix(abs.Trim(), 500));
                    var ans = root.TryGetProperty("Answer", out var anEl) ? anEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(ans))
                        lines.Add(Text.Prefix(ans.Trim(), 300));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }

        // 3. Fallback: Wikipedia REST summary (Ukrainian for Cyrillic queries, else English)
        if (lines.Count == 0)
        {
            try
            {
                var hasCyrillic = q.Any(c => c is >= '\u0400' and <= '\u04FF');
                var host = hasCyrillic ? "uk.wikipedia.org" : "en.wikipedia.org";
                var url = $"https://{host}/api/rest_v1/page/summary/" + Uri.EscapeDataString(q.Replace(' ', '_'));
                var json = await DownloadStringAsync(http, url, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("extract", out var exEl) && exEl.GetString() is { Length: > 0 } extract)
                        lines.Add(Text.Prefix(extract.Trim(), 500));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }

        if (lines.Count == 0)
            return new[] { $"No background search results found for \"{q}\"." };
        return lines;
    }

    public static bool LooksJsRendered(string rawHtml, string extractedText)
    {
        if ((extractedText ?? "").Trim().Length >= 140) return false;
        if (string.IsNullOrWhiteSpace(rawHtml)) return false;
        return rawHtml.Contains("<script", StringComparison.OrdinalIgnoreCase)
            || rawHtml.Contains("__NEXT_DATA__", StringComparison.OrdinalIgnoreCase)
            || rawHtml.Contains("id=\"root\"", StringComparison.OrdinalIgnoreCase)
            || rawHtml.Contains("id=\"app\"", StringComparison.OrdinalIgnoreCase)
            || rawHtml.Contains("enable javascript", StringComparison.OrdinalIgnoreCase)
            || rawHtml.Contains("<noscript", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<(IReadOnlyList<string> Lines, bool NeedsJsFallback)> FetchTextWithMetaAsync(string url, CancellationToken ct = default, HttpMessageHandler? handler = null)
    {
        if (!IsSafePublicUrl(url, out var safe) || safe is null)
            return (new[] { "Blocked: I only fetch public http or https pages." }, false);

        using var owned = handler is null ? null : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(TimeoutSeconds) };
        var http = owned ?? DefaultHttp;
        try
        {
            var body = await DownloadStringAsync(http, safe.AbsoluteUri, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
                return (new[] { "That page returned no readable content." }, false);
            var readable = ExtractReadableText(body, 2200);
            var needsJs = LooksJsRendered(body, readable);
            if (string.IsNullOrWhiteSpace(readable))
                return (new[] { "No readable text found on that page." }, needsJs);
            var chunks = new List<string>();
            for (int i = 0; i < readable.Length; i += 200)
                chunks.Add(readable.Substring(i, Math.Min(200, readable.Length - i)));
            return (chunks, needsJs);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            return (new[] { $"Could not read page in background: {Text.Prefix(e.Message, 120)}" }, false);
        }
    }

    public static async Task<IReadOnlyList<string>> FetchTextAsync(string url, CancellationToken ct = default, HttpMessageHandler? handler = null)
    {
        var (lines, _) = await FetchTextWithMetaAsync(url, ct, handler).ConfigureAwait(false);
        return lines;
    }

    // ---- HTML parsing & text extraction -----------------------------------------------------------------------

    private static readonly Regex DdgLinkRx = new(
        @"<a[^>]*class=""[^""]*result__a[^""]*""[^>]*href=""(?<href>[^""]+)""[^>]*>(?<title>.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex DdgSnippetRx = new(
        @"<(?:a|div)[^>]*class=""[^""]*result__snippet[^""]*""[^>]*>(?<snip>.*?)</(?:a|div)>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex StripBlockRx = new(
        @"<(script|style|noscript|svg|nav|footer|header)[^>]*>.*?</\1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex TitleRx = new(
        @"<title[^>]*>(?<t>.*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex TagRx = new(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex SpaceRx = new(@"\s+", RegexOptions.Compiled);

    public static IReadOnlyList<WebResult> ParseDuckDuckGoHtml(string html, int maxResults = 5)
    {
        var results = new List<WebResult>();
        var links = DdgLinkRx.Matches(html);
        var snippets = DdgSnippetRx.Matches(html);
        var count = Math.Min(maxResults, links.Count);
        for (int i = 0; i < count; i++)
        {
            var rawHref = WebUtility.HtmlDecode(links[i].Groups["href"].Value);
            var url = UnwrapDuckDuckGoUrl(rawHref);
            var title = CleanHtml(links[i].Groups["title"].Value);
            var snip = i < snippets.Count ? CleanHtml(snippets[i].Groups["snip"].Value) : "";
            if (title.Length > 0)
                results.Add(new WebResult(Text.Prefix(title, 120), Text.Prefix(snip, 240), url));
        }
        return results;
    }

    private static string UnwrapDuckDuckGoUrl(string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal)) href = "https:" + href;
        var idx = href.IndexOf("uddg=", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var rest = href[(idx + 5)..];
            var amp = rest.IndexOf('&');
            if (amp >= 0) rest = rest[..amp];
            return Uri.UnescapeDataString(rest);
        }
        return href;
    }

    public static string ExtractReadableText(string html, int maxChars = 2400)
    {
        var titleMatch = TitleRx.Match(html);
        var title = titleMatch.Success ? CleanHtml(titleMatch.Groups["t"].Value) : "";
        var stripped = StripBlockRx.Replace(html, " ");
        var body = CleanHtml(stripped);
        var combined = title.Length > 0 && !body.StartsWith(title, StringComparison.OrdinalIgnoreCase)
            ? $"{title} — {body}"
            : body;
        return Text.Prefix(combined, maxChars);
    }

    private static string CleanHtml(string raw) =>
        SpaceRx.Replace(WebUtility.HtmlDecode(TagRx.Replace(raw, " ")), " ").Trim();

    private static async Task<string> DownloadStringAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return "";
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            var remaining = MaxResponseBytes - (int)ms.Length;
            if (remaining <= 0) break;
            ms.Write(buffer, 0, Math.Min(read, remaining));
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
