using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using JARVIS.Core;
using Windows.Media.Control;

namespace JARVIS.App;

/// <summary>
/// Expanded zero-LLM native Windows system actions for Phase C:
/// WinRT media session info &amp; transport, WacOS-safe window tiling, DDC/CI &amp; WMI monitor brightness,
/// zero-overhead Win32 RAM/battery status, and thread-safe clipboard reading.
/// </summary>
internal static class SystemActions
{
    private const int SW_MAXIMIZE = 3;
    private const int SW_MINIMIZE = 6;
    private const uint SWP_NOZORDER = 0x0004;
    private const int BrightnessStep = 15;
    private const int ClipboardMaxChars = 120;
    private static bool sysinfoWarmed;

    /// <summary>
    /// Hook wired by <c>Program.cs</c> to execute v3.0/v4.0 instant 0-LLM app commands
    /// (<c>snip</c>, <c>radial</c>, <c>translate_screen</c>, <c>subtitles_*</c>, <c>meeting_*</c>,
    /// <c>undo_jarvis</c>, <c>browser_*</c>, <c>workflow_*</c>) cleanly in one switch block.
    /// </summary>
    public static Action<string>? OnAppFeatureCommand { get; set; }

    /// <summary>
    /// Optional richer handler <c>(command, isUkrainian) =&gt; spokenConfirmation</c> that takes precedence
    /// over <see cref="OnAppFeatureCommand"/> when it returns a non-null confirmation string.
    /// </summary>
    public static Func<string, bool, string?>? AppFeatureHandler { get; set; }

    // ---- Private Win32 / DDC-CI P/Invokes (kept local so Native.cs is untouched) ------------------------------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? className, string? windowName);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(nint hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(nint hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(nint hMonitor, uint dwNewBrightness);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    // ---- Public Entry Points -----------------------------------------------------------------------------------

    /// <summary>
    /// Attempts to execute a Phase C instant system action.
    /// Returns a short EN or UA spoken confirmation string when handled, or <c>null</c> so
    /// <see cref="SystemControls.Run"/> falls through to existing commands.
    /// </summary>
    public static string? TryRun(string command, string language, nint lastAppHwnd)
    {
        var uk = string.Equals(language, "uk", StringComparison.OrdinalIgnoreCase);
        switch (command)
        {
            case "time":
            {
                var now = DateTime.Now;
                return uk ? $"Зараз {now:HH:mm}." : $"It's {now:h:mm tt}.";
            }
            case "date":
            {
                var now = DateTime.Now;
                if (uk)
                {
                    var cult = new System.Globalization.CultureInfo("uk-UA");
                    return $"Сьогодні {now.ToString("dddd, d MMMM yyyy", cult)}.";
                }
                return $"Today is {now:dddd, MMMM d, yyyy}.";
            }
            case "media info":
                return GetMediaInfo(uk);
            case "media play":
                return TryMediaTransport(command) ? (uk ? "Медіа перемкнено." : "Toggled media playback.") : null;
            case "media next":
                return TryMediaTransport(command) ? (uk ? "Наступний трек." : "Skipped to next track.") : null;
            case "media previous":
                return TryMediaTransport(command) ? (uk ? "Попередній трек." : "Returned to previous track.") : null;
            case "brightness up":
                return AdjustBrightness(+BrightnessStep, null, uk, lastAppHwnd);
            case "brightness down":
                return AdjustBrightness(-BrightnessStep, null, uk, lastAppHwnd);
            case "tile left":
            case "tile right":
            case "tile max":
            case "tile min":
                return TileWindow(command, uk, lastAppHwnd);
            case "sysinfo":
                return GetSystemStatus(uk);
            case "clipboard":
                return ReadClipboard(uk);
            case "mute others":
                return uk ? "Інші програми приглушено." : "Other apps muted.";
            case "unmute others":
                return uk ? "Звук інших програм повернено." : "Other apps unmuted.";
            default:
                if (Router.IsAppFeatureCommand(command))
                    return RunAppFeatureCommand(command, uk);
                if (command.StartsWith("brightness ", StringComparison.Ordinal) && int.TryParse(command[11..], out var pct))
                    return AdjustBrightness(0, Math.Clamp(pct, 0, 100), uk, lastAppHwnd);
                return null;
        }
    }

