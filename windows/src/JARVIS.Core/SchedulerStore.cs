using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public enum ScheduleKind { Timer, Alarm, Reminder, Directive }

public enum ScheduleRecurrence { Once, Daily, Weekdays, IntervalMinutes, Cron }

public sealed record ScheduledItem(
    string Id,
    string Label,
    ScheduleKind Kind,
    ScheduleRecurrence Recurrence,
    DateTimeOffset NextRunUtc,
    int IntervalMinutes,
    string? TimeOfDay,
    string? CronExpr,
    string Payload,
    bool Enabled,
    DateTimeOffset CreatedAtUtc);

/// <summary>Zero-dependency 5-field cron evaluator (minute hour dayOfMonth month dayOfWeek; 0 and 7 are Sunday).</summary>
public static class CronParser
{
    public static bool IsValid(string? expr) => TryParse(expr, out _);

    public static DateTimeOffset? NextOccurrence(string? expr, DateTimeOffset afterLocal)
    {
        if (!TryParse(expr, out var spec)) return null;
        var cur = new DateTimeOffset(afterLocal.Year, afterLocal.Month, afterLocal.Day, afterLocal.Hour, afterLocal.Minute, 0, afterLocal.Offset).AddMinutes(1);
        var limit = cur.AddDays(366);

        while (cur <= limit)
        {
            if (!spec.Months.Contains(cur.Month))
            {
                var nextMonth = new DateTime(cur.Year, cur.Month, 1).AddMonths(1);
                cur = new DateTimeOffset(nextMonth.Year, nextMonth.Month, 1, 0, 0, 0, cur.Offset);
                continue;
            }
            if (!spec.DaysOfMonth.Contains(cur.Day) || !spec.DaysOfWeek.Contains((int)cur.DayOfWeek))
            {
                cur = new DateTimeOffset(cur.Year, cur.Month, cur.Day, 0, 0, 0, cur.Offset).AddDays(1);
                continue;
            }
            if (!spec.Hours.Contains(cur.Hour))
            {
                cur = new DateTimeOffset(cur.Year, cur.Month, cur.Day, cur.Hour, 0, 0, cur.Offset).AddHours(1);
                continue;
            }
            if (spec.Minutes.Contains(cur.Minute))
                return cur;
            cur = cur.AddMinutes(1);
        }
        return null;
    }

    private sealed record CronSpec(HashSet<int> Minutes, HashSet<int> Hours, HashSet<int> DaysOfMonth, HashSet<int> Months, HashSet<int> DaysOfWeek);

    private static bool TryParse(string? expr, out CronSpec spec)
    {
        spec = null!;
        if (string.IsNullOrWhiteSpace(expr)) return false;
        var fields = expr.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) return false;
        if (!ParseField(fields[0], 0, 59, false, out var min)) return false;
        if (!ParseField(fields[1], 0, 23, false, out var hr)) return false;
        if (!ParseField(fields[2], 1, 31, false, out var dom)) return false;
        if (!ParseField(fields[3], 1, 12, false, out var mon)) return false;
        if (!ParseField(fields[4], 0, 7, true, out var dow)) return false;
        spec = new CronSpec(min, hr, dom, mon, dow);
        return true;
    }

    private static bool ParseField(string field, int min, int max, bool isDow, out HashSet<int> values)
    {
        values = new HashSet<int>();
        foreach (var rawPart in field.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Trim();
            int step = 1;
            var slash = part.IndexOf('/');
            if (slash >= 0)
            {
                if (!int.TryParse(part[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step <= 0)
                    return false;
                part = part[..slash];
            }

            int lo, hi;
            if (part == "*")
            {
                lo = min;
                hi = max;
            }
            else if (part.Contains('-'))
            {
                var bounds = part.Split('-');
                if (bounds.Length != 2
                    || !int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out lo)
                    || !int.TryParse(bounds[1], NumberStyles.None, CultureInfo.InvariantCulture, out hi))
                    return false;
                if (lo < min || hi > max || lo > hi) return false;
            }
            else
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out lo))
                    return false;
                if (lo < min || lo > max) return false;
                hi = slash >= 0 ? max : lo;
            }

            for (int v = lo; v <= hi; v += step)
                values.Add(isDow && v == 7 ? 0 : v);
        }
        return values.Count > 0;
    }
}

public abstract record ScheduleIntent
{
    public sealed record Add(
        ScheduleKind Kind,
        ScheduleRecurrence Recurrence,
        DateTimeOffset NextRunLocal,
        int IntervalMinutes,
        string? TimeOfDay,
        string? CronExpr,
        string Label,
        string Payload) : ScheduleIntent;

    public sealed record List : ScheduleIntent;
    public sealed record Cancel(string Query) : ScheduleIntent;
}

