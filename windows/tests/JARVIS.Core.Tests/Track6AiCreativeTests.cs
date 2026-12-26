using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Track6AiCreativeTests
{
    private static ConnectorInfo Make(string id, ConnectorStatus status) =>
        new(id, id, "AI Creative", "", status, "mcp", 10, "", Array.Empty<string>());

    [Fact]
    public void AiRouter_RoutesModalitiesAndFallbacks()
    {
        var allConnected = new[]
        {
            Make("google-flow", ConnectorStatus.Connected),
            Make("higgsfield", ConnectorStatus.Connected),
            Make("elevenlabs", ConnectorStatus.Connected),
            Make("kling-ai", ConnectorStatus.Connected),
            Make("cardboard", ConnectorStatus.Connected),
            Make("tripo", ConnectorStatus.Connected),
        };

        Assert.Equal("google-flow", AiRouter.Recommend("image", allConnected).ConnectorId);
        Assert.Equal("nano-banana-pro", AiRouter.Recommend("image", allConnected).ModelId);
        Assert.Equal("google-flow", AiRouter.Recommend("video", allConnected).ConnectorId);
        Assert.Equal("omni-flash", AiRouter.Recommend("omni", allConnected).ModelId);
        Assert.Equal("higgsfield", AiRouter.Recommend("motion_transfer", allConnected).ConnectorId);
        Assert.Equal("hf_mult_motion_control", AiRouter.Recommend("motion_transfer", allConnected).ModelId);
        Assert.Equal("elevenlabs", AiRouter.Recommend("voice", allConnected).ConnectorId);
        Assert.Equal("eleven_v4", AiRouter.Recommend("voice", allConnected).ModelId);
        Assert.Equal("kling-ai", AiRouter.Recommend("video", allConnected, "kling-ai").ConnectorId);
        Assert.Equal("cardboard", AiRouter.Recommend("music", allConnected).ConnectorId);
        Assert.Equal("tripo", AiRouter.Recommend("3d", allConnected).ConnectorId);

        // Graceful fallback when preferred provider is disconnected.
        var onlyFlow = new[] { Make("google-flow", ConnectorStatus.Connected) };
        var fallback = AiRouter.Recommend("video", onlyFlow, "kling-ai");
        Assert.True(fallback.IsConnected);
        Assert.Equal("google-flow", fallback.ConnectorId);
    }

    [Fact]
    public void CreativePromptBuilder_And_AiOutputVault()
    {
        Assert.Contains("camera", CreativePromptBuilder.Build("video", "A neon car speeding", duration: "6s", aspect: "16:9"));
        Assert.Contains("50mm", CreativePromptBuilder.Build("image", "Portrait of an astronaut"));
        Assert.StartsWith("[whispering]", CreativePromptBuilder.Build("voice", "Follow me.", emotion: "whispering"));
        Assert.Contains("synthwave", CreativePromptBuilder.Build("music", "night drive", genre: "synthwave"));
        Assert.Contains("sound effect", CreativePromptBuilder.Build("sfx", "heavy rain on glass"));

        var tempRoot = Path.Combine(Path.GetTempPath(), "jarvis_studio_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var imgDir = AiOutputVault.EnsureSubfolder("image", tempRoot);
            Assert.True(Directory.Exists(imgDir));

            AiOutputVault.Record(new AiGenerationRecord(DateTimeOffset.UtcNow.AddMinutes(-5), "google-flow", "image", "nano-banana-pro", "First", "a.png"), tempRoot);
            AiOutputVault.Record(new AiGenerationRecord(DateTimeOffset.UtcNow, "elevenlabs", "voice", "eleven_v4", "Second", "b.mp3"), tempRoot);

            var recent = AiOutputVault.Recent(10, tempRoot);
            Assert.Equal(2, recent.Count);
            Assert.Equal("elevenlabs", recent[0].Provider);
            Assert.Equal("google-flow", recent[1].Provider);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ConnectorGuidance_AppExpertise_Safety_And_Catalog()
    {
        Assert.True(ConnectorGuidance.IsLongRunningConnector("google-flow"));
        Assert.True(ConnectorGuidance.IsLongRunningConnector("higgsfield"));
        Assert.True(ConnectorGuidance.IsLongRunningConnector("elevenlabs"));
        Assert.True(ConnectorGuidance.IsLongRunningConnector("kling-ai"));
        Assert.False(ConnectorGuidance.IsLongRunningConnector("gmail"));
        Assert.Contains("auto_confirm=false", ConnectorGuidance.PromptHintFor("google-flow"));
        Assert.Contains("eleven_v4", ConnectorGuidance.PromptHintFor("elevenlabs"));

        Assert.Equal("google-flow", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Flow", "Browser URL: https://labs.google/fx/tools/flow"));
        Assert.Equal("higgsfield", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Higgsfield", "Browser URL: https://higgsfield.ai/"));
        Assert.Equal("elevenlabs", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "ElevenLabs", "Browser URL: https://elevenlabs.io/app"));
        Assert.Equal("kling-ai", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "Kling", "Browser URL: https://klingai.com/"));
        Assert.Equal("ai-studio", AppExpertise.DetectProfileKey("Chrome", "chrome.exe", "AI Studio", "Browser URL: https://aistudio.google.com/"));

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("ai", "status", ""), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("ai", "route", "modality=video"), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("ai", "craft_prompt", "kind=video subject=car"), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("ai", "recent", ""), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("ai", "generate", "kind=video dry_run=true prompt=test"), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("ai", "generate", "kind=video prompt=test"), null, null, "chrome.exe"));

        var emptyHome = Path.Combine(Path.GetTempPath(), "jarvis_aiconn_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyHome);
        try
        {
            var connectors = ConnectorCatalog.Discover(emptyHome);
            Assert.Contains(connectors, c => c.Id == "google-flow");
            Assert.Contains(connectors, c => c.Id == "higgsfield");
            Assert.Contains(connectors, c => c.Id == "elevenlabs");
            Assert.Contains(connectors, c => c.Id == "kling-ai");
            Assert.Contains(connectors, c => c.Id == "cardboard");

            Assert.Equal("google-flow", ConnectorCatalog.SuggestForRequest("make an image with nano banana", connectors)?.Id);
            Assert.Equal("elevenlabs", ConnectorCatalog.SuggestForRequest("зроби озвучку тексту", connectors)?.Id);
            Assert.Equal("kling-ai", ConnectorCatalog.SuggestForRequest("render with kling ai", connectors)?.Id);

            // Verify PromptSummary keeps >16 connected connectors.
            var many = Enumerable.Range(1, 22).Select(i => Make($"conn{i}", ConnectorStatus.Connected)).ToList();
            var summary = ConnectorCatalog.PromptSummary(many);
            Assert.NotNull(summary);
            Assert.Contains("conn22", summary);
        }
        finally
        {
            try { Directory.Delete(emptyHome, recursive: true); } catch { }
        }
    }
}
