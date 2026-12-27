using System.Buffers;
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
/// Built-in Windows 10/11 WinRT bilingual OCR fallback (zero downloads, zero API keys).
/// Enumerates <see cref="OcrEngine.AvailableRecognizerLanguages"/> to run primary + Ukrainian (<c>uk</c>) /
/// English (<c>en</c>) engines when installed (fixing Ukrainian OCR on English Windows), merges unique text boxes
/// with script-aware quality scoring, and deduplicates against existing UIA target rectangles via IoU &gt; 0.5.
/// </summary>
internal static class OcrFallback
{
    public const int SparseThreshold = 12;
    public const int MaxOcrItems = 80;
    public const double DedupeIoUThreshold = 0.50;

    private readonly record struct NamedOcrEngine(string LangTag, bool IsUkrainian, bool IsEnglish, OcrEngine Engine);

    private static readonly Lazy<IReadOnlyList<NamedOcrEngine>> CachedEngines = new(BuildEngines);

    public static IReadOnlyList<string> AvailableLanguages =>
        CachedEngines.Value.Select(e => e.LangTag).ToList();

    private static IReadOnlyList<NamedOcrEngine> BuildEngines()
    {
        var list = new List<NamedOcrEngine>(3);
        var coveredPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static string PrefixOf(string tag)
        {
            int dash = tag.IndexOf('-');
            return dash > 0 ? tag[..dash] : tag;
        }

        try
        {
            var primary = OcrEngine.TryCreateFromUserProfileLanguages();
            if (primary is not null)
            {
                var tag = primary.RecognizerLanguage?.LanguageTag ?? "default";
                var pfx = PrefixOf(tag);
                coveredPrefixes.Add(pfx);
                list.Add(new NamedOcrEngine(
                    tag,
                    pfx.Equals("uk", StringComparison.OrdinalIgnoreCase),
                    pfx.Equals("en", StringComparison.OrdinalIgnoreCase),
                    primary));
            }
        }
        catch (Exception e) { Log("ocr primary engine", e); }

        try
        {
            foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
            {
                var tag = lang.LanguageTag ?? "";
                if (tag.Length == 0) continue;
                var pfx = PrefixOf(tag);
                bool wantUk = pfx.Equals("uk", StringComparison.OrdinalIgnoreCase) && !coveredPrefixes.Contains("uk");
                bool wantEn = pfx.Equals("en", StringComparison.OrdinalIgnoreCase) && !coveredPrefixes.Contains("en");
                if (!wantUk && !wantEn) continue;

                var eng = OcrEngine.TryCreateFromLanguage(lang);
                if (eng is not null)
                {
                    coveredPrefixes.Add(pfx);
                    list.Add(new NamedOcrEngine(tag, wantUk, wantEn, eng));
                }
            }
        }
        catch (Exception e) { Log("ocr language enumeration", e); }

        return list;
    }

    /// <summary>Computes Intersection-over-Union (IoU) in [0, 1] between two desktop rectangles.</summary>
    public static double ComputeIoU(RectD a, RectD b)
    {
        if (a.Width <= 0 || a.Height <= 0 || b.Width <= 0 || b.Height <= 0) return 0.0;
        double ix1 = Math.Max(a.MinX, b.MinX);
        double iy1 = Math.Max(a.MinY, b.MinY);
        double ix2 = Math.Min(a.MaxX, b.MaxX);
        double iy2 = Math.Min(a.MaxY, b.MaxY);
        if (ix2 <= ix1 || iy2 <= iy1) return 0.0;

        double inter = (ix2 - ix1) * (iy2 - iy1);
        double union = a.Width * a.Height + b.Width * b.Height - inter;
        return union > 0.0 ? inter / union : 0.0;
    }

    /// <summary>Runs bilingual WinRT OCR directly on a shared <see cref="PooledFrame"/> (zero extra screen capture).</summary>
    public static List<(string Text, RectD Rect)> RecognizePooledFrame(PooledFrame frame)
    {
        if (frame is null || frame.Width < 8 || frame.Height < 8 || CachedEngines.Value.Count == 0)
            return new List<(string, RectD)>();
        try
        {
            using var swBmp = frame.CreateSoftwareBitmap();
            return RecognizeSoftwareBitmap(swBmp, frame.DesktopArea);
        }
        catch (Exception e)
        {
            Log("ocr pooled frame", e);
            return new List<(string, RectD)>();
        }
    }