/// <summary>Zero-LLM EN + UA parser for instant timers, alarms, and reminders.</summary>
public static class ScheduleParser
{
    private const RegexOptions RxOpts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private static readonly Regex ListRx = new(
        @"^(?:(?:list|show)(?: my| all)? (?:timers?|alarms?|reminders?|schedules?)|what (?:timers?|alarms?|reminders?) do i have|my (?:timers?|alarms?|reminders?|schedules?)|(?:які|мої|список) (?:таймери|таймерів|будильники|будильників|нагадування|нагадувань|розклад))$",
        RxOpts);

    private static readonly Regex CancelRx = new(
        @"^(?:cancel|stop|delete|remove|turn off|disable|скасуй|зупини|видали|вимкни)\s+(?:all\s+|the\s+|my\s+|усі\s+|всі\s+)?(?:timers?|alarms?|reminders?|schedules?|таймер(?:и)?|будильник(?:и)?|нагадування)(?:\s+(?:for|called|named|на|про)?\s*(.+))?$",
        RxOpts);

    private static readonly Regex TimerPrefixRx = new(
        @"^(?:(?:set|start|create|add)\s+)?(?:a\s+)?(?:timer|countdown)(?:\s+(?:for|of))?\s+(.+)$|^(?:(?:постав|запусти|створи|увімкни)\s+)?таймер(?:\s+на)?\s+(.+)$",
        RxOpts);

    private static readonly Regex RemindInRx = new(
        @"^(?:remind me\s+in|set (?:a )?reminder\s+in)\s+(.+?)\s+(?:to|that|about|for)\s+(.+)$|^(?:нагадай(?:\s+мені)?\s+через)\s+(.+?)\s+(?:про\s+те\s+що|що|про)?\s*(.+)$",
        RxOpts);

    private static readonly Regex RemindAtRx = new(
        @"^(?:remind me\s+at|set (?:a )?reminder\s+(?:at|for))\s+([0-9]{1,2}(?::[0-9]{2})?\s*(?:am|pm)?)\s+(?:to|that|about|for)\s+(.+)$|^(?:нагадай(?:\s+мені)?\s+(?:о|об|на))\s+([0-9]{1,2}:[0-9]{2})\s+(.+)$",
        RxOpts);

    private static readonly Regex AlarmRx = new(
        @"^(?:(?:set|add|create)\s+)?(?:an\s+)?alarm(?:\s+(?:for|at))?\s+([0-9]{1,2}(?::[0-9]{2})?\s*(?:am|pm)?)(?:\s+(?:for|called|label)?\s*(.*))?$|^(?:(?:постав|встанови|створи)\s+)?будильник(?:\s+(?:на|о|об))?\s+([0-9]{1,2}:[0-9]{2})(?:\s+(.*))?$",
        RxOpts);

    private static readonly Regex DurChunkRx = new(
        @"([0-9]+)\s*(hours?|hrs?|h|годин[иу]?|год|minutes?|mins?|m|хвилин[иу]?|хв|seconds?|secs?|s|секунд[иу]?|сек)(?![a-zа-яіїєґ])",
        RxOpts);

    private static readonly Regex TimeOfDayRx = new(
        @"^([0-9]{1,2})(?::([0-9]{2}))?\s*(am|pm)?$",
        RxOpts);

