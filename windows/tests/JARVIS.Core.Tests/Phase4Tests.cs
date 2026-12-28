using System.Text.Json.Nodes;
using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class Phase4Tests
{
    [Fact]
    public void CodexSessionCandidatesAndDrops()
    {
        var candidates = CodexSession.Candidates(
            @"C:\Users\demo",
            @"C:\Users\demo\AppData\Local",
            @"C:\Users\demo\AppData\Roaming",
            @"C:\Tools;""C:\Program Files\nodejs""");

        Assert.Contains(candidates, p => p.EndsWith(@"npm\codex.cmd", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(candidates, p => p.EndsWith(@"npm\codex.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(candidates, p => p.EndsWith(@"Programs\codex\codex.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(candidates, p => p.EndsWith(@".codex\bin\codex.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(candidates, p => p.Equals(@"C:\Program Files\nodejs\codex.exe", StringComparison.OrdinalIgnoreCase));

        Assert.Contains("OPENAI_API_KEY", CodexSession.Drops);
        Assert.Contains("OPENAI_BASE_URL", CodexSession.Drops);

        var located = CodexSession.Locate(
            @"C:\Users\demo",
            @"C:\Users\demo\AppData\Local",
            @"C:\Users\demo\AppData\Roaming",
            @"C:\Tools",
            p => p.EndsWith(@"npm\codex.cmd", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(located);
        Assert.EndsWith(@"npm\codex.cmd", located!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ModelChoiceBuildsAllFiveProviders()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jarvis-p4-models-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var apps = new[] { "Notepad" };

            var agy = new ModelChoice(ModelKind.Antigravity).Brains(folder, apps, null);
            Assert.IsType<AntigravitySession>(agy.Fast);
            Assert.IsType<AntigravitySession>(agy.Strong);

            var claude = new ModelChoice(ModelKind.Claude, "", "claude-sonnet-4-6", "claude-opus-4-6").Brains(folder, apps, null);
            Assert.IsType<ClaudeSession>(claude.Fast);
            Assert.IsType<ClaudeSession>(claude.Strong);

            var codex = new ModelChoice(ModelKind.ChatGpt, "", "gpt-5.4-mini", "gpt-5.4").Brains(folder, apps, null);
            Assert.IsType<CodexSession>(codex.Fast);
            Assert.IsType<CodexSession>(codex.Strong);
            Assert.Same(codex.Fast, codex.Spare);
            Assert.Equal("gpt-5.4-mini", ((CodexSession)codex.Fast).Model);
            Assert.Equal("gpt-5.4", ((CodexSession)codex.Strong).Model);

            var codexDefault = new ModelChoice(ModelKind.ChatGpt).Brains(folder, apps, null);
            Assert.Equal("auto", ((CodexSession)codexDefault.Fast).Model);
            Assert.Equal("auto", ((CodexSession)codexDefault.Strong).Model);

            var local = new ModelChoice(ModelKind.Local, "http://localhost:1234/v1", "qwen2.5-vl").Brains(folder, apps, null);
            Assert.IsType<ServerSession>(local.Fast);
            Assert.IsType<ServerSession>(local.Strong);

            var api = new ModelChoice(ModelKind.Api, "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash").Brains(folder, apps, "test-key");
            Assert.IsType<ServerSession>(api.Fast);
            Assert.IsType<ServerSession>(api.Strong);

            Assert.Equal("GPT Codex", ModelChoice.ProviderLabel(ModelKind.ChatGpt));
            Assert.Equal("Claude Code", ModelChoice.ProviderLabel(ModelKind.Claude));
            Assert.Equal("Antigravity (Gemini Cloud)", ModelChoice.ProviderLabel(ModelKind.Antigravity));
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch { }
        }
    }

    [Fact]
    public void LiveBudgetStoreTracksSpendEnforcesCapAndResetsMonthly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jarvis-p4-budget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "live-usage.json");
        try
        {
            Assert.Equal(0.038, LiveBudgetStore.EstimatedCostPerMinute(GeminiLiveClient.Live1Model, true), 4);
            Assert.Equal(0.023, LiveBudgetStore.EstimatedCostPerMinute(GeminiLiveClient.Live1Model, false), 4);
            Assert.Equal(0.105, LiveBudgetStore.EstimatedCostPerMinute(GeminiLiveClient.Duplex1Model, true), 4);
            Assert.Equal(0.090, LiveBudgetStore.EstimatedCostPerMinute(GeminiLiveClient.Duplex1Model, false), 4);

            var dec = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
            var store = LiveBudgetStore.Load(path, dec);
            Assert.True(store.CanStart(0.20, dec));

            // 60 seconds of Duplex AV = $0.105
            store.Record(GeminiLiveClient.Duplex1Model, 60, 60, dec);
            var reloaded = LiveBudgetStore.Load(path, dec);
            var snap = reloaded.Snapshot(dec);
            Assert.Equal("2026-12", snap.Month);
            Assert.Equal(0.105, snap.EstimatedUsd, 4);
            Assert.True(reloaded.CanStart(0.20, dec));

            // Add another 60 seconds -> $0.210 >= $0.20 cap
            reloaded.Record(GeminiLiveClient.Duplex1Model, 60, 60, dec);
            Assert.False(reloaded.CanStart(0.20, dec));
            Assert.Equal(0.0, reloaded.RemainingUsd(0.20, dec), 4);

            // Next calendar month auto-resets
            var jan = new DateTimeOffset(2027, 1, 1, 0, 5, 0, TimeSpan.Zero);
            var janSnap = reloaded.Snapshot(jan);
            Assert.Equal("2027-01", janSnap.Month);
            Assert.Equal(0.0, janSnap.EstimatedUsd, 4);
            Assert.True(reloaded.CanStart(0.20, jan));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void GeminiLiveBuildCreateInteractionJsonMatchesV1BetaSpec()
    {
        var live1Cfg = new LiveSessionConfig(
            GeminiLiveClient.Live1Model,
            "Fola",
            "uk-UA",
            true,
            "You are JARVIS.",
            "LOW");
        var live1Obj = JsonNode.Parse(GeminiLiveClient.BuildCreateInteractionJson(live1Cfg))!.AsObject();
        Assert.Equal("gemini-live-1", (string?)live1Obj["model"]);
        Assert.False((bool?)live1Obj["store"]);
        Assert.Equal("low", (string?)live1Obj["generation_config"]?["thinking_level"]);

        var speechArr = live1Obj["generation_config"]?["speech_config"] as JsonArray;
        Assert.NotNull(speechArr);
        Assert.Single(speechArr!);
        Assert.Equal("Fola", (string?)speechArr![0]?["voice"]);
        Assert.Equal("uk-UA", (string?)speechArr[0]?["language"]);

        var tools = live1Obj["tools"]!.AsArray();
        Assert.Contains(tools, t => (string?)t?["type"] == "google_search");
        Assert.Contains(tools, t => (string?)t?["type"] == "function" && (string?)t?["name"] == GeminiLiveClient.ActionToolName);

        // Duplex 1 MUST coerce "minimal" -> "medium" (lowercase)
        var duplexCfg = new LiveSessionConfig(
            GeminiLiveClient.Duplex1Model,
            "Kore",
            "en-US",
            true,
            "Vision",
            "minimal");
        var duplexObj = JsonNode.Parse(GeminiLiveClient.BuildCreateInteractionJson(duplexCfg))!.AsObject();
        Assert.Equal("medium", (string?)duplexObj["generation_config"]?["thinking_level"]);
        Assert.Equal("audio/pcm;rate=16000", (string?)live1Obj["generation_config"]?["audio_config"]?["input_stream"]);
        Assert.Equal("auto", (string?)live1Obj["generation_config"]?["audio_config"]?["vad_mode"]);
        Assert.Equal("audio/pcm;rate=16000", (string?)duplexObj["generation_config"]?["audio_config"]?["input_stream"]);
        Assert.Null(duplexObj["generation_config"]?["audio_config"]?["vad_mode"]);

        // interaction.connect MUST send "id" (not "interaction_id")
        var connObj = JsonNode.Parse(GeminiLiveClient.BuildConnectEventJson("int-abc-123"))!.AsObject();
        Assert.Equal("interaction.connect", (string?)connObj["event_type"]);
        Assert.Equal("int-abc-123", (string?)connObj["id"]);
        Assert.Null(connObj["interaction_id"]);
    }

    [Fact]
    public void GeminiLiveParseServerEventHandlesAllWireEvents()
    {
        Assert.IsType<LiveServerEvent.Connected>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"interaction.connected"}"""));
        Assert.IsType<LiveServerEvent.RequiresReconnection>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"interaction.requires_reconnection"}"""));
        Assert.IsType<LiveServerEvent.Interrupted>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"output.interrupted"}"""));
        Assert.IsType<LiveServerEvent.Completed>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"interaction.completed"}"""));

        var audio = Assert.IsType<LiveServerEvent.AudioChunk>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"output.audio.append","data":"AQIDBA=="}"""));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, audio.Pcm24k);

        var trDelta = Assert.IsType<LiveServerEvent.Transcript>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"output.transcript.delta","transcript_id":"t1","source":"model","text":"Hello"}"""));
        Assert.Equal("t1", trDelta.TranscriptId);
        Assert.Equal("model", trDelta.Source);
        Assert.Equal("Hello", trDelta.Text);
        Assert.False(trDelta.IsFinal);

        var trStop = Assert.IsType<LiveServerEvent.Transcript>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"output.transcript.stop","transcript_id":"t1","source":"user","text":"Open Chrome"}"""));
        Assert.True(trStop.IsFinal);
        Assert.Equal("user", trStop.Source);

        var fc = Assert.IsType<LiveServerEvent.FunctionCall>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"function_call","call_id":"c-42","name":"run_jarvis_action","arguments":{"directive":"open paint"}}"""));
        Assert.Equal("c-42", fc.CallId);
        Assert.Equal("run_jarvis_action", fc.Name);
        Assert.Equal("open paint", fc.Directive);

        var err = Assert.IsType<LiveServerEvent.Error>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"error","error":{"code":"quota_exceeded","message":"Limit hit"}}"""));
        Assert.Equal("quota_exceeded", err.Code);
        Assert.Equal("Limit hit", err.Message);
    }

    [Fact]
    public void GeminiLiveParseServerEventsUnwrapsBatchedEnvelopeAndCanceled()
    {
        var batched = GeminiLiveClient.ParseServerEvents("""
        {
          "events": [
            { "event_type": "interaction.connected" },
            { "event_type": "interaction.status_update", "status": "in_progress" },
            { "event_type": "media.active" },
            { "event_type": "interaction.canceled" }
          ]
        }
        """);

        Assert.Equal(4, batched.Count);
        Assert.IsType<LiveServerEvent.Connected>(batched[0]);
        Assert.Equal("in_progress", Assert.IsType<LiveServerEvent.StatusUpdate>(batched[1]).Status);
        Assert.Equal("media.active", Assert.IsType<LiveServerEvent.StatusUpdate>(batched[2]).Status);
        Assert.IsType<LiveServerEvent.Completed>(batched[3]);
    }
}
