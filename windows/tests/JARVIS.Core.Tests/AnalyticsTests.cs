using System.Text.Json.Nodes;

namespace JARVIS.Core.Tests;

// The twin of Tests/DiveCoreTests/AnalyticsTests.swift.
public class AnalyticsTests
{
    private sealed class Sent
    {
        public readonly List<byte[]> Bodies = new();
        public int Count { get { lock (Bodies) return Bodies.Count; } }
    }

    private static (AnalyticsRecorder R, Sent S, string Folder) Recorder(bool optedIn = true, Dictionary<string, string?>? env = null, bool ok = true)
    {
        var folder = Path.Combine(Path.GetTempPath(), "jarvis-analytics-" + Guid.NewGuid());
        var sent = new Sent();
        var r = new AnalyticsRecorder(folder, "windows", "1.0.0", optedIn, "phc_test", env ?? new Dictionary<string, string?>(), (body, _) =>
        {
            lock (sent.Bodies) sent.Bodies.Add(body);
            return Task.FromResult(ok);
        });
        return (r, sent, folder);
    }

    [Fact]
    public void PayloadKeepsOnlyAllowlistedKeys()
    {
        var props = new Dictionary<string, object?>
        {
            ["outcome"] = "finished", ["steps"] = 3, ["total_ms"] = 1200, ["first_response_ms"] = 300, ["lane"] = "plan",
            // None of these may leave the PC.
            ["prompt"] = "open my bank and pay rent", ["transcript"] = "hello", ["app_name"] = "Outlook", ["window_title"] = "Inbox",
            ["path"] = @"C:\Users\someone\file.txt", ["error_kind"] = @"C:\Users\someone", ["$set"] = "x",
        };
        var p = Analytics.Payload("jarvis_task", props, "id-1", "windows", "1.0.0")!;
        var sent = p["properties"]!.AsObject();
        var keys = sent.Select(kv => kv.Key).ToHashSet();
        Assert.Subset(Analytics.AllKeys.ToHashSet(), keys);
        Assert.Subset(Analytics.Events["jarvis_task"].Concat(Analytics.Common).Concat(Analytics.Fixed).Append("distinct_id").ToHashSet(), keys);
        Assert.False(sent.ContainsKey("prompt") || sent.ContainsKey("path") || sent.ContainsKey("error_kind") || sent.ContainsKey("$set"));
        Assert.Equal("finished", (string?)sent["outcome"]);
        Assert.Equal(3, (int)sent["steps"]!);
        Assert.Equal("jarvis", (string?)sent["app"]);
        Assert.Equal("id-1", (string?)sent["distinct_id"]);
        Assert.True(sent.ContainsKey("$ip") && sent["$ip"] is null);
        Assert.True((bool)sent["$geoip_disable"]!);
        Assert.False((bool)sent["$process_person_profile"]!);
        Assert.Contains("\"$ip\":null", p.ToJsonString());
        Assert.Null(Analytics.Payload("jarvis_prompt", new Dictionary<string, object?> { ["text"] = "x" }, "i", "windows", "1"));
        foreach (var (name, k) in Analytics.Events)
        {
            Assert.StartsWith("jarvis_", name);
            Assert.Subset(Analytics.Rules.Keys.ToHashSet(), k.Concat(Analytics.Common).ToHashSet());
        }
        Assert.Null(Analytics.Clean("outcome", "deleted my files"));
        Assert.Null(Analytics.Clean("value", @"C:\Users\me"));
        Assert.Equal("signed_out", Analytics.Clean("error_kind", "signed_out"));
        Assert.Null(Analytics.Clean("steps", true));
    }

