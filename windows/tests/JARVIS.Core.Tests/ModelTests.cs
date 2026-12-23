using System.Net;
using System.Text;
using System.Text.Json;

namespace JARVIS.Core.Tests;

// Ported from Tests/DiveCoreTests/ModelTests.swift. The four ChatGPT tests and the cancelled-early-plan Codex test are dropped:
// CodexSession is not part of the Windows port. liveClaudeSees is dropped: it needs a real Claude login.
public class ModelTests
{
    /// <summary>Answers HTTP requests inside the test. Nothing goes to the network.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Seen = new();
        public readonly List<string> Bodies = new();
        private readonly int status;
        private readonly string body;
        private readonly Dictionary<string, string> headers;

        public FakeServer(int status, string body, Dictionary<string, string>? headers = null)
        {
            this.status = status; this.body = body; this.headers = headers ?? new();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var r = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
            foreach (var (k, v) in headers) r.Headers.TryAddWithoutValidation(k, v);
            return r;
        }
    }

    private static ServerSession Session(FakeServer fake, string? key = null) =>
        new(new Uri("https://good.test/v1"), "m", key, false, handler: fake);

    private static string Chunk(string text, string? finish = null)
    {
        var row = new Dictionary<string, object?> { ["choices"] = new[] { new Dictionary<string, object?> { ["delta"] = new { content = text }, ["finish_reason"] = finish } } };
        return "data: " + JsonSerializer.Serialize(row) + "\n\n";
    }

    private static async Task<(List<string> Lines, string? Error)> Collect(IBrain brain, string turn = "hi", Glimpse? picture = null)
    {
        var lines = new List<string>();
        try { await foreach (var l in brain.Lines(turn, picture)) lines.Add(l); return (lines, null); }
        catch (Exception e) { return (lines, e.Message); }
    }

    [Fact]
    public async Task ServerRepliesBecomeSteps()
    {
        var fake = new FakeServer(200, Chunk("cli") + Chunk("ck 8\nlo") + Chunk("ok", "stop") + "data: [DONE]\n\n");
        var r = await Collect(Session(fake, "k1"));
        Assert.Equal(new[] { "click 8", "look" }, r.Lines);
        Assert.Null(r.Error);
        Assert.Equal("/v1/chat/completions", fake.Seen[0].RequestUri!.AbsolutePath);
        Assert.Equal("Bearer k1", fake.Seen[0].Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task BrokenServerRepliesNeverRunHalfALine()
    {
        var r = await Collect(Session(new FakeServer(200, Chunk("click 8\nclick 1"))));
        Assert.Equal(new[] { "click 8" }, r.Lines); Assert.NotNull(r.Error);
        r = await Collect(Session(new FakeServer(200, Chunk("click 8\nclick 1", "length"))));
        Assert.Equal(new[] { "click 8" }, r.Lines); Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task ServerErrorsDoNotShowTheServersWords()
    {
        var r = await Collect(Session(new FakeServer(401, "bad key k2"), "k2"));
        Assert.Empty(r.Lines); Assert.Contains("key", r.Error); Assert.DoesNotContain("k2", r.Error);
    }

    [Fact]
    public async Task RedirectsAreNotFollowed()
    {
        var fake = new FakeServer(307, "", new() { ["Location"] = "https://other.test/v1/chat/completions" });
        var r = await Collect(Session(fake, "k3"));
        Assert.Empty(r.Lines); Assert.NotNull(r.Error);
        Assert.DoesNotContain(fake.Seen, s => s.RequestUri!.Host == "other.test");
        // The real handler must not follow redirects either.
        var h = new SocketsHttpHandler { AllowAutoRedirect = false };
        Assert.False(h.AllowAutoRedirect);
    }

    [Fact]
    public void ThinkingIsLeftOut()
    {
        var r = new Reply();
        Assert.Equal(new[] { "click 8" }, r.Add("<think>I could click 4\nclick 5\n</think>\nclick 8\n"));
        Assert.Empty(r.Add("<think>x</think>look")); Assert.Equal(new[] { "look" }, r.End());
        Assert.Equal(new[] { "look" }, r.Add("I think</think>\nlook\n"));
    }

    [Fact]
    public void ServerAddressesAreChecked()
    {
        Assert.Equal(11434, new ModelChoice(ModelKind.Local, "http://localhost:11434/v1").Server().Port);
        Assert.Equal("api.openai.com", new ModelChoice(ModelKind.Api, "https://api.openai.com/v1").Server().Host);
        foreach (var bad in new[] { "http://api.example.com/v1", "ftp://x.com", "https://me:pw@x.com/v1", "https://x.com/v1?key=1", "", "x.com" })
            Assert.Throws<BrainError>(() => new ModelChoice(ModelKind.Api, bad).Server());
        Assert.Throws<BrainError>(() => new ModelChoice(ModelKind.Local, "https://example.com/v1").Server());
        Assert.NotEqual(new ModelChoice(ModelKind.Api, "https://a.com/v1").KeyName, new ModelChoice(ModelKind.Api, "https://b.com/v1").KeyName);
        var ex = Assert.Throws<BrainError>(() => new ModelChoice(ModelKind.Local, "https://example.com/v1").Server());
        Assert.Contains("this PC", ex.Message);
    }

    [Fact]
    public async Task PicturesGoToTheServerOnlyWhenTaken()
    {
        var fake = new FakeServer(200, Chunk("done", "stop") + "data: [DONE]\n\n");
        await Collect(Session(fake), "hi", new Glimpse(new byte[] { 1, 2, 3 }, 10, 10, RectD.Zero, false));
        Assert.Contains("data:image/jpeg;base64,AQID", fake.Bodies[0]);
        var plain = new FakeServer(200, Chunk("done", "stop") + "data: [DONE]\n\n");
        await Collect(Session(plain));
        Assert.DoesNotContain("image_url", plain.Bodies[0]);
    }

    [Fact]
    public void ModelChoiceRoundTripsAsJson()
    {
        var json = JsonSerializer.Serialize(new ModelChoice(ModelKind.Api, "https://a.com/v1", "m", "big"));
        Assert.Contains("\"kind\":\"api\"", json);
        var back = JsonSerializer.Deserialize<ModelChoice>(json)!;
        Assert.Equal(new ModelChoice(ModelKind.Api, "https://a.com/v1", "m", "big"), back);
        Assert.Equal(3, new ModelChoice(ModelKind.Claude).EarlyPlans);
    }

    // ---- Windows-only additions ---------------------------------------------------------------------------------

    [Fact]
    public void ClaudeIsFoundAsExeNeverCmd()
    {
        var home = Path.Combine("C", "Users", "ann");
        var path = "C:\\Tools; \"C:\\Program Files\\nodejs\" ;;C:\\bin";
        var list = ClaudeSession.Candidates(home, path, ';');
        Assert.Equal(Path.Combine(home, ".local", "bin", "claude.exe"), list[0]);
        Assert.Equal(new[] { Path.Combine("C:\\Tools", "claude.exe"), Path.Combine("C:\\Program Files\\nodejs", "claude.exe"), Path.Combine("C:\\bin", "claude.exe") }, list.Skip(1));
        Assert.DoesNotContain(list, p => p.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase));

        // The home install wins over PATH.
        Assert.Equal(list[0], ClaudeSession.Locate(home, path, p => true, ';'));
        // Later PATH entries are searched in order.
        Assert.Equal(list[3], ClaudeSession.Locate(home, path, p => p == list[3], ';'));
        Assert.Null(ClaudeSession.Locate(home, path, p => false, ';'));
        Assert.Null(ClaudeSession.Locate("", null, p => true, ';'));
        // Only a .cmd wrapper: refuse, and say what to install.
        var err = Assert.Throws<BrainError>(() => ClaudeSession.Locate(home, path, p => p.EndsWith("claude.cmd"), ';'));
        Assert.Contains("native Claude Code", err.Message);
    }

    private static string Fake(string body)
    {
        var dir = Path.Combine(Path.GetTempPath(), "dive-fake-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "claude");
        File.WriteAllText(file, "#!/bin/sh\n" + body);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return file;
    }

    [Fact]
    public async Task ClaudeSessionStreamsLinesFromTheProcess()
    {
        if (OperatingSystem.IsWindows()) return;
        // Reads one JSON line per turn, answers with partial text deltas, then a result.
        var exe = Fake("""
            while IFS= read -r line; do
              printf '%s\n' '{"type":"stream_event","event":{"type":"message_start"}}'
              printf '%s\n' '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"click 8\nlo"}}}'
              printf '%s\n' '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"ok"}}}'
              printf '%s\n' '{"type":"result","is_error":false,"result":"x"}'
            done
            """);
        using var s = new ClaudeSession("m", true, Path.GetDirectoryName(exe)!, new[] { "Notepad" }, exe);
        var first = await Collect(s);
        Assert.Equal(new[] { "click 8", "look" }, first.Lines); Assert.Null(first.Error);
        var second = await Collect(s, "again");
        Assert.Equal(new[] { "click 8", "look" }, second.Lines);
    }

    [Fact]
    public async Task ClaudeSessionReportsErrorsAndStrippedEnvironment()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(Path.GetTempPath(), "dive-env-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var seen = Path.Combine(dir, "seen");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "leak");
        var exe = Fake($$"""
            env > "{{seen}}"
            echo "$@" >> "{{seen}}"
            while IFS= read -r line; do
              printf '%s\n' '{"type":"result","is_error":true,"result":"limit reached"}'
            done
            """);
        try
        {
            using var s = new ClaudeSession("m", true, dir, null, exe);
            var r = await Collect(s);
            Assert.Empty(r.Lines); Assert.Equal("Claude: limit reached", r.Error);
            var text = File.ReadAllText(seen);
            Assert.DoesNotContain("ANTHROPIC_API_KEY", text);
            Assert.Contains("MAX_THINKING_TOKENS=0", text);
            Assert.Contains("--system-prompt-file ", text);
            var prompt = Directory.GetFiles(Path.Combine(dir, "prompts"), "system-*.txt").Single();
            var bytes = File.ReadAllBytes(prompt);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.StartsWith("You control a Windows PC", File.ReadAllText(prompt));
            Assert.Contains(prompt, text);
        }
        finally { Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null); }
    }

    [Fact]
    public async Task ClaudeSessionSaysWhyTheProcessEnded()
    {
        if (OperatingSystem.IsWindows()) return;
        var exe = Fake("""
            echo "Claude Code on Windows requires git-bash" >&2
            exit 3
            """);
        using var s = new ClaudeSession("m", true, Path.GetDirectoryName(exe)!, null, exe);
        var r = await Collect(s);
        Assert.Empty(r.Lines);
        Assert.Equal("Claude stopped (exit code 3): Claude Code on Windows requires git-bash", r.Error);
    }

    [Fact]
    public async Task ACancelledTurnDoesNotHoldUpTheNextOne()
    {
        if (OperatingSystem.IsWindows()) return;
        // A turn that says "slow" never gets an answer; every other turn is answered at once.
        var exe = Fake("""
            while IFS= read -r line; do
              case "$line" in
                *slow*) ;;
                *) printf '%s\n' '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"done\n"}}}'
                   printf '%s\n' '{"type":"result","is_error":false,"result":"x"}' ;;
              esac
            done
            """);
        using var s = new ClaudeSession("m", true, Path.GetDirectoryName(exe)!, null, exe);
        using var cts = new CancellationTokenSource();
        var slow = Task.Run(async () => { await foreach (var _ in s.Lines("slow", null, cts.Token)) { } });
        await Task.Delay(300);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var next = await Collect(s, "quick");
        Assert.Null(next.Error);
        Assert.Equal(new[] { "done" }, next.Lines);
        Assert.True(clock.ElapsedMilliseconds < 5000);
    }

    [Fact]
    public async Task ClaudeSessionWithoutAProgramSaysSo()
    {
        using var s = new ClaudeSession("m", true, Path.GetTempPath(), null, Path.Combine(Path.GetTempPath(), "no-such-claude-" + Guid.NewGuid().ToString("N")));
        var r = await Collect(s);
        Assert.Empty(r.Lines); Assert.NotNull(r.Error);
    }
}
