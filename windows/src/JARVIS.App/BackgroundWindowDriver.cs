using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;
using FlaUI.UIA3;
using JARVIS.Core;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace JARVIS.App;

/// <summary>
/// Tier 1 Stark Multi-Seat driver (works on every Windows edition including Home, zero admin).
/// Inspects, clicks, types, scrolls, and captures occluded background windows via FlaUI UIA3,
/// <c>PostMessageW</c>, and <c>PrintWindow(PW_RENDERFULLCONTENT)</c> without moving the physical cursor
/// or stealing foreground focus. Always enforces password/private window safety checks.
/// </summary>
internal sealed class BackgroundWindowDriver
{
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const uint CWP_SKIPINVISIBLE = 0x0001;
    private const uint CWP_SKIPDISABLED = 0x0002;
    private const uint CWP_SKIPTRANSPARENT = 0x0004;

    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_KEYUP = 0x0101;
    private const uint WM_CHAR = 0x0102;
    private const uint MK_LBUTTON = 0x0001;
    private const uint MK_RBUTTON = 0x0002;
    private const uint VK_RETURN = 0x0D;
    private const int WHEEL_DELTA = 120;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref POINT pt);
    [DllImport("user32.dll")] private static extern nint ChildWindowFromPointEx(nint hwndParent, POINT pt, uint flags);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    public IReadOnlyList<SeatWindowInfo> ListBackgroundWindows(int max = 25)
    {
        var list = new List<SeatWindowInfo>();
        var selfPid = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (list.Count >= max) return false;
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == selfPid) return true;
            if (Front.IsShell(hwnd)) return true;
            if (!GetWindowRect(hwnd, out var rc)) return true;
            int w = rc.Right - rc.Left;
            int h = rc.Bottom - rc.Top;
            if (w < 64 || h < 48) return true;
            var info = Front.Of(hwnd);
            if (info is null || string.IsNullOrWhiteSpace(info.Title)) return true;
            if (IsPrivateOrSensitive(info.Exe, info.Title)) return true;
            list.Add(new SeatWindowInfo((long)hwnd, info.Title, Desktop.FileName(info.Exe), w, h));
            return true;
        }, 0);
        return list;
    }

    public SeatWindowInfo FindWindow(string? queryOrHwnd)
    {
        if (string.IsNullOrWhiteSpace(queryOrHwnd))
            throw new Miss("Specify a background window (e.g. window=Spotify or window=Notepad).");

        var raw = queryOrHwnd.Trim();
        if (TryParseHwnd(raw, out var explicitHwnd))
        {
            if (!IsWindow(explicitHwnd))
                throw new Miss($"Window handle {raw} no longer exists.");
            var info = Front.Of(explicitHwnd) ?? throw new Miss($"Could not inspect window handle {raw}.");
            if (IsPrivateOrSensitive(info.Exe, info.Title))
                throw new Miss($"Refused background access to private/password window '{info.Title}'.");
            GetWindowRect(explicitHwnd, out var rc);
            return new SeatWindowInfo((long)explicitHwnd, info.Title, Desktop.FileName(info.Exe), Math.Max(0, rc.Right - rc.Left), Math.Max(0, rc.Bottom - rc.Top));
        }

        // First check against ALL visible non-shell windows so we explicitly refuse password/sensitive matches.
        var selfPid = (uint)Environment.ProcessId;
        SeatWindowInfo? bestSafe = null;
        int bestScore = 0;
        string? blockedTitle = null;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == selfPid || Front.IsShell(hwnd)) return true;
            var info = Front.Of(hwnd);
            if (info is null || string.IsNullOrWhiteSpace(info.Title)) return true;
            var exe = Desktop.FileName(info.Exe);
            int score = ScoreWindowMatch(raw, info.Title, exe);
            if (score <= 0) return true;
            if (IsPrivateOrSensitive(info.Exe, info.Title))
            {
                blockedTitle ??= info.Title;
                return true;
            }
            if (score > bestScore)
            {
                GetWindowRect(hwnd, out var rc);
                bestScore = score;
                bestSafe = new SeatWindowInfo((long)hwnd, info.Title, exe, Math.Max(0, rc.Right - rc.Left), Math.Max(0, rc.Bottom - rc.Top));
            }
            return true;
        }, 0);

        if (bestSafe is not null) return bestSafe;
        if (blockedTitle is not null)
            throw new Miss($"Refused background access to private/password window '{blockedTitle}'.");
        throw new Miss($"No visible background window matched '{raw}'. Run apptool seat windows to list available windows.");
    }

    public Glimpse CaptureWindowGlimpse(nint hwnd, int maxWidth = 1280)
    {
        EnsureAllowedWindow(hwnd);
        if (IsIconic(hwnd))
            throw new Miss("That window is minimized so Windows paused its pixels. Restore it behind your current app or use Seat 1.");
        if (!GetWindowRect(hwnd, out var rc))
            throw new Miss("Could not read target window bounds.");
        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w < 16 || h < 16)
            throw new Miss("Target window has an empty surface.");

        using var bmp = new Drawing.Bitmap(w, h, Imaging.PixelFormat.Format32bppArgb);
        bool ok;
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(Drawing.Color.Black);
            var hdc = g.GetHdc();
            try
            {
                ok = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT);
                if (!ok) ok = PrintWindow(hwnd, hdc, 0);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        if (!ok)
            throw new Miss("PrintWindow could not capture that background window (some GPU surfaces require Seat 1).");

        var (jpeg, outW, outH) = EncodeScaledJpeg(bmp, maxWidth, 82L);
        return new Glimpse(jpeg, outW, outH, new RectD(0, 0, outW, outH), whole: false);
    }

    public string InspectWindowElements(nint hwnd, string? query = null, int maxItems = 40)
    {
        EnsureAllowedWindow(hwnd);
        if (!GetWindowRect(hwnd, out var winRect))
            throw new Miss("Could not read window bounds.");

        var q = (query ?? "").Trim();
        var lines = new List<string>();
        try
        {
            using var uia = new UIA3Automation();
            var root = uia.FromHandle(hwnd);
            if (root is null) return "Could not attach UIA tree to window.";

            var cf = uia.ConditionFactory;
            var cond = cf.ByControlType(ControlType.Button)
                .Or(cf.ByControlType(ControlType.Edit))
                .Or(cf.ByControlType(ControlType.Document))
                .Or(cf.ByControlType(ControlType.MenuItem))
                .Or(cf.ByControlType(ControlType.TabItem))
                .Or(cf.ByControlType(ControlType.ListItem))
                .Or(cf.ByControlType(ControlType.CheckBox))
                .Or(cf.ByControlType(ControlType.ComboBox))
                .Or(cf.ByControlType(ControlType.Hyperlink))
                .Or(cf.ByControlType(ControlType.TreeItem));

            var elems = root.FindAllDescendants(cond);
            int idx = 0;
            foreach (var el in elems)
            {
                if (lines.Count >= Math.Clamp(maxItems, 5, 100)) break;
                try
                {
                    if (el.Properties.IsOffscreen.ValueOrDefault) continue;
                    if (el.Properties.IsPassword.ValueOrDefault) continue;
                    var name = (el.Name ?? "").Trim();
                    var ct = el.ControlType.ToString();
                    var val = "";
                    if (el.Patterns.Value.IsSupported && el.ControlType is ControlType.Edit or ControlType.ComboBox or ControlType.Document)
                    {
                        try { val = (el.Patterns.Value.Pattern.Value.ValueOrDefault ?? "").Trim(); } catch { }
                        if (val.Length > 60) val = val[..60] + "...";
                    }
                    if (q.Length > 0 && !name.Contains(q, StringComparison.OrdinalIgnoreCase) && !val.Contains(q, StringComparison.OrdinalIgnoreCase) && !ct.Contains(q, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (name.Length == 0 && val.Length == 0) continue;

                    idx++;
                    var br = el.BoundingRectangle;
                    var rx = (int)(br.Left - winRect.Left + br.Width / 2);
                    var ry = (int)(br.Top - winRect.Top + br.Height / 2);
                    var valPart = val.Length > 0 ? $" (val=\"{val}\")" : "";
                    lines.Add($"[{idx}] {ct} \"{Native.Prefix(name, 70)}\"{valPart} @ {rx},{ry}");
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            Native.Log("seat inspect", ex);
            throw new Miss($"Background UIA inspect failed: {ex.Message}");
        }

        return lines.Count == 0
            ? (q.Length > 0 ? $"No accessible elements matching '{q}'." : "No accessible interactive elements found.")
            : string.Join("\n", lines);
    }

    public Task<string> ClickBackgroundAsync(
        nint hwnd,
        string? elementName,
        int? x,
        int? y,
        bool rightClick = false,
        bool doubleClick = false,
        CancellationToken ct = default) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        EnsureAllowedWindow(hwnd);

        // First try zero-focus FlaUI UIA3 pattern invocation when elementName is supplied.
        if (!string.IsNullOrWhiteSpace(elementName) && !rightClick)
        {
            var (hit, msg, fallbackPt) = TryInvokeUiaElement(hwnd, elementName.Trim(), doubleClick);
            if (hit) return msg;
            if (x is null && y is null && fallbackPt is { } pt)
            {
                x = pt.X;
                y = pt.Y;
            }
        }

        if (x is null || y is null)
            throw new Miss(string.IsNullOrWhiteSpace(elementName)
                ? "Provide element=<name> or x=<n> y=<n>."
                : $"Could not find background element '{elementName}'. Run apptool seat inspect first or pass x, y.");

        var target = ResolveChildTarget(hwnd, x.Value, y.Value, out var cx, out var cy);
        var lParam = MakeLParam(cx, cy);
        PostMessageW(target, WM_MOUSEMOVE, 0, lParam);
        if (rightClick)
        {
            PostMessageW(target, WM_RBUTTONDOWN, (nint)MK_RBUTTON, lParam);
            PostMessageW(target, WM_RBUTTONUP, 0, lParam);
            return $"Right-clicked background window at ({x},{y}) via PostMessage (zero focus).";
        }
        if (doubleClick)
        {
            PostMessageW(target, WM_LBUTTONDOWN, (nint)MK_LBUTTON, lParam);
            PostMessageW(target, WM_LBUTTONUP, 0, lParam);
            PostMessageW(target, WM_LBUTTONDBLCLK, (nint)MK_LBUTTON, lParam);
            PostMessageW(target, WM_LBUTTONUP, 0, lParam);
            return $"Double-clicked background window at ({x},{y}) via PostMessage (zero focus).";
        }
        PostMessageW(target, WM_LBUTTONDOWN, (nint)MK_LBUTTON, lParam);
        PostMessageW(target, WM_LBUTTONUP, 0, lParam);
        return $"Clicked background window at ({x},{y}) via PostMessage (zero focus).";
    }, ct);

    public Task<string> TypeBackgroundAsync(
        nint hwnd,
        string text,
        string? fieldName = null,
        bool submit = false,
        CancellationToken ct = default) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        EnsureAllowedWindow(hwnd);
        if (text is null) text = "";

        nint targetHwnd = hwnd;
        bool setViaUia = false;

        if (!string.IsNullOrWhiteSpace(fieldName))
        {
            using var uia = new UIA3Automation();
            var root = uia.FromHandle(hwnd);
            if (root is not null)
            {
                var el = FindElementByName(root, fieldName.Trim(), preferEditable: true);
                if (el is not null)
                {
                    if (el.Properties.IsPassword.ValueOrDefault)
                        throw new Miss($"Refused typing into password field '{fieldName}'.");
                    if (el.Properties.NativeWindowHandle.ValueOrDefault is { } nh && nh != 0)
                        targetHwnd = nh;
                    if (el.Patterns.Value.IsSupported && !el.Patterns.Value.Pattern.IsReadOnly.ValueOrDefault)
                    {
                        try
                        {
                            el.Patterns.Value.Pattern.SetValue(text);
                            setViaUia = true;
                        }
                        catch { }
                    }
                }
            }
        }

        if (!setViaUia)
        {
            foreach (var ch in text)
            {
                ct.ThrowIfCancellationRequested();
                PostMessageW(targetHwnd, WM_CHAR, ch, 1);
            }
        }

        if (submit)
            SendVirtualKey(targetHwnd, VK_RETURN);

        return setViaUia
            ? $"Set '{fieldName}' value in background via UIA{(submit ? " + Enter" : "")} (zero focus)."
            : $"Typed {text.Length} char(s) in background via PostMessage{(submit ? " + Enter" : "")} (zero focus).";
    }, ct);

    public Task<string> KeyBackgroundAsync(nint hwnd, string keyName, CancellationToken ct = default) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        EnsureAllowedWindow(hwnd);
        var vk = MultiSeatProtocol.ParseKeyNameToVirtualKey(keyName);
        if (vk == 0)
            throw new Miss($"Unsupported key '{keyName}'. Try enter, tab, escape, backspace, space, arrows, a-z, 0-9, f1-f12.");
        SendVirtualKey(hwnd, vk);
        return $"Sent '{keyName}' to background window via PostMessage (zero focus).";
    }, ct);

    public Task<string> ScrollBackgroundAsync(nint hwnd, int lines, int? x = null, int? y = null, CancellationToken ct = default) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        EnsureAllowedWindow(hwnd);
        if (!GetWindowRect(hwnd, out var rc))
            throw new Miss("Could not read window bounds.");
        int sx = x ?? Math.Max(10, (rc.Right - rc.Left) / 2);
        int sy = y ?? Math.Max(10, (rc.Bottom - rc.Top) / 2);
        var target = ResolveChildTarget(hwnd, sx, sy, out _, out _);
        int screenX = rc.Left + sx;
        int screenY = rc.Top + sy;
        var wParam = (nint)((lines * WHEEL_DELTA) << 16);
        var lParam = MakeLParam(screenX, screenY);
        PostMessageW(target, WM_MOUSEWHEEL, wParam, lParam);
        return $"Scrolled background window by {lines} line(s) via PostMessage (zero focus).";
    }, ct);

    private static (bool Hit, string Msg, POINT? FallbackPt) TryInvokeUiaElement(nint hwnd, string query, bool doubleClick)
    {
        try
        {
            using var uia = new UIA3Automation();
            var root = uia.FromHandle(hwnd);
            if (root is null) return (false, "", null);
            var el = FindElementByName(root, query, preferEditable: false);
            if (el is null) return (false, "", null);
            if (el.Properties.IsPassword.ValueOrDefault)
                throw new Miss($"Refused interacting with password field '{query}'.");

            if (!doubleClick)
            {
                if (el.Patterns.Invoke.IsSupported)
                {
                    el.Patterns.Invoke.Pattern.Invoke();
                    return (true, $"Invoked background element \"{el.Name}\" via UIA (zero focus).", null);
                }
                if (el.Patterns.Toggle.IsSupported)
                {
                    el.Patterns.Toggle.Pattern.Toggle();
                    return (true, $"Toggled background element \"{el.Name}\" via UIA (zero focus).", null);
                }
                if (el.Patterns.SelectionItem.IsSupported)
                {
                    el.Patterns.SelectionItem.Pattern.Select();
                    return (true, $"Selected background element \"{el.Name}\" via UIA (zero focus).", null);
                }
                if (el.Patterns.ExpandCollapse.IsSupported)
                {
                    var st = el.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.ValueOrDefault;
                    if (st == ExpandCollapseState.Collapsed) el.Patterns.ExpandCollapse.Pattern.Expand();
                    else el.Patterns.ExpandCollapse.Pattern.Collapse();
                    return (true, $"Toggled expand/collapse on \"{el.Name}\" via UIA (zero focus).", null);
                }
            }

            if (GetWindowRect(hwnd, out var wr))
            {
                var br = el.BoundingRectangle;
                var pt = new POINT
                {
                    X = (int)(br.Left - wr.Left + br.Width / 2),
                    Y = (int)(br.Top - wr.Top + br.Height / 2),
                };
                return (false, "", pt);
            }
        }
        catch (Miss) { throw; }
        catch (Exception ex) { Native.Log("seat uia invoke", ex); }
        return (false, "", null);
    }

    private static AutomationElement? FindElementByName(AutomationElement root, string query, bool preferEditable)
    {
        var all = root.FindAllDescendants();
        AutomationElement? contains = null;
        foreach (var el in all)
        {
            try
            {
                if (el.Properties.IsOffscreen.ValueOrDefault) continue;
                var name = (el.Name ?? "").Trim();
                if (name.Length == 0) continue;
                bool exact = name.Equals(query, StringComparison.OrdinalIgnoreCase);
                bool part = name.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!exact && !part) continue;
                if (preferEditable && el.ControlType is ControlType.Edit or ControlType.Document or ControlType.ComboBox)
                    return el;
                if (exact) return el;
                contains ??= el;
            }
            catch { }
        }
        return contains;
    }

    private static nint ResolveChildTarget(nint topHwnd, int winRelX, int winRelY, out int childX, out int childY)
    {
        if (!GetWindowRect(topHwnd, out var rc))
        {
            childX = winRelX;
            childY = winRelY;
            return topHwnd;
        }
        var screenPt = new POINT { X = rc.Left + winRelX, Y = rc.Top + winRelY };
        var current = topHwnd;
        for (int depth = 0; depth < 6; depth++)
        {
            var clientPt = screenPt;
            if (!ScreenToClient(current, ref clientPt)) break;
            var child = ChildWindowFromPointEx(current, clientPt, CWP_SKIPINVISIBLE | CWP_SKIPDISABLED | CWP_SKIPTRANSPARENT);
            if (child == 0 || child == current) break;
            current = child;
        }
        var finalPt = screenPt;
        if (ScreenToClient(current, ref finalPt))
        {
            childX = finalPt.X;
            childY = finalPt.Y;
        }
        else
        {
            childX = winRelX;
            childY = winRelY;
        }
        return current;
    }

    private static void SendVirtualKey(nint hwnd, uint vk)
    {
        var scan = MapVirtualKeyW(vk, 0);
        nint downL = (nint)(1 | (scan << 16));
        nint upL = (nint)(1 | (scan << 16) | (1u << 30) | (1u << 31));
        PostMessageW(hwnd, WM_KEYDOWN, (nint)vk, downL);
        PostMessageW(hwnd, WM_KEYUP, (nint)vk, upL);
    }

    private static nint MakeLParam(int x, int y) => (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    private static void EnsureAllowedWindow(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd))
            throw new Miss("Background window no longer exists.");
        var info = Front.Of(hwnd);
        if (info is not null && IsPrivateOrSensitive(info.Exe, info.Title))
            throw new Miss($"Refused background access to private/password window '{info.Title}'.");
    }

    private static bool IsPrivateOrSensitive(string? exe, string? title) =>
        ScreenLook.Secret(exe ?? "")
        || Safety.IsPasswordApp(exe ?? "")
        || Safety.IsPasswordApp(title ?? "")
        || TimelinePrivacy.IsSensitiveWindow(exe ?? "", title ?? "");

    private static int ScoreWindowMatch(string query, string title, string exe)
    {
        if (title.Equals(query, StringComparison.OrdinalIgnoreCase) || exe.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 100;
        var exeNoExt = Path.GetFileNameWithoutExtension(exe);
        if (exeNoExt.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 90;
        if (title.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 60;
        if (exe.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 50;
        return 0;
    }

    private static bool TryParseHwnd(string raw, out nint hwnd)
    {
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(raw[2..], System.Globalization.NumberStyles.HexNumber, null, out var hx) && hx > 0)
        {
            hwnd = (nint)hx;
            return true;
        }
        if (long.TryParse(raw, out var dec) && dec > 65535)
        {
            hwnd = (nint)dec;
            return true;
        }
        hwnd = 0;
        return false;
    }

    internal static (byte[] Jpeg, int Width, int Height) EncodeScaledJpeg(Drawing.Bitmap src, int maxWidth, long quality)
    {
        int outW = src.Width;
        int outH = src.Height;
        Drawing.Bitmap? scaled = null;
        try
        {
            Drawing.Bitmap encodeTarget = src;
            if (maxWidth > 0 && src.Width > maxWidth)
            {
                outW = maxWidth;
                outH = Math.Max(1, (int)Math.Round(src.Height * (maxWidth / (double)src.Width)));
                scaled = new Drawing.Bitmap(outW, outH, Imaging.PixelFormat.Format24bppRgb);
                using var g = Drawing.Graphics.FromImage(scaled);
                g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, outW, outH);
                encodeTarget = scaled;
            }
            var jpegCodec = Imaging.ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == Imaging.ImageFormat.Jpeg.Guid);
            using var ms = new MemoryStream();
            if (jpegCodec is not null)
            {
                using var ep = new Imaging.EncoderParameters(1);
                ep.Param[0] = new Imaging.EncoderParameter(Imaging.Encoder.Quality, quality);
                encodeTarget.Save(ms, jpegCodec, ep);
            }
            else
            {
                encodeTarget.Save(ms, Imaging.ImageFormat.Jpeg);
            }
            return (ms.ToArray(), outW, outH);
        }
        finally
        {
            scaled?.Dispose();
        }
    }
}
