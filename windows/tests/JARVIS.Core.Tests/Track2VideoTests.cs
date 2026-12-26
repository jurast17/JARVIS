using System.Xml.Linq;
using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Track2VideoTests
{
    [Fact]
    public void SubtitleEngine_RoundTripShiftAndTranscript()
    {
        var cues = SubtitleEngine.FromTranscript(
            "Welcome back to the channel! Today we are testing fast automated video editing tools in JARVIS.",
            totalDurationSec: 12.0,
            maxCharsPerCue: 38);
        Assert.True(cues.Count >= 2);
        Assert.Equal(0, cues[0].StartSec, precision: 2);
        Assert.Equal(12.0, cues[^1].EndSec, precision: 2);

        var srt = SubtitleEngine.ToSrt(cues);
        var parsed = SubtitleEngine.ParseSrt(srt);
        Assert.Equal(cues.Count, parsed.Count);
        Assert.Equal(cues[0].Text, parsed[0].Text);

        var vtt = SubtitleEngine.ToVtt(parsed);
        Assert.StartsWith("WEBVTT", vtt);
        Assert.Contains("-->", vtt);

        var shifted = SubtitleEngine.Shift(parsed, -50.0);
        Assert.Equal(0, shifted[0].StartSec);
        Assert.True(shifted[0].EndSec >= 0.1);

        var shiftedUp = SubtitleEngine.Shift(parsed, 2.5);
        Assert.Equal(parsed[0].StartSec + 2.5, shiftedUp[0].StartSec, precision: 2);
    }

    [Fact]
    public void TimelineExchange_TimecodeSilenceEdlAndFcp7Xml()
    {
        Assert.Equal("00:01:05:15", TimelineExchange.FormatTimecode(65.5, 30));
        Assert.Equal("00:00:10:12", TimelineExchange.FormatTimecode(10.5, 24));

        var silences = new[]
        {
            new VideoTimeRange(2.0, 4.0),
            new VideoTimeRange(3.9, 5.0),
            new VideoTimeRange(9.0, 10.0),
        };
        var keeps = TimelineExchange.InvertSilences(silences, totalDurationSec: 10.0, paddingSec: 0.1, minKeepSec: 0.25);
        Assert.Equal(2, keeps.Count);
        Assert.Equal(0, keeps[0].StartSec, precision: 2);
        Assert.Equal(2.1, keeps[0].EndSec, precision: 2);
        Assert.Equal(4.9, keeps[1].StartSec, precision: 2);
        Assert.Equal(9.1, keeps[1].EndSec, precision: 2);

        var edl = TimelineExchange.BuildCmx3600Edl("TestCut", "AX", "clip.mp4", keeps, 30);
        Assert.Contains("TITLE: TestCut", edl);
        Assert.Contains("FROM CLIP NAME: clip.mp4", edl);
        Assert.Contains("001  AX", edl);

        var tempMedia = Path.Combine(Path.GetTempPath(), "jarvis_sample_clip.mp4");
        var xmlText = TimelineExchange.BuildFcp7Xml("JarvisCut", tempMedia, keeps, 30, 1920, 1080);
        var xml = XDocument.Parse(xmlText);
        Assert.Equal("xmeml", xml.Root?.Name.LocalName);
        Assert.Equal("4", xml.Root?.Attribute("version")?.Value);
        Assert.Equal(2, xml.Descendants("video").Descendants("clipitem").Count());
        Assert.Equal(2, xml.Descendants("audio").Descendants("clipitem").Count());

        var parsed = TimelineExchange.ParseCutRanges("0-5.2, 00:01:00-00:01:12.5");
        Assert.Equal(2, parsed.Count);
        Assert.Equal(5.2, parsed[0].EndSec, precision: 2);
        Assert.Equal(60.0, parsed[1].StartSec, precision: 2);
        Assert.Equal(72.5, parsed[1].EndSec, precision: 2);
    }

    [Fact]
    public void CapCutDraftInspector_ReadsMicrosecondsTracksAndNestedCaptions()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "jarvis_capcut_test_" + Guid.NewGuid().ToString("N"));
        var draftDir = Path.Combine(tempRoot, "DemoDraft");
        Directory.CreateDirectory(draftDir);
        try
        {
            var json = """
                {
                  "duration": 15500000,
                  "fps": 60,
                  "canvas_config": { "width": 1080, "height": 1920 },
                  "tracks": [
                    { "type": "video", "segments": [{}, {}] },
                    { "type": "audio", "segments": [{}] },
                    { "type": "text", "segments": [{}] }
                  ],
                  "materials": {
                    "texts": [
                      { "content": "{\"text\":\"Hook caption here\"}" },
                      { "content": "Plain caption" }
                    ]
                  }
                }
                """;
            File.WriteAllText(Path.Combine(draftDir, "draft_content.json"), json);

            var drafts = CapCutDraftInspector.ListDrafts(tempRoot);
            Assert.Single(drafts);
            var d = drafts[0];
            Assert.Equal("DemoDraft", d.Name);
            Assert.Equal(15.5, d.DurationSec, precision: 2);
            Assert.Equal(60, d.Fps);
            Assert.Equal(1080, d.Width);
            Assert.Equal(1920, d.Height);
            Assert.Equal(1, d.VideoTracks);
            Assert.Equal(1, d.AudioTracks);
            Assert.Equal(1, d.TextTracks);
            Assert.Equal(4, d.TotalSegments);
            Assert.Equal(new[] { "Hook caption here", "Plain caption" }, d.SampleCaptions);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AeExpressionLib_ContainsVerifiedExpressions()
    {
        Assert.NotNull(AeExpressionLib.Get("bounce"));
        Assert.NotNull(AeExpressionLib.Get("wiggle"));
        Assert.NotNull(AeExpressionLib.Get("typewriter"));
        Assert.NotNull(AeExpressionLib.Get("counter"));
        Assert.Contains("loopOut('pingpong')", AeExpressionLib.Get("loop_pingpong")!.Value.Code);
        Assert.Contains("bounce", AeExpressionLib.DescribeAll());
    }

    [Fact]
    public void AppExpertise_DetectsVideoEditors()
    {
        Assert.Equal("capcut", AppExpertise.DetectProfileKey("CapCut", "CapCut.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("CapCut", "CapCut.exe"));

        Assert.Equal("after-effects", AppExpertise.DetectProfileKey("Adobe After Effects 2025", "AfterFX.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("Adobe After Effects 2025", "AfterFX.exe"));

        Assert.Equal("premiere-pro", AppExpertise.DetectProfileKey("Adobe Premiere Pro 2025", "Adobe Premiere Pro.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("Adobe Premiere Pro 2025", "Adobe Premiere Pro.exe"));

        Assert.Equal("davinci-resolve", AppExpertise.DetectProfileKey("DaVinci Resolve", "Resolve.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("DaVinci Resolve", "Resolve.exe"));

        Assert.Equal("video-editor-oss", AppExpertise.DetectProfileKey("Kdenlive", "kdenlive.exe"));
        Assert.NotEmpty(AppExpertise.RulesFor("Kdenlive", "kdenlive.exe"));
    }

    [Fact]
    public void StepSafetyAndConnectors_VideoDomain()
    {
        Assert.Equal(new Step.AppTool("video", "probe", "path=a.mp4"), Step.Parse("apptool video probe \"path=a.mp4\""));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("video", "probe", "path=a.mp4"), null, null, "CapCut.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("video", "cut_silence", "path=a.mp4 mode=video"), null, null, "Adobe Premiere Pro.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("video", "reframe", "path=a.mp4 aspect=9:16"), null, null, "CapCut.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("video", "capcut_drafts", ""), null, null, "CapCut.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("video", "ae_expr", "bounce"), null, null, "AfterFX.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("video", "ae_render", "project=a.aep comp=Main out=b.mp4"), null, null, "AfterFX.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("video", "resolve_render", ""), null, null, "Resolve.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("video", "trim", "path=a.mp4 overwrite=true"), null, null, "explorer.exe"));

        var emptyHome = Path.Combine(Path.GetTempPath(), "jarvis_vconn_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyHome);
        try
        {
            var connectors = ConnectorCatalog.Discover(emptyHome);
            Assert.Contains(connectors, c => c.Id == "capcut");
            Assert.Contains(connectors, c => c.Id == "after-effects");
            Assert.Contains(connectors, c => c.Id == "premiere-pro");

            Assert.Equal("after-effects", ConnectorCatalog.SuggestForRequest("animate this in after effects", connectors)?.Id);
            Assert.Equal("premiere-pro", ConnectorCatalog.SuggestForRequest("змонтуй таймлайн у прем'єр", connectors)?.Id);
        }
        finally
        {
            try { Directory.Delete(emptyHome, recursive: true); } catch { }
        }
    }
}
