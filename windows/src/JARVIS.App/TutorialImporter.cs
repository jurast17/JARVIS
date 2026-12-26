using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Multimodal tutorial importer: converts user-dropped screenshots or short screen-recording videos
/// into compact labeled contact sheets and asks Gemini to distill reusable, adaptive app playbooks.
/// </summary>
internal static class TutorialImporter
{
    public static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp",
    };

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".wmv",
    };

    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);

    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path));
    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    public static Glimpse BuildImageGlimpse(string filePath)
    {
        using var src = new Bitmap(filePath);
        return EncodeResized(src, maxLongest: 1400, quality: 84L);
    }

    public static Glimpse BuildMultiImageContactSheet(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1) return BuildImageGlimpse(paths[0]);
        var tiles = new List<Bitmap>();
        try
        {
            foreach (var p in paths.Take(6))
            {
                try { tiles.Add(new Bitmap(p)); }
                catch { }
            }
            if (tiles.Count == 0) throw new DiveError("Could not read any of the selected images.");
            return StitchContactSheet(tiles);
        }
        finally
        {
            foreach (var t in tiles) try { t.Dispose(); } catch { }
        }
    }

    public static async Task<Glimpse> BuildVideoContactSheetAsync(string videoPath, CancellationToken ct)
    {
        var full = Path.GetFullPath(videoPath);
        if (!File.Exists(full)) throw new DiveError("Video file not found.");

        var file = await StorageFile.GetFileFromPathAsync(full).AsTask(ct).ConfigureAwait(false);
        var clip = await MediaClip.CreateFromFileAsync(file).AsTask(ct).ConfigureAwait(false);
        var comp = new MediaComposition();
        comp.Clips.Add(clip);

        var total = clip.OriginalDuration;
        if (total.TotalSeconds <= 0.1)
            throw new DiveError("That video appears to be empty or unreadable.");

        double[] fractions = total.TotalSeconds < 4
            ? new[] { 0.15, 0.40, 0.65, 0.88 }
            : new[] { 0.08, 0.24, 0.40, 0.56, 0.72, 0.88 };

        var frames = new List<Bitmap>();
        try
        {
            foreach (var frac in fractions)
            {
                ct.ThrowIfCancellationRequested();
                var at = TimeSpan.FromTicks((long)(total.Ticks * frac));
                try
                {
                    using var stream = await comp.GetThumbnailAsync(at, 640, 360, VideoFramePrecision.NearestFrame).AsTask(ct).ConfigureAwait(false);
                    var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                    using var soft = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false);
                    using var mem = new MemoryStream();
                    using var ras = mem.AsRandomAccessStream();
                    var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ras).AsTask(ct).ConfigureAwait(false);
                    enc.SetSoftwareBitmap(soft);
                    await enc.FlushAsync().AsTask(ct).ConfigureAwait(false);
                    mem.Position = 0;
                    frames.Add(new Bitmap(mem));
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            if (frames.Count == 0)
                throw new DiveError("Could not extract frames from that video (codec may not be supported by Windows Media). Try MP4 (H.264) or drop screenshots instead.");

            return StitchContactSheet(frames);
        }
        finally
        {
            foreach (var f in frames) try { f.Dispose(); } catch { }
        }
    }

    public static async Task<IReadOnlyList<string>> ImportAsync(
        IReadOnlyList<string> filePaths,
        string appName,
        string goal,
        IBrain brain,
        PlaybookStore playbooks,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var cleanApp = (appName ?? "").Trim();
        if (cleanApp.Length == 0) throw new DiveError("Enter the app name (e.g. CapCut, Photoshop, Paint).");
        var usable = filePaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();
        if (usable.Count == 0) throw new DiveError("Drop or choose at least one screenshot or video file.");

        progress?.Report(L.T("Preparing tutorial frames...", "Підготовка кадрів туторіалу..."));
        var video = usable.FirstOrDefault(IsVideo);
        var images = usable.Where(IsImage).ToList();

        Glimpse sheet;
        if (video is not null)
        {
            progress?.Report(L.T("Extracting 6 keyframes from video...", "Витягую 6 ключових кадрів з відео..."));
            sheet = await BuildVideoContactSheetAsync(video, ct).ConfigureAwait(false);
        }
        else if (images.Count > 0)
        {
            sheet = await Task.Run(() => BuildMultiImageContactSheet(images), ct).ConfigureAwait(false);
        }
        else
        {
            throw new DiveError("Supported files: PNG, JPG, WEBP, BMP, MP4, MOV, MKV, WEBM, AVI, WMV.");
        }

        progress?.Report(L.T("Distilling reusable playbook rules...", "Аналізую кроки та створюю плейбук..."));
        var goalClause = string.IsNullOrWhiteSpace(goal) ? "" : $" Task/goal: \"{goal.Trim()}\".";
        var prompt = Prompt.Turn(
            cleanApp,
            Array.Empty<Target>(),
            $"Tutorial import for {cleanApp}.{goalClause} The attached picture shows numbered step frames (1, 2, ...). Extract 3 to 8 concise, reusable procedural rules (UI panel locations, tool names, keyboard shortcuts, and ordered workflow steps — NOT fragile raw pixel coordinates) that will help operate {cleanApp} in the future. Output ONLY lines in the exact format:\nlearn \"{cleanApp.Replace('"', '\'')}\" \"<concise rule>\"\nand finish with:\ndone",
            Array.Empty<string>(),
            pictures: true,
            picture: sheet,
            now: DateTimeOffset.Now);

        var learned = new List<string>();
        await foreach (var line in brain.Lines(prompt, sheet, ct).ConfigureAwait(false))
        {
            if (Step.Parse(line) is Step.Learn l)
            {
                var targetApp = string.IsNullOrWhiteSpace(l.App) ? cleanApp : l.App;
                if (playbooks.Learn(targetApp, l.Rule))
                    learned.Add(l.Rule);
            }
        }

        progress?.Report(learned.Count > 0
            ? L.T($"Learned {learned.Count} rule(s) for {cleanApp}.", $"Вивчено правил для {cleanApp}: {learned.Count}.")
            : L.T("No clear rules extracted. Try clearer frames or add a short goal.", "Не вдалося витягти правила. Спробуйте чіткіші кадри або додайте короткий опис."));
        return learned;
    }

    private static Glimpse StitchContactSheet(IReadOnlyList<Bitmap> frames)
    {
        if (frames.Count == 1)
            return EncodeResized(frames[0], maxLongest: 1400, quality: 84L);

        int cols = frames.Count <= 4 ? 2 : 3;
        int rows = (int)Math.Ceiling(frames.Count / (double)cols);
        int cellW = cols == 3 ? 520 : 720;
        int cellH = cols == 3 ? 320 : 420;
        int pad = 10;
        int outW = cols * cellW + (cols + 1) * pad;
        int outH = rows * cellH + (rows + 1) * pad;

        using var canvas = new Bitmap(outW, outH, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.FromArgb(10, 18, 30));
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var badgeBg = new SolidBrush(Color.FromArgb(215, 0, 180, 220));
            using var badgeFg = new SolidBrush(Color.White);
            using var font = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var borderPen = new Pen(Color.FromArgb(120, 0, 229, 255), 1.5f);

            for (int i = 0; i < frames.Count; i++)
            {
                int c = i % cols;
                int r = i / cols;
                int x = pad + c * (cellW + pad);
                int y = pad + r * (cellH + pad);
                var src = frames[i];
                var scale = Math.Min((double)cellW / src.Width, (double)cellH / src.Height);
                var dw = Math.Max(1, (int)Math.Round(src.Width * scale));
                var dh = Math.Max(1, (int)Math.Round(src.Height * scale));
                var dx = x + (cellW - dw) / 2;
                var dy = y + (cellH - dh) / 2;

                g.DrawImage(src, new Rectangle(dx, dy, dw, dh));
                g.DrawRectangle(borderPen, x, y, cellW, cellH);

                var badge = (i + 1).ToString();
                var bRect = new Rectangle(x + 8, y + 8, 28, 28);
                g.FillEllipse(badgeBg, bRect);
                var sz = g.MeasureString(badge, font);
                g.DrawString(badge, font, badgeFg, bRect.X + (bRect.Width - sz.Width) / 2f, bRect.Y + (bRect.Height - sz.Height) / 2f);
            }
        }
        return EncodeResized(canvas, maxLongest: 1600, quality: 84L);
    }

    private static Glimpse EncodeResized(Bitmap src, double maxLongest, long quality)
    {
        var longest = Math.Max(src.Width, src.Height);
        Bitmap target = src;
        Bitmap? owned = null;
        if (longest > maxLongest)
        {
            var scale = maxLongest / longest;
            var w = Math.Max(1, (int)Math.Round(src.Width * scale));
            var h = Math.Max(1, (int)Math.Round(src.Height * scale));
            owned = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(owned);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, w, h);
            target = owned;
        }
        try
        {
            using var ms = new MemoryStream();
            if (JpegCodec is not null)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(Encoder.Quality, quality);
                target.Save(ms, JpegCodec, ep);
            }
            else
            {
                target.Save(ms, ImageFormat.Jpeg);
            }
            return new Glimpse(ms.ToArray(), target.Width, target.Height, new RectD(0, 0, target.Width, target.Height), whole: false);
        }
        finally
        {
            owned?.Dispose();
        }
    }
}
