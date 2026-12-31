using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace JARVIS.Core.Tests;

public class UpdateTests
{
    private static SemVer V(string s) => SemVer.Parse(s)!;

    [Fact]
    public void ComparesVersions()
    {
        Assert.True(V("0.6.0") < V("0.6.1"));
        Assert.True(V("0.6.9") < V("0.10.0"));
        Assert.Equal(V("v1.2.3"), V("1.2.3"));
        Assert.Equal(V("1.2"), V("1.2.0"));
        Assert.Equal(V("1.2.3+abc123"), V("1.2.3"));
        Assert.True(V("1.0.0-beta.2") < V("1.0.0-beta.10"));
        Assert.True(V("1.0.0-beta") < V("1.0.0"));
        Assert.True(V("1.0.0-alpha") < V("1.0.0-alpha.1"));
        Assert.True(V("1.0.0-1") < V("1.0.0-alpha"));
        Assert.False(V("2.0.0") < V("1.9.9"));
        foreach (var bad in new[] { "", "v", "1.2.3.4", "1..2", "a.b.c", "1.2.x", "1.2.3-", "-1.2.3", "1.2.3-a..b", null })
            Assert.Null(SemVer.Parse(bad));
    }

    private const string Sample = """
        {"tag_name": "v0.7.0", "html_url": "https://github.com/jurast17/JARVIS/releases/tag/v0.7.0", "assets": [
         {"name": "JARVIS-win-x64.zip", "size": 1000, "browser_download_url": "https://github.com/jurast17/JARVIS/releases/download/v0.7.0/JARVIS-win-x64.zip", "digest": "sha256:ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789"},
         {"name": "JARVIS-win-arm64.zip", "size": 0, "browser_download_url": "https://github.com/jurast17/JARVIS/releases/download/v0.7.0/JARVIS-win-arm64.zip"},
         {"name": "JARVIS-win-arm64.zip.bak", "size": 5, "browser_download_url": "https://github.com/jurast17/JARVIS/releases/download/v0.7.0/JARVIS-win-arm64.zip.bak"},
         {"name": "JARVIS-win-x86.zip", "size": 5, "browser_download_url": "https://evil.example/JARVIS-win-x86.zip"}
        ]}
        """;

    [Fact]
    public void ReadsTheLatestRelease()
    {
        var r = Updates.ParseRelease(Sample)!;
        Assert.Equal(V("0.7.0"), r.Version);
        Assert.NotNull(Updates.Newer(r, "0.6.0"));
        Assert.NotNull(Updates.Newer(r, "0.6.0+3f2a1b"));
        Assert.Null(Updates.Newer(r, "0.7.0"));
        Assert.Null(Updates.Newer(r, "0.8.0"));
        Assert.Null(Updates.Newer(r, "not a version"));
        Assert.Null(Updates.ParseRelease("{\"message\": \"Not Found\"}"));
        Assert.Null(Updates.ParseRelease("not json"));
    }

    [Fact]
    public void PicksOnlyTheExpectedAsset()
    {
        var r = Updates.ParseRelease(Sample)!;
        var x64 = Updates.AssetFor(r, Architecture.X64)!;
        Assert.Equal("JARVIS-win-x64.zip", x64.Name);
        Assert.Equal(1000, x64.Size);
        Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", Release.Sha256(x64));
        // A zero size, a near-miss name, another host or another processor are refused.
        Assert.Null(Updates.AssetFor(r, Architecture.Arm64));
        Assert.Null(r.Asset("JARVIS-win-x86.zip"));
        Assert.Null(Updates.AssetFor(r, Architecture.X86));
        Assert.Equal("JARVIS-win-arm64.zip", Updates.AssetName(Architecture.Arm64));
    }