    /// <summary>Runs bilingual WinRT OCR on an in-memory bitmap (using pooled BGRA transfer) and maps boxes to desktop coordinates.</summary>
    public static List<(string Text, RectD Rect)> RecognizeBitmap(Bitmap source, RectD desktopArea)
    {
        if (CachedEngines.Value.Count == 0 || source.Width < 8 || source.Height < 8)
            return new List<(string, RectD)>();

        using var bgra = source.PixelFormat == PixelFormat.Format32bppArgb
            ? null
            : new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        var target = bgra ?? source;
        if (bgra is not null)
        {
            using var g = Graphics.FromImage(bgra);
            g.DrawImage(source, 0, 0, source.Width, source.Height);
        }

        int rowBytes = target.Width * 4;
        int totalBytes = rowBytes * target.Height;
        var rect = new Rectangle(0, 0, target.Width, target.Height);
        var data = target.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var pooled = ArrayPool<byte>.Shared.Rent(totalBytes);
        try
        {
            if (data.Stride == rowBytes)
            {
                Marshal.Copy(data.Scan0, pooled, 0, totalBytes);
            }
            else
            {
                for (int y = 0; y < target.Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, pooled, y * rowBytes, rowBytes);
            }

            IBuffer ibuf = new Windows.Storage.Streams.Buffer((uint)totalBytes) { Length = (uint)totalBytes };
            if (!ScreenLook.TryCopyBytesIntoIBuffer(pooled, totalBytes, ibuf))
            {
                using var writer = new DataWriter();
                var exact = new byte[totalBytes];
                System.Buffer.BlockCopy(pooled, 0, exact, 0, totalBytes);
                writer.WriteBytes(exact);
                ibuf = writer.DetachBuffer();
            }

            using var swBmp = SoftwareBitmap.CreateCopyFromBuffer(ibuf, BitmapPixelFormat.Bgra8, target.Width, target.Height, BitmapAlphaMode.Premultiplied);
            return RecognizeSoftwareBitmap(swBmp, desktopArea);
        }
        finally
        {
            target.UnlockBits(data);
            ArrayPool<byte>.Shared.Return(pooled);
        }
    }

    /// <summary>Runs all configured bilingual engines (primary + Ukrainian/English) on a single <see cref="SoftwareBitmap"/> and merges unique boxes.</summary>
    public static List<(string Text, RectD Rect)> RecognizeSoftwareBitmap(SoftwareBitmap swBmp, RectD desktopArea)
    {
        var engines = CachedEngines.Value;
        var merged = new List<(string Text, RectD Rect, double Quality, bool IsUk)>();
        if (engines.Count == 0 || swBmp.PixelWidth < 8 || swBmp.PixelHeight < 8)
            return new List<(string, RectD)>();

        double scaleX = desktopArea.Width / Math.Max(1, swBmp.PixelWidth);
        double scaleY = desktopArea.Height / Math.Max(1, swBmp.PixelHeight);

        foreach (var entry in engines)
        {
            OcrResult? ocrResult;
            try { ocrResult = entry.Engine.RecognizeAsync(swBmp).AsTask().GetAwaiter().GetResult(); }
            catch (Exception e) { Log($"ocr run ({entry.LangTag})", e); continue; }
            if (ocrResult?.Lines is null) continue;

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
                var capped = text.Length <= 80 ? text : text[..80];
                var quality = ScoreOcrTextQuality(capped, entry.IsUkrainian);

                // Merge overlapping boxes across EN + UA engines: keep the cleaner script recognition!
                int overlapIdx = -1;
                for (int i = 0; i < merged.Count; i++)
                {
                    if (ComputeIoU(merged[i].Rect, box) > DedupeIoUThreshold)
                    {
                        overlapIdx = i;
                        break;
                    }
                }

                if (overlapIdx >= 0)
                {
                    if (quality > merged[overlapIdx].Quality + 0.08)
                        merged[overlapIdx] = (capped, box, quality, entry.IsUkrainian);
                }
                else if (merged.Count < MaxOcrItems)
                {
                    merged.Add((capped, box, quality, entry.IsUkrainian));
                }
            }
        }

