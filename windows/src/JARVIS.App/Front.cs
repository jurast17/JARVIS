using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// The window in front and the program it belongs to. <see cref="Exe"/> is what Safety calls the "bundle".
/// Store apps run inside ApplicationFrameHost.exe, so <see cref="AppPid"/> and <see cref="Exe"/> name the real app inside.
/// </summary>
internal sealed record Front(nint Hwnd, int Pid, int AppPid, string Exe, string Name)
{
    private const string FrameHost = "applicationframehost.exe";
    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<int, (string? Path, long AtMs)> PidExeCache = new();

    /// <summary>Without a frame host, the whole app counts as the same place, as on the Mac.</summary>
    public bool Same(Front? o) => o is not null && Pid == o.Pid && (!IsFrameHost || Hwnd == o.Hwnd);

    private bool IsFrameHost => string.Equals(Path.GetFileName(ExePathOf(Pid) ?? ""), FrameHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>The window title. It is app text, so it never goes in the "App:" line.</summary>
    public string Title => Native.Title(Hwnd);

    /// <summary>The front window, or null when it is JARVIS's own, a shell surface (taskbar, Start, search) or there is none.</summary>
    public static Front? Current() => Of(Native.GetForegroundWindow());

    /// <summary>Like <see cref="Current"/>, but a shell surface counts. For steps that open one on purpose, such as the notification panel.</summary>
    public static Front? CurrentAny() => Of(Native.GetForegroundWindow(), shell: true);

    /// <summary>
    /// True for the taskbar, tray, WacOS shell overlays, Start, search, action centre, and invisible/cloaked windows.
    /// </summary>
    public static bool IsShell(nint hwnd)
    {
        if (hwnd == 0) return true;
        try
        {
            var cls = Native.ClassName(hwnd);
            var exe = ExePathOf(Native.Pid(hwnd));
            return Desktop.IsShell(cls, exe, Native.IsWindowVisible(hwnd), Native.Cloaked(hwnd));
        }
        catch (Exception e) { Native.Log("shell check", e); return false; }
    }

    /// <summary>Enumerates visible, non-cloaked, non-shell top-level app windows in Z-order.</summary>
    public static List<Front> OpenWindows(int max = 20)
    {
        var list = new List<Front>();
        var selfPid = Environment.ProcessId;
        Native.EnumWindows((h, _) =>
        {
            try
            {
                if (!Native.IsWindowVisible(h) || Native.Cloaked(h)) return true;
                var pid = Native.Pid(h);
                if (pid == 0 || pid == selfPid) return true;
                var r = Native.Rect(h);
                if (r.Right - r.Left <= 40 || r.Bottom - r.Top <= 40) return true;
                if (IsShell(h)) return true;
                if (Of(h) is { } f && (!string.IsNullOrWhiteSpace(f.Title) || !string.IsNullOrWhiteSpace(f.Exe)))
                    list.Add(f);
            }
            catch { }
            return list.Count < max;
        }, 0);
        return list;
    }

    public static Front? Of(nint hwnd, bool shell = false)
    {
        if (hwnd == 0) return null;
        if (!shell && IsShell(hwnd)) return null;
        var pid = Native.Pid(hwnd);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        var appPid = pid;
        var path = ExePathOf(pid);
        if (string.Equals(Path.GetFileName(path ?? ""), FrameHost, StringComparison.OrdinalIgnoreCase))
        {
            // The real Store app is a child window of another process.
            var inner = 0;
            Native.EnumChildWindows(hwnd, (child, _) =>
            {
                var p = Native.Pid(child);
                if (p != pid && p != 0) { inner = p; return false; }
                return true;
            }, 0);
            if (inner != 0) { appPid = inner; path = ExePathOf(inner) ?? path; }
        }
        var exe = Path.GetFileName(path ?? "");
        return new Front(hwnd, pid, appPid, exe, NameOf(path, hwnd));
    }

    internal static string? ExePathOf(int pid)
    {
        if (pid <= 0) return null;
        var now = Environment.TickCount64;
        if (PidExeCache.TryGetValue(pid, out var cached) && now - cached.AtMs < 15_000) return cached.Path;
        if (PidExeCache.Count > 256) PidExeCache.Clear();
        var path = Native.ExePath(pid);
        PidExeCache[pid] = (path, now);
        return path;
    }

    /// <summary>The name people use for the app: the program's description ("Notepad"), else its file name.</summary>
    private static string NameOf(string? path, nint hwnd)
    {
        if (string.IsNullOrEmpty(path)) return "App";
        return Names.GetOrAdd(path, p =>
        {
            try
            {
                var d = FileVersionInfo.GetVersionInfo(p).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(d) && d.Length <= 40) return d;
            }
            catch (Exception e) { Native.Log("name", e); }
            return Path.GetFileNameWithoutExtension(p);
        });
    }