    [Fact]
    public void FramesHaveNoPaths()
    {
        var lines = new[]
        {
            "3   Dive   0x0000000100a2c3d4 $s4Dive6EngineC4workyyF + 52", "/Users/someone/dev/Dive.swift:12",
            @"   at JARVIS.App.Engine.Work(Job j) in C:\Users\someone\src\Engine.cs:line 120", "   at System.Threading.Tasks.Task.Run()",
        };
        var f = Analytics.Frames(lines);
        Assert.Equal("$s4Dive6EngineC4workyyF | JARVIS.App.Engine.Work | System.Threading.Tasks.Task.Run", f);
        Assert.DoesNotContain("someone", f);
        Assert.Equal(f, Analytics.Clean("frames", f));
    }

    [Fact]
    public async Task OffSwitchAndEnvironmentStopSending()
    {
        var none = new Dictionary<string, string?>();
        Assert.True(Analytics.Allowed(true, none));
        Assert.False(Analytics.Allowed(false, none));
        Assert.False(Analytics.Allowed(true, new Dictionary<string, string?> { ["JARVIS_NO_ANALYTICS"] = "1" }));
        Assert.False(Analytics.Allowed(true, new Dictionary<string, string?> { ["DO_NOT_TRACK"] = "1" }));
        Assert.False(Analytics.Allowed(true, new Dictionary<string, string?> { ["DO_NOT_TRACK"] = "true" }));
        Assert.True(Analytics.Allowed(true, new Dictionary<string, string?> { ["DO_NOT_TRACK"] = "0" }));

        foreach (var (optedIn, env) in new[]
        {
            (false, none), (true, new Dictionary<string, string?> { ["JARVIS_NO_ANALYTICS"] = "1" }), (true, new Dictionary<string, string?> { ["DO_NOT_TRACK"] = "1" }),
        })
        {
            var (r, sent, folder) = Recorder(optedIn, env);
            r.Track("jarvis_app_started", new Dictionary<string, object?> { ["os"] = "windows" });
            r.DailyActive();
            await r.FlushAsync();
            r.Finish(TimeSpan.FromSeconds(1));
            Assert.False(r.IsEnabled);
            Assert.Equal(0, r.Pending);
            Assert.Equal(0, sent.Count);
            Assert.False(Directory.Exists(folder), "nothing is written while off");
        }
    }

    [Fact]
    public async Task TurningOffDropsTheQueue()
    {
        var (r, sent, folder) = Recorder(ok: false);
        r.Track("jarvis_app_started", new Dictionary<string, object?> { ["os"] = "windows" });
        r.Track("jarvis_daily_active");
        Assert.Equal(2, r.Pending);
        r.SetOptedIn(false);
        Assert.Equal(0, r.Pending);
        r.Track("jarvis_task", new Dictionary<string, object?> { ["outcome"] = "finished" });
        await r.FlushAsync();
        r.Finish(TimeSpan.FromSeconds(1));
        Assert.Equal(0, r.Pending);
        Assert.Equal(0, sent.Count);
        Assert.False(File.Exists(Path.Combine(folder, "queue.jsonl")));
    }

    [Fact]
    public void SendsBatchesAndKeepsFailures()
    {
        var (r, sent, folder) = Recorder();
        for (int i = 0; i < 3; i++) r.Track("jarvis_task", new Dictionary<string, object?> { ["outcome"] = "finished", ["steps"] = 1 });
        r.Finish(TimeSpan.FromSeconds(2));
        Assert.Equal(1, sent.Count);
        Assert.Equal(0, r.Pending);
        var body = JsonNode.Parse(sent.Bodies[0])!.AsObject();
        Assert.Equal("phc_test", (string?)body["api_key"]);
        Assert.Equal(3, body["batch"]!.AsArray().Count);
        Assert.True(Guid.TryParse(File.ReadAllText(Path.Combine(folder, "install-id")), out _));

        var (r2, _, folder2) = Recorder(ok: false);
        r2.Track("jarvis_daily_active");
        r2.Finish(TimeSpan.FromSeconds(2));
        Assert.Equal(1, r2.Pending);
        var reopened = new AnalyticsRecorder(folder2, "windows", "1", true, "phc_test", new Dictionary<string, string?>(), (_, _) => Task.FromResult(false));
        Assert.Equal(1, reopened.Pending);
    }
}