        return merged.Select(m => (m.Text, m.Rect)).ToList();
    }

    private static double ScoreOcrTextQuality(string text, bool fromUkrainianEngine)
    {
        if (string.IsNullOrEmpty(text)) return 0.0;
        int total = 0, letters = 0, cyrillic = 0, latin = 0, weird = 0;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch)) continue;
            total++;
            if (ch is >= '\u0400' and <= '\u04FF') { letters++; cyrillic++; }
            else if (ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')) { letters++; latin++; }
            else if (char.IsLetter(ch)) { letters++; }
            else if (!char.IsDigit(ch) && ch is not ('.' or ',' or ':' or ';' or '-' or '_' or '/' or '(' or ')' or '%' or '+' or '?' or '!' or '\'' or '"'))
            {
                weird++;
            }
        }
        if (total == 0) return 0.0;
        double letterRatio = (double)letters / total;
        double junkPenalty = (double)weird / total;
        double scriptBonus = 0.0;
        if (fromUkrainianEngine && cyrillic > 0 && cyrillic >= latin)
            scriptBonus = 0.25;
        else if (!fromUkrainianEngine && latin > 0 && cyrillic == 0 && weird == 0)
            scriptBonus = 0.12;
        return letterRatio - junkPenalty * 0.8 + scriptBonus;
    }

    /// <summary>
    /// Augments sparse UI Automation scans with clickable bilingual OCR text targets,
    /// strictly skipping any OCR box overlapping an existing UIA target with IoU &gt; 0.5.
    /// </summary>
    public static Shot Augment(Shot shot, bool forceViewportOcr = false)
    {
        if (shot.Blocked || ScreenLook.Secret(shot.Front.Exe)) return shot;

        var uiaRects = shot.Items.Select(i => i.Target.Rect).Where(r => r.Width > 0 && r.Height > 0).ToList();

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

                    using var pooled = ScreenLook.CaptureRegionBitBltPooled(r.Left, r.Top, w, hh);
                    if (pooled is null) continue;

                    var found = RecognizePooledFrame(pooled);
                    foreach (var (text, box) in found)
                    {
                        var key = Router.Key(text);
                        if (key.Length == 0 || OverlapsAny(box, uiaRects) || !seen.Add(key)) continue;
                        popupItems.Add(new Item(new Target("menuitem", text, null, box), null));
                        uiaRects.Add(box);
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
        if (!forceViewportOcr && shot.Complete && realCount >= SparseThreshold) return shot;

        try
        {
            var frame = FrameRect(shot.Front.Hwnd);
            var w = frame.Right - frame.Left;
            var h = frame.Bottom - frame.Top;
            if (w <= 16 || h <= 16) return shot;

            using var pooled = ScreenLook.CaptureRegionBitBltPooled(frame.Left, frame.Top, w, h);
            if (pooled is null) return shot;

            List<(string Text, RectD Rect)> found;
            if (Math.Max(w, h) <= 1280)
            {
                found = RecognizePooledFrame(pooled);
            }
            else
            {
                var scale = 1280.0 / Math.Max(w, h);
                var cw = Math.Max(16, (int)Math.Round(w * scale));
                var ch = Math.Max(16, (int)Math.Round(h * scale));
                using var scaled = pooled.ToScaledBitmap(cw, ch, fastScale: true, drawCursor: false);
                found = RecognizeBitmap(scaled, pooled.DesktopArea);
            }

            if (found.Count == 0) return shot;

            var existing = new HashSet<string>(
                shot.Items.Select(i => Router.Key(i.Target.Label)).Where(k => k.Length > 0),
                StringComparer.Ordinal);
            var merged = shot.Items.ToList();
            foreach (var (text, box) in found)
            {
                if (OverlapsAny(box, uiaRects)) continue;
                var key = Router.Key(text);
                if (key.Length == 0 || !existing.Add(key)) continue;
                merged.Add(new Item(new Target("ocr", text, null, box), null));
                uiaRects.Add(box);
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

    private static bool OverlapsAny(RectD box, List<RectD> existingRects)
    {
        for (int i = 0; i < existingRects.Count; i++)
        {
            if (ComputeIoU(box, existingRects[i]) > DedupeIoUThreshold)
                return true;
        }
        return false;
    }
}