    [Fact]
    public void BuildsTheHelperCommandLine()
    {
        var args = UpdateStage.HelperArguments(@"C:\Users\A B\AppData\Local\JARVIS\update\Update.cmd", 42, @"C:\Users\A B\AppData\Local\JARVIS\update\staging", @"C:\Tools\JARVIS & Co\");
        Assert.Equal("/d /s /c \"\"C:\\Users\\A B\\AppData\\Local\\JARVIS\\update\\Update.cmd\" 42 \"C:\\Users\\A B\\AppData\\Local\\JARVIS\\update\\staging\" \"C:\\Tools\\JARVIS & Co\"\"", args);
        Assert.Throws<ArgumentException>(() => UpdateStage.HelperArguments("h", 1, "s", @"C:\100%done"));
        Assert.Throws<ArgumentException>(() => UpdateStage.HelperArguments("h", 1, "s", "C:\\a\"b"));
    }

    private sealed class Serve(byte[] body, long? length = null) : HttpMessageHandler
    {
        public Uri? Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;
            var content = new ByteArrayContent(body);
            if (length is { } l) content.Headers.ContentLength = l;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private static byte[] Zip(params string[] names)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var n in names) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write("x"); }
        return ms.ToArray();
    }

    private static ReleaseAsset Asset(byte[] body, string? digest = null) =>
        new("JARVIS-win-x64.zip", body.Length, "https://github.com/jurast17/JARVIS/releases/download/v0.7.0/JARVIS-win-x64.zip", digest);

    private static string Temp() => Directory.CreateTempSubdirectory("jarvis-update-test-").FullName;

    [Fact]
    public async Task StagesAGoodZip()
    {
        var body = Zip("JARVIS.exe", "JARVIS.dll", "runtimes/win-x64/native/a.dll");
        var folder = Temp();
        var serve = new Serve(body);
        var staging = await UpdateStage.StageAsync(Asset(body, "sha256:" + Convert.ToHexStringLower(SHA256.HashData(body))), folder, serve);
        Assert.Equal(Path.Combine(folder, "staging"), staging);
        Assert.True(File.Exists(Path.Combine(staging, "JARVIS.exe")));
        Assert.True(File.Exists(Path.Combine(staging, "runtimes", "win-x64", "native", "a.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "JARVIS-win-x64.zip")));
        Assert.Equal("github.com", serve.Asked?.Host);
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task RefusesABadDownload()
    {
        var good = Zip("JARVIS.exe");
        var folder = Temp();
        // Wrong size, wrong checksum, no JARVIS.exe at the top, and a download from elsewhere.
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateStage.StageAsync(Asset(good) with { Size = good.Length + 1 }, folder, new Serve(good)));
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateStage.StageAsync(Asset(good) with { Size = good.Length - 1 }, folder, new Serve(good, good.Length - 1)));
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateStage.StageAsync(Asset(good, "sha256:" + new string('0', 64)), folder, new Serve(good)));
        var nested = Zip("JARVIS/JARVIS.exe");
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateStage.StageAsync(Asset(nested), folder, new Serve(nested)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateStage.StageAsync(Asset(good) with { Url = "https://evil.example/JARVIS-win-x64.zip" }, folder, new Serve(good)));
        Assert.False(Directory.Exists(Path.Combine(folder, "staging")));
        Assert.False(File.Exists(Path.Combine(folder, "JARVIS-win-x64.zip")));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void ResolveHelperSourcePrefersStagingThenTarget()
    {
        var root = Temp();
        try
        {
            var staging = Path.Combine(root, "staging");
            var target = Path.Combine(root, "target");
            Directory.CreateDirectory(staging);
            Directory.CreateDirectory(target);
            var targetHelper = Path.Combine(target, UpdateStage.Helper);
            var stagedHelper = Path.Combine(staging, UpdateStage.Helper);
            File.WriteAllText(targetHelper, "old");

            Assert.Equal(targetHelper, UpdateStage.ResolveHelperSource(staging, target));

            File.WriteAllText(stagedHelper, "new");
            Assert.Equal(stagedHelper, UpdateStage.ResolveHelperSource(staging, target));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ShouldSkipDuplicateSessionLaunchHandlesCrossSessionAndStandalone()
    {
        const string exe = @"C:\Users\Test\AppData\Local\Programs\JARVIS\JARVIS.exe";

        // No other instances: always allow (including standalone RDP session).
        Assert.False(UpdateStage.ShouldSkipDuplicateSessionLaunch(100, 2, exe, isAutostart: false, isRemoteSession: true, []));
        Assert.False(UpdateStage.ShouldSkipDuplicateSessionLaunch(100, 2, exe, isAutostart: true, isRemoteSession: true, []));

        // Same-session self entry is ignored.
        Assert.False(UpdateStage.ShouldSkipDuplicateSessionLaunch(100, 1, exe, isAutostart: true, isRemoteSession: false, [(100, 1, exe)]));

        // Child Session --autostart while primary Session 1 runs (even if MainModule path is unreadable).
        Assert.True(UpdateStage.ShouldSkipDuplicateSessionLaunch(200, 2, exe, isAutostart: true, isRemoteSession: false, [(100, 1, null)]));

        // Same install path running in another session.
        Assert.True(UpdateStage.ShouldSkipDuplicateSessionLaunch(200, 2, exe, isAutostart: false, isRemoteSession: false, [(100, 1, exe.ToUpperInvariant())]));

        // Remote session while another session runs JARVIS.exe (path unreadable).
        Assert.True(UpdateStage.ShouldSkipDuplicateSessionLaunch(200, 2, exe, isAutostart: false, isRemoteSession: true, [(100, 1, null)]));

        // Different path, non-autostart, non-remote session: allow.
        Assert.False(UpdateStage.ShouldSkipDuplicateSessionLaunch(200, 2, exe, isAutostart: false, isRemoteSession: false, [(100, 1, @"D:\Other\JARVIS.exe")]));
    }
}