    private static string RunAppFeatureCommand(string command, bool uk)
    {
        if (AppFeatureHandler is { } rich)
        {
            try
            {
                var custom = rich(command, uk);
                if (!string.IsNullOrWhiteSpace(custom)) return custom;
            }
            catch (Exception e) { Native.Log("sys-feature-handler", e); }
        }

        if (OnAppFeatureCommand is { } hook)
        {
            try { hook(command); }
            catch (Exception e) { Native.Log("sys-feature-hook", e); }
        }
        else if (command == "undo_jarvis")
        {
            return UndoBridge.Revert().Summary;
        }

        return command switch
        {
            "snip" => uk ? "Відкриваю виділення області." : "Opening Snip and Ask.",
            "radial" => uk ? "Відкриваю радіальне меню." : "Opening radial command wheel.",
            "translate_screen" => uk ? "Перекладаю екран." : "Translating screen.",
            "subtitles_toggle" => uk ? "Перемикаю живі субтитри." : "Toggling live subtitles.",
            "subtitles_on" => uk ? "Живі субтитри увімкнено." : "Live subtitles enabled.",
            "subtitles_off" => uk ? "Живі субтитри вимкнено." : "Live subtitles disabled.",
            "meeting_start" => uk ? "Починаю запис зустрічі." : "Started meeting notes.",
            "meeting_stop" => uk ? "Зупиняю запис зустрічі." : "Stopped meeting notes.",
            "meeting_export" => uk ? "Експортую нотатки зустрічі." : "Exporting meeting notes.",
            "meeting_toggle" => uk ? "Перемикаю запис зустрічі." : "Toggling meeting notes.",
            "undo_jarvis" => uk ? "Скасовую останню дію Джарвіса." : "Reverting last JARVIS action.",
            "browser_show" => uk ? "Показую браузер Джарвіса." : "Showing JARVIS browser.",
            "browser_hide" => uk ? "Ховаю браузер Джарвіса." : "Hiding JARVIS browser.",
            "workflow_record" => uk ? "Записую сценарій ваших дій." : "Recording workflow.",
            "workflow_stop" => uk ? "Зупиняю запис сценарію." : "Stopped workflow recording.",
            _ => uk ? "Команду виконано." : "Command executed.",
        };
    }

