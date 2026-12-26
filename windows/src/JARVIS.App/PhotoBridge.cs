using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Native Track 1 Photo Retouch Bridge:
/// 1. Direct running-only Adobe Photoshop COM Automation (ExtendScript wrapped in single-undo suspendHistory).
/// 2. Adobe Lightroom Classic/CC non-destructive XMP sidecar editing via <see cref="XmpSidecar"/>.
/// 3. Fast managed C# headless pixel retouch engine (LockBits + Marshal.Copy, zero extra dependencies).
/// 4. Local GIMP console detection helper.
/// </summary>
internal static class PhotoBridge
{
    private const int PsDisplayNoDialogs = 3;
    private const int ComTimeoutMs = 15000;
    private const int ContextTimeoutMs = 220;

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int CLSIDFromProgID(string lpszProgID, out Guid pclsid);

    [DllImport("oleaut32.dll", PreserveSig = true)]
    private static extern int GetActiveObject(ref Guid rclsid, nint pvReserved, [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);

    /// <summary>Fast check whether Adobe Photoshop is currently running (never launches it).</summary>
    public static bool IsPhotoshopRunning()
    {
        try
        {
            return Process.GetProcessesByName("Photoshop").Length > 0
                || Process.GetProcessesByName("PhotoshopBeta").Length > 0;
        }
        catch { return false; }
    }

    private static object? TryAttachRunningPhotoshop()
    {
        if (!IsPhotoshopRunning()) return null;
        foreach (var progId in new[] { "Photoshop.Application", "Photoshop.Application.Beta" })
        {
            try
            {
                if (CLSIDFromProgID(progId, out var clsid) != 0) continue;
                if (GetActiveObject(ref clsid, nint.Zero, out var obj) == 0 && obj is not null)
                    return obj;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Fast read-only Photoshop document summary for NativeBridge.ReadContext.
    /// Strictly running-only and timeout-guarded.
    /// </summary>
    public static string? TryReadPhotoshopContext()
    {
        if (!IsPhotoshopRunning()) return null;
        try
        {
            const string js = """
                (function() {
                    if (app.documents.length === 0) return "Photoshop open (no active document)";
                    var d = app.activeDocument;
                    var w = Math.round(d.width.as("px"));
                    var h = Math.round(d.height.as("px"));
                    var res = Math.round(d.resolution);
                    var bits = d.bitsPerChannel === BitsPerChannelType.SIXTEEN ? "16" : (d.bitsPerChannel === BitsPerChannelType.THIRTYTWO ? "32" : "8");
                    var mode = String(d.mode).replace("DocumentMode.", "");
                    var l = d.activeLayer;
                    var lkind = l && l.kind ? String(l.kind).replace("LayerKind.", "") : "layer";
                    var linfo = l ? (l.name + " (" + lkind + ", opacity=" + Math.round(l.opacity) + "%, blend=" + String(l.blendMode).replace("BlendMode.", "") + ")") : "none";
                    var hasSel = "no";
                    try { var b = d.selection.bounds; if (b && b.length === 4) hasSel = "yes"; } catch (e) {}
                    return "Photoshop doc: \"" + d.name + "\" (" + w + "x" + h + "px, " + res + "dpi, " + bits + "bit, " + mode + ") | Layers (" + d.layers.length + "): active=\"" + linfo + "\" | Selection: " + hasSel;
                })();
                """;
            var task = Task.Run(() => RunPhotoshopJsx(js, wrapHistory: false, historyName: ""));
            return task.Wait(ContextTimeoutMs) ? task.Result : null;
        }
        catch { return null; }
    }

    public static Task<string> RunAsync(string action, string args, Front front, CancellationToken ct) =>
        Task.Run(() => RunSync(action, args, front, ct), ct);

    private static string RunSync(string action, string args, Front front, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var act = (action ?? "").Trim().ToLowerInvariant();
        switch (act)
        {
            case "presets":
                return "Presets: " + string.Join(", ", PhotoGradeSpec.PresetNames)
                    + " | Actions: info, camera_raw, freq_sep, dodge_burn, grade, adjust, layer, export, xmp, retouch, auto_retouch, jsx";

            case "info":
                return RunInfo(args, front);

            case "camera_raw":
                return RunCameraRaw(args);

            case "freq_sep":
                return RunFrequencySeparation(args);

            case "dodge_burn":
                return RunDodgeAndBurn();

            case "grade":
                return RunGrade(args, front);

            case "adjust":
                return RunAdjustmentLayer(args);

            case "layer":
                return RunLayerAction(args);

            case "export":
                return RunExport(args);

            case "jsx":
                return RunCustomJsx(args);

            case "xmp":
                return RunXmp(args, front);

            case "retouch":
            case "auto_retouch":
                return RunHeadlessRetouch(args, front, autoLevelsDefault: act == "auto_retouch");

            default:
                throw new Miss($"Unknown photo action '{act}'. Use info, camera_raw, freq_sep, dodge_burn, grade, adjust, layer, export, xmp, retouch, presets, or jsx.");
        }
    }

    private static string RunInfo(string args, Front front)
    {
        var _ = PhotoGradeSpec.ParseArgs(args, out var extras);
        if (extras.TryGetValue("path", out var filePath) && File.Exists(filePath))
            return DescribeImageFile(filePath);

        if (IsPhotoshopRunning())
        {
            const string js = """
                (function() {
                    if (app.documents.length === 0) return "Photoshop is running with no open document.";
                    var d = app.activeDocument;
                    var out = [];
                    var w = Math.round(d.width.as("px"));
                    var h = Math.round(d.height.as("px"));
                    var bits = d.bitsPerChannel === BitsPerChannelType.SIXTEEN ? "16" : (d.bitsPerChannel === BitsPerChannelType.THIRTYTWO ? "32" : "8");
                    var mode = String(d.mode).replace("DocumentMode.", "");
                    out.push("Doc: " + d.name + " | " + w + "x" + h + "px | " + Math.round(d.resolution) + "dpi | " + bits + "bit | " + mode);
                    var active = d.activeLayer;
                    var count = 0;
                    function walk(layers, indent) {
                        for (var i = 0; i < layers.length && count < 40; i++) {
                            var l = layers[i];
                            count++;
                            var mark = (active && l === active) ? "* " : "  ";
                            var vis = l.visible ? "vis" : "hid";
                            var kind = l.kind ? String(l.kind).replace("LayerKind.", "") : (l.typename === "LayerSet" ? "GROUP" : "layer");
                            out.push(indent + mark + l.name + " [" + kind + ", " + vis + ", " + Math.round(l.opacity) + "%, " + String(l.blendMode).replace("BlendMode.", "") + "]");
                            if (l.typename === "LayerSet" && l.layers && l.layers.length > 0) walk(l.layers, indent + "  ");
                        }
                    }
                    walk(d.layers, "");
                    if (count >= 40) out.push("... (layer list truncated at 40)");
                    return out.join("\n");
                })();
                """;
            return RunPhotoshopJsx(js, wrapHistory: false, historyName: "");
        }

        var gimp = FindGimpConsole();
        var exe = Path.GetFileName(front.Exe ?? "").ToLowerInvariant();
        if (exe.StartsWith("gimp", StringComparison.Ordinal))
            return gimp is not null ? $"GIMP active. Console CLI detected: {gimp}" : "GIMP active (console CLI not found in standard paths).";

        return gimp is not null
            ? $"Photoshop is not running. Pass path=<file> for file inspection or XMP/retouch. GIMP CLI available: {gimp}"
            : "Photoshop is not running. Pass path=<file> for file inspection, XMP sidecar edits, or headless retouch.";
    }

    private static string DescribeImageFile(string path)
    {
        var fi = new FileInfo(path);
        var xmp = XmpSidecar.SidecarPathFor(path);
        var xmpNote = File.Exists(xmp) ? $" | XMP: {Path.GetFileName(xmp)}" : " | XMP: none";
        try
        {
            using var img = Image.FromFile(path);
            return $"File: {fi.Name} | {img.Width}x{img.Height}px | {img.PixelFormat} | {fi.Length / 1024.0:F0} KB{xmpNote}";
        }
        catch
        {
            return $"File: {fi.Name} | {fi.Length / 1024.0:F0} KB (RAW or non-GDI format){xmpNote}";
        }
    }

    private static string RunCameraRaw(string args)
    {
        var spec = PhotoGradeSpec.ParseArgs(args, out var extras);
        if (!spec.HasAnyAdjustment)
            throw new Miss("camera_raw needs at least one slider or preset (e.g. \"exposure=0.3 contrast=15\" or \"preset=portrait\").");
        bool makeSmart = !extras.TryGetValue("smart", out var s) || !s.Equals("false", StringComparison.OrdinalIgnoreCase);

        var js = BuildCameraRawJs(spec, makeSmart);
        var res = RunPhotoshopJsx(js, wrapHistory: true, historyName: "JARVIS Camera Raw");
        return $"{res} ({spec.Summary()})";
    }

    private static string BuildCameraRawJs(PhotoGradeSpec spec, bool makeSmart)
    {
        var sb = new StringBuilder();
        sb.AppendLine("if (app.documents.length === 0) throw new Error('No open Photoshop document.');");
        sb.AppendLine("var doc = app.activeDocument;");
        sb.AppendLine("var lyr = doc.activeLayer;");
        if (makeSmart)
        {
            sb.AppendLine("if (lyr.isBackgroundLayer) { lyr.isBackgroundLayer = false; }");
            sb.AppendLine("if (lyr.kind !== LayerKind.SMARTOBJECT) {");
            sb.AppendLine("  var idnewPlacedLayer = stringIDToTypeID('newPlacedLayer');");
            sb.AppendLine("  executeAction(idnewPlacedLayer, undefined, DialogModes.NO);");
            sb.AppendLine("}");
        }
        sb.AppendLine("var desc = new ActionDescriptor();");
        // Verified Camera Raw Filter 4-char IDs: Ex12 (Double), Blacks is Bk12 (NOT Bl12!).
        if (spec.Exposure is { } ex)
            sb.AppendLine($"desc.putDouble(charIDToTypeID('Ex12'), {ex.ToString("0.00", CultureInfo.InvariantCulture)});");
        if (spec.Contrast is { } cr)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Cr12'), {cr});");
        if (spec.Highlights is { } hi)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Hi12'), {hi});");
        if (spec.Shadows is { } sh)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Sh12'), {sh});");
        if (spec.Whites is { } wh)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Wh12'), {wh});");
        if (spec.Blacks is { } bk)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Bk12'), {bk});");
        if (spec.Clarity is { } cl)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Cl12'), {cl});");
        if (spec.Vibrance is { } vb)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Vibr'), {vb});");
        if (spec.Saturation is { } st)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Strt'), {st});");
        if (spec.Temperature is { } tm)
        {
            var relTemp = tm >= 2000 ? Math.Clamp((tm - 5500) / 50, -100, 100) : tm;
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Temp'), {relTemp});");
        }
        if (spec.Tint is { } tn)
            sb.AppendLine($"desc.putInteger(charIDToTypeID('Tint'), {tn});");
        if (spec.Texture is { } tx)
            sb.AppendLine($"desc.putInteger(stringIDToTypeID('texture'), {tx});");
        if (spec.Dehaze is { } dh)
            sb.AppendLine($"desc.putInteger(stringIDToTypeID('dehaze'), {dh});");

        sb.AppendLine("executeAction(stringIDToTypeID('Adobe Camera Raw Filter'), desc, DialogModes.NO);");
        sb.AppendLine(makeSmart
            ? "return 'Applied non-destructive Smart Object Camera Raw Filter';"
            : "return 'Applied Camera Raw Filter';");
        return sb.ToString();
    }

    private static string RunFrequencySeparation(string args)
    {
        var _ = PhotoGradeSpec.ParseArgs(args, out var extras);
        double radius = 5.0;
        if (extras.TryGetValue("radius", out var rStr)
            && double.TryParse(rStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            radius = Math.Clamp(parsed, 1.0, 25.0);
        else if (extras.TryGetValue("value", out var vStr)
            && double.TryParse(vStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedV))
            radius = Math.Clamp(parsedV, 1.0, 25.0);

        var js = $$"""
            if (app.documents.length === 0) throw new Error('No open Photoshop document.');
            var doc = app.activeDocument;
            var radius = {{radius.ToString("0.0", CultureInfo.InvariantCulture)}};
            var is16 = doc.bitsPerChannel === BitsPerChannelType.SIXTEEN;
            var src = doc.activeLayer;
            var grp = doc.layerSets.add();
            grp.name = 'JARVIS Frequency Separation';
            var low = src.duplicate(grp, ElementPlacement.INSIDE);
            low.name = 'Low Freq (Color & Tone)';
            low.visible = true;
            var high = src.duplicate(grp, ElementPlacement.INSIDE);
            high.name = 'High Freq (Texture)';
            high.move(low, ElementPlacement.PLACEBEFORE);
            high.visible = true;
            doc.activeLayer = low;
            low.applyGaussianBlur(radius);
            doc.activeLayer = high;
            var desc = new ActionDescriptor();
            var withDesc = new ActionDescriptor();
            var ref = new ActionReference();
            ref.putEnumerated(charIDToTypeID('Chnl'), charIDToTypeID('Chnl'), charIDToTypeID('RGB '));
            ref.putName(charIDToTypeID('Lyr '), low.name);
            withDesc.putReference(charIDToTypeID('T   '), ref);
            if (is16) {
                withDesc.putEnumerated(charIDToTypeID('Clcl'), charIDToTypeID('Clcn'), charIDToTypeID('Add '));
                withDesc.putDouble(charIDToTypeID('Scl '), 2.0);
                withDesc.putInteger(charIDToTypeID('Ofst'), 0);
                withDesc.putBoolean(charIDToTypeID('Invr'), true);
            } else {
                withDesc.putEnumerated(charIDToTypeID('Clcl'), charIDToTypeID('Clcn'), charIDToTypeID('Sbtr'));
                withDesc.putDouble(charIDToTypeID('Scl '), 2.0);
                withDesc.putInteger(charIDToTypeID('Ofst'), 128);
            }
            desc.putObject(charIDToTypeID('With'), charIDToTypeID('Clcl'), withDesc);
            executeAction(charIDToTypeID('AppI'), desc, DialogModes.NO);
            high.blendMode = BlendMode.LINEARLIGHT;
            doc.activeLayer = low;
            return 'Created non-destructive Frequency Separation group (radius=' + radius + 'px, ' + (is16 ? '16-bit Add/Invert' : '8-bit Subtract') + '). Active layer: Low Freq.';
            """;
        return RunPhotoshopJsx(js, wrapHistory: true, historyName: "JARVIS Frequency Separation");
    }

    private static string RunDodgeAndBurn()
    {
        const string js = """
            if (app.documents.length === 0) throw new Error('No open Photoshop document.');
            var doc = app.activeDocument;
            var db = doc.artLayers.add();
            db.name = 'JARVIS Dodge & Burn';
            doc.selection.selectAll();
            var gray = new SolidColor();
            gray.rgb.red = 128; gray.rgb.green = 128; gray.rgb.blue = 128;
            doc.selection.fill(gray);
            doc.selection.deselect();
            db.blendMode = BlendMode.SOFTLIGHT;
            db.opacity = 100;
            doc.activeLayer = db;
            try { app.currentTool = 'paintbrushTool'; } catch (e) {}
            return 'Created non-destructive 50% gray Dodge & Burn layer (Soft Light). Paint white to dodge, black to burn.';
            """;
        return RunPhotoshopJsx(js, wrapHistory: true, historyName: "JARVIS Dodge & Burn");
    }

    private static string RunGrade(string args, Front front)
    {
        var spec = PhotoGradeSpec.ParseArgs(args, out var extras);
        if (!spec.HasAnyAdjustment)
            throw new Miss("Unknown or empty preset. Available: " + string.Join(", ", PhotoGradeSpec.PresetNames));

        if (extras.TryGetValue("path", out var filePath) && !string.IsNullOrWhiteSpace(filePath))
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext is ".cr2" or ".cr3" or ".nef" or ".arw" or ".dng" or ".raf" or ".orf" or ".rw2" or ".pef")
            {
                var xr = XmpSidecar.ApplyToFile(filePath, spec);
                return $"Applied XMP grade to {xr.XmpPath} ({xr.Summary}). In Lightroom, run Read Metadata from File.";
            }
            return RunHeadlessRetouch(args, front, autoLevelsDefault: false);
        }

        if (!IsPhotoshopRunning())
            throw new Miss("Photoshop is not open. Pass path=<image> to grade a file non-destructively (or generate an XMP sidecar for RAW).");

        var sb = new StringBuilder();
        sb.AppendLine(BuildCameraRawJs(spec, makeSmart: true));
        if (spec.Grayscale == true)
        {
            sb.AppendLine("""
                var bwDesc = new ActionDescriptor();
                var bwRef = new ActionReference();
                bwRef.putClass(charIDToTypeID('AdjL'));
                bwDesc.putReference(charIDToTypeID('null'), bwRef);
                var bwType = new ActionDescriptor();
                bwType.putObject(charIDToTypeID('Type'), charIDToTypeID('BanW'), new ActionDescriptor());
                bwDesc.putObject(charIDToTypeID('Usng'), charIDToTypeID('AdjL'), bwType);
                executeAction(charIDToTypeID('Mk  '), bwDesc, DialogModes.NO);
                """);
        }
        RunPhotoshopJsx(sb.ToString(), wrapHistory: true, historyName: $"JARVIS Grade ({spec.PresetName ?? "custom"})");
        return $"Applied non-destructive grade in Photoshop ({spec.Summary()}).";
    }

    private static string RunAdjustmentLayer(string args)
    {
        var _ = PhotoGradeSpec.ParseArgs(args, out var extras);
        var kind = (extras.TryGetValue("type", out var t) ? t : extras.TryGetValue("value", out var v) ? v : "").Trim().ToLowerInvariant();
        if (kind.Length == 0)
            throw new Miss("adjust requires a type: curves, levels, hue_sat, color_balance, vibrance, or bw.");

        int vib = GetInt(extras, "vibrance", 15);
        int sat = GetInt(extras, "saturation", 0);
        int hue = GetInt(extras, "hue", 0);
        int lit = GetInt(extras, "lightness", 0);

        var (classId, setupJs, label) = kind switch
        {
            "curves" => ("Crvs", "", "Curves"),
            "levels" => ("Lvls", "", "Levels"),
            "vibrance" => ("vibrance", $"adj.putInteger(stringIDToTypeID('vibrance'), {vib}); adj.putInteger(charIDToTypeID('Strt'), {sat});", "Vibrance"),
            "hue_sat" or "huesat" or "hsl" => ("HStr",
                $"var col = new ActionDescriptor(); col.putInteger(charIDToTypeID('H   '), {hue}); col.putInteger(charIDToTypeID('Strt'), {sat}); col.putInteger(charIDToTypeID('Lght'), {lit}); var lst = new ActionList(); lst.putObject(charIDToTypeID('Hst2'), col); adj.putList(charIDToTypeID('Adjs'), lst);",
                "Hue/Saturation"),
            "color_balance" or "colorbalance" => ("ClrB", "", "Color Balance"),
            "bw" or "grayscale" or "blackwhite" => ("BanW", "", "Black & White"),
            _ => throw new Miss($"Unknown adjustment layer '{kind}'. Use curves, levels, hue_sat, color_balance, vibrance, or bw."),
        };

        var typeExpr = classId.Length == 4
            ? $"charIDToTypeID('{classId}')"
            : $"stringIDToTypeID('{classId}')";

        var js = $$"""
            if (app.documents.length === 0) throw new Error('No open Photoshop document.');
            var desc = new ActionDescriptor();
            var ref = new ActionReference();
            ref.putClass(charIDToTypeID('AdjL'));
            desc.putReference(charIDToTypeID('null'), ref);
            var usingDesc = new ActionDescriptor();
            var adj = new ActionDescriptor();
            {{setupJs}}
            usingDesc.putObject(charIDToTypeID('Type'), {{typeExpr}}, adj);
            desc.putObject(charIDToTypeID('Usng'), charIDToTypeID('AdjL'), usingDesc);
            executeAction(charIDToTypeID('Mk  '), desc, DialogModes.NO);
            return 'Created non-destructive {{label}} Adjustment Layer.';
            """;
        return RunPhotoshopJsx(js, wrapHistory: true, historyName: $"JARVIS {label}");
    }

    private static string RunLayerAction(string args)
    {
        var tokens = PhotoGradeSpec.Tokenize(args ?? "");
        if (tokens.Count == 0)
            throw new Miss("layer needs a sub-action: new, duplicate, stamp_visible, smart_object, mask, invert_mask, opacity, blend, select, toggle, or delete.");
        var sub = tokens[0].Trim('"', '\'').ToLowerInvariant();
        var arg1 = tokens.Count > 1 ? tokens[1].Trim('"', '\'') : "";
        var esc = JsStr(arg1);

        string js = sub switch
        {
            "new" => $$"""
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var l = app.activeDocument.artLayers.add();
                if ({{esc}}.length > 0) l.name = {{esc}};
                return 'Created layer ' + l.name;
                """,
            "duplicate" or "dup" => $$"""
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var d = app.activeDocument.activeLayer.duplicate();
                if ({{esc}}.length > 0) d.name = {{esc}};
                return 'Duplicated layer to ' + d.name;
                """,
            "stamp_visible" or "stamp" => """
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var l = app.activeDocument.artLayers.add();
                l.name = 'Stamped Visible';
                var desc = new ActionDescriptor();
                desc.putBoolean(charIDToTypeID('Dplc'), true);
                executeAction(charIDToTypeID('MrgV'), desc, DialogModes.NO);
                return 'Created stamped visible layer.';
                """,
            "smart_object" or "smart" => """
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var l = app.activeDocument.activeLayer;
                if (l.isBackgroundLayer) l.isBackgroundLayer = false;
                if (l.kind !== LayerKind.SMARTOBJECT) executeAction(stringIDToTypeID('newPlacedLayer'), undefined, DialogModes.NO);
                return 'Converted active layer to Smart Object.';
                """,
            "mask" => """
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var desc = new ActionDescriptor();
                desc.putClass(charIDToTypeID('Nw  '), charIDToTypeID('Chnl'));
                var ref = new ActionReference();
                ref.putEnumerated(charIDToTypeID('Chnl'), charIDToTypeID('Chnl'), charIDToTypeID('Msk '));
                desc.putReference(charIDToTypeID('At  '), ref);
                desc.putEnumerated(charIDToTypeID('Usng'), charIDToTypeID('UsrM'), charIDToTypeID('RvlA'));
                executeAction(charIDToTypeID('Mk  '), desc, DialogModes.NO);
                return 'Added Reveal All layer mask.';
                """,
            "invert_mask" => """
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var l = app.activeDocument.activeLayer;
                if (l.isBackgroundLayer) l.isBackgroundLayer = false;
                var desc = new ActionDescriptor();
                desc.putClass(charIDToTypeID('Nw  '), charIDToTypeID('Chnl'));
                var ref = new ActionReference();
                ref.putEnumerated(charIDToTypeID('Chnl'), charIDToTypeID('Chnl'), charIDToTypeID('Msk '));
                desc.putReference(charIDToTypeID('At  '), ref);
                desc.putEnumerated(charIDToTypeID('Usng'), charIDToTypeID('UsrM'), charIDToTypeID('HdAl'));
                executeAction(charIDToTypeID('Mk  '), desc, DialogModes.NO);
                return 'Added Hide All (inverted) layer mask.';
                """,
            "opacity" => int.TryParse(arg1, out var op)
                ? $"if (app.documents.length === 0) throw new Error('No open Photoshop document.'); app.activeDocument.activeLayer.opacity = {Math.Clamp(op, 0, 100)}; return 'Set active layer opacity to {Math.Clamp(op, 0, 100)}%';"
                : throw new Miss("layer opacity needs a number 0..100."),
            "blend" => BuildBlendJs(arg1),
            "select" => $$"""
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var target = app.activeDocument.layers.getByName({{esc}});
                app.activeDocument.activeLayer = target;
                return 'Selected layer ' + target.name;
                """,
            "toggle" => $$"""
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var target = {{esc}}.length > 0 ? app.activeDocument.layers.getByName({{esc}}) : app.activeDocument.activeLayer;
                target.visible = !target.visible;
                return target.name + ' visible=' + target.visible;
                """,
            "delete" => $$"""
                if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                var target = {{esc}}.length > 0 ? app.activeDocument.layers.getByName({{esc}}) : app.activeDocument.activeLayer;
                var n = target.name;
                target.remove();
                return 'Deleted layer ' + n;
                """,
            _ => throw new Miss($"Unknown layer sub-action '{sub}'."),
        };

        return RunPhotoshopJsx(js, wrapHistory: true, historyName: $"JARVIS Layer ({sub})");
    }

    private static string BuildBlendJs(string mode)
    {
        var bm = mode.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "") switch
        {
            "normal" => "BlendMode.NORMAL",
            "multiply" => "BlendMode.MULTIPLY",
            "screen" => "BlendMode.SCREEN",
            "overlay" => "BlendMode.OVERLAY",
            "softlight" => "BlendMode.SOFTLIGHT",
            "hardlight" => "BlendMode.HARDLIGHT",
            "linearlight" => "BlendMode.LINEARLIGHT",
            "color" => "BlendMode.COLORBLEND",
            "luminosity" => "BlendMode.LUMINOSITY",
            "darken" => "BlendMode.DARKEN",
            "lighten" => "BlendMode.LIGHTEN",
            _ => throw new Miss($"Unknown blend mode '{mode}'."),
        };
        return $"if (app.documents.length === 0) throw new Error('No open Photoshop document.'); app.activeDocument.activeLayer.blendMode = {bm}; return 'Set blend mode to {mode}';";
    }

    private static string RunExport(string args)
    {
        var _ = PhotoGradeSpec.ParseArgs(args, out var extras);
        var fmt = (extras.TryGetValue("format", out var f) ? f : "jpg").Trim().ToLowerInvariant().TrimStart('.');
        if (fmt is "jpeg") fmt = "jpg";
        if (fmt is not ("jpg" or "png" or "psd"))
            throw new Miss("export format must be jpg, png, or psd.");

        int quality = Math.Clamp(GetInt(extras, "quality", 10), 1, 12);
        int maxWidth = Math.Clamp(GetInt(extras, "maxwidth", 0), 0, 16000);
        string outPath = extras.TryGetValue("path", out var p) ? p : "";
        var jsOut = JsStr(outPath);

        var js = $$"""
            if (app.documents.length === 0) throw new Error('No open Photoshop document.');
            var src = app.activeDocument;
            var fmt = '{{fmt}}';
            var outPath = {{jsOut}};
            if (!outPath) {
                var base = src.name.replace(/\.[^\.]+$/, '');
                var folder = src.saved ? src.path : Folder.desktop;
                outPath = folder.fsName + '/' + base + '_export.' + fmt;
            }
            var targetFile = new File(outPath);
            var copy = src.duplicate('__JARVIS_EXPORT__', true);
            try {
                if ({{maxWidth}} > 0 && copy.width.as('px') > {{maxWidth}}) {
                    copy.resizeImage(UnitValue({{maxWidth}}, 'px'), undefined, undefined, ResampleMethod.BICUBICSHARPER);
                }
                if (fmt === 'jpg') {
                    var jo = new JPEGSaveOptions();
                    jo.quality = {{quality}};
                    jo.embedColorProfile = true;
                    copy.saveAs(targetFile, jo, true, Extension.LOWERCASE);
                } else if (fmt === 'png') {
                    var po = new PNGSaveOptions();
                    po.interlaced = false;
                    copy.saveAs(targetFile, po, true, Extension.LOWERCASE);
                } else {
                    var so = new PhotoshopSaveOptions();
                    so.layers = true;
                    so.embedColorProfile = true;
                    copy.saveAs(targetFile, so, true, Extension.LOWERCASE);
                }
                return 'Exported ' + targetFile.fsName;
            } finally {
                copy.close(SaveOptions.DONOTSAVECHANGES);
            }
            """;
        return RunPhotoshopJsx(js, wrapHistory: false, historyName: "");
    }

    private static string RunCustomJsx(string args)
    {
        if (string.IsNullOrWhiteSpace(args))
            throw new Miss("jsx requires ExtendScript code.");
        return RunPhotoshopJsx(args, wrapHistory: true, historyName: "JARVIS Custom Script");
    }

    private static string RunXmp(string args, Front front)
    {
        var spec = PhotoGradeSpec.ParseArgs(args, out var extras);
        if (!spec.HasAnyAdjustment)
            throw new Miss("xmp needs a preset or at least one adjustment slider (e.g. preset=cinematic exposure=0.2).");
        if (!extras.TryGetValue("path", out var path) || string.IsNullOrWhiteSpace(path))
            throw new Miss("xmp requires path=<image-or-folder>.");

        path = Environment.ExpandEnvironmentVariables(path);
        if (Directory.Exists(path))
        {
            var batch = XmpSidecar.ApplyToDirectory(path, spec);
            return $"Updated {batch.UpdatedCount} and created {batch.CreatedCount} XMP sidecar(s) in {batch.DirectoryPath}"
                + (batch.SkippedCount > 0 ? $" (skipped {batch.SkippedCount})" : "")
                + $". Sample: {string.Join(", ", batch.SamplePaths)}. In Lightroom, run Metadata -> Read Metadata from File.";
        }
        var res = XmpSidecar.ApplyToFile(path, spec);
        return $"{(res.Created ? "Created" : "Updated")} XMP sidecar {res.XmpPath} ({res.Summary}). In Lightroom, run Metadata -> Read Metadata from File.";
    }

    internal static string RunPhotoshopJsx(string js, bool wrapHistory, string historyName)
    {
        object? psObj = null;
        try
        {
            psObj = TryAttachRunningPhotoshop()
                ?? throw new Miss("Adobe Photoshop is not running. Open Photoshop first or use apptool photo retouch/xmp on a file path.");

            dynamic ps = psObj;
            int prevDialogs = PsDisplayNoDialogs;
            try { prevDialogs = Convert.ToInt32(ps.DisplayDialogs); } catch { }
            try
            {
                ps.DisplayDialogs = PsDisplayNoDialogs;
                var script = wrapHistory
                    ? $$"""
                        (function() {
                            if (app.documents.length === 0) throw new Error('No open Photoshop document.');
                            var __jarvisRes = 'ok';
                            var __jarvisCode = {{JsStr("(function(){" + js + "})()")}};
                            app.activeDocument.suspendHistory({{JsStr(historyName)}}, '__jarvisRes = eval(__jarvisCode);');
                            return __jarvisRes === undefined || __jarvisRes === null ? 'ok' : String(__jarvisRes);
                        })();
                        """
                    : js;
                var result = ps.DoJavaScript(script);
                return result?.ToString() ?? "ok";
            }
            finally
            {
                try { ps.DisplayDialogs = prevDialogs; } catch { }
            }
        }
        catch (Miss) { throw; }
        catch (Exception ex)
        {
            throw new Miss($"Photoshop COM error: {ex.Message}");
        }
        finally
        {
            try
            {
                if (psObj is not null && Marshal.IsComObject(psObj))
                    Marshal.ReleaseComObject(psObj);
            }
            catch { }
        }
    }

    // -------------------------------------------------------------------------
    // Pure C# Managed Headless Non-Destructive Image Retouch Engine (LockBits)
    // -------------------------------------------------------------------------

    private static string RunHeadlessRetouch(string args, Front front, bool autoLevelsDefault)
    {
        var spec = PhotoGradeSpec.ParseArgs(args, out var extras);
        if (!extras.TryGetValue("path", out var inputPath) || string.IsNullOrWhiteSpace(inputPath))
            throw new Miss("retouch requires path=<image file>.");

        inputPath = Environment.ExpandEnvironmentVariables(inputPath);
        if (!File.Exists(inputPath))
            throw new Miss($"Image file not found: {inputPath}");

        bool overwrite = extras.TryGetValue("overwrite", out var ov)
            && ov.Equals("true", StringComparison.OrdinalIgnoreCase);
        bool autoLevels = autoLevelsDefault || (extras.TryGetValue("auto_levels", out var al)
            && al.Equals("true", StringComparison.OrdinalIgnoreCase));
        int maxWidth = Math.Clamp(GetInt(extras, "maxwidth", 0), 0, 12000);
        int quality = Math.Clamp(GetInt(extras, "quality", 94), 10, 100);

        string outputPath;
        if (extras.TryGetValue("out", out var customOut) && !string.IsNullOrWhiteSpace(customOut))
            outputPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(customOut));
        else if (overwrite)
            outputPath = Path.GetFullPath(inputPath);
        else
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(inputPath)) ?? "";
            var stem = Path.GetFileNameWithoutExtension(inputPath);
            var ext = Path.GetExtension(inputPath);
            if (string.IsNullOrEmpty(ext)) ext = ".jpg";
            outputPath = Path.Combine(dir, $"{stem}_retouched{ext}");
        }

        if (!spec.HasAnyAdjustment && !autoLevels && maxWidth == 0)
            spec = PhotoGradeSpec.Preset("clean_studio")!;

        var sw = Stopwatch.StartNew();
        using var srcImg = Image.FromFile(inputPath);
        int targetW = srcImg.Width;
        int targetH = srcImg.Height;
        if (maxWidth > 0 && targetW > maxWidth)
        {
            double scale = (double)maxWidth / targetW;
            targetW = maxWidth;
            targetH = Math.Max(1, (int)Math.Round(targetH * scale));
        }

        using var bmp = new Bitmap(targetW, targetH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.DrawImage(srcImg, 0, 0, targetW, targetH);
        }

        ApplyPixelPipeline(bmp, spec, autoLevels);

        var outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        SaveBitmap(bmp, outputPath, quality);
        sw.Stop();

        return $"Retouched {targetW}x{targetH}px in {sw.ElapsedMilliseconds}ms -> {outputPath} ({spec.Summary()}{(autoLevels ? ", auto_levels" : "")})";
    }

