using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Phase2Tests
{
    [Fact]
    public void CronParserValidatesAndComputesNextOccurrence()
    {
        Assert.True(CronParser.IsValid("0 9 * * 1-5"));
        Assert.True(CronParser.IsValid("*/15 * * * *"));
        Assert.True(CronParser.IsValid("30 23 * * 7"));
        Assert.False(CronParser.IsValid("60 9 * * *"));
        Assert.False(CronParser.IsValid("0 24 * * *"));
        Assert.False(CronParser.IsValid("0 9 * *"));
        Assert.False(CronParser.IsValid("bad cron expr"));

        // Friday 2026-12-25 10:00 -> next weekday 09:00 is Monday 2026-12-28 09:00
        var fri = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.FromHours(2));
        var nextWeekday = CronParser.NextOccurrence("0 9 * * 1-5", fri);
        Assert.NotNull(nextWeekday);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(2)), nextWeekday!.Value);

        var next15 = CronParser.NextOccurrence("*/15 * * * *", new DateTimeOffset(2026, 12, 26, 12, 16, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 12, 30, 0, TimeSpan.Zero), next15);
    }

    [Fact]
    public void ScheduleParserHandlesEnglishAndUkrainian()
    {
        var now = new DateTimeOffset(2026, 12, 26, 16, 0, 0, TimeSpan.FromHours(2));

        var t1 = Assert.IsType<ScheduleIntent.Add>(ScheduleParser.TryParse("set a timer for 10 minutes", now));
        Assert.Equal(ScheduleKind.Timer, t1.Kind);
        Assert.Equal(TimeSpan.FromMinutes(10), t1.NextRunLocal - now);

        var t2 = Assert.IsType<ScheduleIntent.Add>(ScheduleParser.TryParse("timer 1 hour 30 min pasta", now));
        Assert.Equal(TimeSpan.FromMinutes(90), t2.NextRunLocal - now);
        Assert.Equal("pasta", t2.Label);

        var tUk = Assert.IsType<ScheduleIntent.Add>(ScheduleParser.TryParse("таймер на 30 секунд чай", now));
        Assert.Equal(TimeSpan.FromSeconds(30), tUk.NextRunLocal - now);
        Assert.Equal("чай", tUk.Label);

        var r1 = Assert.IsType<ScheduleIntent.Add>(ScheduleParser.TryParse("remind me in 20 minutes to check the oven", now));
        Assert.Equal(ScheduleKind.Reminder, r1.Kind);
        Assert.Equal("check the oven", r1.Payload);

        var r2 = Assert.IsType<ScheduleIntent.Add>(ScheduleParser.TryParse("remind me at 18:30 to call mom", now));
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 18, 30, 0, now.Offset), r2.NextRunLocal);
        Assert.Equal("call mom", r2.Payload);

        var rUk = Assert.IsType<ScheduleIntent.Add>(ScheduleParser.TryParse("нагадай о 18:30 подзвонити мамі", now));
        Assert.Equal(ScheduleKind.Reminder, rUk.Kind);
        Assert.Equal("подзвонити мамі", rUk.Payload);

        var a1 = Assert.IsType<ScheduleIntent.Add>(ScheduleParser.TryParse("set an alarm for 7:30 am", now));
        Assert.Equal(ScheduleKind.Alarm, a1.Kind);
        Assert.Equal(new DateTimeOffset(2026, 12, 27, 7, 30, 0, now.Offset), a1.NextRunLocal);

        var aUk = Assert.IsType<ScheduleIntent.Add>(ScheduleParser.TryParse("будильник на 08:00", now));
        Assert.Equal(new DateTimeOffset(2026, 12, 27, 8, 0, 0, now.Offset), aUk.NextRunLocal);

        Assert.IsType<ScheduleIntent.List>(ScheduleParser.TryParse("list timers", now));
        Assert.IsType<ScheduleIntent.List>(ScheduleParser.TryParse("які таймери", now));

        var c1 = Assert.IsType<ScheduleIntent.Cancel>(ScheduleParser.TryParse("cancel timer pasta", now));
        Assert.Equal("pasta", c1.Query);
        var cAll = Assert.IsType<ScheduleIntent.Cancel>(ScheduleParser.TryParse("cancel all timers", now));
        Assert.Equal("", cAll.Query);
    }

    [Fact]
    public void SchedulerStorePersistsAndAdvancesRecurringItems()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jarvis-sched-{Guid.NewGuid():N}.json");
        try
        {
            var store = SchedulerStore.Load(path);
            var t0 = new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);
            store.Add(new ScheduledItem("once1", "tea", ScheduleKind.Timer, ScheduleRecurrence.Once, t0.AddMinutes(-1), 0, null, null, "tea", true, t0));
            store.Add(new ScheduledItem("iv1", "stretch", ScheduleKind.Reminder, ScheduleRecurrence.IntervalMinutes, t0.AddMinutes(-1), 30, null, null, "stretch", true, t0));
            store.Add(new ScheduledItem("daily1", "brief", ScheduleKind.Directive, ScheduleRecurrence.Daily, t0.AddMinutes(-1), 0, "09:00", null, "check weather", true, t0));

            var due = store.PopDue(t0, TimeZoneInfo.Utc);
            Assert.Equal(3, due.Count);

            var reloaded = SchedulerStore.Load(path);
            var remaining = reloaded.Snapshot();
            Assert.Equal(2, remaining.Count);
            Assert.Contains(remaining, i => i.Id == "iv1" && i.NextRunUtc == t0.AddMinutes(30));
            Assert.Contains(remaining, i => i.Id == "daily1" && i.NextRunUtc == t0.AddDays(1));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void TodoParserAndStoreRoundTrip()
    {
        var a1 = Assert.IsType<TodoIntent.Add>(TodoParser.TryParse("add buy milk to my to-do list"));
        Assert.Equal("buy milk", a1.Text);
        var a2 = Assert.IsType<TodoIntent.Add>(TodoParser.TryParse("додай купити молоко в список справ"));
        Assert.Equal("купити молоко", a2.Text);
        var c1 = Assert.IsType<TodoIntent.Complete>(TodoParser.TryParse("mark buy milk done"));
        Assert.Equal("buy milk", c1.Query);
        var r1 = Assert.IsType<TodoIntent.Remove>(TodoParser.TryParse("remove buy milk from tasks"));
        Assert.Equal("buy milk", r1.Query);
        Assert.IsType<TodoIntent.List>(TodoParser.TryParse("show my to-do list"));
        Assert.IsType<TodoIntent.List>(TodoParser.TryParse("список справ"));
        // Must not hijack normal action commands.
        Assert.Null(TodoParser.TryParse("finish painting the horse"));

        var path = Path.Combine(Path.GetTempPath(), $"jarvis-todo-{Guid.NewGuid():N}.json");
        try
        {
            var store = TodoStore.Load(path);
            store.Add("Buy milk");
            store.Add("Email Alex");
            Assert.Equal(1, store.CompleteMatching("milk"));
            Assert.Single(store.OpenItemsForPrompt());

            var reloaded = TodoStore.Load(path);
            Assert.Equal(2, reloaded.Count);
            Assert.Equal(1, reloaded.ClearCompleted());
            Assert.Single(reloaded.Snapshot());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HistoryAndInstructionsStoresPersistAndCap()
    {
        var hPath = Path.Combine(Path.GetTempPath(), $"jarvis-hist-{Guid.NewGuid():N}.json");
        var iPath = Path.Combine(Path.GetTempPath(), $"jarvis-instr-{Guid.NewGuid():N}.txt");
        try
        {
            var hs = HistoryStore.Load(hPath);
            for (int i = 1; i <= HistoryStore.MaxEntries + 5; i++)
                hs.Add(new HistoryEntry(i, $"req {i}", i % 2 == 0 ? $"ans {i}" : null, "App", "done", 1, DateTimeOffset.UtcNow));

            Assert.Equal(HistoryStore.MaxEntries, hs.Count);
            Assert.Equal($"ans {HistoryStore.MaxEntries + 4}", hs.LatestAnswer());

            var h2 = HistoryStore.Load(hPath);
            Assert.Equal(HistoryStore.MaxEntries, h2.Count);
            Assert.Equal($"req {HistoryStore.MaxEntries + 5}", h2.Snapshot(1)[0].Request);

            var ins = InstructionsStore.Load(iPath);
            ins.Save("Always prefer Google Chrome.");
            Assert.Equal("Always prefer Google Chrome.", InstructionsStore.Load(iPath).Get());
        }
        finally
        {
            if (File.Exists(hPath)) File.Delete(hPath);
            if (File.Exists(iPath)) File.Delete(iPath);
        }
    }

    [Fact]
    public void BackgroundBrowserDetectsJsRenderedPages()
    {
        Assert.True(BackgroundBrowser.LooksJsRendered("<html><body><div id=\"root\"></div><script src=\"app.js\"></script></body></html>", ""));
        Assert.True(BackgroundBrowser.LooksJsRendered("<html><script id=\"__NEXT_DATA__\"></script><body>Loading...</body></html>", "Loading..."));
        var longText = new string('a', 200);
        Assert.False(BackgroundBrowser.LooksJsRendered("<html><script></script><body>" + longText + "</body></html>", longText));
    }

    [Fact]
    public void Phase2StepsSafetyAndUtteranceCommands()
    {
        var tm = Assert.IsType<Step.Timer>(Step.Parse("timer 300 \"tea\""));
        Assert.Equal(300, tm.Seconds);
        Assert.Equal("tea", tm.Label);
        Assert.IsType<Verdict.Allow>(Safety.Check(tm, null, null, "chrome.exe"));

        var rem = Assert.IsType<Step.Schedule>(Step.Parse("remind \"09:00\" \"daily\" \"take vitamins\""));
        Assert.False(rem.IsDirective);
        Assert.IsType<Verdict.Allow>(Safety.Check(rem, null, null, "chrome.exe"));

        var schSafe = Assert.IsType<Step.Schedule>(Step.Parse("schedule \"09:00\" \"weekdays\" \"check weather\""));
        Assert.True(schSafe.IsDirective);
        Assert.IsType<Verdict.Allow>(Safety.Check(schSafe, null, null, "chrome.exe"));

        var schRisky = Assert.IsType<Step.Schedule>(Step.Parse("schedule \"09:00\" \"daily\" \"delete old logs\""));
        Assert.IsType<Verdict.Confirm>(Safety.Check(schRisky, null, null, "chrome.exe"));

        Assert.IsType<Step.Unschedule>(Step.Parse("unschedule \"tea\""));
        Assert.IsType<Step.Todo>(Step.Parse("todo add \"buy milk\""));
        Assert.IsType<Step.Todo>(Step.Parse("todo list"));
        Assert.IsType<Step.ReadClipboard>(Step.Parse("clipboard"));

        Assert.Equal("repeat answer", Utterance.SystemCommand("repeat that"));
        Assert.Equal("repeat answer", Utterance.SystemCommand("повтори останню відповідь"));
        Assert.Equal("copy answer", Utterance.SystemCommand("copy last answer"));
        Assert.Equal("copy answer", Utterance.SystemCommand("скопіюй відповідь"));
    }
}