    /// <summary>
    /// Windows of the same program above this one that belong to it: owned by it, or a menu, a combo list or a Chromium
    /// popup. Shell windows, the desktop, tooltips and tool windows never count. A Store app's frame host holds every
    /// Store app, so it has none.
    /// </summary>
    public List<nint> Popups(int most = 4)
    {
        var found = new List<nint>();
        if (IsFrameHost) return found;
        var self = Hwnd;
        var pid = Pid;
        Native.EnumWindows((h, _) =>
        {
            // EnumWindows goes from the top of the Z order down, so everything before this window is above it.
            if (h == self) return false;
            try
            {
                if (Native.IsWindowVisible(h) && Native.Pid(h) == pid && !Native.Cloaked(h))
                {
                    var r = Native.Rect(h);
                    if (r.Right - r.Left > 4 && r.Bottom - r.Top > 4)
                    {
                        var style = (long)Native.GetWindowLongPtr(h, Native.GWL_STYLE);
                        var ex = (long)Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
                        if (Desktop.IsPopupOf(Native.ClassName(h), OwnedBy(h, self), (style & Native.WS_POPUP) != 0, (ex & Native.WS_EX_TOOLWINDOW) != 0, Exe))
                            found.Add(h);
                    }
                }
            }
            catch (Exception e) { Native.Log("popups", e); }
            return found.Count < most;
        }, 0);
        return found;
    }

    /// <summary>
    /// Visible classic Win32 popup menus (#32768, ComboLBox) of the same process above this window.
    /// Pure Win32 EnumWindows (&lt;1 ms) — never touches UIA so it cannot block on WM_ENTERMENULOOP.
    /// </summary>
    public List<nint> MenuPopups(int most = 3)
    {
        var found = new List<nint>();
        if (IsFrameHost) return found;
        var self = Hwnd;
        var pid = Pid;
        Native.EnumWindows((h, _) =>
        {
            if (h == self) return false;
            try
            {
                if (Native.IsWindowVisible(h) && Native.Pid(h) == pid && !Native.Cloaked(h))
                {
                    var r = Native.Rect(h);
                    if (r.Right - r.Left > 4 && r.Bottom - r.Top > 4 && Desktop.IsMenuPopupClass(Native.ClassName(h)))
                        found.Add(h);
                }
            }
            catch (Exception e) { Native.Log("menu popups", e); }
            return found.Count < most;
        }, 0);
        return found;
    }

    /// <summary>Enumerates all connected display monitors with relative positions (Primary, Left, Right, Above, Below).</summary>
    public static IReadOnlyList<DisplayMonitor> Monitors()
    {
        var raw = new List<DisplayMonitor>();
        try
        {
            Native.EnumDisplayMonitors(0, 0, (nint hMon, nint _, ref Native.RECT _, nint _) =>
            {
                var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
                if (Native.GetMonitorInfoW(hMon, ref info))
                {
                    var b = info.rcMonitor;
                    var w = info.rcWork;
                    var primary = (info.dwFlags & Native.MONITORINFOF_PRIMARY) != 0;
                    raw.Add(new DisplayMonitor(
                        raw.Count + 1,
                        primary,
                        new RectD(b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top),
                        new RectD(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top),
                        primary ? "Primary" : "Display"));
                }
                return true;
            }, 0);
        }
        catch (Exception e) { Native.Log("monitors", e); }
        return MonitorLayout.AssignPositions(raw);
    }

    public static int MonitorIndexOf(nint hwnd, IReadOnlyList<DisplayMonitor> monitors)
    {
        if (monitors.Count == 0 || hwnd == 0) return 1;
        var hMon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfoW(hMon, ref info)) return 1;
        var cx = (info.rcMonitor.Left + info.rcMonitor.Right) * 0.5;
        var cy = (info.rcMonitor.Top + info.rcMonitor.Bottom) * 0.5;
        foreach (var m in monitors)
            if (cx >= m.Bounds.MinX && cx < m.Bounds.MaxX && cy >= m.Bounds.MinY && cy < m.Bounds.MaxY)
                return m.Index;
        return 1;
    }

    public static string? MultiMonitorSummary(nint activeHwnd)
    {
        var monitors = Monitors();
        if (monitors.Count <= 1) return null;
        var wins = OpenWindows(16)
            .Select(w => new MonitorWindow(MonitorIndexOf(w.Hwnd, monitors), w.Name, w.Title, w.Hwnd == activeHwnd))
            .ToList();
        return MonitorLayout.BuildSummary(monitors, wins);
    }

    /// <summary>True when the owner chain of <paramref name="h"/> reaches <paramref name="top"/>.</summary>
    private static bool OwnedBy(nint h, nint top)
    {
        var owner = Native.GetWindow(h, Native.GW_OWNER);
        for (int n = 0; n < 8 && owner != 0; n++)
        {
            if (owner == top) return true;
            owner = Native.GetWindow(owner, Native.GW_OWNER);
        }
        return false;
    }
}