    private static void ApplyPixelPipeline(Bitmap bmp, PhotoGradeSpec spec, bool autoLevels)
    {
        int w = bmp.Width, h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            int byteCount = stride * h;
            var pixels = new byte[byteCount];
            Marshal.Copy(data.Scan0, pixels, 0, byteCount);

            // Auto-levels via 1st/99th percentile luminance histogram (60% gentle blend).
            double alLow = 0, alScale = 1;
            if (autoLevels)
            {
                var hist = new int[256];
                int step = Math.Max(1, (w * h) / 65536);
                int samples = 0;
                for (int y = 0; y < h; y += (step > 1 ? 2 : 1))
                {
                    int row = y * stride;
                    for (int x = 0; x < w; x += (step > 1 ? 2 : 1))
                    {
                        int i = row + x * 4;
                        int lum = (pixels[i + 2] * 77 + pixels[i + 1] * 150 + pixels[i] * 29) >> 8;
                        hist[lum]++;
                        samples++;
                    }
                }
                int loTarget = Math.Max(1, (int)(samples * 0.01));
                int hiTarget = Math.Max(1, (int)(samples * 0.99));
                int acc = 0, lo = 0, hi = 255;
                for (int b = 0; b < 256; b++) { acc += hist[b]; if (acc >= loTarget) { lo = b; break; } }
                acc = 0;
                for (int b = 0; b < 256; b++) { acc += hist[b]; if (acc >= hiTarget) { hi = b; break; } }
                if (hi - lo > 16)
                {
                    alLow = lo / 255.0;
                    alScale = 255.0 / (hi - lo);
                }
            }

            double evMul = Math.Pow(2.0, spec.Exposure ?? 0.0);
            double contrast = (spec.Contrast ?? 0) / 100.0;
            double highlights = (spec.Highlights ?? 0) / 100.0;
            double shadows = (spec.Shadows ?? 0) / 100.0;
            double whites = (spec.Whites ?? 0) / 100.0;
            double blacks = (spec.Blacks ?? 0) / 100.0;
            double vibrance = (spec.Vibrance ?? 0) / 100.0;
            double sat = 1.0 + (spec.Saturation ?? 0) / 100.0;
            double relTemp = spec.Temperature is { } tm ? (tm >= 2000 ? (tm - 5500) / 50.0 : tm) : 0.0;
            double tempR = 1.0 + relTemp * 0.0045;
            double tempB = 1.0 - relTemp * 0.0045;
            double tintG = 1.0 - (spec.Tint ?? 0) * 0.0025;
            double vigAmt = (spec.Vignette ?? 0) / 100.0;
            bool grayscale = spec.Grayscale == true;

            double cx = w * 0.5, cy = h * 0.5;
            double invR2 = 1.0 / Math.Max(1.0, cx * cx + cy * cy);

            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                double dy = y - cy;
                double dy2 = dy * dy;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x * 4;
                    double b = pixels[i] / 255.0;
                    double g = pixels[i + 1] / 255.0;
                    double r = pixels[i + 2] / 255.0;

                    if (autoLevels && alScale > 1.0)
                    {
                        r = r * 0.4 + Math.Clamp((r - alLow) * alScale, 0, 1) * 0.6;
                        g = g * 0.4 + Math.Clamp((g - alLow) * alScale, 0, 1) * 0.6;
                        b = b * 0.4 + Math.Clamp((b - alLow) * alScale, 0, 1) * 0.6;
                    }

                    // Exposure & white balance.
                    r *= evMul * tempR;
                    g *= evMul * tintG;
                    b *= evMul * tempB;

                    // Parametric tonal adjustments.
                    double lum = Math.Clamp(0.299 * r + 0.587 * g + 0.114 * b, 0, 1);
                    double delta = 0.0;
                    if (shadows != 0) delta += shadows * 0.28 * Math.Pow(1.0 - lum, 2.2) * lum * 2.5;
                    if (highlights != 0) delta += highlights * 0.25 * Math.Pow(lum, 2.0);
                    if (blacks != 0) delta += blacks * 0.18 * Math.Pow(1.0 - lum, 3.0);
                    if (whites != 0) delta += whites * 0.18 * Math.Pow(lum, 3.0);
                    r += delta; g += delta; b += delta;

                    // Contrast S-curve.
                    if (contrast != 0)
                    {
                        double k = 1.0 + contrast * 0.75;
                        r = (r - 0.5) * k + 0.5;
                        g = (g - 0.5) * k + 0.5;
                        b = (b - 0.5) * k + 0.5;
                    }

                    r = Math.Clamp(r, 0, 1);
                    g = Math.Clamp(g, 0, 1);
                    b = Math.Clamp(b, 0, 1);

                    if (grayscale)
                    {
                        double gray = 0.34 * r + 0.54 * g + 0.12 * b;
                        r = g = b = gray;
                    }
                    else if (vibrance != 0 || Math.Abs(sat - 1.0) > 0.001)
                    {
                        double l2 = 0.299 * r + 0.587 * g + 0.114 * b;
                        double maxC = Math.Max(r, Math.Max(g, b));
                        double minC = Math.Min(r, Math.Min(g, b));
                        double curSat = maxC - minC;
                        // Skin-tone protection: soften vibrance boost when R > G > B.
                        bool looksSkin = r > g && g > b && (r - b) > 0.06;
                        double vibBoost = vibrance * (1.0 - curSat) * (looksSkin ? 0.45 : 1.0);
                        double totalSat = Math.Max(0, sat + vibBoost);
                        r = Math.Clamp(l2 + (r - l2) * totalSat, 0, 1);
                        g = Math.Clamp(l2 + (g - l2) * totalSat, 0, 1);
                        b = Math.Clamp(l2 + (b - l2) * totalSat, 0, 1);
                    }

                    if (vigAmt != 0)
                    {
                        double dx = x - cx;
                        double dist2 = (dx * dx + dy2) * invR2;
                        double vm = Math.Clamp(1.0 + vigAmt * dist2 * 0.85, 0.2, 1.3);
                        r *= vm; g *= vm; b *= vm;
                    }

                    pixels[i] = (byte)Math.Clamp((int)Math.Round(b * 255.0), 0, 255);
                    pixels[i + 1] = (byte)Math.Clamp((int)Math.Round(g * 255.0), 0, 255);
                    pixels[i + 2] = (byte)Math.Clamp((int)Math.Round(r * 255.0), 0, 255);
                }
            }

            // Optional edge-preserving skin smoothing & unsharp-mask clarity/sharpness.
            int smooth = spec.SmoothSkin ?? 0;
            double sharpAmt = ((spec.Sharpness ?? 0) * 0.008) + Math.Max(0, spec.Clarity ?? 0) * 0.006;
            if (smooth > 0 || sharpAmt > 0.02)
            {
                var srcCopy = (byte[])pixels.Clone();
                double smoothStrength = Math.Clamp(smooth / 100.0, 0, 1);
                for (int y = 1; y < h - 1; y++)
                {
                    int row = y * stride;
                    int up = (y - 1) * stride;
                    int dn = (y + 1) * stride;
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = row + x * 4;
                        for (int c = 0; c < 3; c++)
                        {
                            int center = srcCopy[i + c];
                            int avg = (srcCopy[up + x * 4 + c] + srcCopy[dn + x * 4 + c]
                                     + srcCopy[row + (x - 1) * 4 + c] + srcCopy[row + (x + 1) * 4 + c]) >> 2;
                            int val = center;
                            int diff = center - avg;
                            if (smoothStrength > 0 && Math.Abs(diff) < 22)
                                val = (int)Math.Round(center * (1.0 - smoothStrength * 0.55) + avg * (smoothStrength * 0.55));
                            if (sharpAmt > 0.02 && Math.Abs(diff) > 2)
                                val = (int)Math.Round(val + diff * sharpAmt);
                            pixels[i + c] = (byte)Math.Clamp(val, 0, 255);
                        }
                    }
                }
            }

            Marshal.Copy(pixels, 0, data.Scan0, byteCount);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static void SaveBitmap(Bitmap bmp, string path, int quality)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".jpg" or ".jpeg")
        {
            var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (codec is not null)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                bmp.Save(path, codec, ep);
                return;
            }
            bmp.Save(path, ImageFormat.Jpeg);
            return;
        }
        if (ext == ".png") { bmp.Save(path, ImageFormat.Png); return; }
        if (ext == ".bmp") { bmp.Save(path, ImageFormat.Bmp); return; }
        if (ext is ".tif" or ".tiff") { bmp.Save(path, ImageFormat.Tiff); return; }
        bmp.Save(path, ImageFormat.Png);
    }

    /// <summary>Detects local GIMP console executable for optional batch CLI workflows.</summary>
    public static string? FindGimpConsole()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root, "GIMP*"))
                {
                    var bin = Path.Combine(dir, "bin");
                    if (!Directory.Exists(bin)) continue;
                    var exe = Directory.EnumerateFiles(bin, "gimp-console*.exe").FirstOrDefault();
                    if (exe is not null) return exe;
                }
            }
            catch { }
        }
        return null;
    }

    private static int GetInt(Dictionary<string, string> map, string key, int fallback)
    {
        if (map.TryGetValue(key, out var val) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            return n;
        return fallback;
    }

    private static string JsStr(string s) => JsonSerializer.Serialize(s ?? "");
}
