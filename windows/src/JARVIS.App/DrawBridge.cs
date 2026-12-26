using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Native Track 4 Visual Illustration &amp; Vector Graphics Bridge:
/// 1. Running-only Adobe Illustrator COM Automation (ExtendScript wrapped in DONTDISPLAYALERTS).
/// 2. Pure SVG inspection, recoloring, Plain-SVG cleanup, and template generation.
/// 3. WCAG-aware color harmony &amp; mood palette swatch generator.
/// 4. Anti-aliased GDI+ raster graphic renderer with STA clipboard paste support for MS Paint / Krita / ArtCraft.
/// 5. Headless Inkscape CLI exporter.
/// </summary>
internal static class DrawBridge
{
    private const int ContextTimeoutMs = 220;

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int CLSIDFromProgID(string lpszProgID, out Guid pclsid);

    [DllImport("oleaut32.dll", PreserveSig = true)]
    private static extern int GetActiveObject(ref Guid rclsid, nint pvReserved, [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);

    public static bool IsIllustratorRunning()
    {
        try { return Process.GetProcessesByName("Illustrator").Length > 0; }
        catch { return false; }
    }

    private static object? TryAttachRunningIllustrator()
    {
        if (!IsIllustratorRunning()) return null;
        try
        {
            if (CLSIDFromProgID("Illustrator.Application", out var clsid) != 0) return null;
            if (GetActiveObject(ref clsid, nint.Zero, out var obj) == 0 && obj is not null)
                return obj;
        }
        catch { }
        return null;
    }

    public static string? TryReadIllustratorContext()
    {
        if (!IsIllustratorRunning()) return null;
        try
        {
            const string js = """
                (function() {
                    if (app.documents.length === 0) return "Illustrator open (no active document)";
                    var d = app.activeDocument;
                    var abIdx = d.artboards.getActiveArtboardIndex();
                    var ab = d.artboards[abIdx].artboardRect;
                    var w = Math.round(Math.abs(ab[2] - ab[0]));
                    var h = Math.round(Math.abs(ab[1] - ab[3]));
                    var cs = String(d.documentColorSpace).replace("DocumentColorSpace.", "");
                    var selCount = d.selection ? d.selection.length : 0;
                    var lyr = d.activeLayer ? d.activeLayer.name : "none";
                    return "Illustrator doc: \"" + d.name + "\" | Artboards: " + d.artboards.length + " (active " + w + "x" + h + "pt) | " + cs + " | Layers: " + d.layers.length + " (active=\"" + lyr + "\") | Selection: " + selCount;
                })();
                """;
            var task = Task.Run(() => RunIllustratorJsx(js));
            return task.Wait(ContextTimeoutMs) ? task.Result : null;
        }
        catch { return null; }
    }

    public static Task<string> RunAsync(string action, string args, Front front, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        return act switch
        {
            "presets" => Task.FromResult(RunPresets()),
            "palette_swatch" => Task.FromResult(RunPaletteSwatch(args)),
            "svg_info" => Task.FromResult(RunSvgInfo(args)),
            "svg_recolor" => Task.FromResult(RunSvgRecolor(args)),
            "svg_clean" => Task.FromResult(RunSvgClean(args)),
            "svg_create" => Task.FromResult(RunSvgCreate(args)),
            "canvas_render" => Task.Run(() => RunCanvasRender(args), ct),
            "paint_image" => Task.Run(() => PainterBridge.RunPaintImage(args), ct),
            "paint_live" => PainterBridge.RunPaintLiveAsync(args, front, ct),
            "inkscape_export" => RunInkscapeExportAsync(args, ct),
            "ai_info" => Task.Run(RunAiInfo, ct),
            "ai_shape" => Task.Run(() => RunAiShape(args), ct),
            "ai_trace" => Task.Run(() => RunAiTrace(args), ct),
            "ai_export" => Task.Run(() => RunAiExport(args), ct),
            "ai_jsx" => Task.Run(() => RunAiJsx(args), ct),
            _ => throw new Miss($"Unknown draw action '{act}'. Use presets, palette_swatch, svg_info, svg_recolor, svg_clean, svg_create, canvas_render, paint_image, paint_live, inkscape_export, ai_info, ai_shape, ai_trace, ai_export, or ai_jsx."),
        };
    }

    private static string RunPresets() =>
        "Draw Actions: presets, palette_swatch, svg_info, svg_recolor, svg_clean, svg_create, canvas_render, paint_image, paint_live, inkscape_export, ai_info, ai_shape, ai_trace, ai_export, ai_jsx"
        + "\nPainter styles: " + string.Join(", ", BrushstrokePlanner.Styles)
        + "\nPalette harmonies: " + string.Join(", ", ColorPaletteEngine.HarmonyNames)
        + "\nPalette moods: " + string.Join(", ", ColorPaletteEngine.MoodNames)
        + "\nSVG templates: " + string.Join(", ", SvgEngine.Templates);

    private static string RunPaletteSwatch(string args)
    {
        var map = ParseMap(args);
        PaletteResult palette;
        if (map.TryGetValue("mood", out var mood) && !string.IsNullOrWhiteSpace(mood))
            palette = ColorPaletteEngine.GetMood(mood);
        else
        {
            var color = map.TryGetValue("color", out var c) && !string.IsNullOrWhiteSpace(c) ? c : "#00D4FF";
            var harmony = map.TryGetValue("harmony", out var h) && !string.IsNullOrWhiteSpace(h) ? h : "triadic";
            palette = ColorPaletteEngine.GenerateHarmony(color, harmony);
        }

        var info = $"Palette '{palette.Name}': {string.Join(", ", palette.HexColors)} | Recommended text on first: {palette.RecommendedTextHex} (WCAG {palette.BestTextContrastOnFirst:0.1}:1)";
        if (map.TryGetValue("out", out var outPath) && !string.IsNullOrWhiteSpace(outPath))
        {
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(outPath));
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(full, ColorPaletteEngine.BuildSwatchSvg(palette), new UTF8Encoding(false));
            info += $" | Saved SVG swatch -> {full}";
        }
        return info;
    }

