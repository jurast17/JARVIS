using System.Text;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public sealed record DisplayMonitor(int Index, bool Primary, RectD Bounds, RectD WorkArea, string Position);

public sealed record MonitorWindow(int MonitorIndex, string App, string Title, bool Active);

/// <summary>
/// Pure multi-monitor layout labeling, compact prompt summary builder (returns null on single-monitor setups),
/// and bilingual focus-return intent detector.
/// </summary>
public static class MonitorLayout
{
    private static readonly Regex FocusReturnRx = new(
        @"(?i)\b(bring me (right )?back|return( my)? focus|switch( me)? back|back to what i was doing|back here when (you're |you are )?done)\b|поверни(\s+мене)?\s+назад|поверни\s+фокус|потім\s+повернись",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool WantsFocusReturn(string? request) =>
        !string.IsNullOrWhiteSpace(request) && FocusReturnRx.IsMatch(request);

    public static IReadOnlyList<DisplayMonitor> AssignPositions(IReadOnlyList<DisplayMonitor> raw)
    {
        if (raw.Count == 0) return Array.Empty<DisplayMonitor>();
        var sorted = raw
            .OrderByDescending(m => m.Primary)
            .ThenBy(m => m.Bounds.X)
            .ThenBy(m => m.Bounds.Y)
            .ToList();

        var primary = sorted.FirstOrDefault(m => m.Primary) ?? sorted[0];
        var pCx = primary.Bounds.X + primary.Bounds.Width * 0.5;
        var pCy = primary.Bounds.Y + primary.Bounds.Height * 0.5;

        var result = new List<DisplayMonitor>(sorted.Count);
        for (int i = 0; i < sorted.Count; i++)
        {
            var m = sorted[i];
            string pos;
            if (m.Primary) pos = "Primary";
            else
            {
                var cx = m.Bounds.X + m.Bounds.Width * 0.5;
                var cy = m.Bounds.Y + m.Bounds.Height * 0.5;
                var dx = cx - pCx;
                var dy = cy - pCy;
                pos = Math.Abs(dx) >= Math.Abs(dy)
                    ? (dx < 0 ? "Left" : "Right")
                    : (dy < 0 ? "Above" : "Below");
            }
            result.Add(m with { Index = i + 1, Position = pos });
        }
        return result;
    }

    public static string? BuildSummary(IReadOnlyList<DisplayMonitor> monitors, IReadOnlyList<MonitorWindow> windows)
    {
        if (monitors.Count <= 1) return null;
        var sb = new StringBuilder("Monitors: ");
        for (int i = 0; i < monitors.Count; i++)
        {
            if (i > 0) sb.Append("; ");
            var m = monitors[i];
            sb.Append($"M{m.Index} {m.Position} ({(int)m.Bounds.Width}x{(int)m.Bounds.Height})");
            var wins = windows.Where(w => w.MonitorIndex == m.Index).Take(4).ToList();
            if (wins.Count > 0)
            {
                sb.Append(" [");
                sb.Append(string.Join(", ", wins.Select(w => w.Active ? w.App + "*" : w.App)));
                sb.Append(']');
            }
        }
        return Core.Text.Prefix(sb.ToString(), 320);
    }
}
