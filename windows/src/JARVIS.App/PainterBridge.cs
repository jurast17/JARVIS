using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Local algorithmic coarse-to-fine brushstroke painter.
/// Supports instant painterly rendering (<c>paint_image</c>) with optional SVG export, clipboard paste,
/// MS Paint launch, or Photoshop Smart/Layer placement, PLUS live stroke-by-stroke painting (<c>paint_live</c>)
/// inside Photoshop (COM Brush Tool) or any desktop canvas (MS Paint, Krita, ArtCraft, Photopea) via <see cref="Input.Stroke"/>.
/// </summary>
internal static class PainterBridge
{
    private static readonly Regex KvRx = new(@"([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|(\S+))", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Remembers the most recent image attached via the Directive box so callers can omit path=.</summary>
    public static string? LastAttachedImagePath { get; set; }

    public static string RunPaintImage(string args)
    {
        var map = ParseArgs(args);
        var path = ResolveImagePath(map);
        var style = (GetArg(map, "style") ?? "oil").Trim().ToLowerInvariant();
        var maxStrokes = Math.Clamp(GetInt(map, "strokes", 900), 50, 4000);
        var paletteLimit = Math.Clamp(GetInt(map, "palette", 0), 0, 64);
        var requestedW = GetInt(map, "width", 0);
        var detailBias = Math.Clamp(GetDouble(map, "detail", 0.65), 0.0, 1.5);
        var exportSvg = IsTrue(map, "svg");
        var toClipboard = IsTrue(map, "clipboard");
        var openPaint = IsTrue(map, "open_paint");
        var placeInPs = IsTrue(map, "photoshop");

        using var src = LoadBitmapUnlocked(path);
        var (outW, outH) = ComputeOutputSize(src.Width, src.Height, requestedW, maxSide: 1600);
        var (anaW, anaH) = ComputeOutputSize(src.Width, src.Height, 0, maxSide: 320);

        var rgb = ExtractRgbBytes(src, anaW, anaH);
        var plan = BrushstrokePlanner.Plan(rgb, anaW, anaH, new PainterOptions(
            Style: style,
            MaxStrokes: maxStrokes,
            PaletteLimit: paletteLimit,
            ClusterByColor: false,
            DetailBias: detailBias));

        var outPath = ResolveOutputPath(path, GetArg(map, "out"), $"_painted_{plan.Style}", ".png");
        using var rendered = RenderPlanToBitmap(plan, outW, outH);
        var outDir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        rendered.Save(outPath, ImageFormat.Png);

        var notes = new List<string>();
        if (exportSvg)
        {
            var svgPath = Path.ChangeExtension(outPath, ".svg");
            File.WriteAllText(svgPath, BrushstrokePlanner.ExportSvg(plan), Encoding.UTF8);
            notes.Add($"SVG: {svgPath}");
        }
        if (toClipboard)
        {
            DrawBridge.CopyBitmapToClipboardSta(rendered);
            notes.Add("Copied to clipboard (press Ctrl+V in Paint/Krita/ArtCraft)");
        }
        if (openPaint)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mspaint.exe", $"\"{outPath}\"") { UseShellExecute = true });
                notes.Add("Opened in MS Paint");
            }
            catch { }
        }
        if (placeInPs && PhotoBridge.IsPhotoshopRunning())
        {
            try
            {
                var psRes = PlaceImageInPhotoshop(outPath, $"JARVIS Painted ({plan.Style})");
                notes.Add(psRes);
            }
            catch (Exception ex)
            {
                notes.Add($"Photoshop place skipped: {ex.Message}");
            }
        }

        var extra = notes.Count == 0 ? "" : " | " + string.Join(" | ", notes);
        return string.Create(CultureInfo.InvariantCulture,
            $"Painted '{Path.GetFileName(path)}' in {plan.Style} style: {plan.Strokes.Count} layered strokes across {plan.LayerCount} scales ({outW}x{outH}), error {plan.InitialMeanError:0.#} -> {plan.FinalMeanError:0.#} -> {outPath}{extra}");
    }

    public static async Task<string> RunPaintLiveAsync(string args, Front front, CancellationToken ct)
    {
        var map = ParseArgs(args);
        var path = ResolveImagePath(map);
        var isPsFront = front.Exe.Equals("photoshop.exe", StringComparison.OrdinalIgnoreCase)
            || front.Exe.Equals("photoshopbeta.exe", StringComparison.OrdinalIgnoreCase);

        var defaultStyle = isPsFront ? "oil" : "sketch";
        var style = (GetArg(map, "style") ?? defaultStyle).Trim().ToLowerInvariant();
        var defaultStrokes = isPsFront ? 220 : 180;
        var maxStrokes = Math.Clamp(GetInt(map, "strokes", defaultStrokes), 30, 1200);
        var defaultPalette = isPsFront ? 24 : 0;
        var paletteLimit = Math.Clamp(GetInt(map, "palette", defaultPalette), 0, 64);

        using var src = LoadBitmapUnlocked(path);
        var (anaW, anaH) = ComputeOutputSize(src.Width, src.Height, 0, maxSide: 260);
        var rgb = ExtractRgbBytes(src, anaW, anaH);
        var plan = BrushstrokePlanner.Plan(rgb, anaW, anaH, new PainterOptions(
            Style: style,
            MaxStrokes: maxStrokes,
            PaletteLimit: paletteLimit,
            ClusterByColor: true,
            DetailBias: 0.72));

        // Path A: Adobe Photoshop live Brush Tool COM automation (full color, opacity, and brush size!).
        if (isPsFront && PhotoBridge.IsPhotoshopRunning())
        {
            var psMsg = await Task.Run(() => PaintLiveInPhotoshop(plan), ct);
            return $"{psMsg} (source: {Path.GetFileName(path)}, error {plan.InitialMeanError:0.#} -> {plan.FinalMeanError:0.#})";
        }

        // Path B: Universal live canvas stroke streaming (MS Paint, Krita, ArtCraft, Photopea, Whiteboard).
        var canvasRect = ResolveTargetCanvas(map, front);
        if (canvasRect.Width < 60 || canvasRect.Height < 60)
            throw new Miss("Could not determine a usable drawing canvas area on the front window.");

        // Fit planned image inside canvasRect preserving aspect ratio.
        double scale = Math.Min(canvasRect.Width / Math.Max(1.0, plan.Width), canvasRect.Height / Math.Max(1.0, plan.Height));
        double drawW = plan.Width * scale;
        double drawH = plan.Height * scale;
        double ox = canvasRect.X + (canvasRect.Width - drawW) * 0.5;
        double oy = canvasRect.Y + (canvasRect.Height - drawH) * 0.5;

        int drawn = 0;
        bool stoppedEarly = false;
        foreach (var st in plan.Strokes)
        {
            ct.ThrowIfCancellationRequested();
            if (Front.Current() is not { } now || !now.Same(front))
            {
                stoppedEarly = true;
                break;
            }
            if (st.Points.Count < 2) continue;

            var mapped = new List<PointD>(st.Points.Count);
            foreach (var p in st.Points)
                mapped.Add(new PointD(ox + p.X * scale, oy + p.Y * scale));

            var sampled = mapped.Count >= 3
                ? PathMath.SampleCatmullRom(mapped, 4.0)
                : PathMath.SamplePolyline(mapped, 4.0);
            if (sampled.Count < 2) continue;

            await Input.Stroke(sampled, ct);
            drawn++;
        }

        var stopNote = stoppedEarly ? " (stopped early because window focus changed)" : "";
        var colorTip = style != "sketch"
            ? " Tip: for full multi-color oil/watercolor brushwork in Paint, use apptool draw paint_image \"clipboard=true\" and press Ctrl+V."
            : "";
        return $"Live-painted {drawn}/{plan.Strokes.Count} curved {plan.Style} strokes onto {front.Name}{stopNote}.{colorTip}";
    }

    private static string PaintLiveInPhotoshop(BrushstrokePlan plan)
    {
        const int BatchSize = 36;
        // Create target layer once.
        var initJs = $$"""
            if (app.documents.length === 0) throw new Error('No open Photoshop document.');
            var doc = app.activeDocument;
            var lyr = doc.artLayers.add();
            lyr.name = {{JsStr($"JARVIS Brushstrokes ({plan.Style})")}};
            return Math.round(doc.width.as('px')) + 'x' + Math.round(doc.height.as('px'));
            """;
        var dims = PhotoBridge.RunPhotoshopJsx(initJs, wrapHistory: true, historyName: "JARVIS Brush Layer");
        var parts = dims.Split('x');
        double docW = parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var dw) ? dw : plan.Width;
        double docH = parts.Length == 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var dh) ? dh : plan.Height;

        double scale = Math.Min(docW / Math.Max(1.0, plan.Width), docH / Math.Max(1.0, plan.Height));
        double ox = (docW - plan.Width * scale) * 0.5;
        double oy = (docH - plan.Height * scale) * 0.5;

        int completed = 0;
        for (int i = 0; i < plan.Strokes.Count; i += BatchSize)
        {
            var chunk = plan.Strokes.Skip(i).Take(BatchSize).ToList();
            var sb = new StringBuilder(chunk.Count * 180 + 512);
            sb.AppendLine("var doc = app.activeDocument;");
            sb.AppendLine("var prevRuler = app.preferences.rulerUnits;");
            sb.AppendLine("app.preferences.rulerUnits = Units.PIXELS;");
            sb.AppendLine("function setBrushSize(px) {");
            sb.AppendLine("  var d = new ActionDescriptor(); var r = new ActionReference();");
            sb.AppendLine("  r.putEnumerated(charIDToTypeID('Brsh'), charIDToTypeID('Ordn'), charIDToTypeID('Trgt'));");
            sb.AppendLine("  d.putReference(charIDToTypeID('null'), r);");
            sb.AppendLine("  var b = new ActionDescriptor(); b.putUnitDouble(stringIDToTypeID('masterDiameter'), charIDToTypeID('#Pxl'), Math.max(1, px));");
            sb.AppendLine("  d.putObject(charIDToTypeID('T   '), charIDToTypeID('Brsh'), b);");
            sb.AppendLine("  executeAction(charIDToTypeID('setd'), d, DialogModes.NO);");
            sb.AppendLine("}");
            sb.AppendLine("var strokes = [");
            for (int si = 0; si < chunk.Count; si++)
            {
                var st = chunk[si];
                var pxPts = st.Points.Select(p => $"[{Math.Round(ox + p.X * scale, 1).ToString(CultureInfo.InvariantCulture)},{Math.Round(oy + p.Y * scale, 1).ToString(CultureInfo.InvariantCulture)}]");
                double diam = Math.Max(2.0, st.Radius * 2.0 * scale);
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"  {{r:{st.R},g:{st.G},b:{st.B},s:{diam:0.#},p:[{string.Join(",", pxPts)}]}},"));
            }
            sb.AppendLine("];");
            sb.AppendLine("for (var k = 0; k < strokes.length; k++) {");
            sb.AppendLine("  var s = strokes[k]; if (s.p.length < 2) continue;");
            sb.AppendLine("  var col = new SolidColor(); col.rgb.red = s.r; col.rgb.green = s.g; col.rgb.blue = s.b; app.foregroundColor = col;");
            sb.AppendLine("  setBrushSize(s.s);");
            sb.AppendLine("  var spi = new SubPathInfo(); spi.operation = ShapeOperation.SHAPEXOR; spi.closed = false; spi.entireSubPath = [];");
            sb.AppendLine("  for (var j = 0; j < s.p.length; j++) {");
            sb.AppendLine("    var pt = new PathPointInfo(); pt.kind = PointKind.CORNERPOINT;");
            sb.AppendLine("    pt.anchor = s.p[j]; pt.leftDirection = s.p[j]; pt.rightDirection = s.p[j]; spi.entireSubPath.push(pt);");
            sb.AppendLine("  }");
            sb.AppendLine("  var pi = doc.pathItems.add('__jarvis_st_' + k, [spi]);");
            sb.AppendLine("  pi.strokePath(ToolType.BRUSH, false);");
            sb.AppendLine("  pi.remove();");
            sb.AppendLine("}");
            sb.AppendLine("app.preferences.rulerUnits = prevRuler;");
            sb.AppendLine("return String(strokes.length);");

            PhotoBridge.RunPhotoshopJsx(sb.ToString(), wrapHistory: true, historyName: $"JARVIS Paint Batch {(i / BatchSize) + 1}");
            completed += chunk.Count;
        }

        return $"Live-painted {completed} curved {plan.Style} brushstrokes in Photoshop on layer 'JARVIS Brushstrokes ({plan.Style})'";
    }

    private static string PlaceImageInPhotoshop(string imagePath, string layerName)
    {
        var js = $$"""
            if (app.documents.length === 0) throw new Error('No open Photoshop document.');
            var desc = new ActionDescriptor();
            desc.putPath(charIDToTypeID('null'), new File({{JsStr(imagePath)}}));
            desc.putEnumerated(charIDToTypeID('FTcs'), charIDToTypeID('QCSt'), charIDToTypeID('Qcsa'));
            executeAction(charIDToTypeID('Plc '), desc, DialogModes.NO);
            app.activeDocument.activeLayer.name = {{JsStr(layerName)}};
            return 'Placed layer in Photoshop';
            """;
        return PhotoBridge.RunPhotoshopJsx(js, wrapHistory: true, historyName: "JARVIS Place Painted Layer");
    }

    private static Bitmap RenderPlanToBitmap(BrushstrokePlan plan, int outW, int outH)
    {
        var bmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
        double sx = (double)outW / Math.Max(1, plan.Width);
        double sy = (double)outH / Math.Max(1, plan.Height);
        double sr = (sx + sy) * 0.5;

        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.FromArgb(255, plan.BgR, plan.BgG, plan.BgB));

        foreach (var st in plan.Strokes)
        {
            if (st.Points.Count < 2) continue;
            var alpha = (int)Math.Clamp(Math.Round(st.Opacity * 255.0), 10, 255);
            var penWidth = Math.Max(1.0f, (float)(st.Radius * 2.0 * sr));
            using var pen = new Pen(Color.FromArgb(alpha, st.R, st.G, st.B), penWidth)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };

            var pts = new PointF[st.Points.Count];
            for (int i = 0; i < st.Points.Count; i++)
                pts[i] = new PointF((float)(st.Points[i].X * sx), (float)(st.Points[i].Y * sy));

            if (pts.Length == 2)
            {
                g.DrawLine(pen, pts[0], pts[1]);
            }
            else
            {
                using var path = new GraphicsPath();
                path.AddCurve(pts, 0.5f);
                g.DrawPath(pen, path);
            }
        }

        return bmp;
    }

    private static Bitmap LoadBitmapUnlocked(string path)
    {
        using var fs = File.OpenRead(path);
        using var tmp = Image.FromStream(fs, useEmbeddedColorManagement: true, validateImageData: true);
        return new Bitmap(tmp);
    }

    private static byte[] ExtractRgbBytes(Bitmap source, int targetW, int targetH)
    {
        using var resized = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.DrawImage(source, new Rectangle(0, 0, targetW, targetH));
        }

        var rect = new Rectangle(0, 0, targetW, targetH);
        var data = resized.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int stride = data.Stride;
            var raw = new byte[Math.Abs(stride) * targetH];
            Marshal.Copy(data.Scan0, raw, 0, raw.Length);
            var rgb = new byte[targetW * targetH * 3];
            for (int y = 0; y < targetH; y++)
            {
                int srcRow = y * stride;
                int dstRow = y * targetW * 3;
                for (int x = 0; x < targetW; x++)
                {
                    // GDI+ 24bppRgb stores BGR byte order.
                    int si = srcRow + x * 3;
                    int di = dstRow + x * 3;
                    rgb[di] = raw[si + 2];
                    rgb[di + 1] = raw[si + 1];
                    rgb[di + 2] = raw[si];
                }
            }
            return rgb;
        }
        finally
        {
            resized.UnlockBits(data);
        }
    }

    private static (int W, int H) ComputeOutputSize(int srcW, int srcH, int requestedW, int maxSide)
    {
        double aspect = (double)Math.Max(1, srcH) / Math.Max(1, srcW);
        int w = requestedW > 0 ? Math.Clamp(requestedW, 64, maxSide) : srcW;
        int h = Math.Max(1, (int)Math.Round(w * aspect));
        if (w > maxSide || h > maxSide)
        {
            double s = (double)maxSide / Math.Max(w, h);
            w = Math.Max(1, (int)Math.Round(w * s));
            h = Math.Max(1, (int)Math.Round(h * s));
        }
        return (w, h);
    }

    private static RectD ResolveTargetCanvas(Dictionary<string, string> map, Front front)
    {
        if (GetArg(map, "canvas") is { } raw)
        {
            var nums = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (nums.Length == 4
                && double.TryParse(nums[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var cx)
                && double.TryParse(nums[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var cy)
                && double.TryParse(nums[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var cw)
                && double.TryParse(nums[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var ch))
                return new RectD(cx, cy, cw, ch);
        }

        var fr = Native.FrameRect(front.Hwnd);
        double fw = Math.Max(0, fr.Right - fr.Left);
        double fh = Math.Max(0, fr.Bottom - fr.Top);
        return new RectD(fr.Left + fw * 0.06, fr.Top + fh * 0.14, fw * 0.88, fh * 0.78);
    }

    private static string ResolveImagePath(Dictionary<string, string> map)
    {
        var raw = GetArg(map, "path") ?? LastAttachedImagePath;
        if (string.IsNullOrWhiteSpace(raw))
            throw new Miss("No reference image path provided. Attach an image in Directive or pass path=\"C:\\photo.jpg\".");
        var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"')));
        if (!File.Exists(full))
            throw new Miss($"Reference image not found: {full}");
        return full;
    }

    private static string ResolveOutputPath(string inputPath, string? requestedOut, string suffix, string ext)
    {
        if (!string.IsNullOrWhiteSpace(requestedOut))
        {
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(requestedOut.Trim().Trim('"')));
            return full;
        }
        var dir = Path.GetDirectoryName(inputPath) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        return Path.Combine(dir, stem + suffix + ext);
    }

    private static Dictionary<string, string> ParseArgs(string? raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return map;
        foreach (Match m in KvRx.Matches(raw))
        {
            var val = m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[3].Success ? m.Groups[3].Value
                : m.Groups[4].Value;
            map[m.Groups[1].Value] = val;
        }
        return map;
    }

    private static string? GetArg(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    private static bool IsTrue(Dictionary<string, string> map, string key) =>
        GetArg(map, key) is { } v && (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v == "1");

    private static int GetInt(Dictionary<string, string> map, string key, int fallback) =>
        GetArg(map, key) is { } s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;

    private static double GetDouble(Dictionary<string, string> map, string key, double fallback) =>
        GetArg(map, key) is { } s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static string JsStr(string s) => JsonSerializer.Serialize(s ?? "");
}