    public static ScheduleIntent? TryParse(string raw, DateTimeOffset nowLocal)
    {
        var text = Utterance.Core(raw).Trim();
        if (text.Length == 0) return null;

        if (ListRx.IsMatch(text))
            return new ScheduleIntent.List();

        var cancel = CancelRx.Match(text);
        if (cancel.Success)
        {
            var q = cancel.Groups[1].Value.Trim();
            if (string.Equals(q, "all", StringComparison.OrdinalIgnoreCase)) q = "";
            return new ScheduleIntent.Cancel(q);
        }

        var remIn = RemindInRx.Match(text);
        if (remIn.Success)
        {
            var durText = remIn.Groups[1].Success ? remIn.Groups[1].Value : remIn.Groups[3].Value;
            var payload = (remIn.Groups[2].Success ? remIn.Groups[2].Value : remIn.Groups[4].Value).Trim();
            if (TryParseDuration(durText, out var span, out _) && payload.Length > 0)
            {
                return new ScheduleIntent.Add(
                    ScheduleKind.Reminder, ScheduleRecurrence.Once, nowLocal + span, 0, null, null,
                    Text.Prefix(payload, 80), payload);
            }
        }

        var remAt = RemindAtRx.Match(text);
        if (remAt.Success)
        {
            var timeText = remAt.Groups[1].Success ? remAt.Groups[1].Value : remAt.Groups[3].Value;
            var payload = (remAt.Groups[2].Success ? remAt.Groups[2].Value : remAt.Groups[4].Value).Trim();
            if (TryParseTimeOfDay(timeText, out var tod) && payload.Length > 0)
            {
                var next = NextTimeOfDay(nowLocal, tod);
                return new ScheduleIntent.Add(
                    ScheduleKind.Reminder, ScheduleRecurrence.Once, next, 0,
                    $"{tod.Hours:00}:{tod.Minutes:00}", null,
                    Text.Prefix(payload, 80), payload);
            }
        }

        var alarm = AlarmRx.Match(text);
        if (alarm.Success)
        {
            var timeText = alarm.Groups[1].Success ? alarm.Groups[1].Value : alarm.Groups[3].Value;
            var labelRaw = (alarm.Groups[2].Success ? alarm.Groups[2].Value : alarm.Groups[4].Value).Trim();
            if (TryParseTimeOfDay(timeText, out var tod))
            {
                var next = NextTimeOfDay(nowLocal, tod);
                var fmt = $"{tod.Hours:00}:{tod.Minutes:00}";
                var label = labelRaw.Length > 0 ? Text.Prefix(labelRaw, 80) : $"Alarm {fmt}";
                return new ScheduleIntent.Add(
                    ScheduleKind.Alarm, ScheduleRecurrence.Once, next, 0, fmt, null, label, label);
            }
        }

        var timer = TimerPrefixRx.Match(text);
        if (timer.Success)
        {
            var body = (timer.Groups[1].Success ? timer.Groups[1].Value : timer.Groups[2].Value).Trim();
            if (TryParseDuration(body, out var span, out var leftover))
            {
                var label = Regex.Replace(leftover, @"^(?:for|called|named|to|для|на)\s+", "", RxOpts).Trim();
                if (label.Length == 0) label = $"Timer ({FormatDuration(span)})";
                return new ScheduleIntent.Add(
                    ScheduleKind.Timer, ScheduleRecurrence.Once, nowLocal + span, 0, null, null,
                    Text.Prefix(label, 80), label);
            }
        }

        return null;
    }

    public static bool TryParseDuration(string text, out TimeSpan duration, out string leftover)
    {
        duration = TimeSpan.Zero;
        leftover = text;
        var matches = DurChunkRx.Matches(text);
        if (matches.Count == 0) return false;

        long totalSeconds = 0;
        var lastEnd = 0;
        foreach (Match m in matches)
        {
            if (!long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var num) || num <= 0)
                return false;
            var unit = m.Groups[2].Value.ToLowerInvariant();
            if (unit.StartsWith('h') || unit.StartsWith("год", StringComparison.Ordinal))
                totalSeconds += num * 3600;
            else if (unit.StartsWith('m') || unit.StartsWith("хв", StringComparison.Ordinal))
                totalSeconds += num * 60;
            else
                totalSeconds += num;
            if (m.Index + m.Length > lastEnd) lastEnd = m.Index + m.Length;
        }
        if (totalSeconds <= 0 || totalSeconds > 86400 * 7) return false;
        duration = TimeSpan.FromSeconds(totalSeconds);
        leftover = text[lastEnd..].Trim();
        return true;
    }

    public static bool TryParseTimeOfDay(string text, out TimeSpan tod)
    {
        tod = TimeSpan.Zero;
        var m = TimeOfDayRx.Match((text ?? "").Trim());
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hour)) return false;
        var min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        var ampm = m.Groups[3].Value.ToLowerInvariant();
        if (min is < 0 or > 59) return false;
        if (ampm.Length > 0)
        {
            if (hour is < 1 or > 12) return false;
            if (ampm == "pm" && hour < 12) hour += 12;
            if (ampm == "am" && hour == 12) hour = 0;
        }
        else if (hour is < 0 or > 23)
        {
            return false;
        }
        tod = new TimeSpan(hour, min, 0);
        return true;
    }

    public static DateTimeOffset NextTimeOfDay(DateTimeOffset nowLocal, TimeSpan tod, bool weekdaysOnly = false)
    {
        var candidate = new DateTimeOffset(nowLocal.Year, nowLocal.Month, nowLocal.Day, tod.Hours, tod.Minutes, 0, nowLocal.Offset);
        if (candidate <= nowLocal) candidate = candidate.AddDays(1);
        if (weekdaysOnly)
        {
            while (candidate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                candidate = candidate.AddDays(1);
        }
        return candidate;
    }

    public static string FormatDuration(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
            return ts.Minutes > 0 ? $"{(int)ts.TotalHours}h {ts.Minutes}m" : $"{(int)ts.TotalHours}h";
        if (ts.TotalMinutes >= 1)
            return ts.Seconds > 0 ? $"{(int)ts.TotalMinutes}m {ts.Seconds}s" : $"{(int)ts.TotalMinutes}m";
        return $"{Math.Max(1, (int)Math.Round(ts.TotalSeconds))}s";
    }
}

