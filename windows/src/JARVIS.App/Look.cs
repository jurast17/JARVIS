using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Captures single JPEG screenshots in memory (never written to disk) for multimodal Gemini grounding.
/// Supports adaptive resolution/quality, non-destructive in-memory coordinate grids, Set-of-Mark (SoM) badges,
/// and 1:1 native region zoom crops.
/// Excludes password managers and respects <c>WDA_EXCLUDEFROMCAPTURE</c> (so JARVIS's own pill never appears).
/// </summary>
internal static class ScreenLook
{
    public const double StandardLongest = 1280.0;
    public const double HighLongest = 1600.0;
    public const long StandardJpegQuality = 78L;
    public const long HighJpegQuality = 86L;

    private const int MaxMarks = 40;

    private static readonly Regex SecretApp = new(
        @"(?i)(1password|agilebits|bitwarden|keepass|dashlane|lastpass|enpass|nordpass|proton\.?pass|roboform|keeper|strongbox)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex VisualWorkspaceApp = new(
        @"(?i)(mspaint|krita|photoshop|figma|blender|gimp|capcut|obs64|premiere|resolve|inkscape|aseprite)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);

    public static bool Secret(string? exe) => !string.IsNullOrEmpty(exe) && SecretApp.IsMatch(exe);

    /// <summary>
    /// True when the front app is a visual/creative/media workspace or exposes very sparse UIA targets (&lt; 8),
    /// signalling that high-resolution screenshots and a coordinate grid will aid visual grounding.
    /// </summary>
    public static bool IsVisualWorkspace(string? exe, int targetCount) =>
        targetCount < 8 || (!string.IsNullOrEmpty(exe) && VisualWorkspaceApp.IsMatch(exe));

    /// <summary>The root window PID currently visible at a physical desktop coordinate (walks past WacOS titlebar/shell chrome).</summary>
    public static int OwnerAt(PointD point)
    {
        var px = (int)Math.Round(point.X);
        var py = (int)Math.Round(point.Y);
        var hit = WindowFromPoint(new POINT { X = px, Y = py });
        if (hit == 0) return 0;
        var root = GetAncestor(hit, GA_ROOT);
        if (root == 0) root = hit;
        // Walk down Z-order past WacOS macOS-style titlebar overlays / shell chrome so clicks near titlebars don't falsely abort.
        for (int hops = 0; root != 0 && hops < 12; hops++)
        {
            var pid = Pid(root);
            var exe = Path.GetFileName(Front.ExePathOf(pid) ?? "");
            var isChrome = string.Equals(exe, "WacOSTitleBars.exe", StringComparison.OrdinalIgnoreCase) || Front.IsShell(root);
            if (!isChrome) return pid;
            var next = GetWindow(root, GW_HWNDNEXT);
            root = 0;
            while (next != 0)
            {
                if (IsWindowVisible(next) && !Cloaked(next))
                {
                    var r = FrameRect(next);
                    if (px >= r.Left && px < r.Right && py >= r.Top && py < r.Bottom) { root = next; break; }
                }
                next = GetWindow(next, GW_HWNDNEXT);
            }
        }
        return 0;
    }

    /// <summary>
    /// Takes a JPEG screenshot of the front window (plus popups) or the whole monitor containing it.
    /// Optionally renders an in-memory coordinate grid and/or capped Set-of-Mark (SoM) badges onto the captured bitmap.
    /// </summary>
    public static Glimpse Take(
        Front front,
        bool whole,
        bool grid = false,
        IReadOnlyList<Target>? marks = null,
        bool highRes = false)
    {
        if (!whole && Secret(front.Exe))
            throw new Miss("I never take pictures of password apps.");

        var screenRect = MonitorBounds(front.Hwnd);

        RECT target = screenRect;
        if (!whole)
        {
            var r = FrameRect(front.Hwnd);
            foreach (var pop in front.Popups())
            {
                var pr = FrameRect(pop);
                if (pr.Right > pr.Left && pr.Bottom > pr.Top)
                {
                    r.Left = Math.Min(r.Left, pr.Left);
                    r.Top = Math.Min(r.Top, pr.Top);
                    r.Right = Math.Max(r.Right, pr.Right);
                    r.Bottom = Math.Max(r.Bottom, pr.Bottom);
                }
            }
            target = new RECT
            {
                Left = Math.Max(r.Left, screenRect.Left),
                Top = Math.Max(r.Top, screenRect.Top),
                Right = Math.Min(r.Right, screenRect.Right),
                Bottom = Math.Min(r.Bottom, screenRect.Bottom),
            };
        }

        var w = target.Right - target.Left;
        var h = target.Bottom - target.Top;
        if (w <= 8 || h <= 8) throw new Miss("That window is not visible on a screen.");

        var area = new RectD(target.Left, target.Top, w, h);
        var maxLongest = highRes ? HighLongest : StandardLongest;
        var quality = highRes ? HighJpegQuality : StandardJpegQuality;
        var (outW, outH) = FitTakeSize(w, h, maxLongest);

        using var bmp = CaptureAndScale(target.Left, target.Top, w, h, outW, outH, fastScale: !highRes);
        if (grid) DrawGrid(bmp, step: 100);
        if (marks is { Count: > 0 }) DrawMarks(bmp, area, marks);

        return new Glimpse(EncodeJpeg(bmp, quality), outW, outH, area, whole);
    }

    /// <summary>
    /// Captures a desktop sub-rectangle at 1:1 native pixels (downscaling only above 1600px, and gently upscaling 2x
    /// only when the region is tiny &lt; 260px) so Gemini can inspect fine details and click exact desktop coordinates.
    /// </summary>
    public static Glimpse Crop(Front front, RectD desktopRect, bool grid = true)
    {
        if (Secret(front.Exe))
            throw new Miss("I never take pictures of password apps.");

        if (!double.IsFinite(desktopRect.X) || !double.IsFinite(desktopRect.Y) ||
            !double.IsFinite(desktopRect.Width) || !double.IsFinite(desktopRect.Height))
            throw new Miss("That zoom area is not valid.");

        var screenRect = MonitorBounds(front.Hwnd);
        var left = Math.Max(screenRect.Left, (int)Math.Floor(desktopRect.MinX));
        var top = Math.Max(screenRect.Top, (int)Math.Floor(desktopRect.MinY));
        var right = Math.Min(screenRect.Right, (int)Math.Ceiling(desktopRect.MaxX));
        var bottom = Math.Min(screenRect.Bottom, (int)Math.Ceiling(desktopRect.MaxY));

        var w = right - left;
        var h = bottom - top;
        if (w < 16 || h < 16)
            throw new Miss("That zoom area is too small or outside the screen.");

        var clampedDesktopArea = new RectD(left, top, w, h);
        var (outW, outH) = FitCropSize(w, h);

        using var bmp = CaptureAndScale(left, top, w, h, outW, outH);
        if (grid)
        {
            var step = Math.Max(outW, outH) <= 600 ? 50 : 100;
            DrawGrid(bmp, step);
        }

        return new Glimpse(EncodeJpeg(bmp, HighJpegQuality), outW, outH, clampedDesktopArea, whole: false);
    }

    private static RECT MonitorBounds(nint hwnd)
    {
        var mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfoW(mon, ref info)
            ? info.rcMonitor
            : new RECT { Left = 0, Top = 0, Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) };
    }

