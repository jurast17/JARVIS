using System.Text.RegularExpressions;

namespace JARVIS.Core;

public enum MissionLane { Foreground, Background }
public enum MissionState { Queued, Running, Paused, Completed, Failed, Cancelled }
public enum MissionStepState { Pending, Active, Done, Failed }

public sealed record MissionStepItem(int Index, string Label, MissionStepState State);

public sealed record MissionSnapshot(
    int Id,
    string Title,
    MissionLane Lane,
    MissionState State,
    string StatusLine,
    int StepCount,
    IReadOnlyList<MissionStepItem> Checklist,
    DateTimeOffset StartedUtc,
    DateTimeOffset? FinishedUtc);

/// <summary>
/// Parses numbered plan notes (e.g. <c>plan: 1 open app, 2 search item, 3 export file</c>)
/// into structured step checklists for the live Mission Control HUD.
/// </summary>
public static class MissionPlanParser
{
    private static readonly Regex PlanPrefixRx = new(
        @"^(?:plan|steps|checklist)\s*:\s*(.+)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex NumberedSplitRx = new(
        @"(?:^|[,;\n]\s*|\s+)(?:\d{1,2})[.)]\s+|(?:^|[,;\n]\s*)(?:\d{1,2})\s+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyList<string> ParsePlanNote(string? noteText)
    {
        if (string.IsNullOrWhiteSpace(noteText)) return Array.Empty<string>();
        var trimmed = noteText.Trim();
        var pm = PlanPrefixRx.Match(trimmed);
        if (!pm.Success) return Array.Empty<string>();

        var body = pm.Groups[1].Value.Trim();
        if (body.Length == 0) return Array.Empty<string>();

        var matches = NumberedSplitRx.Matches(body);
        if (matches.Count < 2) return Array.Empty<string>();

        var steps = new List<string>(Math.Min(12, matches.Count));
        for (int i = 0; i < matches.Count && steps.Count < 12; i++)
        {
            var start = matches[i].Index + matches[i].Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : body.Length;
            if (end <= start) continue;
            var label = body[start..end].Trim(' ', ',', ';', '\r', '\n', '.');
            if (label.Length == 0) continue;
            steps.Add(Core.Text.Prefix(label, 80));
        }
        return steps.Count >= 2 ? steps : Array.Empty<string>();
    }
}

/// <summary>
/// Classifies whether an incoming directive can execute concurrently on a headless background worker
/// without stealing the mouse cursor, keyboard focus, or active window.
/// </summary>
public static class BackgroundTaskClassifier
{
    private static readonly Regex ExplicitBgRx = new(
        @"(?i)\b(in the background|in background|silently|without stealing focus|background browser|off[- ]?screen)\b|у\s+фоні|в\s+фоні|фоново|тихо",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ForegroundGuiRx = new(
        @"(?i)\b(click|tap|double[- ]?click|right[- ]?click|draw|paint|sketch|highlight|circle|underline|annotate|drag|scroll|zoom|watch\s+this|watch\s+my|record\s+workflow|record\s+routine|play\s+game|move\s+cursor|press\s+key|hold\s+key|type\s+into|open\s+on\s+screen)\b|намалюй|клікн|натисн|підсвіт|обвед|підкресл|прокрут|запиши\s+сценарій",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex BgIntentRx = new(
        @"(?i)\b(weather|forecast|temperature|rain|lookup|search\s+the\s+web|google\s+for|fetch\s+https?://|knowledge|rag|search\s+my\s+(documents|notes|files|vault)|clipboard\s+(history|list|search)|git\s+(status|diff|log)|folder\s+summary|find\s+duplicates|duplicate\s+files|organize\s+(my\s+)?(downloads|desktop|folder)|bulk\s+rename|zip\s+(up|folder|create)|compress\s+video|convert\s+video|reframe\s+video|cut\s+silence|ffmpeg|docx|xlsx|pptx|spreadsheet|gmail|email|inbox|calendar|meeting|telegram|notion|youtube\s+transcript|google\s+drive|github|undo\s+(last|revert)|background\s+browser|headless\s+browser)\b|погода|прогноз\s+погоди|пошукай\s+у\s+файлах|знайди\s+дублікат|організуй\s+завантаження|статус\s+git|історі[яю]\s+буфера|пошт|календар|телеграм|скасуй\s+останню\s+зміну",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsExplicitBackground(string? request) =>
        !string.IsNullOrWhiteSpace(request) && ExplicitBgRx.IsMatch(request);

    public static bool CanRunInBackground(string? request)
    {
        if (string.IsNullOrWhiteSpace(request)) return false;
        var hasGui = ForegroundGuiRx.IsMatch(request);
        if (hasGui) return false;
        if (IsExplicitBackground(request)) return true;
        return BgIntentRx.IsMatch(request);
    }
}

/// <summary>
/// Thread-safe tracker for the active foreground mission, up to 3 concurrent background workers,
/// their live parsed step checklists, and recent completed mission history.
/// </summary>
public sealed class MissionTracker
{
    private const int MaxRecent = 12;
    private readonly object gate = new();
    private readonly Dictionary<int, MissionEntry> active = new();
    private readonly List<MissionSnapshot> recent = new();
    private int version;

    private sealed class MissionEntry
    {
        public int Id;
        public string Title = "";
        public MissionLane Lane;
        public MissionState State = MissionState.Running;
        public string StatusLine = "";
        public int StepCount;
        public List<MissionStepItem> Checklist = new();
        public DateTimeOffset StartedUtc;
    }

    public int Version { get { lock (gate) return version; } }

    public int ActiveBackgroundCount
    {
        get { lock (gate) return active.Values.Count(m => m.Lane == MissionLane.Background); }
    }

    public int ActiveCount
    {
        get { lock (gate) return active.Count; }
    }

    public void Start(int id, string title, MissionLane lane)
    {
        var cleanTitle = Core.Text.Prefix((title ?? "").Trim(), 90);
        lock (gate)
        {
            active[id] = new MissionEntry
            {
                Id = id,
                Title = cleanTitle.Length == 0 ? $"Mission #{id}" : cleanTitle,
                Lane = lane,
                State = MissionState.Running,
                StatusLine = lane == MissionLane.Background ? "Starting background worker..." : "Starting...",
                StartedUtc = DateTimeOffset.UtcNow,
            };
            version++;
        }
    }

    public void SetStatus(int id, string status, int? stepCount = null)
    {
        lock (gate)
        {
            if (!active.TryGetValue(id, out var m)) return;
            var clean = Core.Text.Prefix((status ?? "").Trim(), 120);
            if (m.StatusLine == clean && (stepCount is null || m.StepCount == stepCount.Value)) return;
            m.StatusLine = clean;
            if (stepCount is { } sc) m.StepCount = sc;
            version++;
        }
    }

    public void SetPlan(int id, IReadOnlyList<string> labels)
    {
        if (labels.Count == 0) return;
        lock (gate)
        {
            if (!active.TryGetValue(id, out var m)) return;
            m.Checklist = labels
                .Select((lbl, idx) => new MissionStepItem(
                    idx + 1,
                    Core.Text.Prefix(lbl.Trim(), 80),
                    idx == 0 ? MissionStepState.Active : MissionStepState.Pending))
                .ToList();
            version++;
        }
    }

    public void AdvanceChecklist(int id)
    {
        lock (gate)
        {
            if (!active.TryGetValue(id, out var m) || m.Checklist.Count == 0) return;
            var activeIdx = m.Checklist.FindIndex(s => s.State == MissionStepState.Active);
            if (activeIdx >= 0)
            {
                m.Checklist[activeIdx] = m.Checklist[activeIdx] with { State = MissionStepState.Done };
                if (activeIdx + 1 < m.Checklist.Count)
                    m.Checklist[activeIdx + 1] = m.Checklist[activeIdx + 1] with { State = MissionStepState.Active };
                version++;
            }
            else
            {
                var pendingIdx = m.Checklist.FindIndex(s => s.State == MissionStepState.Pending);
                if (pendingIdx >= 0)
                {
                    m.Checklist[pendingIdx] = m.Checklist[pendingIdx] with { State = MissionStepState.Active };
                    version++;
                }
            }
        }
    }

    public void SetState(int id, MissionState state, string? statusLine = null)
    {
        lock (gate)
        {
            if (!active.TryGetValue(id, out var m)) return;
            m.State = state;
            if (!string.IsNullOrWhiteSpace(statusLine))
                m.StatusLine = Core.Text.Prefix(statusLine.Trim(), 120);

            if (state is MissionState.Completed or MissionState.Failed or MissionState.Cancelled)
            {
                if (state == MissionState.Completed)
                {
                    for (int i = 0; i < m.Checklist.Count; i++)
                        m.Checklist[i] = m.Checklist[i] with { State = MissionStepState.Done };
                }
                else if (state == MissionState.Failed)
                {
                    var activeIdx = m.Checklist.FindIndex(s => s.State == MissionStepState.Active);
                    if (activeIdx >= 0)
                        m.Checklist[activeIdx] = m.Checklist[activeIdx] with { State = MissionStepState.Failed };
                }
                var snap = ToSnapshot(m, DateTimeOffset.UtcNow);
                active.Remove(id);
                recent.Insert(0, snap);
                if (recent.Count > MaxRecent) recent.RemoveAt(recent.Count - 1);
            }
            version++;
        }
    }

    public IReadOnlyList<MissionSnapshot> SnapshotActive()
    {
        lock (gate)
        {
            return active.Values
                .OrderBy(m => m.Lane)
                .ThenBy(m => m.StartedUtc)
                .Select(m => ToSnapshot(m, null))
                .ToList();
        }
    }

    public IReadOnlyList<MissionSnapshot> SnapshotRecent(int max = 8)
    {
        lock (gate) return recent.Take(Math.Clamp(max, 1, MaxRecent)).ToList();
    }

    private static MissionSnapshot ToSnapshot(MissionEntry m, DateTimeOffset? finished) =>
        new(m.Id, m.Title, m.Lane, m.State, m.StatusLine, m.StepCount, m.Checklist.ToList(), m.StartedUtc, finished);
}
