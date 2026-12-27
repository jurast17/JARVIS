using System.Text.Json;

namespace JARVIS.Core.Tests;

public class AntigravityTests
{
    private static readonly string Home = Path.Combine("C", "Users", "ann");
    private static readonly string Local = Path.Combine("C", "Users", "ann", "AppData", "Local");

    [Fact]
    public void AgyIsFoundInStandardLocationsAndPath()
    {
        var list = AntigravitySession.Candidates(Home, "C:\\Tools;\"C:\\Bin\"", ';', Local);
        Assert.Equal(Path.Combine(Local, "agy", "bin", "agy.exe"), list[0]);
        Assert.Equal(Path.Combine(Home, ".local", "bin", "agy.exe"), list[1]);
        Assert.Equal(Path.Combine(Local, "Microsoft", "WinGet", "Links", "agy.exe"), list[2]);
        Assert.Equal(Path.Combine("C:\\Tools", "agy.exe"), list[3]);
        Assert.Equal(Path.Combine("C:\\Bin", "agy.exe"), list[4]);

        Assert.Equal(list[0], AntigravitySession.Locate(Home, "C:\\Tools", _ => true, ';', Local));
        Assert.Equal(list[3], AntigravitySession.Locate(Home, "C:\\Tools", p => p == list[3], ';', Local));
        Assert.Null(AntigravitySession.Locate(Home, "C:\\Tools", _ => false, ';', Local));
    }

    [Fact]
    public void EnvironmentStripsAmbientApiKeysAndOverrides()
    {
        Assert.True(AntigravitySession.Drops("GEMINI_API_KEY"));
        Assert.True(AntigravitySession.Drops("gemini_api_key"));
        Assert.True(AntigravitySession.Drops("GOOGLE_API_KEY"));
        Assert.True(AntigravitySession.Drops("GOOGLE_GENAI_USE_VERTEXAI"));
        Assert.True(AntigravitySession.Drops("GOOGLE_APPLICATION_CREDENTIALS"));
        Assert.True(AntigravitySession.Drops("VERTEX_PROJECT"));
        Assert.True(AntigravitySession.Drops("OPENAI_API_KEY"));
        Assert.True(AntigravitySession.Drops("ANTHROPIC_API_KEY"));
        Assert.False(AntigravitySession.Drops("PATH"));
        Assert.False(AntigravitySession.Drops("LOCALAPPDATA"));
    }

