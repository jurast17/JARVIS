using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Phase45SpeedAndLatencyTests
{
    private static Local Steps(Step s) => Local.One(s);

    [Fact]
    public void VoiceLatencyTracker_EmptyStateAndRingBufferRollover()
    {
        var tracker = new VoiceLatencyTracker();
        Assert.Null(tracker.Latest);
        Assert.Empty(tracker.Snapshot());
        Assert.Equal("LATENCY: awaiting first turn", tracker.FormatLatestLine(false));
        Assert.Equal("ЗАТРИМКА: очікування першого запиту", tracker.FormatLatestLine(true));
        Assert.Equal("no turns recorded yet", tracker.FormatDiagnosticsSummary());

        var baseTime = DateTimeOffset.UtcNow;
        for (int i = 1; i <= 25; i++)
        {
            tracker.Record(new TurnLatencySample(
                baseTime.AddSeconds(i),
                i % 2 == 0 ? "instant" : "antigravity",
                VadEndMs: 240,
                SttMs: i * 10,
                ContextMs: 15,
                LlmTtftMs: i % 2 == 0 ? 0 : 300,
                TtsTtfbMs: 0,
                TotalMs: i * 100,
                PreemptiveHit: i % 5 == 0));
        }

        Assert.Equal(25, tracker.Version);
        var snap = tracker.Snapshot();
        Assert.Equal(VoiceLatencyTracker.Capacity, snap.Count);
        Assert.Equal(600, snap[0].TotalMs);
        Assert.Equal(2500, snap[^1].TotalMs);
        Assert.Equal(2500, tracker.Latest!.TotalMs);

        Assert.True(tracker.UpdateLatestTtsTtfb(123));
        Assert.Equal(123, tracker.Latest!.TtsTtfbMs);
        Assert.False(tracker.UpdateLatestTtsTtfb(999));
        Assert.Equal(123, tracker.Latest!.TtsTtfbMs);

        var stats = tracker.ComputeStats();
        Assert.Equal(20, stats.Count);
        Assert.True(stats.P50TotalMs > 0);
        Assert.True(stats.P95TotalMs >= stats.P50TotalMs);
        Assert.Equal(4, stats.PreemptiveHits);
        Assert.Equal(20, stats.PreemptiveHitRatePct);

        var lineEn = tracker.FormatLatestLine(false);
        Assert.Contains("LATENCY [antigravity]", lineEn);
        Assert.Contains("TOTAL 2500ms", lineEn);
        Assert.Contains("TTS 123ms", lineEn);
        Assert.Contains("⚡", lineEn);

        var lineUk = tracker.FormatLatestLine(true);
        Assert.Contains("ЗАТРИМКА [antigravity]", lineUk);

        var diag = tracker.FormatDiagnosticsSummary();
        Assert.Contains("n=20", diag);
        Assert.Contains("prewarm=20%", diag);
    }

    [Fact]
    public void VoiceLatencyTracker_ClampsNegativeDurations()
    {
        var tracker = new VoiceLatencyTracker();
        tracker.Record(new TurnLatencySample(DateTimeOffset.UtcNow, " ", -5, -10, -2, -1, -3, -40, false));
        var last = tracker.Latest!;
        Assert.Equal("unknown", last.Lane);
        Assert.Equal(0, last.VadEndMs);
        Assert.Equal(0, last.SttMs);
        Assert.Equal(0, last.ContextMs);
        Assert.Equal(0, last.LlmTtftMs);
        Assert.Equal(0, last.TtsTtfbMs);
        Assert.Equal(0, last.TotalMs);
    }

    [Fact]
    public void PreemptivePredictor_ScoresDraftsCorrectly()
    {
        Assert.False(PreemptivePredictor.ScoreDraft("", 500).ShouldPrewarm);
        Assert.False(PreemptivePredictor.ScoreDraft("   ", 500).ShouldPrewarm);
        Assert.False(PreemptivePredictor.ScoreDraft("/snip now", 600).ShouldPrewarm);
        Assert.Equal("slash_command", PreemptivePredictor.ScoreDraft("/bg check mail", 600).Reason);
        Assert.False(PreemptivePredictor.ScoreDraft("hi", 800).ShouldPrewarm);
        Assert.Equal("too_short", PreemptivePredictor.ScoreDraft("open", 800).Reason);

        var weak = PreemptivePredictor.ScoreDraft("hello world", 50);
        Assert.False(weak.ShouldPrewarm);

        var strongEn = PreemptivePredictor.ScoreDraft("open chrome and check weather", 300);
        Assert.True(strongEn.ShouldPrewarm);
        Assert.True(strongEn.Confidence >= PreemptivePredictor.PrewarmThreshold);

        var strongUk = PreemptivePredictor.ScoreDraft("відкрий будь ласка налаштування звуку.", 260);
        Assert.True(strongUk.ShouldPrewarm);
        Assert.Contains("punct", strongUk.Reason);
    }

    [Theory]
    [InlineData("close tab", new[] { "ctrl", "w" })]
    [InlineData("reopen tab", new[] { "ctrl", "shift", "t" })]
    [InlineData("restore tab", new[] { "ctrl", "shift", "t" })]
    [InlineData("refresh", new[] { "f5" })]
    [InlineData("reload", new[] { "f5" })]
    [InlineData("reload page", new[] { "f5" })]
    [InlineData("refresh page", new[] { "f5" })]
    [InlineData("switch window", new[] { "alt", "tab" })]
    [InlineData("alt tab", new[] { "alt", "tab" })]
    [InlineData("show desktop", new[] { "win", "d" })]
    [InlineData("save", new[] { "ctrl", "s" })]
    [InlineData("save file", new[] { "ctrl", "s" })]
    [InlineData("go back", new[] { "alt", "left" })]
    [InlineData("back", new[] { "alt", "left" })]
    [InlineData("go forward", new[] { "alt", "right" })]
    [InlineData("forward", new[] { "alt", "right" })]
    [InlineData("find on page", new[] { "ctrl", "f" })]
    [InlineData("take screenshot", new[] { "win", "shift", "s" })]
    [InlineData("snipping tool", new[] { "win", "shift", "s" })]
    [InlineData("закрий вкладку", new[] { "ctrl", "w" })]
    [InlineData("віднови вкладку", new[] { "ctrl", "shift", "t" })]
    [InlineData("онови сторінку", new[] { "f5" })]
    [InlineData("перезавантаж", new[] { "f5" })]
    [InlineData("перемкни вікно", new[] { "alt", "tab" })]
    [InlineData("покажи робочий стіл", new[] { "win", "d" })]
    [InlineData("збережи", new[] { "ctrl", "s" })]
    [InlineData("збережи файл", new[] { "ctrl", "s" })]
    [InlineData("назад", new[] { "alt", "left" })]
    [InlineData("вперед", new[] { "alt", "right" })]
    [InlineData("пошук на сторінці", new[] { "ctrl", "f" })]
    [InlineData("зроби скріншот", new[] { "win", "shift", "s" })]
    public void Router_MatchesExpandedEnAndUkShortcuts(string spoken, string[] expectedKeys)
    {
        var r = new Router();
        Assert.Equal(Steps(new Step.Key(expectedKeys)), r.Match(spoken, 0));
    }

    [Theory]
    [InlineData("timer for 5 minutes", 300, "")]
    [InlineData("set a timer for 30 seconds", 30, "")]
    [InlineData("set timer 2 min tea", 120, "tea")]
    [InlineData("timer 1 hour for pasta", 3600, "pasta")]
    [InlineData("set a 10 minute timer", 600, "")]
    [InlineData("таймер на 5 хвилин", 300, "")]
    [InlineData("постав таймер на 30 секунд", 30, "")]
    [InlineData("таймер на 1 годину", 3600, "")]
    [InlineData("таймер 2 хв чай", 120, "чай")]
    public void Router_MatchesInstantTimerReflexes(string spoken, int seconds, string label)
    {
        var r = new Router();
        var got = r.Match(spoken, 0);
        var steps = Assert.IsType<Local.Steps>(got);
        var timer = Assert.IsType<Step.Timer>(Assert.Single(steps.Items));
        Assert.Equal(seconds, timer.Seconds);
        Assert.Equal(label, timer.Label);
    }

    [Fact]
    public void Router_RejectsOutOfRangeTimers()
    {
        var r = new Router();
        Assert.Null(r.Match("timer for 0 seconds", 0));
        Assert.Null(r.Match("timer for 25 hours", 0));
        Assert.Null(r.Match("таймер на 0 хвилин", 0));
        Assert.Null(r.Match("таймер на 30 годин", 0));
    }

    [Theory]
    [InlineData("time", "time")]
    [InlineData("what time is it", "time")]
    [InlineData("what's the time", "time")]
    [InlineData("час", "time")]
    [InlineData("котра година", "time")]
    [InlineData("date", "date")]
    [InlineData("today's date", "date")]
    [InlineData("дата", "date")]
    [InlineData("яка дата", "date")]
    public void Router_MatchesInstantTimeAndDateReflexes(string spoken, string expectedCmd)
    {
        var r = new Router();
        Assert.Equal(Steps(new Step.SystemControl(expectedCmd)), r.Match(spoken, 0));
    }
}
