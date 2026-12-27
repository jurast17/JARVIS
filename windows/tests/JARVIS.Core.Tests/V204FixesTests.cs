using System.Text.Json.Nodes;
using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class V204FixesTests
{
    [Theory]
    [InlineData("WindowsTerminal.exe", true)]
    [InlineData("wt.exe", true)]
    [InlineData("powershell.exe", true)]
    [InlineData("pwsh.exe", true)]
    [InlineData("cmd.exe", true)]
    [InlineData("wezterm-gui.exe", true)]
    [InlineData("notepad.exe", false)]
    [InlineData("chrome.exe", false)]
    public void Safety_IsTerminalApp_MatchesTerminalsOnly(string exe, bool expected)
    {
        Assert.Equal(expected, Safety.IsTerminalApp(exe));
    }

    [Fact]
    public void Target_TerminalRoleCountsAsEditableField()
    {
        Assert.True(new Target("terminal", "PowerShell").IsField);
        Assert.True(new Target("textarea", "Prompt").IsField);
        Assert.True(new Target("field", "Search").IsField);
        Assert.True(new Target("search", "Find").IsField);
        Assert.False(new Target("button", "Send").IsField);
    }

    [Fact]
    public void GeminiLive_ConnectEventUsesIdField()
    {
        var json = GeminiLiveClient.BuildConnectEventJson("session-42");
        var obj = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("interaction.connect", (string?)obj["event_type"]);
        Assert.Equal("session-42", (string?)obj["id"]);
        Assert.Null(obj["interaction_id"]);
        Assert.IsType<LiveServerEvent.Connected>(
            GeminiLiveClient.ParseServerEvent("""{"event_type":"interaction.created","interaction_id":"session-42"}"""));
    }

    [Fact]
    public void Safety_GatesJarvisSelfControlCorrectly()
    {
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "status", ""), null, null, "JARVIS.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "set", "transparency=80 hud_theme=gold"), null, null, "JARVIS.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "open_settings", "tab=voice"), null, null, "JARVIS.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "action", "name=toggle_mute_others"), null, null, "JARVIS.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("jarvis", "set", "asks=false"), null, null, "JARVIS.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("jarvis", "set", "hud_theme=cyan asks=0"), null, null, "JARVIS.exe"));
    }
}
