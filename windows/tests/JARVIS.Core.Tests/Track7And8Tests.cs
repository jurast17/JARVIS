using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Track7And8Tests
{
    [Fact]
    public void GameMacroEngine_ParsesValidAndBlocksUnsafe()
    {
        var actions = GameMacroEngine.Parse("down:shift;hold:w:500;tap:space;wait:100;up:shift;look:120,-20,150;mclick:left", out var err);
        Assert.Null(err);
        Assert.Equal(7, actions.Count);
        Assert.Equal("down", actions[0].Kind);
        Assert.Equal(500, actions[1].DurationMs);
        Assert.Equal(120, actions[5].Dx);
        Assert.Equal(-20, actions[5].Dy);
        Assert.True(GameMacroEngine.EstimateDurationMs(actions) >= 800);

        Assert.Empty(GameMacroEngine.Parse("tap:win+r", out var err1));
        Assert.NotNull(err1);
        Assert.Empty(GameMacroEngine.Parse("tap:alt+f4", out var err2));
        Assert.NotNull(err2);

        var tooMany = string.Join(";", Enumerable.Repeat("tap:e", GameMacroEngine.MaxActions + 2));
        Assert.Empty(GameMacroEngine.Parse(tooMany, out var err3));
        Assert.NotNull(err3);

        var tooLong = "hold:w:9000;hold:a:9000;hold:s:5000";
        Assert.Empty(GameMacroEngine.Parse(tooLong, out var err4));
        Assert.NotNull(err4);
    }

    [Fact]
    public void GameMacroStore_SaveListGetDeleteRoundTrip()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"jarvis_macros_{Guid.NewGuid():N}.json");
        try
        {
            GameMacroStore.Save(new GameMacroEntry("sprint_jump", "minecraft", "down:shift;hold:w:400;tap:space;up:shift"), tempFile);
            Assert.Single(GameMacroStore.List(tempFile));
            Assert.Equal("minecraft", GameMacroStore.Get("sprint_jump", tempFile)?.Game);
            Assert.True(GameMacroStore.Delete("sprint_jump", tempFile));
            Assert.Empty(GameMacroStore.List(tempFile));
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public void WebExtraction_MetadataLinksTablesOutlineAndFeeds()
    {
        const string html = """
            <html>
              <head>
                <title>Test Gadget</title>
                <meta name="description" content="Fast USB-C hub">
                <meta property="og:site_name" content="TechShop">
                <link rel="canonical" href="https://example.com/hub">
                <script type="application/ld+json">
                  {"@type":"Product","name":"USB Hub","offers":{"price":49.99,"priceCurrency":"USD"},"aggregateRating":{"ratingValue":4.8}}
                </script>
              </head>
              <body>
                <h1>USB Hub Overview</h1>
                <h2>Specs</h2>
                <p>Supports 100W PD and 4K HDMI output.</p>
                <a href="/buy?utm_source=ads&id=7&fbclid=xyz">Buy Now</a>
                <a href="https://other.org/docs">Docs</a>
                <table>
                  <tr><th>Port</th><th>Speed</th></tr>
                  <tr><td>USB-C</td><td>10 Gbps</td></tr>
                </table>
              </body>
            </html>
            """;

        var meta = WebExtraction.ExtractMetadata(html, "https://example.com/hub?ref=1");
        Assert.Equal("Test Gadget", meta.Title);
        Assert.Equal("Fast USB-C hub", meta.Description);
        Assert.Equal("TechShop", meta.SiteName);
        Assert.Equal("https://example.com/hub", meta.CanonicalUrl);
        Assert.Contains(meta.JsonLdSummaries, s => s.Contains("49.99 USD") && s.Contains("4.8"));

        var links = WebExtraction.ExtractLinks(html, "https://example.com/store/");
        Assert.Equal(2, links.Count);
        Assert.Equal("https://example.com/buy?id=7", links[0].Url);
        var filtered = WebExtraction.ExtractLinks(html, "https://example.com/store/", filter: "docs");
        Assert.Single(filtered);

        var tables = WebExtraction.ExtractTables(html);
        Assert.Single(tables);
        Assert.Contains("| Port | Speed |", tables[0]);
        Assert.Contains("10 Gbps", tables[0]);

        var outline = WebExtraction.ExtractOutline(html);
        Assert.Contains("H1: USB Hub Overview", outline);
        Assert.Contains("  H2: Specs", outline);
        Assert.Contains("min read", outline);

        const string rss = """
            <rss version="2.0"><channel>
              <item><title>Release v2</title><link>https://example.com/v2</link><pubDate>2026-12-26</pubDate><description>Big update</description></item>
            </channel></rss>
            """;
        var rssItems = WebExtraction.ExtractFeed(rss);
        Assert.Single(rssItems);
        Assert.Equal("Release v2", rssItems[0].Title);

        const string atom = """
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry><title>Atom Post</title><link href="https://example.com/atom"/><updated>2026-12-26T00:00:00Z</updated><summary>Hello</summary></entry>
            </feed>
            """;
        var atomItems = WebExtraction.ExtractFeed(atom);
        Assert.Single(atomItems);
        Assert.Equal("https://example.com/atom", atomItems[0].Link);
    }

    [Fact]
    public void AppExpertiseAndSafety_Track7And8()
    {
        Assert.Equal("chess", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Chess", "Browser URL: https://www.chess.com/play"));
        Assert.Equal("chess", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Lichess", "Browser URL: https://lichess.org/"));
        Assert.Equal("game", AppExpertise.DetectProfileKey("Roblox", "RobloxPlayerBeta.exe"));
        Assert.Equal("game", AppExpertise.DetectProfileKey("Steam", "Steam.exe"));
        Assert.Equal("game", AppExpertise.DetectProfileKey("Minecraft", "javaw.exe", "Minecraft 1.21"));

        // Specific web apps MUST beat generic browser fallback.
        Assert.Equal("canva", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Poster", "Browser URL: https://www.canva.com/"));
        Assert.Equal("browser", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Wikipedia", "Browser URL: https://en.wikipedia.org/wiki/C_Sharp"));

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("game", "look", "dx=100 dy=0"), null, null, "cs2.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("game", "combo", "seq=tap:e"), null, null, "cs2.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("game", "delete_macro", "name=old"), null, null, "cs2.exe"));

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("web", "meta", "url=https://example.com"), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("web", "tables", "url=https://example.com"), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("web", "deep_search", "query=dotnet"), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("web", "playwright", "read page title"), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("web", "playwright", "submit order form"), null, null, "chrome.exe"));
    }
}
