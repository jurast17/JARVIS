using System.IO.Compression;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class V21UpgradesTests
{
    [Fact]
    public void McpProtocolParsesConfigAndFraming()
    {
        const string json = """
        {
          "mcpServers": {
            "youtube": {
              "command": "npx.cmd",
              "args": ["-y", "zubeid-youtube-mcp-server"],
              "env": { "YOUTUBE_API_KEY": "abc" }
            },
            "remote": {
              "url": "https://example.com/mcp",
              "headers": { "Authorization": "Bearer tok" }
            },
            "off": {
              "command": "node",
              "disabled": true
            }
          }
        }
        """;
        var configs = McpProtocol.ParseConfigJson(json);
        Assert.Equal(3, configs.Count);

        var yt = configs.Single(c => c.Id == "youtube");
        Assert.Equal("stdio", yt.Transport);
        Assert.Equal("npx.cmd", yt.Command);
        Assert.Equal(2, yt.Args.Count);
        Assert.Equal("abc", yt.Env["YOUTUBE_API_KEY"]);
        Assert.False(yt.Disabled);

        var rem = configs.Single(c => c.Id == "remote");
        Assert.Equal("http", rem.Transport);
        Assert.Equal("https://example.com/mcp", rem.Url);
        Assert.Equal("Bearer tok", rem.Headers["Authorization"]);

        Assert.True(configs.Single(c => c.Id == "off").Disabled);

        var req = McpProtocol.BuildRequest(7, "tools/call", new { name = "search", arguments = new { q = "hi" } });
        using var reqDoc = JsonDocument.Parse(req);
        Assert.Equal("2.0", reqDoc.RootElement.GetProperty("jsonrpc").GetString());
        Assert.Equal(7, reqDoc.RootElement.GetProperty("id").GetInt32());
        Assert.Equal("tools/call", reqDoc.RootElement.GetProperty("method").GetString());

        var notif = McpProtocol.BuildNotification("notifications/initialized");
        Assert.Contains("\"method\":\"notifications/initialized\"", notif);
        Assert.DoesNotContain("\"id\":", notif);
    }

    [Fact]
    public void McpProtocolParsesDirectCallsToolsAndSse()
    {
        Assert.True(McpProtocol.TryParseDirectCall("tools", out var t1, out _));
        Assert.Equal("__list_tools__", t1);

        Assert.True(McpProtocol.TryParseDirectCall("tool=list_layers {\"doc\":\"a.psd\"}", out var t2, out var a2));
        Assert.Equal("list_layers", t2);
        Assert.Contains("\"doc\"", a2);

        Assert.True(McpProtocol.TryParseDirectCall("get_weather {\"city\":\"Kyiv\"}", out var t3, out var a3));
        Assert.Equal("get_weather", t3);
        Assert.Contains("Kyiv", a3);

        Assert.False(McpProtocol.TryParseDirectCall("check my unread emails from yesterday", out _, out _));

        using var toolsDoc = JsonDocument.Parse("""
        {"tools":[{"name":"search","description":"Search videos","inputSchema":{"properties":{"query":{},"limit":{}},"required":["query"]}}]}
        """);
        var tools = McpProtocol.ParseToolsList(toolsDoc.RootElement);
        Assert.Single(tools);
        Assert.Equal("search", tools[0].Name);
        Assert.Equal("query*, limit", tools[0].InputSchemaSummary);

        using var resDoc = JsonDocument.Parse("""{"content":[{"type":"text","text":"Hello MCP"}]}""");
        Assert.Equal("Hello MCP", McpProtocol.ExtractCallText(resDoc.RootElement));

        using var errDoc = JsonDocument.Parse("""{"isError":true,"content":[{"type":"text","text":"Boom"}]}""");
        Assert.StartsWith("MCP error:", McpProtocol.ExtractCallText(errDoc.RootElement));

        var sse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"ok\":true}}\n\n";
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"ok\":true}}", McpProtocol.ExtractSseOrJsonPayload(sse));
    }

    [Fact]
    public void KnowledgeIndexChunksSanitizesAndExtractsPdf()
    {
        Assert.True(KnowledgeIndex.IsIndexableFile(@"C:\docs\notes.md"));
        Assert.True(KnowledgeIndex.IsIndexableFile(@"C:\proj\board.kicad_sch"));
        Assert.False(KnowledgeIndex.IsIndexableFile(@"C:\bin\app.exe"));
        Assert.True(KnowledgeIndex.IsIgnoredDirectory("node_modules"));
        Assert.True(KnowledgeIndex.IsIgnoredDirectory("obj"));
        Assert.False(KnowledgeIndex.IsIgnoredDirectory("Documents"));

        var longText = string.Join(" ", Enumerable.Range(1, 220).Select(i => $"word{i}"));
        var chunks = KnowledgeIndex.ChunkText(longText, maxChars: 250, overlap: 40);
        Assert.True(chunks.Count >= 4);
        Assert.All(chunks, c => Assert.True(c.Length <= 260));

        var qEn = KnowledgeIndex.BuildFtsQuery("hello-world! \"test\"");
        Assert.Contains("\"hello\"*", qEn);
        Assert.Contains("\"world\"*", qEn);
        Assert.Contains("\"test\"*", qEn);

        var qUa = KnowledgeIndex.BuildFtsQuery("Привіт Джарвіс, пошукай звіт!");
        Assert.Contains("\"Привіт\"*", qUa);
        Assert.Contains("\"Джарвіс\"*", qUa);
        Assert.Contains("\"звіт\"*", qUa);

        var qAny = KnowledgeIndex.BuildFtsQuery("alpha beta", matchAny: true);
        Assert.Equal("\"alpha\"* OR \"beta\"*", qAny);

        // Minimal synthetic PDF with FlateDecode compressed text stream.
        var rawStream = Encoding.Latin1.GetBytes("BT /F1 12 Tf (Hello PDF World) Tj ET");
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(rawStream);
            compressed = ms.ToArray();
        }
        var header = Encoding.Latin1.GetBytes("%PDF-1.4\n1 0 obj << /Filter /FlateDecode >>\nstream\n");
        var footer = Encoding.Latin1.GetBytes("\nendstream\nendobj\n");
        var pdfBytes = header.Concat(compressed).Concat(footer).ToArray();
        var extracted = KnowledgeIndex.ExtractPdfTextLite(pdfBytes);
        Assert.Contains("Hello PDF World", extracted);
    }

    [Fact]
    public void WorkflowDistillerAndStorePersistSafely()
    {
        var raw = new List<WorkflowAction>
        {
            new("focus", "Notepad", "", "", "", "", 100),
            new("focus", "Notepad", "", "", "", "", 200),
            new("click", "Bitwarden", "button", "Unlock", "", "", 50),
            new("type", "Notepad", "password", "PIN", "", "1234", 50),
            new("type", "Notepad", "field", "Editor", "", "H", 20),
            new("type", "Notepad", "field", "Editor", "", "i", 20),
            new("key", "Notepad", "field", "Editor", "ctrl+s", "", 100),
        };
        var compressed = WorkflowDistiller.Compress(raw);
        Assert.Equal(3, compressed.Count);
        Assert.Equal("focus", compressed[0].Kind);
        Assert.Equal("type", compressed[1].Kind);
        Assert.Equal("Hi", compressed[1].Text);
        Assert.Equal("key", compressed[2].Kind);
        Assert.Equal("ctrl+s", compressed[2].Keys);

        var tmp = Path.Combine(Path.GetTempPath(), $"jarvis-wf-{Guid.NewGuid():N}.json");
        try
        {
            var store = WorkflowStore.Load(tmp);
            store.AddOrUpdate("Quick Note", "Opens and saves note", "Notepad", raw);
            var reloaded = WorkflowStore.Load(tmp);
            Assert.Equal(1, reloaded.Count);
            Assert.NotNull(reloaded.Find("quick note"));
            Assert.Contains("Quick Note", reloaded.PromptSummary()!);
            Assert.True(reloaded.Delete("Quick Note"));
            Assert.Equal(0, reloaded.Count);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void ClipboardRingDedupsEvictsAndSearches()
    {
        var ring = new ClipboardRing(capacity: 5);
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(ClipboardKind.Url, ClipboardRing.ClassifyText("https://github.com/jurast17/JARVIS"));
        Assert.Equal(ClipboardKind.Text, ClipboardRing.ClassifyText("plain text snippet"));

        var (e1, ev1) = ring.Add(ClipboardKind.Text, "first", null, "Chrome", now);
        Assert.Null(ev1);
        var (e1Dup, _) = ring.Add(ClipboardKind.Text, "first", null, "Chrome", now.AddSeconds(5));
        Assert.Equal(e1.Id, e1Dup.Id);
        Assert.Equal(1, ring.Count);

        ring.Add(ClipboardKind.Image, "c:\\img1.png", "c:\\img1.png", "Paint", now.AddSeconds(6));
        ring.Add(ClipboardKind.Text, "two", null, "Code", now.AddSeconds(7));
        ring.Add(ClipboardKind.Text, "three", null, "Code", now.AddSeconds(8));
        ring.Add(ClipboardKind.Text, "four", null, "Code", now.AddSeconds(9));
        var (_, evicted) = ring.Add(ClipboardKind.Text, "five", null, "Code", now.AddSeconds(10));
        Assert.Equal(5, ring.Count);
        Assert.Null(evicted);

        var (_, evictedImg) = ring.Add(ClipboardKind.Text, "six", null, "Code", now.AddSeconds(11));
        Assert.Equal("c:\\img1.png", evictedImg);

        var hits = ring.Search("four");
        Assert.Single(hits);
        Assert.Equal("four", hits[0].FullText);

        ring.Add(ClipboardKind.Image, "c:\\img2.png", "c:\\img2.png", "Paint", now.AddSeconds(12));
        var cleared = ring.Clear();
        Assert.Contains("c:\\img2.png", cleared);
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void MonitorLayoutAndFocusReturnWork()
    {
        var single = MonitorLayout.AssignPositions(new[]
        {
            new DisplayMonitor(1, true, new RectD(0, 0, 1920, 1080), new RectD(0, 0, 1920, 1040), ""),
        });
        Assert.Null(MonitorLayout.BuildSummary(single, Array.Empty<MonitorWindow>()));

        var dual = MonitorLayout.AssignPositions(new[]
        {
            new DisplayMonitor(1, false, new RectD(1920, 0, 2560, 1440), new RectD(1920, 0, 2560, 1400), ""),
            new DisplayMonitor(2, true, new RectD(0, 0, 1920, 1080), new RectD(0, 0, 1920, 1040), ""),
        });
        Assert.Equal("Primary", dual[0].Position);
        Assert.Equal("Right", dual[1].Position);
        var summary = MonitorLayout.BuildSummary(dual, new[]
        {
            new MonitorWindow(1, "Chrome", "Docs", true),
            new MonitorWindow(2, "OBS", "Scene", false),
        });
        Assert.NotNull(summary);
        Assert.Contains("M1 Primary (1920x1080) [Chrome*]", summary);
        Assert.Contains("M2 Right (2560x1440) [OBS]", summary);

        Assert.True(MonitorLayout.WantsFocusReturn("check obs and bring me right back"));
        Assert.True(MonitorLayout.WantsFocusReturn("перевір телеграм і поверни мене назад"));
        Assert.False(MonitorLayout.WantsFocusReturn("open notepad"));
    }

    [Fact]
    public void V21StepsAndSafetyRulesWork()
    {
        Assert.IsType<Step.ReturnFocus>(Step.Parse("return_focus"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.ReturnFocus(), null, null, "chrome.exe"));

        var kbSearch = Assert.IsType<Step.AppTool>(Step.Parse("apptool knowledge search \"query=budget\""));
        Assert.Equal("knowledge", kbSearch.Domain);
        Assert.IsType<Verdict.Allow>(Safety.Check(kbSearch, null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("knowledge", "clear", ""), null, null, "explorer.exe"));

        var wfRun = Assert.IsType<Step.AppTool>(Step.Parse("apptool workflow run \"name=Daily\""));
        Assert.IsType<Verdict.Allow>(Safety.Check(wfRun, null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("workflow", "delete", "name=Daily"), null, null, "explorer.exe"));

        var clipList = Assert.IsType<Step.AppTool>(Step.Parse("apptool clipboard list"));
        Assert.IsType<Verdict.Allow>(Safety.Check(clipList, null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("clipboard", "clear", ""), null, null, "explorer.exe"));

        var turn = Prompt.Turn(
            "Chrome",
            Array.Empty<Target>(),
            "test",
            Array.Empty<string>(),
            monitors: "Monitors: M1 Primary (1920x1080) [Chrome*]; M2 Right (2560x1440)",
            workflows: "Quick Note (Notepad, 3 steps)");
        Assert.Contains("M1 Primary (1920x1080)", turn);
        Assert.Contains("Quick Note (Notepad, 3 steps)", turn);
    }
}
