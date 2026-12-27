using System.Text;
using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class Phase3ProactiveRemoteTests
{
    [Fact]
    public void SystemTelemetryRulesProtectProcessesAndPickRemoteIps()
    {
        Assert.True(SystemTelemetryRules.IsCriticalProcess("lsass"));
        Assert.True(SystemTelemetryRules.IsCriticalProcess("csrss.exe"));
        Assert.True(SystemTelemetryRules.IsCriticalProcess("explorer"));
        Assert.True(SystemTelemetryRules.IsCriticalProcess("JARVIS.exe"));
        Assert.False(SystemTelemetryRules.IsCriticalProcess("notepad.exe"));

        var snap = new SystemSnapshot(24.3, 8.2, 16.0, 51.2, 78, true, 120.5, 512.0, "C:", DateTimeOffset.UtcNow);
        var bar = SystemTelemetryRules.FormatCompactHudBar(snap);
        Assert.Contains("CPU 24%", bar);
        Assert.Contains("RAM 51%", bar);
        Assert.Contains("BAT 78%⚡", bar);

        var (ts, lan) = SystemTelemetryRules.SelectPreferredRemoteAddresses(new[] { "127.0.0.1", "169.254.10.5", "192.168.1.42", "100.88.12.34" });
        Assert.Equal("100.88.12.34", ts);
        Assert.Equal("192.168.1.42", lan);
    }

    [Fact]
    public void AutomationMatcherAndStoreWork()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"jarvis-auto-{Guid.NewGuid():N}.json");
        try
        {
            var store = AutomationStore.Load(tmp);
            var appRule = store.Add(new AutomationRule("", "CapCut Mute", AutomationTriggerKind.AppOpen, "CapCut", AutomationActionKind.MuteOthers, "on", 30, true, DateTimeOffset.UtcNow));
            Assert.True(AutomationMatcher.MatchesApp(appRule, "CapCut", "CapCut.exe"));
            Assert.False(AutomationMatcher.MatchesApp(appRule, "Chrome", "chrome.exe"));

            Assert.True(AutomationMatcher.MatchesFileFilter("*.pdf;*.docx", "Invoice.PDF"));
            Assert.False(AutomationMatcher.MatchesFileFilter("*.pdf;*.docx", "image.png"));

            var batRule = new AutomationRule("b1", "Bat", AutomationTriggerKind.BatteryLow, "20", AutomationActionKind.Announce, "Low {value}%", 60, true, DateTimeOffset.UtcNow);
            Assert.True(AutomationMatcher.MatchesThreshold(batRule, 18));
            Assert.False(AutomationMatcher.MatchesThreshold(batRule, 55));
            Assert.Equal("Low 18%", AutomationMatcher.ExpandPayload(batRule.Payload, value: "18"));

            var reloaded = AutomationStore.Load(tmp);
            Assert.Equal(1, reloaded.Count);
            Assert.True(reloaded.SetEnabled(appRule.Id, false));
            Assert.False(reloaded.Snapshot()[0].Enabled);
            Assert.True(reloaded.Remove(appRule.Id));
            Assert.Equal(0, reloaded.Count);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void RemoteCompanionProtocolDecodesWavAndParsesHttpAndTelegram()
    {
        var pin = RemoteCompanionProtocol.GeneratePairingPin();
        Assert.Equal(6, pin.Length);
        Assert.True(pin.All(char.IsDigit));

        var tok = RemoteCompanionProtocol.GenerateAuthToken();
        Assert.True(tok.Length >= 40);
        Assert.True(RemoteCompanionProtocol.ConstantTimeEquals(tok, tok));
        Assert.False(RemoteCompanionProtocol.ConstantTimeEquals(tok, "wrong"));

        // Synthetic 16 kHz mono PCM16 WAV (100 samples)
        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + 200);
            bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            bw.Write(16);
            bw.Write((ushort)1);
            bw.Write((ushort)1);
            bw.Write(16000);
            bw.Write(32000);
            bw.Write((ushort)2);
            bw.Write((ushort)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(200);
            for (int i = 0; i < 100; i++) bw.Write((short)(i * 100));
        }
        Assert.True(RemoteCompanionProtocol.TryDecodeWavPcm16k(ms.ToArray(), out var pcm));
        Assert.Equal(100, pcm.Length);

        var head = RemoteCompanionProtocol.ParseHttpRequestHead("GET /api/status?token=abc HTTP/1.1\r\nHost: pc\r\nX-Jarvis-Token: xyz\r\n");
        Assert.NotNull(head);
        Assert.Equal("GET", head!.Method);
        Assert.Equal("/api/status", head.Path);
        Assert.Equal("abc", head.Query["token"]);
        Assert.Equal("xyz", head.Headers["X-Jarvis-Token"]);

        var html = RemoteCompanionProtocol.BuildMobileHtml();
        Assert.Contains("J.A.R.V.I.S", html);
        Assert.Contains("/api/voice", html);

        var tgPair = RemoteCompanionProtocol.ParseTelegramCommand("/pair 123456");
        Assert.Equal(TelegramCommandKind.Pair, tgPair.Kind);
        Assert.Equal("123456", tgPair.Argument);
        Assert.Equal(TelegramCommandKind.Screen, RemoteCompanionProtocol.ParseTelegramCommand("/screen").Kind);
        Assert.Equal(TelegramCommandKind.Directive, RemoteCompanionProtocol.ParseTelegramCommand("check weather").Kind);
    }

    [Fact]
    public void Phase3SafetyRulesProtectSystemAndValidateAutomation()
    {
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("system", "status", ""), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Deny>(Safety.Check(new Step.AppTool("system", "kill_process", "name=lsass"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("system", "kill_process", "name=notepad"), null, null, "explorer.exe"));

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("automation", "list", ""), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("automation", "add", "name=Test"), null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("automation", "remove", "name=Test"), null, null, "explorer.exe"));
    }
}
