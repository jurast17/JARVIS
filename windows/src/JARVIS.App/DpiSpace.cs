using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Centralized PerMonitorV2 physical-pixel &lt;-&gt; WPF-DIP coordinate conversion helper.
/// Uses <c>MonitorFromPoint</c>, <c>GetDpiForMonitor</c>, and <c>GetMonitorInfoW</c> so overlays,
/// pills, pop-outs, and tool windows stay pixel-accurate across negative secondary-monitor
/// coordinates (left/top displays) and mixed DPI setups (e.g. 100% + 150% + 200%).
/// </summary>
internal static class DpiSpace
{
    public const double StandardDpi = 96.0;

    /// <summary>Returns the effective DPI scale (dpiX/96, dpiY/96) for the monitor containing physical point (px, py).</summary>
    public static (double ScaleX, double ScaleY) GetScaleAtPoint(int px, int py)
    {
        try
        {
            var hMon = MonitorFromPoint(new POINT { X = px, Y = py }, MONITOR_DEFAULTTONEAREST);
            return GetScaleForMonitor(hMon);
        }
        catch
        {
            return (1.0, 1.0);
        }
    }

    /// <summary>Returns the effective DPI scale for the monitor containing the given HWND.</summary>
    public static (double ScaleX, double ScaleY) GetScaleForWindow(nint hwnd)
    {
        try
        {
            var hMon = hwnd != 0
                ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)
                : MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY);
            return GetScaleForMonitor(hMon);
        }
        catch
        {
            return (1.0, 1.0);
        }
    }

    /// <summary>Returns the effective DPI scale for a WPF Visual (or the primary monitor if detached).</summary>
    public static (double ScaleX, double ScaleY) GetScaleForVisual(Visual? reference)
    {
        if (reference is not null)
        {
            try
            {
                if (PresentationSource.FromVisual(reference)?.CompositionTarget is { } ct)
                {
                    var m = ct.TransformToDevice;
                    var sx = m.M11 > 0.1 && double.IsFinite(m.M11) ? m.M11 : 1.0;
                    var sy = m.M22 > 0.1 && double.IsFinite(m.M22) ? m.M22 : 1.0;
                    return (sx, sy);
                }
                if (reference is Window win)
                {
                    var hwnd = new WindowInteropHelper(win).Handle;
                    if (hwnd != 0) return GetScaleForWindow(hwnd);
                }
            }
            catch { }
        }
        return GetScaleForWindow(0);
    }

    private static (double ScaleX, double ScaleY) GetScaleForMonitor(nint hMon)
    {
        if (hMon != 0 && GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out var dpiX, out var dpiY) == 0 && dpiX >= 48 && dpiY >= 48)
            return (dpiX / StandardDpi, dpiY / StandardDpi);
        return (1.0, 1.0);
    }

    /// <summary>Converts a physical desktop screen coordinate (including negative secondary-monitor coordinates) to WPF DIPs on that point's monitor.</summary>
    public static Point PhysicalToDip(int px, int py)
    {
        var (sx, sy) = GetScaleAtPoint(px, py);
        return new Point(px / sx, py / sy);
    }

    /// <summary>Converts a double-precision physical desktop coordinate to WPF DIPs on that point's monitor.</summary>
    public static Point PhysicalToDip(double px, double py)
    {
        var (sx, sy) = GetScaleAtPoint((int)Math.Round(px), (int)Math.Round(py));
        return new Point(px / sx, py / sy);
    }

    /// <summary>
    /// Converts a physical desktop coordinate to local DIPs inside a specific WPF Visual (such as a full-virtual-screen overlay canvas).
    /// Handles mixed-DPI virtual desktops without assuming uniform scale.
    /// </summary>
    public static Point PhysicalToLocalDip(int px, int py, Visual? reference)
    {
        if (reference is not null)
        {
            try
            {
                if (PresentationSource.FromVisual(reference) is not null)
                    return reference.PointFromScreen(new Point(px, py));
            }
            catch { }
        }
        return PhysicalToDip(px, py);
    }

    /// <summary>Converts a physical desktop rectangle to WPF DIPs using the monitor containing the rectangle's center.</summary>
    public static Rect PhysicalRectToDip(int x, int y, int w, int h)
    {
        int cx = x + Math.Max(0, w) / 2;
        int cy = y + Math.Max(0, h) / 2;
        var (sx, sy) = GetScaleAtPoint(cx, cy);
        return new Rect(x / sx, y / sy, Math.Max(0, w) / sx, Math.Max(0, h) / sy);
    }

    /// <summary>Converts a physical <see cref="RectD"/> to a WPF DIP <see cref="Rect"/>.</summary>
    public static Rect PhysicalRectToDip(RectD physRect)
    {
        int cx = (int)Math.Round(physRect.X + Math.Max(0, physRect.Width) * 0.5);
        int cy = (int)Math.Round(physRect.Y + Math.Max(0, physRect.Height) * 0.5);
        var (sx, sy) = GetScaleAtPoint(cx, cy);
        return new Rect(
            physRect.X / sx,
            physRect.Y / sy,
            Math.Max(0.0, physRect.Width) / sx,
            Math.Max(0.0, physRect.Height) / sy);
    }

    /// <summary>Converts WPF DIP coordinates to physical desktop pixels using <paramref name="reference"/>'s DPI transform.</summary>
    public static (int X, int Y) DipToPhysical(double dipX, double dipY, Visual? reference = null)
    {
        var (sx, sy) = GetScaleForVisual(reference);
        return ((int)Math.Round(dipX * sx), (int)Math.Round(dipY * sy));
    }

    /// <summary>Converts a local WPF Visual DIP point directly to physical desktop screen pixels.</summary>
    public static (int X, int Y) LocalDipToPhysical(double localDipX, double localDipY, Visual reference)
    {
        try
        {
            if (PresentationSource.FromVisual(reference) is not null)
            {
                var p = reference.PointToScreen(new Point(localDipX, localDipY));
                return ((int)Math.Round(p.X), (int)Math.Round(p.Y));
            }
        }
        catch { }
        return DipToPhysical(localDipX, localDipY, reference);
    }

    /// <summary>Returns the physical work area (excluding taskbar) of the monitor containing physical point (px, py).</summary>
    public static RECT GetWorkAreaPhysicalAtPoint(int px, int py)
    {
        try
        {
            var hMon = MonitorFromPoint(new POINT { X = px, Y = py }, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (hMon != 0 && GetMonitorInfoW(hMon, ref info) && info.rcWork.Right > info.rcWork.Left && info.rcWork.Bottom > info.rcWork.Top)
                return info.rcWork;
        }
        catch { }
        return new RECT { Left = 0, Top = 0, Right = Math.Max(640, GetSystemMetrics(0)), Bottom = Math.Max(480, GetSystemMetrics(1)) };
    }

    /// <summary>
    /// Returns the monitor work area in WPF DIPs for the monitor containing physical point (px, py).
    /// Preserves negative Left/Top coordinates on left or above secondary monitors.
    /// </summary>
    public static Rect GetWorkAreaDipAtPoint(int px, int py)
    {
        var hMon = MonitorFromPoint(new POINT { X = px, Y = py }, MONITOR_DEFAULTTONEAREST);
        var (sx, sy) = GetScaleForMonitor(hMon);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon != 0 && GetMonitorInfoW(hMon, ref info) && info.rcWork.Right > info.rcWork.Left && info.rcWork.Bottom > info.rcWork.Top)
        {
            var w = info.rcWork;
            return new Rect(w.Left / sx, w.Top / sy, (w.Right - w.Left) / sx, (w.Bottom - w.Top) / sy);
        }
        var fallback = GetWorkAreaPhysicalAtPoint(px, py);
        return new Rect(fallback.Left / sx, fallback.Top / sy, (fallback.Right - fallback.Left) / sx, (fallback.Bottom - fallback.Top) / sy);
    }

    /// <summary>
    /// Clamps a proposed window rectangle (in WPF DIPs) inside the work area of the monitor at physical point
    /// (<paramref name="anchorPhysX"/>, <paramref name="anchorPhysY"/>), preserving negative coordinates on left/top monitors.
    /// </summary>
    public static Rect ClampWindowRectToMonitorWorkArea(
        double dipX,
        double dipY,
        double dipW,
        double dipH,
        int anchorPhysX,
        int anchorPhysY,
        double marginDip = 8.0)
    {
        var work = GetWorkAreaDipAtPoint(anchorPhysX, anchorPhysY);
        var margin = Math.Max(0.0, marginDip);
        var maxW = Math.Max(1.0, work.Width - 2.0 * margin);
        var maxH = Math.Max(1.0, work.Height - 2.0 * margin);
        var w = Math.Clamp(double.IsFinite(dipW) ? dipW : 320.0, 1.0, maxW);
        var h = Math.Clamp(double.IsFinite(dipH) ? dipH : 200.0, 1.0, maxH);

        var minX = work.Left + margin;
        var maxX = Math.Max(minX, work.Right - w - margin);
        var minY = work.Top + margin;
        var maxY = Math.Max(minY, work.Bottom - h - margin);

        var x = Math.Clamp(double.IsFinite(dipX) ? dipX : minX, minX, maxX);
        var y = Math.Clamp(double.IsFinite(dipY) ? dipY : minY, minY, maxY);
        return new Rect(x, y, w, h);
    }

    /// <summary>Overload accepting a WPF <see cref="Rect"/>.</summary>
    public static Rect ClampWindowRectToMonitorWorkArea(Rect desiredDip, int anchorPhysX, int anchorPhysY, double marginDip = 8.0) =>
        ClampWindowRectToMonitorWorkArea(desiredDip.X, desiredDip.Y, desiredDip.Width, desiredDip.Height, anchorPhysX, anchorPhysY, marginDip);

    /// <summary>
    /// Places a WPF window at an exact physical-pixel monitor rectangle via Win32 <c>SetWindowPos</c>,
    /// bypassing cross-monitor WPF DIP scaling artifacts on mixed-DPI setups.
    /// </summary>
    public static bool PositionWindowPhysical(Window window, int physX, int physY, int physW, int physH, bool noActivate = true)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == 0) return false;
            uint flags = noActivate ? SWP_NOACTIVATE : 0u;
            return SetWindowPos(hwnd, 0, physX, physY, Math.Max(1, physW), Math.Max(1, physH), flags);
        }
        catch
        {
            return false;
        }
    }
}
