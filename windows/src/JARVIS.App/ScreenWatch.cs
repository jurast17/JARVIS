using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Watch Mode 2.0 local visual-diff watcher (zero API keys, zero yellow WGC border).
/// Captures occluded background windows via <c>PrintWindow(PW_RENDERFULLCONTENT)</c> with a clean
/// <c>CopyFromScreen</c> fallback, reuses pooled capture bitmaps to avoid GC churn, runs 8x6 tile-grid
/// diffing with exposure-flicker suppression via <see cref="WatchMath.CompareTiles"/>, and composes a
/// 2x2 temporal filmstrip montage (<c>T-1 BEFORE</c>, <c>T0 CHANGE</c>, <c>T+1</c>, <c>T+2</c>) whenever
/// significant change occurs so Gemini perceives real motion in a single turn.
/// </summary>
internal sealed class ScreenWatch : IDisposable
{
    public const int MinDispatchGapMs = 2500;
    public const int SettleDelayMs = 350;
    public const int FilmstripStepMs = 200;
    public const int MaxWatchMinutes = 20;
    public const int MaxPanelWidth = 640;
    public const int MaxPanelHeight = 360;
    public const int MaxMontageWidth = 1280;
    public const int MaxMontageHeight = 720;
    public const long MontageJpegQuality = 78L;

