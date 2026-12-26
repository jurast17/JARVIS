using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using JARVIS.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Built-in Windows 10/11 WinRT OCR fallback (zero downloads, zero API keys).
/// Extracts visible text lines with exact bounding boxes when UI Automation returns sparse controls
/// (e.g., Electron, canvas apps, PDFs, or games), reducing hallucinated pixel clicks.
/// </summary>
internal static class OcrFallback
{
    public const int SparseThreshold = 12;
    public const int MaxOcrItems = 80;
    private static readonly Lazy<OcrEngine?> CachedEngine = new(() => OcrEngine.TryCreateFromUserProfileLanguages());

    /// <summary>Runs WinRT OCR on an in-memory bitmap and returns recognized lines mapped to desktop coordinates.</summary>
    public static List<(string Text, RectD Rect)> RecognizeBitmap(Bitmap source, RectD desktopArea)
    {
        var results = new List<(string Text, RectD Rect)>();
        var engine = CachedEngine.Value;
        if (engine is null || source.Width < 8 || source.Height < 8) return results;

        using var bgra = source.PixelFormat == PixelFormat.Format32bppArgb
            ? null
            : new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        var target = bgra ?? source;
        if (bgra is not null)
        {
            using var g = Graphics.FromImage(bgra);
            g.DrawImage(source, 0, 0, source.Width, source.Height);
        }

        var rect = new Rectangle(0, 0, target.Width, target.Height);
        var data = target.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] bytes;
        try
        {
            bytes = new byte[Math.Abs(data.Stride) * target.Height];
            for (int y = 0; y < target.Height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * target.Width * 4, target.Width * 4);
        }
        finally
        {
            target.UnlockBits(data);
        }

        using var writer = new DataWriter();
        writer.WriteBytes(bytes);
        var buffer = writer.DetachBuffer();
        using var swBmp = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Bgra8, target.Width, target.Height, BitmapAlphaMode.Premultiplied);
        var ocrResult = engine.RecognizeAsync(swBmp).AsTask().GetAwaiter().GetResult();
        if (ocrResult?.Lines is null) return results;

        var scaleX = desktopArea.Width / Math.Max(1, target.Width);
        var scaleY = desktopArea.Height / Math.Max(1, target.Height);

        foreach (var line in ocrResult.Lines)
        {
            var text = (line.Text ?? "").Trim();
            if (text.Length < 2 || line.Words.Count == 0) continue;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var w in line.Words)
            {
                var r = w.BoundingRect;
                minX = Math.Min(minX, r.X);
                minY = Math.Min(minY, r.Y);
                maxX = Math.Max(maxX, r.X + r.Width);
                maxY = Math.Max(maxY, r.Y + r.Height);
            }
            if (maxX <= minX || maxY <= minY) continue;
            var box = new RectD(
                desktopArea.MinX + minX * scaleX,
                desktopArea.MinY + minY * scaleY,
                (maxX - minX) * scaleX,
                (maxY - minY) * scaleY);
            results.Add((text.Length <= 80 ? text : text[..80], box));
            if (results.Count >= MaxOcrItems) break;
        }
        return results;
    }

    /// <summary>Augments sparse UI Automation scans with clickable OCR text targets.</summary>
    public static Shot Augment(Shot shot)
    {
        if (shot.Blocked || ScreenLook.Secret(shot.Front.Exe)) return shot;

        // Prioritize open classic Win32 menu popups (#32768 / ComboLBox) at 1:1 native scale for crisp menu labels.
        var menuPopups = shot.Front.MenuPopups();
        if (menuPopups.Count > 0)
        {
            var popupItems = new List<Item>();
            var seen = new HashSet<string>(
                shot.Items.Select(i => Router.Key(i.Target.Label)).Where(k => k.Length > 0),
                StringComparer.Ordinal);
            foreach (var h in menuPopups)
            {
                try
                {
                    var r = Rect(h);
                    var w = r.Right - r.Left;
                    var hh = r.Bottom - r.Top;
                    if (w <= 12 || hh <= 12) continue;
                    var scale = Math.Min(1.0, 1280.0 / Math.Max(w, hh));
                    var cw = Math.Max(12, (int)Math.Round(w * scale));
                    var ch = Math.Max(12, (int)Math.Round(hh * scale));
                    var area = new RectD(r.Left, r.Top, w, hh);

                    using var raw = new Bitmap(w, hh, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(raw))
                        g.CopyFromScreen(r.Left, r.Top, 0, 0, new Size(w, hh), CopyPixelOperation.SourceCopy);

                    using var scaled = cw == w && ch == hh ? null : new Bitmap(raw, new Size(cw, ch));
                    foreach (var (text, box) in RecognizeBitmap(scaled ?? raw, area))
                    {
                        var key = Router.Key(text);
                        if (key.Length == 0 || !seen.Add(key)) continue;
                        popupItems.Add(new Item(new Target("menuitem", text, null, box), null));
                        if (popupItems.Count >= MaxOcrItems) break;
                    }
                }
                catch (Exception e) { Log("ocr popup", e); }
            }
            if (popupItems.Count > 0)
            {
                popupItems.AddRange(shot.Items);
                return shot with { Items = popupItems };
            }
        }

        var realCount = shot.Items.Count(i => i.Target.Role is not ("window button" or "menu"));
        if (shot.Complete && realCount >= SparseThreshold) return shot;

        try
        {
            var frame = FrameRect(shot.Front.Hwnd);
            var w = frame.Right - frame.Left;
            var h = frame.Bottom - frame.Top;
            if (w <= 16 || h <= 16) return shot;
            // Cap capture dimensions for fast OCR (<120 ms).
            var scale = Math.Min(1.0, 1280.0 / Math.Max(w, h));
            var cw = Math.Max(16, (int)Math.Round(w * scale));
            var ch = Math.Max(16, (int)Math.Round(h * scale));
            var area = new RectD(frame.Left, frame.Top, w, h);

            using var raw = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(raw))
                g.CopyFromScreen(frame.Left, frame.Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);

            using var scaled = cw == w && ch == h ? null : new Bitmap(raw, new Size(cw, ch));
            var found = RecognizeBitmap(scaled ?? raw, area);
            if (found.Count == 0) return shot;

            var existing = new HashSet<string>(
                shot.Items.Select(i => Router.Key(i.Target.Label)).Where(k => k.Length > 0),
                StringComparer.Ordinal);
            var merged = shot.Items.ToList();
            foreach (var (text, box) in found)
            {
                var key = Router.Key(text);
                if (key.Length == 0 || !existing.Add(key)) continue;
                merged.Add(new Item(new Target("ocr", text, null, box), null));
                if (merged.Count >= Screen.MostItems) break;
            }
            if (merged.Count == shot.Items.Count) return shot;
            return shot with { Items = merged };
        }
        catch (Exception e)
        {
            Log("ocr", e);
            return shot;
        }
    }
}
