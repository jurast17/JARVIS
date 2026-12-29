using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Phase41StarkUpgradesTests
{
    [Fact]
    public void DuplexTuning_AppendsVerbatimBlocksInOrderWithEmDash()
    {
        var calm = GeminiLiveClient.ApplyDuplexTuning("Be concise.", GeminiLiveClient.DuplexStyleCalm);
        var bcLowIdx = calm.IndexOf(GeminiLiveClient.BackchannelLow, StringComparison.Ordinal);
        var intLowIdx = calm.IndexOf(GeminiLiveClient.InterruptionLow, StringComparison.Ordinal);
        Assert.True(bcLowIdx > 0);
        Assert.True(intLowIdx > bcLowIdx);
        Assert.Contains("\n\nModel backchannel frequency: LOW.", calm);
        Assert.Contains("\n\nModel interruption frequency: LOW.", calm);
        Assert.Contains("stalls—even", calm);

        var active = GeminiLiveClient.ApplyDuplexTuning("Persona.", GeminiLiveClient.DuplexStyleActive);
        Assert.Contains("Model backchannel frequency: HIGH.", active);
        Assert.Contains("Model interruption frequency: LOW.", active);

        var sparring = GeminiLiveClient.ApplyDuplexTuning("Persona.", GeminiLiveClient.DuplexStyleSparring);
        Assert.Contains("Model backchannel frequency: HIGH.", sparring);
        Assert.Contains("Model interruption frequency: HIGH.", sparring);
    }

    [Fact]
    public void IntentToolSelector_GameIncludesCrosshairHoldAndJarvisIncludesSelfDiag()
    {
        var gameCard = IntentToolSelector.SelectToolCards("mine this tree in minecraft", "javaw.exe", "Minecraft 1.21");
        Assert.Contains("mhold", gameCard);
        Assert.Contains("NEVER pass X Y", gameCard);

        var diagEn = IntentToolSelector.SelectToolCards("check your logs and diagnose yourself", "code.exe", "VS Code");
        Assert.Contains("diagnose", diagEn);
        Assert.Contains("source", diagEn);

        var diagUk = IntentToolSelector.SelectToolCards("перевір свої логи та подивись свій код", "explorer.exe", "Desktop");
        Assert.Contains("logs", diagUk);
        Assert.Contains("source", diagUk);
    }

    [Fact]
    public void Safety_AllowsReadOnlyJarvisSelfDiagnostics()
    {
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "logs", "lines=80 filter=error"), null, null, "jarvis.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "diagnose", ""), null, null, "jarvis.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("jarvis", "source", "file=LiveStreamHost.cs lines=160-220"), null, null, "jarvis.exe"));
    }

    [Fact]
    public void RemoteCompanionProtocol_IncludesVideoCallCameraControlsEnAndUk()
    {
        var htmlEn = RemoteCompanionProtocol.BuildMobileHtml("en");
        Assert.Contains("icCamBtn", htmlEn);
        Assert.Contains("icFlipBtn", htmlEn);
        Assert.Contains("icSnapBtn", htmlEn);
        Assert.Contains("facingMode", htmlEn);
        Assert.Contains("type:'frame'", htmlEn);
        Assert.Contains("type:'snap_ask'", htmlEn);

        var htmlUk = RemoteCompanionProtocol.BuildMobileHtml("uk");
        Assert.Contains("Камера", htmlUk);
        Assert.Contains("Знімок + Запит", htmlUk);
    }
}
