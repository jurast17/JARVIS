using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public class Phase43MultiSeatTests
{
    [Theory]
    [InlineData("Professional", true)]
    [InlineData("ProfessionalWorkstation", true)]
    [InlineData("ProfessionalEducation", true)]
    [InlineData("Enterprise", true)]
    [InlineData("EnterpriseS", true)]
    [InlineData("Education", true)]
    [InlineData("IoTEnterprise", true)]
    [InlineData("ServerStandard", true)]
    [InlineData("Core", false)]
    [InlineData("CoreSingleLanguage", false)]
    [InlineData("CoreN", false)]
    [InlineData("Home", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsProOrEnterpriseEditionDetectsChildSessionSupport(string? edition, bool expected)
    {
        Assert.Equal(expected, MultiSeatProtocol.IsProOrEnterpriseEdition(edition));
    }

    [Theory]
    [InlineData("auto", MultiSeatProtocol.ModeAuto)]
    [InlineData("background", MultiSeatProtocol.ModeBackground)]
    [InlineData("BG", MultiSeatProtocol.ModeBackground)]
    [InlineData("uia", MultiSeatProtocol.ModeBackground)]
    [InlineData("child", MultiSeatProtocol.ModeChild)]
    [InlineData("rdp", MultiSeatProtocol.ModeChild)]
    [InlineData("invalid", MultiSeatProtocol.ModeAuto)]
    [InlineData(null, MultiSeatProtocol.ModeAuto)]
    public void NormalizeModeMapsAliasesSafely(string? raw, string expected)
    {
        Assert.Equal(expected, MultiSeatProtocol.NormalizeMode(raw));
    }

    [Theory]
    [InlineData(false, "auto", true, SeatBackendMode.Off)]
    [InlineData(true, "background", true, SeatBackendMode.BackgroundWindow)]
    [InlineData(true, "auto", false, SeatBackendMode.BackgroundWindow)]
    [InlineData(true, "child", false, SeatBackendMode.BackgroundWindow)]
    [InlineData(true, "auto", true, SeatBackendMode.ChildSessionAuto)]
    [InlineData(true, "child", true, SeatBackendMode.ChildSessionAuto)]
    public void ResolveBackendRespectsToggleModeAndEdition(bool enabled, string mode, bool supported, SeatBackendMode expected)
    {
        Assert.Equal(expected, MultiSeatProtocol.ResolveBackend(enabled, mode, supported));
    }

    [Theory]
    [InlineData("enter", 0x0D)]
    [InlineData("RETURN", 0x0D)]
    [InlineData("tab", 0x09)]
    [InlineData("esc", 0x1B)]
    [InlineData("escape", 0x1B)]
    [InlineData("backspace", 0x08)]
    [InlineData("space", 0x20)]
    [InlineData("left", 0x25)]
    [InlineData("up", 0x26)]
    [InlineData("right", 0x27)]
    [InlineData("down", 0x28)]
    [InlineData("a", 0x41)]
    [InlineData("z", 0x5A)]
    [InlineData("0", 0x30)]
    [InlineData("9", 0x39)]
    [InlineData("f1", 0x70)]
    [InlineData("f12", 0x7B)]
    [InlineData("f13", 0)]
    [InlineData("unknown_key", 0)]
    public void ParseKeyNameToVirtualKeyMapsCommonKeys(string key, ushort expected)
    {
        Assert.Equal(expected, MultiSeatProtocol.ParseKeyNameToVirtualKey(key));
    }

    [Fact]
    public void BuildStatusSummaryFormatsEnglishAndUkrainianStates()
    {
        var off = new SeatStatusSnapshot(false, SeatBackendMode.Off, true, true, false, 0, false, "Idle", Array.Empty<string>());
        Assert.Contains("off", MultiSeatProtocol.BuildStatusSummary(off, uk: false), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("вимкнено", MultiSeatProtocol.BuildStatusSummary(off, uk: true), StringComparison.OrdinalIgnoreCase);

        var connected = new SeatStatusSnapshot(true, SeatBackendMode.ChildSessionAuto, true, true, true, 4, true, "Connected", new[] { "notepad.exe: Draft" });
        var en = MultiSeatProtocol.BuildStatusSummary(connected, uk: false);
        var uk = MultiSeatProtocol.BuildStatusSummary(connected, uk: true);
        Assert.Contains("Seat 1 connected", en);
        Assert.Contains("ID 4", en);
        Assert.Contains("PiP visible", en);
        Assert.Contains("Seat 1 підключено", uk);
        Assert.Contains("ID 4", uk);
        Assert.Contains("PiP видимий", uk);

        var homeOnly = new SeatStatusSnapshot(true, SeatBackendMode.BackgroundWindow, false, false, false, 0, false, "Idle", Array.Empty<string>());
        Assert.Contains("Tier 1", MultiSeatProtocol.BuildStatusSummary(homeOnly, uk: false));
    }

    [Fact]
    public void BackgroundTaskClassifierRoutesMultiSeatGuiOnlyWhenEnabled()
    {
        const string enGui = "in the background click Play in Spotify";
        const string uaGui = "у фоні клікни Play в Spotify";
        const string seatGui = "in seat 1 click submit";
        const string undoReq = "undo last file rename in the background";

        // Default (Multi-Seat OFF): GUI requests stay on foreground lane.
        Assert.False(BackgroundTaskClassifier.CanRunInBackground(enGui));
        Assert.False(BackgroundTaskClassifier.CanRunInBackground(enGui, multiSeatEnabled: false));
        Assert.False(BackgroundTaskClassifier.CanRunInBackground(uaGui, multiSeatEnabled: false));

        // Multi-Seat ON: explicit background/seat GUI requests run concurrently in background lane.
        Assert.True(BackgroundTaskClassifier.CanRunInBackground(enGui, multiSeatEnabled: true));
        Assert.True(BackgroundTaskClassifier.CanRunInBackground(uaGui, multiSeatEnabled: true));
        Assert.True(BackgroundTaskClassifier.CanRunInBackground(seatGui, multiSeatEnabled: true));

        // Undo commands remain strictly forbidden from background lane even with Multi-Seat ON.
        Assert.False(BackgroundTaskClassifier.CanRunInBackground(undoReq, multiSeatEnabled: true));
    }

    [Theory]
    [InlineData("click play in Spotify without stealing my mouse")]
    [InlineData("start multi-seat and screenshot seat 1")]
    [InlineData("use a second cursor on the background window")]
    [InlineData("не забирай мишку, натисни паузу")]
    [InlineData("увімкни другий курсор")]
    public void IntentToolSelectorRoutesSeatDomainInEnglishAndUkrainian(string query)
    {
        var domains = IntentToolSelector.MatchDomains(query, "code.exe", "Visual Studio Code");
        Assert.Contains("seat", domains);
        var card = IntentToolSelector.GetDomainCard("seat");
        Assert.NotNull(card);
        Assert.Contains("apptool seat", card);
    }

    [Theory]
    [InlineData("status", "")]
    [InlineData("windows", "")]
    [InlineData("inspect", "window=Spotify")]
    [InlineData("screenshot", "seat=1")]
    [InlineData("click", "window=Spotify element=Play")]
    [InlineData("type", "window=Notepad text=Hello submit=true")]
    [InlineData("key", "seat=1 key=enter")]
    [InlineData("scroll", "window=Chrome lines=-4")]
    [InlineData("start", "")]
    [InlineData("stop", "")]
    [InlineData("show_pip", "")]
    [InlineData("hide_pip", "")]
    public void SafetyAllowsKnownSeatActions(string action, string args)
    {
        var step = new Step.AppTool("seat", action, args);
        var verdict = Safety.Check(step, null, null, "");
        Assert.IsType<Verdict.Allow>(verdict);
    }
}
