using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class Phase2AudioVisualTests
{
    [Fact]
    public void MeetingSessionBufferMergesSearchesAndFormatsMarkdown()
    {
        var buf = new MeetingSessionBuffer();
        var t0 = DateTimeOffset.UtcNow;
        buf.Start("Design Sync");
        Assert.True(buf.IsActive);

        buf.AddSegment("System", "We need to finish the PCB review", t0);
        buf.AddSegment("System", "by Friday deadline.", t0.AddSeconds(3));
        Assert.Equal(1, buf.Count);

        buf.AddSegment("You", "I will send the updated BOM tomorrow.", t0.AddSeconds(10));
        Assert.Equal(2, buf.Count);

        var hits = buf.Search("PCB");
        Assert.Single(hits);

        var actions = MeetingNotesFormatter.ExtractActionItemCandidates(buf.Snapshot());
        Assert.Equal(2, actions.Count);

        var md = MeetingNotesFormatter.BuildMarkdown("Design Sync", t0.LocalDateTime, buf.Snapshot(), "Quick sync summary.", actions);
        Assert.Contains("# Design Sync", md);
        Assert.Contains("## Action Items", md);
        Assert.Contains("- [ ]", md);
        Assert.Contains("**System:**", md);
        Assert.Contains("**You:**", md);

        buf.Stop();
        Assert.False(buf.IsActive);
        buf.Clear();
        Assert.Equal(0, buf.Count);
    }

    [Fact]
    public void TimelinePrivacyBlocksSensitiveWindowsAndNormalizesOcr()
    {
        Assert.True(TimelinePrivacy.IsSensitiveWindow("Bitwarden.exe", "Vault"));
        Assert.True(TimelinePrivacy.IsSensitiveWindow("msedge.exe", "Docs — [InPrivate]"));
        Assert.True(TimelinePrivacy.IsSensitiveWindow("chrome.exe", "New Tab - Incognito"));
        Assert.True(TimelinePrivacy.IsSensitiveWindow("chrome.exe", "Нова вкладка — Приватний перегляд"));
        Assert.False(TimelinePrivacy.IsSensitiveWindow("code.exe", "Engine.cs - JARVIS"));

        var norm = TimelinePrivacy.NormalizeOcr(new[] { "a", "Hello", "hello", "World", "  " });
        Assert.Equal("Hello\nWorld", norm);

        Assert.Equal(TimeSpan.FromHours(24), TimelinePrivacy.RetentionSpan("24h"));
        Assert.Equal(TimeSpan.FromHours(72), TimelinePrivacy.RetentionSpan("72h"));
        Assert.Equal(TimeSpan.FromDays(7), TimelinePrivacy.RetentionSpan("7d"));
    }

    [Fact]
    public void ScreenTranslationFiltersPromptsAndParsesCleanly()
    {
        Assert.True(ScreenTranslation.NeedsTranslation("Settings Menu", "uk"));
        Assert.False(ScreenTranslation.NeedsTranslation("Налаштування меню", "uk"));
        Assert.True(ScreenTranslation.NeedsTranslation("Перевірити пошту", "en"));
        Assert.False(ScreenTranslation.NeedsTranslation("Check email", "en"));
        Assert.False(ScreenTranslation.NeedsTranslation("12345", "uk"));

        var blocks = new[]
        {
            new OcrTextBlock(1, "File", new RectD(10, 10, 40, 20)),
            new OcrTextBlock(2, "Save As", new RectD(10, 40, 80, 20)),
        };
        var prompt = ScreenTranslation.BuildTranslationPrompt(blocks, "uk");
        Assert.Contains("Ukrainian", prompt);
        Assert.Contains("1|File", prompt);
        Assert.Contains("2|Save As", prompt);

        var parsed = ScreenTranslation.ParseTranslationLines("```\n1|Файл\nignore prose line\n2|Зберегти як\n```", blocks);
        Assert.Equal(2, parsed.Count);
        Assert.Equal("Файл", parsed[0].Translated);
        Assert.Equal("Зберегти як", parsed[1].Translated);
    }

    [Fact]
    public void Phase2HotkeysAndSafetyRulesWork()
    {
        Assert.NotEmpty(Desktop.SnipCombos);
        Assert.Equal("alt+shift+s", Desktop.SnipCombo("unknown").Id);
        Assert.NotEmpty(Desktop.RadialCombos);
        Assert.Equal("alt+shift+r", Desktop.RadialCombo("unknown").Id);

        var mStart = Assert.IsType<Step.AppTool>(Step.Parse("apptool meeting start \"title=Standup\""));
        Assert.IsType<Verdict.Allow>(Safety.Check(mStart, null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("meeting", "clear", ""), null, null, "explorer.exe"));

        var tlSearch = Assert.IsType<Step.AppTool>(Step.Parse("apptool timeline search \"query=kicad\""));
        Assert.IsType<Verdict.Allow>(Safety.Check(tlSearch, null, null, "explorer.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("timeline", "clear", ""), null, null, "explorer.exe"));

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("translate", "window", "target=uk"), null, null, "chrome.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("subtitles", "start", ""), null, null, "explorer.exe"));
    }
}