    /// <summary>
    /// Controls the active Windows media session directly via WinRT GSMTC
    /// (<c>media play</c>, <c>media next</c>, <c>media previous</c>).
    /// Returns <c>false</c> when no active session accepts the command so callers can fall back to hardware media keys.
    /// </summary>
    public static bool TryMediaTransport(string command)
    {
        if (command is not ("media play" or "media next" or "media previous")) return false;
        return RunWinRt(async () =>
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            var session = mgr?.GetCurrentSession();
            if (session is null) return false;
            return command switch
            {
                "media play" => await session.TryTogglePlayPauseAsync().AsTask().ConfigureAwait(false),
                "media next" => await session.TrySkipNextAsync().AsTask().ConfigureAwait(false),
                "media previous" => await session.TrySkipPreviousAsync().AsTask().ConfigureAwait(false),
                _ => false,
            };
        }, timeoutMs: 600);
    }

    // ---- WinRT Media Session Info ------------------------------------------------------------------------------

    private static string GetMediaInfo(bool uk)
    {
        var result = RunWinRt<(string Title, string Artist, bool Paused)?>(async () =>
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            var session = mgr?.GetCurrentSession();
            if (session is null) return null;
            var playback = session.GetPlaybackInfo();
            var status = playback?.PlaybackStatus ?? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
            if (status is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed
                or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped)
                return null;

            var props = await session.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
            var title = (props?.Title ?? "").Trim();
            var artist = (props?.Artist ?? "").Trim();
            if (title.Length == 0 && artist.Length == 0) return null;
            var paused = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
            return (title, artist, paused);
        }, timeoutMs: 1000);

        if (result is not { } info)
            return uk ? "Зараз нічого не грає." : "Nothing is playing right now.";

        var prefix = info.Paused
            ? (uk ? "На паузі" : "Paused")
            : (uk ? "Зараз грає" : "Now playing");

        if (info.Title.Length > 0 && info.Artist.Length > 0)
            return uk ? $"{prefix}: {info.Title} — {info.Artist}." : $"{prefix}: {info.Title} by {info.Artist}.";
        var label = info.Title.Length > 0 ? info.Title : info.Artist;
        return $"{prefix}: {label}.";
    }

    private static T? RunWinRt<T>(Func<Task<T>> work, int timeoutMs)
    {
        try
        {
            // Execute on an MTA thread pool thread so WinRT async calls never deadlock a WPF STA caller.
            var task = Task.Run(work);
            return task.Wait(timeoutMs) ? task.Result : default;
        }
        catch (Exception e)
        {
            Native.Log("sys-media", e);
            return default;
        }
    }

    // ---- WacOS-Safe Window Tiling ------------------------------------------------------------------------------

    private static string TileWindow(string command, bool uk, nint lastAppHwnd)
    {
        var hwnd = ResolveTargetWindow(lastAppHwnd);
        if (hwnd == 0)
            return uk ? "Немає активного вікна для переміщення." : "No active window to arrange.";

        if (command == "tile min")
        {
            _ = Native.ShowWindow(hwnd, SW_MINIMIZE);
            return uk ? "Вікно згорнуто." : "Window minimized.";
        }

        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfoW(mon, ref mi))
            return uk ? "Не вдалося визначити межі екрана." : "Could not read monitor work area.";

        var work = mi.rcWork;
        var wacOsClamped = ClampForWacOs(ref work, mi.rcMonitor);

        if (command == "tile max")
        {
            if (wacOsClamped)
            {
                // Avoid native SW_MAXIMIZE tucking title bars or footers beneath WacOS menu bar or Dock.
                PlaceWindowInVisibleRect(hwnd, work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
            }
            else
            {
                _ = Native.ShowWindow(hwnd, SW_MAXIMIZE);
            }
            return uk ? "Вікно розгорнуто." : "Window maximized.";
        }

        var workW = work.Right - work.Left;
        var workH = work.Bottom - work.Top;
        if (workW < 100 || workH < 100)
            return uk ? "Недостатньо місця на екрані." : "Work area is too small to tile.";

        var halfW = workW / 2;
        if (command == "tile left")
        {
            PlaceWindowInVisibleRect(hwnd, work.Left, work.Top, halfW, workH);
            return uk ? "Вікно переміщено ліворуч." : "Tiled window to the left.";
        }

        PlaceWindowInVisibleRect(hwnd, work.Left + halfW, work.Top, workW - halfW, workH);
        return uk ? "Вікно переміщено праворуч." : "Tiled window to the right.";
    }

    private static nint ResolveTargetWindow(nint lastAppHwnd)
    {
        var fg = NormalizeRoot(Native.GetForegroundWindow());
        if (IsTileableAppWindow(fg)) return fg;

        var fallback = NormalizeRoot(lastAppHwnd);
        if (IsTileableAppWindow(fallback, allowMinimized: true)) return fallback;

        return 0;
    }

    private static nint NormalizeRoot(nint hwnd)
    {
        if (hwnd == 0 || !Native.IsWindow(hwnd)) return 0;
        var root = Native.GetAncestor(hwnd, Native.GA_ROOT);
        return root != 0 ? root : hwnd;
    }

    private static bool IsTileableAppWindow(nint hwnd, bool allowMinimized = false)
    {
        if (hwnd == 0 || !Native.IsWindow(hwnd)) return false;
        var pid = Native.Pid(hwnd);
        if (pid == 0 || pid == Environment.ProcessId) return false;
        if (allowMinimized && Native.IsIconic(hwnd)) return !Native.Cloaked(hwnd);
        return !Front.IsShell(hwnd);
    }

    /// <summary>
    /// Clamps <paramref name="work"/> against visible WacOS menu bar (<c>ShellBarraDeMenus</c>)
    /// and Dock (<c>ShellDock</c>) windows on the same monitor so tiled windows never sit underneath them.
    /// </summary>
    private static bool ClampForWacOs(ref Native.RECT work, Native.RECT monitor)
    {
        var clamped = false;
        var monW = monitor.Right - monitor.Left;
        var monH = monitor.Bottom - monitor.Top;
        if (monW <= 0 || monH <= 0) return false;

        var menuBar = FindWindowW("ShellBarraDeMenus", null);
        if (menuBar != 0 && Native.IsWindowVisible(menuBar) && !Native.Cloaked(menuBar)
            && Native.GetWindowRect(menuBar, out var bar)
            && bar.Right > monitor.Left && bar.Left < monitor.Right
            && bar.Bottom > work.Top && bar.Top <= monitor.Top + 120 && bar.Bottom < monitor.Bottom - 200)
        {
            work.Top = Math.Max(work.Top, bar.Bottom);
            clamped = true;
        }

        var dockHwnd = FindWindowW("ShellDock", null);
        if (dockHwnd != 0 && Native.IsWindowVisible(dockHwnd) && !Native.Cloaked(dockHwnd)
            && Native.GetWindowRect(dockHwnd, out var dock)
            && dock.Right > monitor.Left && dock.Left < monitor.Right
            && dock.Bottom > monitor.Top && dock.Top < monitor.Bottom)
        {
            var dockW = dock.Right - dock.Left;
            var dockH = dock.Bottom - dock.Top;
            var midY = (monitor.Top + monitor.Bottom) / 2;
            if (dockW > 0 && dockH > 0)
            {
                if (dock.Top >= midY && dockW >= dockH && dock.Top > work.Top + 200)
                {
                    if (dock.Top < work.Bottom)
                    {
                        work.Bottom = dock.Top;
                        clamped = true;
                    }
                }
                else if (dockH > dockW && dock.Right <= monitor.Left + monW / 3 && dock.Right > work.Left)
                {
                    work.Left = Math.Max(work.Left, dock.Right);
                    clamped = true;
                }
                else if (dockH > dockW && dock.Left >= monitor.Right - monW / 3 && dock.Left < work.Right)
                {
                    work.Right = Math.Min(work.Right, dock.Left);
                    clamped = true;
                }
            }
        }

        return clamped;
    }

    private static void PlaceWindowInVisibleRect(nint hwnd, int visX, int visY, int visW, int visH)
    {
        _ = Native.ShowWindow(hwnd, Native.SW_RESTORE);

        // Compensate for invisible Windows 10/11 DWM resize shadow margins so visible edges align cleanly.
        int padL = 0, padT = 0, padR = 0, padB = 0;
        if (Native.GetWindowRect(hwnd, out var winRect))
        {
            var frameRect = Native.FrameRect(hwnd);
            padL = Math.Clamp(frameRect.Left - winRect.Left, 0, 16);
            padT = Math.Clamp(frameRect.Top - winRect.Top, 0, 16);
            padR = Math.Clamp(winRect.Right - frameRect.Right, 0, 16);
            padB = Math.Clamp(winRect.Bottom - frameRect.Bottom, 0, 16);
        }

        var x = visX - padL;
        var y = visY - padT;
        var w = Math.Max(120, visW + padL + padR);
        var h = Math.Max(120, visH + padT + padB);

        _ = Native.SetWindowPos(hwnd, 0, x, y, w, h, SWP_NOZORDER | Native.SWP_SHOWWINDOW);
        if (Native.GetForegroundWindow() != hwnd)
            _ = Native.SetForegroundWindow(hwnd);
    }

    // ---- Monitor Brightness (DDC/CI dxva2.dll + WMI COM fallback, <150ms) -------------------------------------

    private static string AdjustBrightness(int delta, int? exactPct, bool uk, nint lastAppHwnd)
    {
        // Fast path 1: DDC/CI external monitors via dxva2.dll
        if (TryDdcBrightness(delta, exactPct, lastAppHwnd, out var appliedPct))
            return uk ? $"Яскравість {appliedPct} відсотків." : $"Brightness set to {appliedPct} percent.";

        // Fast path 2: Internal laptop display via built-in WbemScripting COM (zero NuGet, ~15ms, no PowerShell spin-up)
        if (TryWmiBrightness(delta, exactPct, out appliedPct))
            return uk ? $"Яскравість {appliedPct} відсотків." : $"Brightness set to {appliedPct} percent.";

        return uk
            ? "Керування яскравістю не підтримується на цьому дисплеї."
            : "Monitor brightness control isn't supported on this display.";
    }

    private static bool TryDdcBrightness(int delta, int? exactPct, nint lastAppHwnd, out int appliedPct)
    {
        appliedPct = 0;
        try
        {
            var refHwnd = lastAppHwnd != 0 && Native.IsWindow(lastAppHwnd) ? lastAppHwnd : Native.GetForegroundWindow();
            var hMon = Native.MonitorFromWindow(refHwnd, Native.MONITOR_DEFAULTTOPRIMARY);
            if (hMon == 0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out var count) || count == 0)
                return false;

            var monitors = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, monitors))
                return false;

            try
            {
                for (int i = 0; i < monitors.Length; i++)
                {
                    var hPhys = monitors[i].hPhysicalMonitor;
                    if (hPhys == 0) continue;
                    if (!GetMonitorBrightness(hPhys, out var min, out var cur, out var max) || max <= min)
                        continue;

                    var curPct = (int)Math.Round((cur - min) * 100.0 / (max - min));
                    var targetPct = exactPct ?? Math.Clamp(curPct + delta, 0, 100);
                    var raw = min + (uint)Math.Round((max - min) * (targetPct / 100.0));
                    if (SetMonitorBrightness(hPhys, raw))
                    {
                        appliedPct = targetPct;
                        return true;
                    }
                }
            }
            finally
            {
                _ = DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch (Exception e)
        {
            Native.Log("sys-brightness-ddc", e);
        }
        return false;
    }

    private static bool TryWmiBrightness(int delta, int? exactPct, out int appliedPct)
    {
        appliedPct = 0;
        try
        {
            var locType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locType is null) return false;
            var loc = Activator.CreateInstance(locType);
            if (loc is null) return false;

            try
            {
                var svc = locType.InvokeMember("ConnectServer", BindingFlags.InvokeMethod, null, loc, new object[] { ".", @"root\wmi" });
                if (svc is null) return false;

                int targetPct;
                if (exactPct is { } exact)
                {
                    targetPct = Math.Clamp(exact, 0, 100);
                }
                else
                {
                    var readItems = svc.GetType().InvokeMember("InstancesOf", BindingFlags.InvokeMethod, null, svc, new object[] { "WmiMonitorBrightness" }) as IEnumerable;
                    if (readItems is null) return false;

                    int? current = null;
                    foreach (var item in readItems)
                    {
                        if (item is null) continue;
                        var val = item.GetType().InvokeMember("CurrentBrightness", BindingFlags.GetProperty, null, item, null);
                        if (val is not null)
                        {
                            current = Convert.ToInt32(val);
                            break;
                        }
                    }
                    if (current is null) return false;
                    targetPct = Math.Clamp(current.Value + delta, 0, 100);
                }

                var methodItems = svc.GetType().InvokeMember("InstancesOf", BindingFlags.InvokeMethod, null, svc, new object[] { "WmiMonitorBrightnessMethods" }) as IEnumerable;
                if (methodItems is null) return false;

                foreach (var item in methodItems)
                {
                    if (item is null) continue;
                    _ = item.GetType().InvokeMember("WmiSetBrightness", BindingFlags.InvokeMethod, null, item, new object[] { 1u, (byte)targetPct });
                    appliedPct = targetPct;
                    return true;
                }
            }
            finally
            {
                if (Marshal.IsComObject(loc)) Marshal.ReleaseComObject(loc);
            }
        }
        catch
        {
            // Desktops without internal WMI backlight throw SWbemException ("Not supported") — expected.
        }
        return false;
    }

    // ---- System Status (Live CPU + RAM + Disk Free + Battery via SystemDiagnosticsBridge) ---------------------

    private static string GetSystemStatus(bool uk)
    {
        var snap = SystemDiagnosticsBridge.TakeSnapshot();
        if (!sysinfoWarmed)
        {
            sysinfoWarmed = true;
            if (snap.CpuPercent == 0)
            {
                Thread.Sleep(60);
                snap = SystemDiagnosticsBridge.TakeSnapshot();
            }
        }

        var parts = new List<string>(4)
        {
            uk ? $"Процесор {snap.CpuPercent:0}%" : $"CPU {snap.CpuPercent:0}%",
        };

        if (snap.RamTotalGb > 0)
        {
            parts.Add(uk
                ? $"оперативна пам'ять {snap.RamPercent:0}% ({snap.RamUsedGb:F1} із {snap.RamTotalGb:F1} ГБ)"
                : $"RAM {snap.RamPercent:0}% ({snap.RamUsedGb:F1} of {snap.RamTotalGb:F1} GB)");
        }

        if (snap.DiskTotalGb > 0)
        {
            parts.Add(uk
                ? $"диск {snap.SystemDrive} вільно {snap.DiskFreeGb:F0} із {snap.DiskTotalGb:F0} ГБ"
                : $"disk {snap.SystemDrive} {snap.DiskFreeGb:F0} GB free of {snap.DiskTotalGb:F0} GB");
        }

        if (snap.BatteryPercent is { } bat)
        {
            if (uk)
            {
                var state = snap.OnAcPower == true ? ", від мережі" : "";
                parts.Add($"батарея {bat}%{state}");
            }
            else
            {
                var state = snap.OnAcPower == true ? ", plugged in" : "";
                parts.Add($"battery {bat}%{state}");
            }
        }
        else if (snap.OnAcPower == true)
        {
            parts.Add(uk ? "живлення від мережі" : "on AC power");
        }
        else
        {
            parts.Add(uk ? "батарея відсутня" : "no battery detected");
        }

        return string.Join(", ", parts) + ".";
    }

    // ---- Thread-Safe Clipboard Reader --------------------------------------------------------------------------

    private static string ReadClipboard(bool uk)
    {
        var raw = TryGetClipboardText();
        if (string.IsNullOrWhiteSpace(raw))
            return uk ? "Буфер обміну порожній або не містить тексту." : "Clipboard is empty or has no text.";

        var clean = Regex.Replace(raw.Trim(), @"\s+", " ");
        if (clean.Length > ClipboardMaxChars)
            clean = clean[..ClipboardMaxChars].TrimEnd() + "...";

        return uk ? $"У буфері обміну: {clean}" : $"Clipboard says: {clean}";
    }

    private static string? TryGetClipboardText()
    {
        static string? ReadOnSta()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null;
                }
                catch (COMException) when (attempt == 0)
                {
                    Thread.Sleep(25);
                }
                catch (Exception e)
                {
                    Native.Log("sys-clipboard", e);
                    return null;
                }
            }
            return null;
        }

        try
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.HasShutdownStarted)
            {
                if (dispatcher.CheckAccess()) return ReadOnSta();
                var op = dispatcher.InvokeAsync(ReadOnSta);
                return op.Task.Wait(800) ? op.Task.Result : null;
            }

            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return ReadOnSta();

            string? text = null;
            var t = new Thread(() => text = ReadOnSta()) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(800);
            return text;
        }
        catch (Exception e)
        {
            Native.Log("sys-clipboard", e);
            return null;
        }
    }
}