    private static int RoundPx(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    private static (int Width, int Height) FitTakeSize(int w, int h, double maxLongest)
    {
        var longest = Math.Max(w, h);
        if (longest <= 0) return (1, 1);
        if (longest > maxLongest)
        {
            var scale = maxLongest / longest;
            return (Math.Max(1, RoundPx(w * scale)), Math.Max(1, RoundPx(h * scale)));
        }
        // Small windows get up to 2x scale so tiny UI text stays readable; larger windows keep crisp 1:1 native pixels.
        if (w <= 640 && h <= 640)
        {
            var scale = Math.Min(2.0, maxLongest / longest);
            return (Math.Max(1, RoundPx(w * scale)), Math.Max(1, RoundPx(h * scale)));
        }
        return (w, h);
    }

    private static (int Width, int Height) FitCropSize(int w, int h)
    {
        var longest = Math.Max(w, h);
        if (longest <= 0) return (1, 1);
        if (longest > HighLongest)
        {
            var scale = HighLongest / longest;
            return (Math.Max(1, RoundPx(w * scale)), Math.Max(1, RoundPx(h * scale)));
        }
        if (longest < 260)
        {
            return (w * 2, h * 2);
        }
        return (w, h);
    }

    private static Bitmap CaptureAndScale(int left, int top, int w, int h, int outW, int outH, bool fastScale = false)
    {
        var raw = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        try
        {
            using (var g = Graphics.FromImage(raw))
            {
                g.CopyFromScreen(left, top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                DrawCursor(g, left, top, w, h);
            }

            if (outW == w && outH == h)
                return raw;

            var resized = new Bitmap(outW, outH, PixelFormat.Format24bppRgb);
            try
            {
                using var g = Graphics.FromImage(resized);
                if (fastScale)
                {
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.CompositingQuality = CompositingQuality.HighSpeed;
                }
                else
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                }
                using var attrs = new ImageAttributes();
                attrs.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(raw, new Rectangle(0, 0, outW, outH), 0, 0, w, h, GraphicsUnit.Pixel, attrs);
            }
            catch
            {
                resized.Dispose();
                throw;
            }
            raw.Dispose();
            return resized;
        }
        catch
        {
            raw.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Draws the real Windows mouse cursor (plus a subtle high-contrast cyan hotspot halo) directly onto
    /// the in-memory capture bitmap so Gemini always sees exactly where the cursor is pointing.
    /// </summary>
    internal static void DrawCursor(Graphics g, int captureLeft, int captureTop, int captureW, int captureH)
    {
        try
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == 0)
                return;

            int hx = ci.ptScreenPos.X - captureLeft;
            int hy = ci.ptScreenPos.Y - captureTop;
            if (hx < -32 || hy < -32 || hx > captureW + 32 || hy > captureH + 32)
                return;

            if (hx >= 0 && hy >= 0 && hx <= captureW && hy <= captureH)
            {
                var prevSmooth = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var shadowPen = new Pen(Color.FromArgb(170, 0, 0, 0), 3.0f);
                using var ringPen = new Pen(Color.FromArgb(225, 0, 212, 255), 1.8f);
                g.DrawEllipse(shadowPen, hx - 9f, hy - 9f, 18f, 18f);
                g.DrawEllipse(ringPen, hx - 9f, hy - 9f, 18f, 18f);
                g.SmoothingMode = prevSmooth;
            }

            if (GetIconInfo(ci.hCursor, out var ii))
            {
                try
                {
                    var hdc = g.GetHdc();
                    try
                    {
                        DrawIconEx(hdc, hx - ii.xHotspot, hy - ii.yHotspot, ci.hCursor, 0, 0, 0, 0, DI_NORMAL);
                    }
                    finally
                    {
                        g.ReleaseHdc(hdc);
                    }
                }
                finally
                {
                    if (ii.hbmMask != 0) DeleteObject(ii.hbmMask);
                    if (ii.hbmColor != 0) DeleteObject(ii.hbmColor);
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// Draws a subtle semi-transparent cyan/slate coordinate grid with 4px edge ticks and compact high-contrast
    /// border labels in output picture coordinates strictly onto the in-memory screenshot bitmap.
    /// </summary>
    private static void DrawGrid(Bitmap bmp, int step)
    {
        var w = bmp.Width;
        var h = bmp.Height;
        if (w < 32 || h < 32 || step < 16) return;

        using var g = Graphics.FromImage(bmp);

        // Pass 1: razor-sharp 1px gridlines and 4px border ticks (no anti-aliasing bleed).
        g.SmoothingMode = SmoothingMode.None;
        using (var gridPen = new Pen(Color.FromArgb(36, 40, 185, 225), 1f))
        using (var tickPen = new Pen(Color.FromArgb(200, 56, 205, 245), 1f))
        {
            var topTick = Math.Min(4, h - 1);
            var leftTick = Math.Min(4, w - 1);
            for (int x = step; x < w; x += step)
            {
                g.DrawLine(gridPen, x, 0, x, h - 1);
                g.DrawLine(tickPen, x, 0, x, topTick);
            }
            for (int y = step; y < h; y += step)
            {
                g.DrawLine(gridPen, 0, y, w - 1, y);
                g.DrawLine(tickPen, 0, y, leftTick, y);
            }
        }

        // Pass 2: high-contrast coordinate labels along top and left borders.
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fmt = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        using var pillFill = new SolidBrush(Color.FromArgb(196, 15, 23, 42));
        using var pillBorder = new Pen(Color.FromArgb(145, 56, 189, 248), 1f);
        using var textBrush = new SolidBrush(Color.FromArgb(245, 236, 250, 255));

        float lastTopRight = 24f;
        for (int x = step; x < w - 14; x += step)
        {
            var label = x.ToString(CultureInfo.InvariantCulture);
            var sz = g.MeasureString(label, font, PointF.Empty, fmt);
            var pillW = Math.Max(18f, (float)Math.Ceiling(sz.Width) + 6f);
            var pillH = Math.Max(12f, (float)Math.Ceiling(sz.Height) + 2f);
            var rx = Math.Clamp(x - pillW * 0.5f, 24f, Math.Max(24f, w - pillW - 2f));
            const float ry = 4f;
            if (rx <= lastTopRight + 2f || rx + pillW > w - 1f || ry + pillH > h - 1f) continue;

            var rect = new RectangleF(rx, ry, pillW, pillH);
            using var path = CreateRoundedRectPath(rect, 3f);
            g.FillPath(pillFill, path);
            g.DrawPath(pillBorder, path);
            g.DrawString(label, font, textBrush, rect, fmt);
            lastTopRight = rect.Right;
        }

        float lastLeftBottom = 20f;
        for (int y = step; y < h - 10; y += step)
        {
            var label = y.ToString(CultureInfo.InvariantCulture);
            var sz = g.MeasureString(label, font, PointF.Empty, fmt);
            var pillW = Math.Max(18f, (float)Math.Ceiling(sz.Width) + 6f);
            var pillH = Math.Max(12f, (float)Math.Ceiling(sz.Height) + 2f);
            const float rx = 4f;
            var ry = Math.Clamp(y - pillH * 0.5f, 20f, Math.Max(20f, h - pillH - 2f));
            if (ry <= lastLeftBottom + 2f || rx + pillW > w - 1f || ry + pillH > h - 1f) continue;

            var rect = new RectangleF(rx, ry, pillW, pillH);
            using var path = CreateRoundedRectPath(rect, 3f);
            g.FillPath(pillFill, path);
            g.DrawPath(pillBorder, path);
            g.DrawString(label, font, textBrush, rect, fmt);
            lastLeftBottom = rect.Bottom;
        }
    }

    /// <summary>
    /// Draws capped (up to 40) non-overlapping 1-based Set-of-Mark (SoM) numbered badges at the top-left corner
    /// of visible UI controls inside <paramref name="area"/>. Skips huge containers (&gt; 45% area) and tiny (&lt; 6px) boxes.
    /// </summary>
    private static void DrawMarks(Bitmap bmp, RectD area, IReadOnlyList<Target> marks)
    {
        var outW = bmp.Width;
        var outH = bmp.Height;
        if (area.Width <= 0 || area.Height <= 0 || outW < 16 || outH < 16 || marks.Count == 0) return;

        var scaleX = outW / area.Width;
        var scaleY = outH / area.Height;
        var maxBoxArea = (double)outW * outH * 0.45;
        var placed = new List<RectangleF>(MaxMarks);

        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fmt = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        using var pillFill = new SolidBrush(Color.FromArgb(224, 15, 23, 42));
        using var pillBorder = new Pen(Color.FromArgb(215, 56, 189, 248), 1f);
        using var textBrush = new SolidBrush(Color.White);

        for (int i = 0; i < marks.Count && placed.Count < MaxMarks; i++)
        {
            var r = marks[i].Rect;
            if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Width) || !double.IsFinite(r.Height))
                continue;
            if (r.Width <= 0 || r.Height <= 0)
                continue;

            var pxLeft = (r.MinX - area.MinX) * scaleX;
            var pxTop = (r.MinY - area.MinY) * scaleY;
            var pxRight = (r.MaxX - area.MinX) * scaleX;
            var pxBottom = (r.MaxY - area.MinY) * scaleY;

            var rawW = pxRight - pxLeft;
            var rawH = pxBottom - pxTop;
            if (rawW < 6.0 || rawH < 6.0) continue;
            if (rawW * rawH > maxBoxArea) continue;

            var visLeft = Math.Clamp(pxLeft, 0.0, outW);
            var visTop = Math.Clamp(pxTop, 0.0, outH);
            var visRight = Math.Clamp(pxRight, 0.0, outW);
            var visBottom = Math.Clamp(pxBottom, 0.0, outH);
            if (visRight - visLeft < 6.0 || visBottom - visTop < 6.0) continue;

            var label = (i + 1).ToString(CultureInfo.InvariantCulture);
            var sz = g.MeasureString(label, font, PointF.Empty, fmt);
            var badgeW = Math.Max(14f, (float)Math.Ceiling(sz.Width) + 6f);
            var badgeH = Math.Max(13f, (float)Math.Ceiling(sz.Height) + 2f);
            var bx = Math.Clamp((float)visLeft, 1f, Math.Max(1f, outW - badgeW - 1f));
            var by = Math.Clamp((float)visTop, 1f, Math.Max(1f, outH - badgeH - 1f));
            var rect = new RectangleF(bx, by, badgeW, badgeH);
            var padded = RectangleF.Inflate(rect, 1f, 1f);

            var overlaps = false;
            for (int p = 0; p < placed.Count; p++)
            {
                if (placed[p].IntersectsWith(padded))
                {
                    overlaps = true;
                    break;
                }
            }
            if (overlaps) continue;

            placed.Add(padded);
            using var path = CreateRoundedRectPath(rect, 3f);
            g.FillPath(pillFill, path);
            g.DrawPath(pillBorder, path);
            g.DrawString(label, font, textBrush, rect, fmt);
        }
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static byte[] EncodeJpeg(Bitmap bmp, long quality)
    {
        using var ms = new MemoryStream();
        if (JpegCodec is not null)
        {
            using var enc = new EncoderParameters(1);
            using var param = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Math.Clamp(quality, 1L, 100L));
            enc.Param[0] = param;
            bmp.Save(ms, JpegCodec, enc);
        }
        else
        {
            bmp.Save(ms, ImageFormat.Jpeg);
        }
        return ms.ToArray();
    }
}