/// <summary>Persistent thread-safe store for timers, alarms, reminders, and recurring scheduled directives.</summary>
public sealed class SchedulerStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object gate = new();
    private readonly List<ScheduledItem> items = new();

    public string? FilePath { get; }
    public int Version { get; private set; }
    public int Count { get { lock (gate) return items.Count; } }

    public SchedulerStore(string? path = null)
    {
        FilePath = path;
    }

    public static SchedulerStore Load(string path)
    {
        var store = new SchedulerStore(path);
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<List<ScheduledItem>>(File.ReadAllText(path), JsonOptions);
                if (loaded is not null)
                {
                    foreach (var it in loaded)
                        if (it is not null && !string.IsNullOrWhiteSpace(it.Id))
                            store.items.Add(it);
                }
            }
        }
        catch
        {
            store.items.Clear();
        }
        return store;
    }

    public ScheduledItem Add(ScheduledItem item)
    {
        lock (gate)
        {
            items.Add(item);
            Version++;
            SaveLocked();
            return item;
        }
    }

    public bool Remove(string id)
    {
        lock (gate)
        {
            var removed = items.RemoveAll(i => string.Equals(i.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) { Version++; SaveLocked(); }
            return removed;
        }
    }

    public int CancelMatching(string query)
    {
        var q = (query ?? "").Trim();
        lock (gate)
        {
            int removed;
            if (q.Length == 0 || string.Equals(q, "all", StringComparison.OrdinalIgnoreCase))
            {
                removed = items.RemoveAll(i => i.Kind is ScheduleKind.Timer or ScheduleKind.Alarm or ScheduleKind.Reminder);
            }
            else
            {
                removed = items.RemoveAll(i =>
                    i.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || i.Payload.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || i.Kind.ToString().Contains(q, StringComparison.OrdinalIgnoreCase));
            }
            if (removed > 0) { Version++; SaveLocked(); }
            return removed;
        }
    }

    public bool SetEnabled(string id, bool enabled)
    {
        lock (gate)
        {
            var idx = items.FindIndex(i => string.Equals(i.Id, id, StringComparison.Ordinal));
            if (idx < 0) return false;
            items[idx] = items[idx] with { Enabled = enabled };
            Version++;
            SaveLocked();
            return true;
        }
    }

    public IReadOnlyList<ScheduledItem> Snapshot()
    {
        lock (gate)
            return items.OrderBy(i => i.NextRunUtc).ToList();
    }

    /// <summary>Returns all enabled items due at or before <paramref name="nowUtc"/>, removing one-shot items and advancing recurring ones.</summary>
    public IReadOnlyList<ScheduledItem> PopDue(DateTimeOffset nowUtc, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        var due = new List<ScheduledItem>();
        lock (gate)
        {
            bool changed = false;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var it = items[i];
                if (!it.Enabled || it.NextRunUtc > nowUtc) continue;
                due.Add(it);
                changed = true;

                if (it.Recurrence == ScheduleRecurrence.Once)
                {
                    items.RemoveAt(i);
                }
                else
                {
                    var next = ComputeNextRun(it, nowUtc, tz);
                    if (next is { } nextUtc)
                        items[i] = it with { NextRunUtc = nextUtc };
                    else
                        items.RemoveAt(i);
                }
            }
            if (changed) { Version++; SaveLocked(); }
        }
        due.Reverse();
        return due;
    }

    public static DateTimeOffset? ComputeNextRun(ScheduledItem item, DateTimeOffset afterUtc, TimeZoneInfo tz)
    {
        var afterLocal = TimeZoneInfo.ConvertTime(afterUtc, tz);
        switch (item.Recurrence)
        {
            case ScheduleRecurrence.IntervalMinutes:
            {
                var mins = Math.Max(1, item.IntervalMinutes);
                return afterUtc.AddMinutes(mins);
            }
            case ScheduleRecurrence.Daily:
            case ScheduleRecurrence.Weekdays:
            {
                if (!ScheduleParser.TryParseTimeOfDay(item.TimeOfDay ?? "09:00", out var tod))
                    tod = new TimeSpan(9, 0, 0);
                var nextLocal = ScheduleParser.NextTimeOfDay(afterLocal, tod, weekdaysOnly: item.Recurrence == ScheduleRecurrence.Weekdays);
                return nextLocal.ToUniversalTime();
            }
            case ScheduleRecurrence.Cron:
            {
                var nextLocal = CronParser.NextOccurrence(item.CronExpr, afterLocal);
                return nextLocal?.ToUniversalTime();
            }
            default:
                return null;
        }
    }

    private void SaveLocked()
    {
        if (string.IsNullOrWhiteSpace(FilePath)) return;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOptions));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}
