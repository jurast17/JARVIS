using System.Globalization;
using System.Windows.Threading;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Unified Stark Multi-Seat Hybrid facade coordinating Tier 1 (zero-focus background windows via UIA3 + PostMessage + PrintWindow)
/// and Tier 2 (isolated Windows RDP Child Session Seat 1 via <c>wtsapi32.dll</c> + <c>mstscax.dll</c>).
/// </summary>
internal sealed class MultiSeatManager : IDisposable
{
    private readonly Settings settings;
    private readonly BackgroundWindowDriver bgDriver = new();
    private readonly ChildSessionSeatHost childHost;

    public event Action? StateChanged;

    public MultiSeatManager(Dispatcher ui, Settings settings)
    {
        this.settings = settings;
        childHost = new ChildSessionSeatHost(ui);
        childHost.StateChanged += () => StateChanged?.Invoke();
    }

    public bool ChildSessionsSupported => childHost.IsSupported;
    public bool ChildSessionsEnabled => childHost.IsChildSessionsEnabled;
    public bool ChildSeatConnected => childHost.IsConnected;
    public uint ChildSessionId => childHost.CurrentChildSessionId;
    public bool PipVisible => childHost.IsPipVisible;

    public SeatStatusSnapshot GetSnapshot()
    {
        var mode = MultiSeatProtocol.ResolveBackend(settings.MultiSeatEnabled, settings.MultiSeatMode, childHost.IsSupported);
        var windows = settings.MultiSeatEnabled
            ? bgDriver.ListBackgroundWindows(15).Select(w => $"{w.Exe}: {Native.Prefix(w.Title, 40)}").ToList()
            : new List<string>();
        return new SeatStatusSnapshot(
            Enabled: settings.MultiSeatEnabled,
            Mode: mode,
            ChildSessionsSupported: childHost.IsSupported,
            ChildSessionsEnabled: childHost.IsChildSessionsEnabled,
            ChildSeatConnected: childHost.IsConnected,
            ChildSessionId: childHost.CurrentChildSessionId,
            PipVisible: childHost.IsPipVisible,
            StatusText: childHost.StatusText,
            ActiveBackgroundWindows: windows);
    }

    public Task<string> StartChildSeatAsync(bool showPip) => childHost.StartSeatAsync(showPip);

    public void StopChildSeat() => childHost.StopSeat();

    public void SetPipVisible(bool visible)
    {
        settings.MultiSeatShowPip = visible;
        childHost.SetPipVisible(visible);
        StateChanged?.Invoke();
    }

    public void TogglePip() => SetPipVisible(!childHost.IsPipVisible);

    public Task<(bool Ok, string Message)> EnableChildSessionsElevatedAsync() => childHost.EnableChildSessionsElevatedAsync();

    public async Task<(string Text, Glimpse? Picture)> RunToolAsync(string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);

        if (act == "status")
        {
            var snap = GetSnapshot();
            var summary = MultiSeatProtocol.BuildStatusSummary(snap, L.IsUk);
            if (snap.Enabled && snap.ActiveBackgroundWindows.Count > 0)
                summary += "\nWindows: " + string.Join(" | ", snap.ActiveBackgroundWindows.Take(10));
            return (summary, null);
        }

        if (!settings.MultiSeatEnabled)
            throw new Miss("Stark Multi-Seat is turned off in Settings. Enable it in Tab 01 Core & Vision or run apptool jarvis set \"multi_seat=on\".");

        bool useSeat1 = IsSeat1Target(map);