    private const uint PW_RENDERFULLCONTENT = 0x2;

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);

    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);

    private readonly object gate = new();
    private CancellationTokenSource? cts;
    private volatile bool active;
    private string goal = "";
    private string targetApp = "";

    public bool Active => active;
    public string Goal => goal;
    public string TargetApp => targetApp;

    /// <summary>Raised when an initial baseline frame or a 2x2 temporal filmstrip montage is ready for Gemini inspection.</summary>
    public event Action<Front, Glimpse, string, bool>? FrameReady;
    /// <summary>Raised when Watch Mode ends (with an optional user-facing reason).</summary>
    public event Action<string?>? Stopped;

    public void Start(Front target, string watchGoal, int intervalMs, Func<bool> busyCheck)
    {
        if (target.Hwnd == 0) throw new Miss("Open the window you want me to watch first.");
        if (ScreenLook.Secret(target.Exe)) throw new Miss("I never watch password apps.");

        var clampedMs = Math.Clamp(intervalMs, 800, 5000);
        var cleanGoal = string.IsNullOrWhiteSpace(watchGoal) ? "report meaningful visual changes" : watchGoal.Trim();

        CancellationToken token;
        lock (gate)
        {
            StopLocked();
            cts = new CancellationTokenSource();
            token = cts.Token;
            active = true;
            goal = cleanGoal;
            targetApp = target.Name;
        }

        _ = Task.Run(async () =>
        {
            string? endReason = null;
            Bitmap? rawBitmap = null;
            Bitmap? thumbBitmap = null;
            Bitmap? prevFrame = null;
            byte[]? rowBuffer = null;

            try
            {
                var started = DateTimeOffset.UtcNow;
                var lastDispatch = Environment.TickCount64;
                thumbBitmap = new Bitmap(WatchMath.ThumbWidth, WatchMath.ThumbHeight, PixelFormat.Format24bppRgb);

                var thumbA = new byte[WatchMath.ThumbWidth * WatchMath.ThumbHeight];
                var thumbB = new byte[WatchMath.ThumbWidth * WatchMath.ThumbHeight];
                bool hasBaseline = false;

                // Capture and dispatch the baseline frame immediately via PrintWindow (with fallback) so JARVIS knows the starting state.
                if (IsWindow(target.Hwnd) && !IsIconic(target.Hwnd))
                {
                    try
                    {
                        var cap = CaptureWindow(target.Hwnd, ref rawBitmap);
                        ExtractGrayThumb(cap.Raw, cap.SrcRect, thumbBitmap, thumbA, ref rowBuffer);
                        hasBaseline = true;

                        var (panelW, panelH) = FitSize(cap.SrcRect.Width, cap.SrcRect.Height, MaxPanelWidth, MaxPanelHeight);
                        prevFrame = CapturePanel(cap.Raw, cap.SrcRect, panelW, panelH, prevFrame);

                        var firstPic = EncodeSingleFrame(cap.Raw, cap.SrcRect, cap.DesktopArea);
                        AppLog.Info("watch", $"started app={target.Name} interval={clampedMs}ms printWindow={cap.UsedPrintWindow}");
                        FrameReady?.Invoke(target, firstPic, cleanGoal, true);
                    }
                    catch (Exception e)
                    {
                        Native.Log("watch baseline", e);
                    }
                }

                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(clampedMs, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) break;

                    if ((DateTimeOffset.UtcNow - started).TotalMinutes >= MaxWatchMinutes)
                    {
                        endReason = "Watch Mode ended after 20 minutes.";
                        break;
                    }
                    if (!IsWindow(target.Hwnd))
                    {
                        endReason = "Watched window closed.";
                        break;
                    }
                    if (IsIconic(target.Hwnd) || busyCheck()) continue;

                    WindowCapture cap;
                    try
                    {
                        cap = CaptureWindow(target.Hwnd, ref rawBitmap);
                        ExtractGrayThumb(cap.Raw, cap.SrcRect, thumbBitmap, thumbB, ref rowBuffer);
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    if (!hasBaseline)
                    {
                        (thumbA, thumbB) = (thumbB, thumbA);
                        hasBaseline = true;
                        var (pw, ph) = FitSize(cap.SrcRect.Width, cap.SrcRect.Height, MaxPanelWidth, MaxPanelHeight);
                        prevFrame = CapturePanel(cap.Raw, cap.SrcRect, pw, ph, prevFrame);
                        continue;
                    }

                    var diff = WatchMath.CompareTiles(thumbA, thumbB);
                    if (diff.LooksLikeGlobalFlicker)
                    {
                        // Re-baseline silently to the new exposure/lighting level so subsequent real motion diffs cleanly.
                        (thumbA, thumbB) = (thumbB, thumbA);
                        var (pw, ph) = FitSize(cap.SrcRect.Width, cap.SrcRect.Height, MaxPanelWidth, MaxPanelHeight);
                        prevFrame = CapturePanel(cap.Raw, cap.SrcRect, pw, ph, prevFrame);
                        continue;
                    }

                    if (!WatchMath.SignificantTile(diff)) continue;
                    if (Environment.TickCount64 - lastDispatch < MinDispatchGapMs) continue;

                    // Triggered: compose a 2x2 IG-VLM temporal filmstrip montage (T-1 BEFORE, T0 CHANGE, T+1, T+2).
                    var (panelW, panelH) = FitSize(cap.SrcRect.Width, cap.SrcRect.Height, MaxPanelWidth, MaxPanelHeight);
                    Bitmap? t0 = null;
                    Bitmap? t1 = null;
                    Bitmap? t2 = null;
                    Glimpse? montage = null;

                    try
                    {
                        t0 = CapturePanel(cap.Raw, cap.SrcRect, panelW, panelH, existing: null);
                        if (prevFrame is null)
                            prevFrame = CapturePanel(cap.Raw, cap.SrcRect, panelW, panelH, existing: null);

                        var latestArea = cap.DesktopArea;

                        await Task.Delay(FilmstripStepMs, token).ConfigureAwait(false);
                        if (token.IsCancellationRequested || !IsWindow(target.Hwnd)) break;

                        if (!IsIconic(target.Hwnd))
                        {
                            try
                            {
                                var cap1 = CaptureWindow(target.Hwnd, ref rawBitmap);
                                t1 = CapturePanel(cap1.Raw, cap1.SrcRect, panelW, panelH, existing: null);
                                latestArea = cap1.DesktopArea;
                            }
                            catch (Exception) { }
                        }
                        t1 ??= (Bitmap)t0.Clone();

                        await Task.Delay(FilmstripStepMs, token).ConfigureAwait(false);
                        if (token.IsCancellationRequested || !IsWindow(target.Hwnd)) break;

                        bool gotT2 = false;
                        if (!IsIconic(target.Hwnd))
                        {
                            try
                            {
                                var cap2 = CaptureWindow(target.Hwnd, ref rawBitmap);
                                t2 = CapturePanel(cap2.Raw, cap2.SrcRect, panelW, panelH, existing: null);
                                ExtractGrayThumb(cap2.Raw, cap2.SrcRect, thumbBitmap, thumbA, ref rowBuffer);
                                latestArea = cap2.DesktopArea;
                                gotT2 = true;
                            }
                            catch (Exception) { }
                        }

                        if (!gotT2 || t2 is null)
                        {
                            t2?.Dispose();
                            t2 = (Bitmap)t1.Clone();
                            (thumbA, thumbB) = (thumbB, thumbA);
                        }

                        if (!busyCheck())
                        {
                            montage = ComposeFilmstripMontage(prevFrame, t0, t1, t2, panelW, panelH, latestArea);
                        }

                        // Promote T+2 to be the rolling T-1 BEFORE frame for the next change event.
                        prevFrame.Dispose();
                        prevFrame = t2;
                        t2 = null;
                    }
                    finally
                    {
                        t0?.Dispose();
                        t1?.Dispose();
                        t2?.Dispose();
                    }

                    if (montage is null || token.IsCancellationRequested || !IsWindow(target.Hwnd))
                        continue;

                    lastDispatch = Environment.TickCount64;
                    AppLog.Info(
                        "watch",
                        $"change delta={diff.GlobalMeanDelta:0.000} frac={diff.ChangedFraction:0.000} maxTile={diff.MaxTileDelta:0.000} tiles={diff.ActiveTiles}");
                    FrameReady?.Invoke(target, montage, cleanGoal, false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Native.Log("watch", e);
                endReason = "Watch Mode stopped unexpectedly.";
            }
            finally
            {
                rawBitmap?.Dispose();
                thumbBitmap?.Dispose();
                prevFrame?.Dispose();

                var wasActive = false;
                lock (gate)
                {
                    if (cts is not null && cts.Token == token)
                    {
                        wasActive = active;
                        active = false;
                        goal = "";
                        targetApp = "";
                        cts.Dispose();
                        cts = null;
                    }
                }
                if (wasActive)
                {
                    AppLog.Info("watch", "stopped");
                    Stopped?.Invoke(endReason);
                }
            }
        });
    }

    public void Stop(string? reason = null)
    {
        bool wasActive;
        lock (gate)
        {
            wasActive = active;
            StopLocked();
            active = false;
            goal = "";
            targetApp = "";
        }
        if (wasActive)
        {
            AppLog.Info("watch", "stopped");
            Stopped?.Invoke(reason);
        }
    }

    private void StopLocked()
    {
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
        cts = null;
    }

    private readonly record struct WindowCapture(Bitmap Raw, Rectangle SrcRect, RectD DesktopArea, bool UsedPrintWindow);

    private static Bitmap EnsureRawBitmap(ref Bitmap? pooled, int w, int h)
    {
        if (pooled is not null && pooled.Width == w && pooled.Height == h)
            return pooled;

        pooled?.Dispose();
        pooled = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        return pooled;
    }

    private static WindowCapture CaptureWindow(nint hwnd, ref Bitmap? pooledRaw)
    {
        var win = Rect(hwnd);
        var frame = FrameRect(hwnd);
        var winW = win.Right - win.Left;
        var winH = win.Bottom - win.Top;

        if (winW > 8 && winH > 8)
        {
            var raw = EnsureRawBitmap(ref pooledRaw, winW, winH);
            bool printed;
            using (var g = Graphics.FromImage(raw))
            {
                // Clear pooled bitmap before PrintWindow so a silent no-op cannot masquerade as valid previous pixels.
                g.Clear(Color.Black);
                var hdc = g.GetHdc();
                try
                {
                    printed = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            if (printed)
            {
                int cropX = Math.Clamp(frame.Left - win.Left, 0, Math.Max(0, winW - 1));
                int cropY = Math.Clamp(frame.Top - win.Top, 0, Math.Max(0, winH - 1));
                int cropW = Math.Clamp(frame.Right - frame.Left, 1, winW - cropX);
                int cropH = Math.Clamp(frame.Bottom - frame.Top, 1, winH - cropY);
                var cropRect = (cropW > 8 && cropH > 8)
                    ? new Rectangle(cropX, cropY, cropW, cropH)
                    : new Rectangle(0, 0, winW, winH);

                if (!IsUniformOrBlack(raw, cropRect))
                {
                    var area = new RectD(win.Left + cropRect.X, win.Top + cropRect.Y, cropRect.Width, cropRect.Height);
                    return new WindowCapture(raw, cropRect, area, UsedPrintWindow: true);
                }
            }
        }

        // Clean fallback for exclusive GPU surfaces where PrintWindow fails or yields a uniform/black frame.
        var mon = MonitorBounds(hwnd);
        int left = Math.Max(frame.Left, mon.Left);
        int top = Math.Max(frame.Top, mon.Top);
        int right = Math.Min(frame.Right, mon.Right);
        int bottom = Math.Min(frame.Bottom, mon.Bottom);
        int fw = right - left;
        int fh = bottom - top;
        if (fw <= 8 || fh <= 8)
            throw new InvalidOperationException("Window not visible.");

        var fallbackRaw = EnsureRawBitmap(ref pooledRaw, fw, fh);
        using (var g = Graphics.FromImage(fallbackRaw))
        {
            g.CopyFromScreen(left, top, 0, 0, new Size(fw, fh), CopyPixelOperation.SourceCopy);
        }

        return new WindowCapture(
            fallbackRaw,
            new Rectangle(0, 0, fw, fh),
            new RectD(left, top, fw, fh),
            UsedPrintWindow: false);
    }

    private static bool IsUniformOrBlack(Bitmap bmp, Rectangle rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return true;

        const int cols = 16;
        const int rows = 12;

        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int minR = 255, maxR = 0;
            int minG = 255, maxG = 0;
            int minB = 255, maxB = 0;

            for (int ry = 0; ry < rows; ry++)
            {
                int y = Math.Clamp((int)((ry + 0.5) * rect.Height / rows), 0, rect.Height - 1);
                nint rowPtr = data.Scan0 + y * data.Stride;
                for (int cx = 0; cx < cols; cx++)
                {
                    int x = Math.Clamp((int)((cx + 0.5) * rect.Width / cols), 0, rect.Width - 1);
                    nint px = rowPtr + x * 3;
                    byte b = Marshal.ReadByte(px);
                    byte gr = Marshal.ReadByte(px + 1);
                    byte r = Marshal.ReadByte(px + 2);

                    if (r < minR) minR = r;
                    if (r > maxR) maxR = r;
                    if (gr < minG) minG = gr;
                    if (gr > maxG) maxG = gr;
                    if (b < minB) minB = b;
                    if (b > maxB) maxB = b;
                }
            }

            bool allBlack = maxR <= 3 && maxG <= 3 && maxB <= 3;
            bool allUniform = (maxR - minR) <= 2 && (maxG - minG) <= 2 && (maxB - minB) <= 2;
            return allBlack || allUniform;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static void ExtractGrayThumb(
        Bitmap raw,
        Rectangle srcRect,
        Bitmap thumb,
        byte[] grayOut,
        ref byte[]? rowBuffer)
    {
        const int tw = WatchMath.ThumbWidth;
        const int th = WatchMath.ThumbHeight;

        using (var g = Graphics.FromImage(thumb))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(raw, new Rectangle(0, 0, tw, th), srcRect, GraphicsUnit.Pixel);
        }

        var data = thumb.LockBits(new Rectangle(0, 0, tw, th), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int strideAbs = Math.Abs(data.Stride);
            if (rowBuffer is null || rowBuffer.Length < strideAbs)
                rowBuffer = new byte[strideAbs];

            for (int y = 0; y < th; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, rowBuffer, 0, strideAbs);
                int rowOut = y * tw;
                for (int x = 0; x < tw; x++)
                {
                    int off = x * 3;
                    int b = rowBuffer[off], gr = rowBuffer[off + 1], r = rowBuffer[off + 2];
                    grayOut[rowOut + x] = (byte)((r * 299 + gr * 587 + b * 114) / 1000);
                }
            }
        }
        finally
        {
            thumb.UnlockBits(data);
        }
    }

    private static Bitmap CapturePanel(Bitmap raw, Rectangle srcRect, int panelW, int panelH, Bitmap? existing)
    {
        Bitmap dst = existing is not null && existing.Width == panelW && existing.Height == panelH
            ? existing
            : new Bitmap(panelW, panelH, PixelFormat.Format24bppRgb);

        if (!ReferenceEquals(dst, existing))
            existing?.Dispose();

        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        using var attrs = new ImageAttributes();
        attrs.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(raw, new Rectangle(0, 0, panelW, panelH), srcRect.X, srcRect.Y, srcRect.Width, srcRect.Height, GraphicsUnit.Pixel, attrs);
        return dst;
    }

    private static Glimpse EncodeSingleFrame(Bitmap raw, Rectangle srcRect, RectD desktopArea)
    {
        var (outW, outH) = FitSize(srcRect.Width, srcRect.Height, MaxMontageWidth, MaxMontageWidth);
        using var outBmp = CapturePanel(raw, srcRect, outW, outH, existing: null);
        return new Glimpse(EncodeJpeg(outBmp, MontageJpegQuality), outW, outH, desktopArea, whole: false);
    }

    private static Glimpse ComposeFilmstripMontage(
        Bitmap tMinus1,
        Bitmap t0,
        Bitmap t1,
        Bitmap t2,
        int panelW,
        int panelH,
        RectD desktopArea)
    {
        int montageW = Math.Clamp(panelW * 2, 2, MaxMontageWidth);
        int montageH = Math.Clamp(panelH * 2, 2, MaxMontageHeight);
        int halfW = montageW / 2;
        int halfH = montageH / 2;

        using var montage = new Bitmap(montageW, montageH, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(montage))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            using (var attrs = new ImageAttributes())
            {
                attrs.SetWrapMode(WrapMode.TileFlipXY);
                DrawPanel(g, tMinus1, new Rectangle(0, 0, halfW, halfH), attrs);
                DrawPanel(g, t0, new Rectangle(halfW, 0, montageW - halfW, halfH), attrs);
                DrawPanel(g, t1, new Rectangle(0, halfH, halfW, montageH - halfH), attrs);
                DrawPanel(g, t2, new Rectangle(halfW, halfH, montageW - halfW, montageH - halfH), attrs);
            }

            // Crisp 2px quadrant dividers.
            g.SmoothingMode = SmoothingMode.None;
            using (var divider = new Pen(Color.FromArgb(220, 15, 23, 42), 2f))
            {
                g.DrawLine(divider, halfW, 0, halfW, montageH);
                g.DrawLine(divider, 0, halfH, montageW, halfH);
            }

            // Crisp dark corner pills identifying the temporal sequence.
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float fontSize = Math.Clamp(Math.Min(halfW, halfH) * 0.055f, 9f, 12.5f);
            using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fmt = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
            };
            using var pillFill = new SolidBrush(Color.FromArgb(224, 15, 23, 42));
            using var neutralBorder = new Pen(Color.FromArgb(190, 148, 163, 184), 1f);
            using var changeBorder = new Pen(Color.FromArgb(235, 56, 189, 248), 1.25f);
            using var textBrush = new SolidBrush(Color.FromArgb(250, 248, 250, 252));

            DrawCornerPill(g, "T-1 BEFORE", 6f, 6f, halfW - 12f, font, fmt, pillFill, neutralBorder, textBrush);
            DrawCornerPill(g, "T0 CHANGE", halfW + 6f, 6f, montageW - halfW - 12f, font, fmt, pillFill, changeBorder, textBrush);
            DrawCornerPill(g, "T+1", 6f, halfH + 6f, halfW - 12f, font, fmt, pillFill, neutralBorder, textBrush);
            DrawCornerPill(g, "T+2", halfW + 6f, halfH + 6f, montageW - halfW - 12f, font, fmt, pillFill, neutralBorder, textBrush);
        }

        return new Glimpse(EncodeJpeg(montage, MontageJpegQuality), montageW, montageH, desktopArea, whole: false);
    }

    private static void DrawPanel(Graphics g, Bitmap src, Rectangle dest, ImageAttributes attrs) =>
        g.DrawImage(src, dest, 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);

    private static void DrawCornerPill(
        Graphics g,
        string label,
        float x,
        float y,
        float maxWidth,
        Font font,
        StringFormat fmt,
        Brush fill,
        Pen border,
        Brush textBrush)
    {
        if (maxWidth < 20f) return;
        var sz = g.MeasureString(label, font, PointF.Empty, fmt);
        float pillW = Math.Min(maxWidth, (float)Math.Ceiling(sz.Width) + 12f);
        float pillH = (float)Math.Ceiling(sz.Height) + 6f;
        var rect = new RectangleF(x, y, pillW, pillH);
        using var path = CreateRoundedRectPath(rect, 4f);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
        g.DrawString(label, font, textBrush, rect, fmt);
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

    private static (int Width, int Height) FitSize(int w, int h, int maxW, int maxH)
    {
        if (w <= 0 || h <= 0) return (1, 1);
        double scale = Math.Min(1.0, Math.Min((double)maxW / w, (double)maxH / h));
        int outW = Math.Max(1, (int)Math.Round(w * scale, MidpointRounding.AwayFromZero));
        int outH = Math.Max(1, (int)Math.Round(h * scale, MidpointRounding.AwayFromZero));
        return (outW, outH);
    }

    private static RECT MonitorBounds(nint hwnd)
    {
        var mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfoW(mon, ref info)
            ? info.rcMonitor
            : new RECT { Left = 0, Top = 0, Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) };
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

    public void Dispose() => Stop();
}