    [Fact]
    public void ErrorClassificationHandlesQuotaAuthAndModelErrors()
    {
        Assert.Contains("quota", AntigravitySession.ClassifyError("RESOURCE_EXHAUSTED: 429 quota exceeded"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("quota", AntigravitySession.ClassifyError("rate limit reached"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("agy login", AntigravitySession.ClassifyError("authentication required, please sign in", 1));
        Assert.Contains("agy login", AntigravitySession.ClassifyError("", 2));
        Assert.Contains("not available", AntigravitySession.ClassifyError("invalid model selection: unknown model"));
        Assert.Equal("Antigravity stopped (exit code 7): something odd", AntigravitySession.ClassifyError("something odd", 7));
    }

    [Fact]
    public void RuntimeFilesCreateNoToolsAgentAndStrictSettings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jarvis-agy-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (agentPath, settingsPath) = AntigravitySession.WriteRuntimeFiles(dir, "You control a Windows PC.");
            Assert.True(Directory.Exists(Path.Combine(dir, ".git")));
            Assert.True(File.Exists(agentPath));
            Assert.True(File.Exists(settingsPath));

            var agentBytes = File.ReadAllBytes(agentPath);
            Assert.False(agentBytes.Length >= 3 && agentBytes[0] == 0xEF && agentBytes[1] == 0xBB && agentBytes[2] == 0xBF);
            var agent = File.ReadAllText(agentPath);
            Assert.Contains("name: jarvis-brain", agent);
            Assert.Contains("tools: []", agent);
            Assert.Contains("excludeDefaultComponents: true", agent);
            Assert.Contains("Never call any tools", agent);
            Assert.Contains("You control a Windows PC.", agent);

            var settings = JsonDocument.Parse(File.ReadAllText(settingsPath)).RootElement;
            Assert.Equal("strict", settings.GetProperty("toolPermission").GetString());
            Assert.Equal("*", settings.GetProperty("permissions").GetProperty("deny")[0].GetString());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void BuildPromptBlocksIncludesJpegImageOnlyWhenProvided()
    {
        var textOnly = AntigravitySession.BuildPromptBlocks("App: Notepad", null);
        Assert.Single(textOnly);
        Assert.Equal("text", (string?)textOnly[0]!["type"]);

        var pic = new Glimpse(new byte[] { 1, 2, 3 }, 10, 10, RectD.Zero, false);
        var withPic = AntigravitySession.BuildPromptBlocks("App: Notepad", pic);
        Assert.Equal(2, withPic.Count);
        Assert.Equal("image", (string?)withPic[0]!["type"]);
        Assert.Equal("image/jpeg", (string?)withPic[0]!["mimeType"]);
        Assert.Equal("AQID", (string?)withPic[0]!["data"]);
        Assert.Equal("text", (string?)withPic[1]!["type"]);
    }

    [Fact]
    public void ParseAcpMessageStreamsTextAndBlocksTools()
    {
        var chunk = AntigravitySession.ParseAcpMessage(
            """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"click 3\n"}}}}""",
            activePromptId: 5);
        Assert.False(chunk.Fatal);
        Assert.True(chunk.Heartbeat);
        Assert.Equal("click 3\n", chunk.Delta);

        var toolCall = AntigravitySession.ParseAcpMessage(
            """{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","update":{"sessionUpdate":"tool_call","title":"run_command"}}}""",
            activePromptId: 5);
        Assert.True(toolCall.Fatal);
        Assert.NotNull(toolCall.Error);
        Assert.Contains("tool", toolCall.Error!.Message, StringComparison.OrdinalIgnoreCase);

        var permReq = AntigravitySession.ParseAcpMessage(
            """{"jsonrpc":"2.0","id":99,"method":"session/request_permission","params":{}}""",
            activePromptId: 5);
        Assert.True(permReq.Fatal);
        Assert.Equal(99L, permReq.RejectRequestId);

        var ok = AntigravitySession.ParseAcpMessage(
            """{"jsonrpc":"2.0","id":5,"result":{"stopReason":"end_turn"}}""",
            activePromptId: 5);
        Assert.True(ok.Complete);
        Assert.Null(ok.Error);

        var quota = AntigravitySession.ParseAcpMessage(
            """{"jsonrpc":"2.0","id":5,"error":{"code":-32000,"message":"RESOURCE_EXHAUSTED 429 quota exceeded"}}""",
            activePromptId: 5);
        Assert.True(quota.Complete);
        Assert.NotNull(quota.Error);
        Assert.Contains("quota", quota.Error!.Message, StringComparison.OrdinalIgnoreCase);

        var otherRpc = AntigravitySession.ParseAcpMessage(
            """{"jsonrpc":"2.0","id":2,"result":{"sessionId":"abc"}}""",
            activePromptId: 5);
        Assert.False(otherRpc.Complete);
        Assert.Equal(2L, otherRpc.ResponseId);
        Assert.Equal("abc", (string?)otherRpc.Result!["sessionId"]);
    }

    [Fact]
    public void ReplyStripsThinkingInsideStreamedDeltas()
    {
        var parser = new Reply();
        Assert.Equal(new[] { "click 2" }, parser.Add("<think>internal plan\nclick 9\n</think>\nclick 2\n"));
        Assert.Empty(parser.Add("done"));
        Assert.Equal(new[] { "done" }, parser.End());
    }

    [Fact]
    public void ModelChoiceAntigravityRoundTripsAndSharesFastSession()
    {
        var choice = new ModelChoice(ModelKind.Antigravity, "", "gemini-4-hydrogen-low", "gemini-4-neon-medium");
        var json = JsonSerializer.Serialize(choice);
        Assert.Contains("\"kind\":\"antigravity\"", json);
        var back = JsonSerializer.Deserialize<ModelChoice>(json)!;
        Assert.Equal(choice, back);
        Assert.Equal(3, choice.EarlyPlans);

        var (fast, spare, strong) = choice.Brains(Path.GetTempPath(), new[] { "Notepad" }, null);
        try
        {
            Assert.Same(fast, spare);
            Assert.NotSame(fast, strong);
            Assert.Equal("gemini-4-hydrogen-low", Assert.IsType<AntigravitySession>(fast).Model);
            Assert.Equal("gemini-4-neon-medium", Assert.IsType<AntigravitySession>(strong).Model);
        }
        finally
        {
            fast.Stop();
            strong.Stop();
        }
    }

    [Fact]
    public void AnalyticsAllowlistIncludesAntigravity()
    {
        Assert.Equal("antigravity", Analytics.Clean("ai_provider", "antigravity"));
        Assert.Equal("antigravity_cli", Analytics.Clean("step", "antigravity_cli"));
        Assert.Equal("plan", Analytics.Lane("antigravity"));
        Assert.Equal("strong", Analytics.Lane("antigravity-strong"));
    }

    [Fact]
    public void CapabilitiesDescribeCloudNoApiKeyProviderWithVision()
    {
        var caps = AntigravitySession.Capabilities;
        Assert.False(caps.UsesApiKey);
        Assert.True(caps.SupportsPictures);
        Assert.NotEmpty(caps.FastModels);
        Assert.NotEmpty(caps.StrongModels);
        Assert.Equal(AntigravitySession.DefaultFastModel, caps.FastModels[0].Id);
        Assert.Equal(AntigravitySession.DefaultStrongModel, caps.StrongModels[0].Id);
    }

    [Fact]
    public void WatchdogLimitsIncludePictureHeadroom()
    {
        Assert.Equal(50_000, AntigravitySession.Limit(true, 1, false));
        Assert.Equal(35_000, AntigravitySession.Limit(true, 2, false));
        Assert.Equal(55_000, AntigravitySession.Limit(true, 2, true));
        Assert.Equal(70_000, AntigravitySession.Limit(false, 1, false));
        Assert.Equal(90_000, AntigravitySession.Limit(false, 1, true));
    }

    [Fact]
    public void ContinuousVoiceCommandsClassifyCorrectly()
    {
        Assert.Equal(OpenTalkKind.Off, OpenTalk.Kind("stop listening"));
        Assert.Equal(OpenTalkKind.Off, OpenTalk.Kind("jarvis stop listening"));
        Assert.Equal(OpenTalkKind.Off, OpenTalk.Kind("go to sleep"));
        Assert.Equal(OpenTalkKind.Stop, OpenTalk.Kind("stop"));
        Assert.Equal(OpenTalkKind.Ignore, OpenTalk.Kind("uh"));
        Assert.Equal(OpenTalkKind.Request, OpenTalk.Kind("open notepad and write hi"));
        Assert.Equal("open Paint", OpenTalk.Direct("Hey Jarvis, open Paint"));
        Assert.True(OpenTalk.Calls("Jarvis"));
        Assert.True(OpenTalk.Calls("Hey, Jarvis!"));
    }

    [Fact]
    public void UtteranceUnwrappingAndInstantSystemControlsWork()
    {
        Assert.Equal("open Paint", Utterance.Core("Okay, um, could you open Paint please?"));
        Assert.Equal("close all tabs", Utterance.Core("Hey Jarvis, go ahead and close all tabs for me."));
        Assert.Equal("thanks", Utterance.Core("thanks"));

        Assert.Equal("mute", Utterance.SystemCommand("mute the speakers"));
        Assert.Equal("unmute", Utterance.SystemCommand("unmute please"));
        Assert.Equal("volume up", Utterance.SystemCommand("turn the volume up a bit"));
        Assert.Equal("volume down", Utterance.SystemCommand("lower the sound"));
        Assert.Equal("volume 40", Utterance.SystemCommand("set volume to 40 percent"));
        Assert.Equal("dark mode on", Utterance.SystemCommand("switch to dark mode"));
        Assert.Equal("dark mode off", Utterance.SystemCommand("turn on light mode"));
        Assert.Equal("toggle dark mode", Utterance.SystemCommand("toggle theme"));
        Assert.Equal("media play", Utterance.SystemCommand("pause the music"));
        Assert.Equal("media next", Utterance.SystemCommand("next track"));
        Assert.Null(Utterance.SystemCommand("open Paint"));

        var router = new Router();
        Assert.Equal(JARVIS.Core.Local.One(new Step.Open("Notepad")), router.Match("Okay, um, could you open Notepad please?", 0));
        Assert.Equal(JARVIS.Core.Local.One(new Step.SystemControl("volume 35")), router.Match("Hey Jarvis, set volume to 35% please", 0));
    }

    [Fact]
    public void DragStepParsesAndRespectsSafety()
    {
        var parsed = Step.Parse("drag 100 200 350 200 \"draw roof\"");
        Assert.Equal(new Step.Drag(100, 200, 350, 200, "draw roof"), parsed);
        Assert.Null(Step.Parse("drag 100 200 350"));
        Assert.Null(Step.Parse("drag 100 200 350 200 \"\""));
        Assert.Null(Step.Parse("drag a b c d \"line\""));
        Assert.Contains("drag", Prompt.System());

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.Drag(10, 10, 50, 50, "draw line"), null, null, "mspaint.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.Drag(10, 10, 50, 50, "delete file"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.Drag(10, 10, 50, 50, "drag tab"), null, null, "WindowsTerminal.exe"));
    }

    [Fact]
    public void MemoryStorePersistsFactsDeduplicatesForgetsAndRecordsTurns()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jarvis-mem-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "memory.json");
        try
        {
            var store = MemoryStore.Load(path);
            Assert.Equal(0, store.FactCount);
            Assert.Equal(0, store.RecentCount);
            Assert.False(store.Remember("   \n\t  "));

            Assert.True(store.Remember("Owner name\nis Yura"));
            Assert.True(store.Remember("owner name is yura")); // case-insensitive dedup
            Assert.Equal(1, store.FactCount);
            Assert.Equal("Owner name is Yura", store.FactsForPrompt()[0]);

            for (int i = 0; i < MemoryStore.MaxFacts + 5; i++)
                Assert.True(store.Remember($"Pref #{i}"));
            Assert.Equal(MemoryStore.MaxFacts, store.FactCount);
            Assert.DoesNotContain(store.FactsForPrompt(), f => f == "Owner name is Yura");

            Assert.True(store.Remember("Prefers dark mode everywhere"));
            Assert.Equal(1, store.ForgetFact("dark mode"));
            Assert.Equal(0, store.ForgetFact("nonexistent keyword"));

            var baseTime = DateTimeOffset.UtcNow.AddMinutes(-10);
            for (int i = 1; i <= MemoryStore.MaxRecent + 3; i++)
            {
                var d = new Done(i, $"request {i}", "Paint", new[] { $"step {i}" }, $"answer {i}", "done") { Title = "Untitled - Paint" };
                store.RecordTurn(d, baseTime.AddSeconds(i * 10));
            }
            Assert.Equal(MemoryStore.MaxRecent, store.RecentCount);
            Assert.Equal(MemoryStore.MaxRecent + 3, store.LastId);

            // Round-trip reload from disk
            var reloaded = MemoryStore.Load(path);
            Assert.Equal(store.FactCount, reloaded.FactCount);
            Assert.Equal(MemoryStore.MaxRecent, reloaded.RecentCount);
            Assert.Equal(MemoryStore.MaxRecent + 3, reloaded.LastId);
            var lines = Done.Lines(reloaded.RecentForPrompt(DateTimeOffset.UtcNow));
            Assert.Equal(MemoryStore.MaxRecent, lines.Count);
            Assert.Contains("You: step", lines[^5]); // 5 newest turns retain step details

            reloaded.ClearAll();
            Assert.Equal(0, reloaded.FactCount);
            Assert.Equal(0, reloaded.RecentCount);
            Assert.Equal(0, MemoryStore.Load(path).FactCount);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RememberAndForgetStepsParseAndInjectIntoPrompt()
    {
        Assert.Equal(new Step.Remember("owner prefers dark mode"), Step.Parse("remember \"owner prefers dark mode\""));
        Assert.Equal(new Step.ForgetMemory("dark mode"), Step.Parse("forget \"dark mode\""));
        Assert.Null(Step.Parse("remember"));
        Assert.Null(Step.Parse("forget"));

        var sys = Prompt.System();
        Assert.Contains("remember", sys);
        Assert.Contains("forget", sys);
        Assert.Contains("JARVIS", sys);

        var turn = Prompt.Turn(
            "Paint",
            Array.Empty<Target>(),
            "make it bigger",
            Array.Empty<string>(),
            memory: new[] { "owner is Yura" });
        Assert.Contains("Saved memory about the owner", turn);
        Assert.Contains("- owner is Yura", turn);
    }

    [Fact]
    public void SelfEchoRejectsOwnVoiceButAllowsInterruptsAndNewSpeech()
    {
        var echo = new SelfEcho();
        var now = DateTimeOffset.UtcNow;
        echo.Record("All systems online. Jarvis ready at your service.", now);
        echo.Record("Усі системи в нормі. Джарвіс готовий до роботи.", now);

        Assert.True(echo.IsEcho("Jarvis ready at your service", now.AddSeconds(1)));
        Assert.True(echo.IsEcho("all systems online", now.AddSeconds(2)));
        Assert.True(echo.IsEcho("системи в нормі готовий", now.AddSeconds(2)));

        // Explicit interrupts and wake-word calls always break through
        Assert.False(echo.IsEcho("stop", now.AddSeconds(1)));
        Assert.False(echo.IsEcho("стоп", now.AddSeconds(1)));
        Assert.False(echo.IsEcho("Jarvis mute the sound", now.AddSeconds(1)));
        Assert.False(echo.IsEcho("Джарвіс відкрий Paint", now.AddSeconds(1)));

        // Unrelated new speech passes through
        Assert.False(echo.IsEcho("open CapCut and create a project", now.AddSeconds(1)));

        // Expired echoes are ignored
        Assert.False(echo.IsEcho("all systems online", now.AddSeconds(SelfEcho.WindowSeconds + 2)));
    }

    [Fact]
    public void UkrainianAndTimeUtterancesAndOpenTalkWork()
    {
        Assert.Equal("time", Utterance.SystemCommand("what time is it"));
        Assert.Equal("time", Utterance.SystemCommand("котра година"));
        Assert.Equal("date", Utterance.SystemCommand("яке сьогодні число"));
        Assert.Equal("date", Utterance.SystemCommand("what date is it"));
        Assert.Equal("clear annotations", Utterance.SystemCommand("прибери підсвітку"));
        Assert.Equal("clear annotations", Utterance.SystemCommand("clear highlights"));
        Assert.Equal("lang uk", Utterance.SystemCommand("перейди на українську"));
        Assert.Equal("lang en", Utterance.SystemCommand("switch to english"));
        Assert.Equal("mute", Utterance.SystemCommand("вимкни звук"));
        Assert.Equal("volume 45", Utterance.SystemCommand("постав гучність на 45%"));
        Assert.Equal("dark mode on", Utterance.SystemCommand("увімкни темну тему"));
        Assert.Equal("media next", Utterance.SystemCommand("наступний трек"));

        Assert.Equal(OpenTalkKind.Stop, OpenTalk.Kind("стоп"));
        Assert.Equal(OpenTalkKind.Off, OpenTalk.Kind("вимкни прослуховування"));
        Assert.Equal("відкрий CapCut", OpenTalk.Direct("Привіт, Джарвіс, відкрий CapCut"));
        Assert.True(OpenTalk.Calls("Джарвіс"));

        var router = new Router();
        Assert.Equal(JARVIS.Core.Local.One(new Step.Open("CapCut")), router.Match("Джарвіс, відкрий CapCut будь ласка", 0));
        Assert.Equal(JARVIS.Core.Local.One(new Step.SystemControl("time")), router.Match("Окей, котра година?", 0));
    }

    [Fact]
    public void HighlightAndAnnotateStepsParseAndPromptHasTimeAndLanguage()
    {
        Assert.Equal(new Step.HighlightTarget(5, "Save button"), Step.Parse("highlight 5 \"Save button\""));
        Assert.Equal(new Step.HighlightBox(10, 20, 300, 80, "Canvas"), Step.Parse("highlight 10 20 300 80 \"Canvas\""));
        Assert.Equal(new Step.Annotate("arrow", 10, 20, 100, 200, "Click"), Step.Parse("annotate arrow 10 20 100 200 \"Click\""));
        Assert.Equal(new Step.Annotate("line", 0, 0, 50, 50, "Edge"), Step.Parse("annotate line 0 0 50 50 \"Edge\""));
        Assert.Equal(new Step.Annotate("circle", 400, 300, 60, 0, "Focus"), Step.Parse("annotate circle 400 300 60 \"Focus\""));
        Assert.Equal(new Step.ClearAnnotations(), Step.Parse("clear highlights"));
        Assert.Null(Step.Parse("highlight 10 20 0 80 \"Bad\""));
        Assert.Null(Step.Parse("annotate circle 10 20 -5 \"Bad\""));

        var now = new DateTimeOffset(2026, 12, 21, 17, 15, 0, TimeSpan.FromHours(2));
        var turn = Prompt.Turn("Paint", Array.Empty<Target>(), "котра година", Array.Empty<string>(), now: now, language: "Ukrainian (reply in Ukrainian)");
        Assert.Contains("Time: 2026-12-21 17:15", turn);
        Assert.Contains("Language: Ukrainian", turn);
        Assert.Contains("highlight", Prompt.System());
        Assert.Contains("annotate arrow", Prompt.System());
    }

    [Fact]
    public void MultilingualSpeechModelsPreserveCompatibility()
    {
        Assert.Same(SpeechModels.ParakeetV3, SpeechModels.For(SpeechEngine.ParakeetMulti));
        Assert.Same(SpeechModels.Parakeet, SpeechModels.For(SpeechEngine.Parakeet, "small.en"));
        Assert.Same(SpeechModels.WhisperSmall, SpeechModels.For(SpeechEngine.Whisper, "small.en"));
        Assert.Same(SpeechModels.WhisperSmallMulti, SpeechModels.For(SpeechEngine.Whisper, "small"));
        Assert.Same(SpeechModels.WhisperBaseMulti, SpeechModels.For(SpeechEngine.Whisper, "base"));
        Assert.Same(SpeechModels.WhisperBase, SpeechModels.For(SpeechEngine.Whisper, "unknown"));
        Assert.Equal(64, SpeechModels.ParakeetV3.Sha256.Length);
        Assert.Equal(64, SpeechModels.WhisperBaseMulti.Sha256.Length);
        Assert.Equal(64, SpeechModels.WhisperSmallMulti.Sha256.Length);
    }

    [Fact]
    public void WakeWordMatchesEnglishAndUkrainianVariants()
    {
        Assert.True(OpenTalk.Calls("Hey Jarvis"));
        Assert.True(OpenTalk.Calls("Hey, Jarvis!"));
        Assert.True(OpenTalk.Calls("Привіт, Джарвіс"));
        Assert.True(OpenTalk.Calls("Окей Джарвіс"));
        Assert.True(OpenTalk.Calls("Yo Jarvas"));
        Assert.Equal("open Paint", OpenTalk.Direct("Hey Jarvis, open Paint"));
        Assert.Equal("котра година?", OpenTalk.Direct("Ей, Джарвіс, котра година?"));
        Assert.False(OpenTalk.Calls("hello world"));
        Assert.Null(OpenTalk.Direct("hello world"));
    }

    [Theory]
    [InlineData("ShellDock")]
    [InlineData("ShellBarraDeMenus")]
    [InlineData("ShellIlha")]
    [InlineData("ShellWidget")]
    [InlineData("ShellWidgetFundo")]
    [InlineData("SequoiaMesa")]
    public void WacOsShellSurfacesAreTreatedAsShell(string className)
    {
        Assert.True(Desktop.IsShell(className, "WacOSShell.exe"));
        Assert.False(Desktop.IsShell("WacOSFinderWindow", "WacOSFinder.exe"));
    }

    [Fact]
    public void WatchMathDetectsVisualChangeAndIgnoresStaticFrames()
    {
        var size = WatchMath.ThumbWidth * WatchMath.ThumbHeight;
        var a = new byte[size];
        var b = new byte[size];
        Array.Fill(a, (byte)100);
        Array.Fill(b, (byte)102); // minor compression noise

        var staticDiff = WatchMath.Compare(a, b);
        Assert.False(WatchMath.Significant(staticDiff));

        // Change ~15% of pixels substantially (like a hand/finger moving or progress bar advancing)
        for (int i = 0; i < size / 6; i++) b[i] = 220;
        var changedDiff = WatchMath.Compare(a, b);
        Assert.True(WatchMath.Significant(changedDiff));
    }

    [Fact]
    public void WatchAndUnwatchStepsAndStopCommandParseCorrectly()
    {
        Assert.Equal(new Step.Watch("fingers change"), Step.Parse("watch \"fingers change\""));
        Assert.Equal(new Step.Unwatch(), Step.Parse("unwatch"));
        Assert.Null(Step.Parse("watch"));
        Assert.Equal("watch stop", Utterance.SystemCommand("stop watching"));
        Assert.Equal("watch stop", Utterance.SystemCommand("зупини спостереження"));
        Assert.Contains("watch", Prompt.System());
        Assert.Contains("unwatch", Prompt.System());
    }

    [Fact]
    public void QuotaErrorClassificationAndCrossPoolFailoverChain()
    {
        Assert.True(AntigravitySession.IsQuotaError("RESOURCE_EXHAUSTED: 429 quota exceeded"));
        Assert.True(AntigravitySession.IsQuotaError("Rate limit reached"));
        Assert.False(AntigravitySession.IsQuotaError("network socket closed"));

        var strongChain = AntigravitySession.FailoverChain("gemini-4-neon-xhigh", strong: true);
        Assert.DoesNotContain("gemini-4-neon-xhigh", strongChain);
        Assert.Contains("claude-opus-5-5-high", strongChain);

        var fastChain = AntigravitySession.FailoverChain("gemini-4-hydrogen-low", strong: false);
        Assert.DoesNotContain("gemini-4-hydrogen-low", fastChain);
        Assert.Contains("gemini-helium-low", fastChain);
    }

    [Fact]
    public void RotateIfHeavyNeverThrashesZeroPictureTextSessionsAndHeadlessLiteUsesSeparateAgentFile()
    {
        // P0 #9: maxPictures <= 0 must NEVER force-rotate a 0-picture text session.
        Assert.False(AntigravitySession.ShouldRotate(stale: false, pictureCount: 0, maxPictures: 0, turns: 5));
        Assert.False(AntigravitySession.ShouldRotate(stale: false, pictureCount: 0, maxPictures: -1, turns: 5));
        Assert.False(AntigravitySession.ShouldRotate(stale: false, pictureCount: 0, maxPictures: 4, turns: 5));
        Assert.False(AntigravitySession.ShouldRotate(stale: false, pictureCount: 3, maxPictures: 4, turns: 5));
        // Rotates when pictures exist and exceed cap (or maxPictures <= 0 with pictureCount > 0), or stale, or turns >= MaxTurns.
        Assert.True(AntigravitySession.ShouldRotate(stale: false, pictureCount: 1, maxPictures: 0, turns: 5));
        Assert.True(AntigravitySession.ShouldRotate(stale: false, pictureCount: 4, maxPictures: 4, turns: 5));
        Assert.True(AntigravitySession.ShouldRotate(stale: true, pictureCount: 0, maxPictures: 4, turns: 1));
        Assert.True(AntigravitySession.ShouldRotate(stale: false, pictureCount: 0, maxPictures: 4, turns: AntigravitySession.MaxTurns));

        // HeadlessLite writes jarvis-lite.md without overwriting jarvis-brain.md.
        var dir = Path.Combine(Path.GetTempPath(), "jarvis-lite-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (mainAgent, _) = AntigravitySession.WriteRuntimeFiles(dir, "Main desktop agent");
            var (liteAgent, _) = AntigravitySession.WriteRuntimeFiles(dir, Prompt.HeadlessLiteSystem, AntigravitySession.HeadlessAgentName);
            Assert.NotEqual(mainAgent, liteAgent);
            Assert.Contains("name: jarvis-brain", File.ReadAllText(mainAgent));
            Assert.Contains("Main desktop agent", File.ReadAllText(mainAgent));
            Assert.Contains("name: jarvis-lite", File.ReadAllText(liteAgent));
            Assert.Contains("Headless Text Engine", File.ReadAllText(liteAgent));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