        switch (act)
        {
            case "windows":
            {
                var wins = bgDriver.ListBackgroundWindows(20);
                if (wins.Count == 0) return ("No eligible background windows found.", null);
                var lines = wins.Select(w => $"hwnd=0x{w.Hwnd:X} | {w.Exe} ({w.Width}x{w.Height}) — \"{Native.Prefix(w.Title, 60)}\"");
                return (string.Join("\n", lines), null);
            }

            case "start":
            {
                var showPip = TryGetBool(map, "pip", settings.MultiSeatShowPip);
                var msg = await childHost.StartSeatAsync(showPip).ConfigureAwait(false);
                return (msg, null);
            }

            case "stop":
                childHost.StopSeat();
                return ("Seat 1 stopped.", null);

            case "show_pip":
                SetPipVisible(true);
                return ("Seat 1 PiP shown.", null);

            case "hide_pip":
                SetPipVisible(false);
                return ("Seat 1 PiP hidden (session stays connected).", null);

            case "inspect":
            {
                if (map.TryGetValue("window", out var wq) && !string.IsNullOrWhiteSpace(wq))
                {
                    var win = bgDriver.FindWindow(wq);
                    var q = map.TryGetValue("query", out var qv) ? qv : null;
                    var tree = await Task.Run(() => bgDriver.InspectWindowElements((nint)win.Hwnd, q, 40), ct).ConfigureAwait(false);
                    return ($"Elements in {win.Exe} \"{Native.Prefix(win.Title, 45)}\":\n{tree}", null);
                }
                return ("Pass window=<title|exe|hwnd> to inspect Tier 1 background UIA elements, or use screenshot \"seat=1\" to inspect Seat 1.", null);
            }

            case "screenshot":
            {
                if (useSeat1 || (!map.ContainsKey("window") && childHost.IsConnected))
                {
                    await EnsureSeat1IfAutoAsync().ConfigureAwait(false);
                    var pic = childHost.CaptureSeatGlimpse(1280);
                    return ("Captured Seat 1 (1280x720) — attached as image.", pic);
                }
                var target = bgDriver.FindWindow(map.GetValueOrDefault("window"));
                var bgPic = await Task.Run(() => bgDriver.CaptureWindowGlimpse((nint)target.Hwnd, 1280), ct).ConfigureAwait(false);
                return ($"Captured background window \"{Native.Prefix(target.Title, 50)}\" — attached as image.", bgPic);
            }

            case "click":
            {
                var x = TryGetInt(map, "x");
                var y = TryGetInt(map, "y");
                var right = TryGetBool(map, "right", false) || string.Equals(map.GetValueOrDefault("button"), "right", StringComparison.OrdinalIgnoreCase);
                var dbl = TryGetBool(map, "double", false);
                if (useSeat1)
                {
                    await EnsureSeat1IfAutoAsync().ConfigureAwait(false);
                    if (x is null || y is null) throw new Miss("Pass x=<n> y=<n> to click inside Seat 1.");
                    return (childHost.ClickSeat(x.Value, y.Value, right, dbl), null);
                }
                var win = bgDriver.FindWindow(map.GetValueOrDefault("window"));
                var elem = map.GetValueOrDefault("element");
                var msg = await bgDriver.ClickBackgroundAsync((nint)win.Hwnd, elem, x, y, right, dbl, ct).ConfigureAwait(false);
                return (msg, null);
            }

            case "type":
            {
                var text = map.GetValueOrDefault("text") ?? "";
                var submit = TryGetBool(map, "submit", false);
                if (useSeat1)
                {
                    await EnsureSeat1IfAutoAsync().ConfigureAwait(false);
                    return (childHost.TypeSeat(text, submit), null);
                }
                var win = bgDriver.FindWindow(map.GetValueOrDefault("window"));
                var field = map.GetValueOrDefault("field") ?? map.GetValueOrDefault("element");
                var msg = await bgDriver.TypeBackgroundAsync((nint)win.Hwnd, text, field, submit, ct).ConfigureAwait(false);
                return (msg, null);
            }

            case "key":
            {
                var key = map.GetValueOrDefault("key") ?? "";
                if (useSeat1)
                {
                    await EnsureSeat1IfAutoAsync().ConfigureAwait(false);
                    return (childHost.KeySeat(key), null);
                }
                var win = bgDriver.FindWindow(map.GetValueOrDefault("window"));
                var msg = await bgDriver.KeyBackgroundAsync((nint)win.Hwnd, key, ct).ConfigureAwait(false);
                return (msg, null);
            }

            case "scroll":
            {
                var lines = TryGetInt(map, "lines") ?? -3;
                var x = TryGetInt(map, "x");
                var y = TryGetInt(map, "y");
                if (useSeat1)
                {
                    await EnsureSeat1IfAutoAsync().ConfigureAwait(false);
                    return (childHost.ScrollSeat(lines, x, y), null);
                }
                var win = bgDriver.FindWindow(map.GetValueOrDefault("window"));
                var msg = await bgDriver.ScrollBackgroundAsync((nint)win.Hwnd, lines, x, y, ct).ConfigureAwait(false);
                return (msg, null);
            }

            default:
                throw new Miss($"Unknown seat action '{act}'. Use status|windows|inspect|screenshot|click|type|key|scroll|start|stop|show_pip|hide_pip.");
        }
    }

    private async Task EnsureSeat1IfAutoAsync()
    {
        if (childHost.IsConnected) return;
        var backend = MultiSeatProtocol.ResolveBackend(settings.MultiSeatEnabled, settings.MultiSeatMode, childHost.IsSupported);
        if (backend == SeatBackendMode.ChildSessionAuto && childHost.IsChildSessionsEnabled)
        {
            await childHost.StartSeatAsync(settings.MultiSeatShowPip).ConfigureAwait(false);
            return;
        }
        if (!childHost.IsSupported)
            throw new Miss("Seat 1 requires Windows Pro/Enterprise/Education. Use window=<name> for Tier 1 background control.");
        if (!childHost.IsChildSessionsEnabled)
            throw new Miss("Windows Child Sessions are not enabled yet. Click 'Enable Child Sessions (1-Time Admin)' in Settings → 01 Core & Vision.");
        throw new Miss("Seat 1 is stopped. Switch mode to Auto/Child Seat or run apptool seat start.");
    }

    private static bool IsSeat1Target(Dictionary<string, string> map)
    {
        if (!map.TryGetValue("seat", out var s)) return false;
        var v = s.Trim().ToLowerInvariant();
        return v is "1" or "seat1" or "child" or "true";
    }

    private static int? TryGetInt(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;

    private static bool TryGetBool(Dictionary<string, string> map, string key, bool fallback)
    {
        if (!map.TryGetValue(key, out var raw)) return fallback;
        var low = raw.Trim().ToLowerInvariant();
        if (low is "true" or "1" or "yes" or "on") return true;
        if (low is "false" or "0" or "no" or "off") return false;
        return fallback;
    }

    public void Dispose()
    {
        childHost.Dispose();
    }
}