    private static string RunSvgInfo(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "svg_info");
        try { return SvgEngine.Inspect(path).Summary(); }
        catch (Exception ex) { throw new Miss($"Failed to inspect SVG: {ex.Message}"); }
    }

    private static string RunSvgRecolor(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "svg_recolor");
        if (!map.TryGetValue("map", out var mapRaw) || string.IsNullOrWhiteSpace(mapRaw))
            throw new Miss("svg_recolor requires map=\"#old1=#new1;#old2=#new2\".");

        var colorMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in mapRaw.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0 || eq >= pair.Length - 1) continue;
            colorMap[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
        }
        if (colorMap.Count == 0) throw new Miss("No valid #old=#new pairs found in map.");

        var updated = SvgEngine.Recolor(File.ReadAllText(path), colorMap);
        var outPath = BuildOut(map, path, "_recolored", ".svg");
        File.WriteAllText(outPath, updated, new UTF8Encoding(false));
        return $"Recolored {colorMap.Count} color mapping(s) -> {outPath}";
    }

    private static string RunSvgClean(string args)
    {
        var map = ParseMap(args);
        var path = RequireFile(map, "svg_clean");
        var raw = File.ReadAllText(path);
        var clean = SvgEngine.CleanSvg(raw);
        var outPath = BuildOut(map, path, "_clean", ".svg");
        File.WriteAllText(outPath, clean, new UTF8Encoding(false));
        var saved = raw.Length - clean.Length;
        return $"Cleaned Plain SVG (saved {saved} bytes, {raw.Length} -> {clean.Length}) -> {outPath}";
    }

    private static string RunSvgCreate(string args)
    {
        var map = ParseMap(args);
        var tpl = map.TryGetValue("template", out var t) ? t : "badge";
        int w = Math.Clamp(GetInt(map, "width", 1000), 64, 8000);
        int h = Math.Clamp(GetInt(map, "height", 600), 64, 8000);
        var title = map.TryGetValue("title", out var ti) ? ti : "J.A.R.V.I.S";
        var subtitle = map.TryGetValue("subtitle", out var st) ? st : "Design Studio";
        var bg = map.TryGetValue("bg", out var b) ? b : "#0A111F";
        var accent = map.TryGetValue("accent", out var a) ? a : "#00D4FF";
        var fg = map.TryGetValue("fg", out var f) ? f : "#F8FAFC";
        var outPath = map.TryGetValue("out", out var o) && !string.IsNullOrWhiteSpace(o)
            ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(o))
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), $"{tpl}.svg");
        var dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outPath, SvgEngine.BuildGraphic(tpl, w, h, title, subtitle, bg, accent, fg), new UTF8Encoding(false));
        return $"Created SVG template '{tpl}' ({w}x{h}) -> {outPath}";
    }

    private static string RunCanvasRender(string args)
    {
        var map = ParseMap(args);
        int w = Math.Clamp(GetInt(map, "width", 1280), 64, 4096);
        int h = Math.Clamp(GetInt(map, "height", 720), 64, 4096);
        var bgColor = ParseDrawingColor(map.TryGetValue("bg", out var bgHex) ? bgHex : "#0B1020", Color.FromArgb(11, 16, 32));
        var accentColor = ParseDrawingColor(map.TryGetValue("accent", out var accHex) ? accHex : "#00D4FF", Color.FromArgb(0, 212, 255));
        var fgColor = ParseDrawingColor(map.TryGetValue("fg", out var fgHex) ? fgHex : "#F8FAFC", Color.White);
        bool toClipboard = map.TryGetValue("clipboard", out var cb) && cb.Equals("true", StringComparison.OrdinalIgnoreCase);
        bool openPaint = map.TryGetValue("open_paint", out var op) && op.Equals("true", StringComparison.OrdinalIgnoreCase);

        var outPath = map.TryGetValue("out", out var custom) && !string.IsNullOrWhiteSpace(custom)
            ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom))
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "jarvis_canvas.png");

        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            if (map.TryGetValue("bg2", out var bg2Hex) && ColorPaletteEngine.TryParseHex(bg2Hex, out var r2, out var g2, out var b2))
            {
                using var lg = new LinearGradientBrush(new Rectangle(0, 0, w, h), bgColor, Color.FromArgb(r2, g2, b2), 35f);
                g.FillRectangle(lg, 0, 0, w, h);
            }
            else g.Clear(bgColor);

            // Optional declarative geometric shapes: rect:x,y,w,h,#hex;circle:cx,cy,r,#hex;line:x1,y1,x2,y2,#hex,width
            if (map.TryGetValue("shapes", out var shapesRaw) && !string.IsNullOrWhiteSpace(shapesRaw))
            {
                foreach (var entry in shapesRaw.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var colon = entry.IndexOf(':');
                    if (colon <= 0) continue;
                    var kind = entry[..colon].Trim().ToLowerInvariant();
                    var parts = entry[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToArray();
                    if (kind == "rect" && parts.Length >= 5
                        && float.TryParse(parts[0], CultureInfo.InvariantCulture, out var rx)
                        && float.TryParse(parts[1], CultureInfo.InvariantCulture, out var ry)
                        && float.TryParse(parts[2], CultureInfo.InvariantCulture, out var rw)
                        && float.TryParse(parts[3], CultureInfo.InvariantCulture, out var rh))
                    {
                        using var br = new SolidBrush(ParseDrawingColor(parts[4], accentColor));
                        g.FillRectangle(br, rx, ry, rw, rh);
                    }
                    else if (kind == "circle" && parts.Length >= 4
                        && float.TryParse(parts[0], CultureInfo.InvariantCulture, out var cx)
                        && float.TryParse(parts[1], CultureInfo.InvariantCulture, out var cy)
                        && float.TryParse(parts[2], CultureInfo.InvariantCulture, out var cr))
                    {
                        using var br = new SolidBrush(ParseDrawingColor(parts[3], accentColor));
                        g.FillEllipse(br, cx - cr, cy - cr, cr * 2, cr * 2);
                    }
                    else if (kind == "line" && parts.Length >= 5
                        && float.TryParse(parts[0], CultureInfo.InvariantCulture, out var x1)
                        && float.TryParse(parts[1], CultureInfo.InvariantCulture, out var y1)
                        && float.TryParse(parts[2], CultureInfo.InvariantCulture, out var x2)
                        && float.TryParse(parts[3], CultureInfo.InvariantCulture, out var y2))
                    {
                        float sw = parts.Length >= 6 && float.TryParse(parts[5], CultureInfo.InvariantCulture, out var pw) ? pw : 3f;
                        using var pen = new Pen(ParseDrawingColor(parts[4], accentColor), sw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                        g.DrawLine(pen, x1, y1, x2, y2);
                    }
                }
            }

            if (map.TryGetValue("title", out var title) && !string.IsNullOrWhiteSpace(title))
            {
                using var font = new Font("Segoe UI", Math.Max(18, h * 0.085f), FontStyle.Bold, GraphicsUnit.Pixel);
                using var br = new SolidBrush(fgColor);
                using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(title, font, br, new RectangleF(w * 0.08f, h * 0.25f, w * 0.84f, h * 0.35f), fmt);
            }
            if (map.TryGetValue("subtitle", out var sub) && !string.IsNullOrWhiteSpace(sub))
            {
                using var font = new Font("Segoe UI", Math.Max(14, h * 0.04f), FontStyle.Regular, GraphicsUnit.Pixel);
                using var br = new SolidBrush(accentColor);
                using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(sub, font, br, new RectangleF(w * 0.1f, h * 0.56f, w * 0.8f, h * 0.16f), fmt);
            }
        }

        var dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        bmp.Save(outPath, ImageFormat.Png);

        string clipNote = "";
        if (toClipboard)
        {
            CopyBitmapToClipboardSta(bmp);
            clipNote = " | Copied to clipboard (press Ctrl+V in Paint/Krita/ArtCraft)";
        }
        if (openPaint)
        {
            try { Process.Start(new ProcessStartInfo("mspaint.exe", $"\"{outPath}\"") { UseShellExecute = true }); } catch { }
        }
        return $"Rendered anti-aliased canvas {w}x{h} -> {outPath}{clipNote}";
    }

    internal static void CopyBitmapToClipboardSta(Bitmap source)
    {
        using var clone = (Bitmap)source.Clone();
        var thread = new Thread(() =>
        {
            try { System.Windows.Forms.Clipboard.SetImage(clone); } catch { }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(3000);
    }

    private static async Task<string> RunInkscapeExportAsync(string args, CancellationToken ct)
    {
        var inkscape = FindInkscape() ?? throw new Miss("Inkscape was not found (checked PATH and C:\\Program Files\\Inkscape\\bin).");
        var map = ParseMap(args);
        var path = RequireFile(map, "inkscape_export");
        bool plainSvg = map.TryGetValue("plain", out var pl) && pl.Equals("true", StringComparison.OrdinalIgnoreCase);
        int dpi = Math.Clamp(GetInt(map, "dpi", 300), 36, 1200);
        var outExt = plainSvg ? ".svg" : (map.TryGetValue("format", out var fm) ? "." + fm.TrimStart('.').ToLowerInvariant() : ".png");
        var outPath = BuildOut(map, path, plainSvg ? "_plain" : "", outExt);

        var cmd = new List<string> { path, $"--export-filename={outPath}" };
        if (plainSvg) cmd.Add("--export-plain-svg");
        else if (outExt == ".png") cmd.Add($"--export-dpi={dpi}");
        if (map.TryGetValue("id", out var objId) && !string.IsNullOrWhiteSpace(objId))
            cmd.Add($"--export-id={objId}");

        var psi = new ProcessStartInfo
        {
            FileName = inkscape,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var c in cmd) psi.ArgumentList.Add(c);
        using var proc = Process.Start(psi) ?? throw new Miss("Could not start Inkscape.");
        var outT = proc.StandardOutput.ReadToEndAsync();
        var errT = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync(ct);
        var _ = await outT;
        var err = await errT;
        if (proc.ExitCode != 0 || !File.Exists(outPath))
            throw new Miss($"Inkscape export failed: {err.Trim()}");
        return $"Inkscape exported -> {outPath}";
    }

    private static string RunAiInfo()
    {
        const string js = """
            if (app.documents.length === 0) return "Illustrator is running with no open document.";
            var d = app.activeDocument;
            var out = [];
            out.push("Doc: " + d.name + " | ColorSpace: " + String(d.documentColorSpace).replace("DocumentColorSpace.", "") + " | Artboards: " + d.artboards.length);
            for (var i = 0; i < d.artboards.length && i < 10; i++) {
                var r = d.artboards[i].artboardRect;
                out.push("  AB" + (i + 1) + ": " + d.artboards[i].name + " (" + Math.round(Math.abs(r[2] - r[0])) + "x" + Math.round(Math.abs(r[1] - r[3])) + "pt)");
            }
            for (var j = 0; j < d.layers.length && j < 25; j++) {
                var l = d.layers[j];
                out.push("  Layer: " + l.name + " [vis=" + l.visible + ", items=" + l.pageItems.length + "]");
            }
            return out.join("\n");
            """;
        return RunIllustratorJsx(js);
    }

    private static string RunAiShape(string args)
    {
        var map = ParseMap(args);
        var kind = (map.TryGetValue("kind", out var k) ? k : "rect").Trim().ToLowerInvariant();
        double x = GetDouble(map, "x", 100), y = GetDouble(map, "y", 300);
        double w = GetDouble(map, "w", 180), h = GetDouble(map, "h", 120);
        double sw = Math.Max(0, GetDouble(map, "stroke_width", 2));
        var fillHex = map.TryGetValue("fill", out var f) ? f : "#00D4FF";
        var strokeHex = map.TryGetValue("stroke", out var s) ? s : "";
        var text = map.TryGetValue("text", out var t) ? t : "JARVIS";

        var fillSetup = ColorPaletteEngine.TryParseHex(fillHex, out var fr, out var fg, out var fb)
            ? $"var fc = new RGBColor(); fc.red={fr}; fc.green={fg}; fc.blue={fb}; item.filled=true; item.fillColor=fc;"
            : "item.filled=false;";
        var strokeSetup = ColorPaletteEngine.TryParseHex(strokeHex, out var sr, out var sg, out var sb)
            ? $"var sc = new RGBColor(); sc.red={sr}; sc.green={sg}; sc.blue={sb}; item.stroked=true; item.strokeColor=sc; item.strokeWidth={sw.ToString("0.##", CultureInfo.InvariantCulture)};"
            : "item.stroked=false;";

        var createJs = kind switch
        {
            "ellipse" or "circle" => $"var item = doc.pathItems.ellipse({y}, {x}, {w}, {h}); {fillSetup} {strokeSetup}",
            "star" => $"var item = doc.pathItems.star({x}, {y}, {w / 2}, {w / 4}, 5); {fillSetup} {strokeSetup}",
            "polygon" => $"var item = doc.pathItems.polygon({x}, {y}, {w / 2}, 6); {fillSetup} {strokeSetup}",
            "text" => $"var tf = doc.textFrames.add(); tf.contents = {JsStr(text)}; tf.position = [{x}, {y}]; tf.textRange.characterAttributes.size = {Math.Max(12, h / 3).ToString("0.#", CultureInfo.InvariantCulture)};",
            _ => $"var item = doc.pathItems.rectangle({y}, {x}, {w}, {h}); {fillSetup} {strokeSetup}",
        };

        var js = $"if (app.documents.length === 0) throw new Error('No open Illustrator document.'); var doc = app.activeDocument; {createJs} return 'Created Illustrator {kind}.';";
        return RunIllustratorJsx(js);
    }

    private static string RunAiTrace(string args)
    {
        var map = ParseMap(args);
        bool expand = !map.TryGetValue("expand", out var ex) || ex.Equals("true", StringComparison.OrdinalIgnoreCase);
        var js = $$"""
            if (app.documents.length === 0) throw new Error('No open Illustrator document.');
            var doc = app.activeDocument;
            if (!doc.selection || doc.selection.length === 0) throw new Error('Select a raster image in Illustrator first.');
            var traced = doc.selection[0].trace();
            {{(expand ? "traced.tracing.expandTracing();" : "")}}
            return 'Image traced{{(expand ? " and expanded to vectors" : "")}}.';
            """;
        return RunIllustratorJsx(js);
    }

    private static string RunAiExport(string args)
    {
        var map = ParseMap(args);
        var fmt = (map.TryGetValue("format", out var f) ? f : "svg").Trim().ToLowerInvariant().TrimStart('.');
        int scale = Math.Clamp(GetInt(map, "scale", 200), 100, 400);
        var outPath = map.TryGetValue("path", out var p) ? p.Replace('\\', '/') : "";
        var js = $$"""
            if (app.documents.length === 0) throw new Error('No open Illustrator document.');
            var doc = app.activeDocument;
            var outPath = {{JsStr(outPath)}};
            if (!outPath) {
                var base = doc.name.replace(/\.[^\.]+$/, '');
                var folder = doc.saved ? doc.path.fsName.replace(/\\/g, '/') : Folder.desktop.fsName.replace(/\\/g, '/');
                outPath = folder + '/' + base + '_export.{{fmt}}';
            }
            var fileSpec = new File(outPath);
            if ('{{fmt}}' === 'svg') {
                var opt = new ExportOptionsSVG();
                opt.embedRasterImages = true;
                opt.coordinatePrecision = 3;
                doc.exportFile(fileSpec, ExportType.SVG, opt);
            } else if ('{{fmt}}' === 'png') {
                var po = new ExportOptionsPNG24();
                po.artBoardClipping = true;
                po.horizontalScale = {{scale}};
                po.verticalScale = {{scale}};
                po.transparency = true;
                doc.exportFile(fileSpec, ExportType.PNG24, po);
            } else if ('{{fmt}}' === 'pdf') {
                var pdfOpt = new PDFSaveOptions();
                doc.saveAs(fileSpec, pdfOpt);
            } else {
                throw new Error('Unsupported format: {{fmt}}');
            }
            return 'Exported Illustrator ' + outPath;
            """;
        return RunIllustratorJsx(js);
    }

    private static string RunAiJsx(string args)
    {
        if (string.IsNullOrWhiteSpace(args)) throw new Miss("ai_jsx requires ExtendScript code.");
        return RunIllustratorJsx(args);
    }

    private static string RunIllustratorJsx(string js)
    {
        object? aiObj = null;
        try
        {
            aiObj = TryAttachRunningIllustrator()
                ?? throw new Miss("Adobe Illustrator is not running. Open Illustrator first or use apptool draw svg_create/canvas_render.");
            dynamic ai = aiObj;
            var wrapped = $$"""
                (function() {
                    var __oldLevel = app.userInteractionLevel;
                    app.userInteractionLevel = UserInteractionLevel.DONTDISPLAYALERTS;
                    try {
                        return (function() { {{js}} })();
                    } finally {
                        app.userInteractionLevel = __oldLevel;
                    }
                })();
                """;
            var res = ai.DoJavaScript(wrapped);
            return res?.ToString() ?? "ok";
        }
        catch (Miss) { throw; }
        catch (Exception ex) { throw new Miss($"Illustrator COM error: {ex.Message}"); }
        finally
        {
            try { if (aiObj is not null && Marshal.IsComObject(aiObj)) Marshal.ReleaseComObject(aiObj); } catch { }
        }
    }

    private static string? FindInkscape()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "inkscape.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        const string def = @"C:\Program Files\Inkscape\bin\inkscape.exe";
        return File.Exists(def) ? def : null;
    }

    private static Dictionary<string, string> ParseMap(string args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in PhotoGradeSpec.Tokenize(args ?? ""))
        {
            var eq = tok.IndexOf('=');
            if (eq <= 0) { map.TryAdd("value", tok.Trim('"', '\'')); continue; }
            map[tok[..eq].Trim().ToLowerInvariant()] = tok[(eq + 1)..].Trim().Trim('"', '\'');
        }
        return map;
    }

    private static string RequireFile(Dictionary<string, string> map, string action)
    {
        if (!map.TryGetValue("path", out var p) || string.IsNullOrWhiteSpace(p))
            throw new Miss($"{action} requires path=<file>.");
        p = Path.GetFullPath(Environment.ExpandEnvironmentVariables(p));
        if (!File.Exists(p)) throw new Miss($"File not found: {p}");
        return p;
    }

    private static string BuildOut(Dictionary<string, string> map, string inputPath, string suffix, string forcedExt)
    {
        if (map.TryGetValue("out", out var custom) && !string.IsNullOrWhiteSpace(custom))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom));
        if (map.TryGetValue("overwrite", out var ov) && ov.Equals("true", StringComparison.OrdinalIgnoreCase))
            return inputPath;
        var dir = Path.GetDirectoryName(inputPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        return Path.Combine(dir, $"{stem}{suffix}{forcedExt}");
    }

    private static int GetInt(Dictionary<string, string> map, string key, int fallback) =>
        map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    private static double GetDouble(Dictionary<string, string> map, string key, double fallback) =>
        map.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static Color ParseDrawingColor(string hex, Color fallback) =>
        ColorPaletteEngine.TryParseHex(hex, out var r, out var g, out var b) ? Color.FromArgb(r, g, b) : fallback;

    private static string JsStr(string s) => JsonSerializer.Serialize(s ?? "");
}
