using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Phase3Tests
{
    [Fact]
    public void ConnectorCatalogDiscoversMcpPluginsAndToolCounts()
    {
        var tempHome = Path.Combine(Path.GetTempPath(), $"jarvis-conn-{Guid.NewGuid():N}");
        try
        {
            var cfgDir = Path.Combine(tempHome, ".gemini", "config");
            var pluginDir = Path.Combine(cfgDir, "plugins");
            var mcpDir = Path.Combine(tempHome, ".gemini", "antigravity", "mcp");
            Directory.CreateDirectory(Path.Combine(pluginDir, "gmail"));
            Directory.CreateDirectory(Path.Combine(pluginDir, "figma"));
            Directory.CreateDirectory(Path.Combine(mcpDir, "telegram"));
            File.WriteAllText(Path.Combine(mcpDir, "telegram", "send.json"), "{}");
            File.WriteAllText(Path.Combine(mcpDir, "telegram", "read.json"), "{}");
            File.WriteAllText(Path.Combine(cfgDir, "mcp_config.json"), """
            {
              "mcpServers": {
                "telegram": { "command": "npx" },
                "my-custom-mcp": { "command": "node" },
                "disabled-mcp": { "command": "node", "disabled": true }
              }
            }
            """);
            File.WriteAllText(Path.Combine(cfgDir, "config.json"), """
            {
              "plugins": {
                "figma": { "enabled": false }
              }
            }
            """);

            var list = ConnectorCatalog.Discover(tempHome);
            var tg = list.Single(c => c.Id == "telegram");
            Assert.Equal(ConnectorStatus.Connected, tg.Status);
            Assert.Equal(2, tg.ToolCount);

            Assert.Equal(ConnectorStatus.Connected, list.Single(c => c.Id == "gmail").Status);
            Assert.Equal(ConnectorStatus.Disabled, list.Single(c => c.Id == "figma").Status);
            Assert.Equal(ConnectorStatus.Connected, list.Single(c => c.Id == "my-custom-mcp").Status);
            Assert.Equal(ConnectorStatus.Disabled, list.Single(c => c.Id == "disabled-mcp").Status);
            Assert.Equal(ConnectorStatus.Available, list.Single(c => c.Id == "github").Status);

            var summary = ConnectorCatalog.PromptSummary(list);
            Assert.NotNull(summary);
            Assert.Contains("telegram", summary);
            Assert.Contains("gmail", summary);
            Assert.DoesNotContain("figma", summary);

            var suggested = ConnectorCatalog.SuggestForRequest("check my github pull requests", list);
            Assert.NotNull(suggested);
            Assert.Equal("github", suggested!.Id);
        }
        finally
        {
            if (Directory.Exists(tempHome)) Directory.Delete(tempHome, true);
        }
    }

    [Fact]
    public void ConnectorWriteClassificationAndSafety()
    {
        Assert.False(ConnectorCatalog.IsWriteAction("list 5 unread emails"));
        Assert.False(ConnectorCatalog.IsWriteAction("search notion for roadmap"));
        Assert.True(ConnectorCatalog.IsWriteAction("send email to Alex"));
        Assert.True(ConnectorCatalog.IsWriteAction("delete message 42"));

        var readStep = Assert.IsType<Step.Mcp>(Step.Parse("mcp \"gmail\" \"list unread emails\""));
        Assert.IsType<Verdict.Allow>(Safety.Check(readStep, null, null, "chrome.exe"));

        var writeStep = Assert.IsType<Step.Mcp>(Step.Parse("mcp \"gmail\" \"send reply to Alex\""));
        Assert.IsType<Verdict.Confirm>(Safety.Check(writeStep, null, null, "chrome.exe"));
    }

    [Fact]
    public void NotificationParserParsesToastXmlAndClassifiesApps()
    {
        const string xml = """
        <toast>
          <visual>
            <binding template="ToastGeneric">
              <text>Alex</text>
              <text>Are we meeting at 6?</text>
            </binding>
          </visual>
        </toast>
        """;
        var (title, body) = NotificationParser.ParseToastXml(xml);
        Assert.Equal("Alex", title);
        Assert.Equal("Are we meeting at 6?", body);

        var tg = NotificationParser.FromRaw(100, "Telegram.TelegramDesktop", xml, DateTimeOffset.UtcNow.ToFileTime());
        Assert.NotNull(tg);
        Assert.Equal("Telegram", tg!.AppName);
        Assert.True(tg.IsMessagingApp);

        const string gmailPush = "<toast><visual><binding template=\"ToastGeneric\"><text>Gmail - Boss</text><text>Quarterly report</text></binding></visual></toast>";
        var gm = NotificationParser.FromRaw(101, "Chrome", gmailPush, DateTimeOffset.UtcNow.ToFileTime());
        Assert.NotNull(gm);
        Assert.Equal("Gmail", gm!.AppName);
        Assert.True(gm.IsMessagingApp);

        var agy = NotificationParser.FromRaw(102, "electron.app.Antigravity", "<toast><visual><binding><text>Agent finished</text></binding></visual></toast>", DateTimeOffset.UtcNow.ToFileTime());
        Assert.NotNull(agy);
        Assert.Equal("Antigravity", agy!.AppName);
        Assert.False(agy.IsMessagingApp);

        Assert.False(NotificationParser.ShouldAnnounce(tg, "off"));
        Assert.True(NotificationParser.ShouldAnnounce(tg, "messages"));
        Assert.False(NotificationParser.ShouldAnnounce(agy, "messages"));
        Assert.True(NotificationParser.ShouldAnnounce(agy, "all"));

        var malformed = NotificationParser.ParseToastXml("<toast><text>Fallback &amp; OK</text>");
        Assert.Equal("Fallback & OK", malformed.Title);
    }

    [Fact]
    public void WidgetStepsAndUtteranceCommands()
    {
        Assert.Equal(new Step.Widget("show", "", ""), Step.Parse("widget show"));
        Assert.Equal(new Step.Widget("hide", "", ""), Step.Parse("widget hide"));
        Assert.Equal(new Step.Widget("clear", "", ""), Step.Parse("widget clear"));
        Assert.Equal(new Step.Widget("pin", "BTC", "$98k"), Step.Parse("widget pin \"BTC\" \"$98k\""));
        Assert.Equal(new Step.Widget("unpin", "BTC", ""), Step.Parse("widget unpin \"BTC\""));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.Widget("show", "", ""), null, null, "chrome.exe"));

        Assert.Equal("widget show", Utterance.SystemCommand("show status widget"));
        Assert.Equal("widget show", Utterance.SystemCommand("покажи віджет"));
        Assert.Equal("widget hide", Utterance.SystemCommand("hide widget"));
        Assert.Equal("widget hide", Utterance.SystemCommand("сховай віджет"));
        Assert.Equal("live notifications", Utterance.SystemCommand("read my latest notifications"));
        Assert.Equal("live notifications", Utterance.SystemCommand("які нові сповіщення"));
    }
}
