using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace JARVIS.Core;

/// <summary>
/// Declarative non-destructive photo grading specification shared by Photoshop Camera Raw,
/// Lightroom Classic/CC XMP sidecars, and JARVIS's headless pixel retouch engine.
/// </summary>
public sealed record PhotoGradeSpec(
    double? Exposure = null,
    int? Contrast = null,
    int? Highlights = null,
    int? Shadows = null,
    int? Whites = null,
    int? Blacks = null,
    int? Clarity = null,
    int? Texture = null,
    int? Dehaze = null,
    int? Vibrance = null,
    int? Saturation = null,
    int? Temperature = null,
    int? Tint = null,
    int? Sharpness = null,
    int? LuminanceSmoothing = null,
    int? Vignette = null,
    bool? Grayscale = null,
    int? SmoothSkin = null,
    string? PresetName = null)
{
    public static readonly IReadOnlyList<string> PresetNames = new[]
    {
        "portrait", "cinematic", "editorial", "vivid", "matte_film", "bw_dramatic", "clean_studio",
    };

    public static PhotoGradeSpec? Preset(string? name) =>
        name?.Trim().ToLowerInvariant().Replace('-', '_') switch
        {
            "portrait" => new PhotoGradeSpec(
                Exposure: 0.1, Contrast: 4, Highlights: -18, Shadows: 22, Whites: 4, Blacks: -4,
                Clarity: -8, Texture: 6, Vibrance: 12, Saturation: 0, Temperature: 6, Tint: 2,
                Sharpness: 35, LuminanceSmoothing: 18, SmoothSkin: 22, PresetName: "portrait"),
            "cinematic" => new PhotoGradeSpec(
                Exposure: -0.1, Contrast: 18, Highlights: -28, Shadows: 14, Whites: 4, Blacks: -12,
                Clarity: 12, Dehaze: 8, Vibrance: 10, Saturation: -8, Temperature: 8, Tint: -4,
                Vignette: -18, PresetName: "cinematic"),
            "editorial" => new PhotoGradeSpec(
                Exposure: 0.15, Contrast: 22, Highlights: -20, Shadows: 10, Whites: 12, Blacks: -14,
                Clarity: 18, Texture: 12, Vibrance: -6, Saturation: -12, Sharpness: 55,
                PresetName: "editorial"),
            "vivid" => new PhotoGradeSpec(
                Exposure: 0.1, Contrast: 14, Highlights: -12, Shadows: 16, Whites: 10, Blacks: -6,
                Clarity: 14, Dehaze: 6, Vibrance: 28, Saturation: 10, PresetName: "vivid"),
            "matte_film" => new PhotoGradeSpec(
                Exposure: 0.05, Contrast: -10, Highlights: -24, Shadows: 26, Blacks: 18,
                Clarity: -6, Vibrance: -8, Saturation: -10, Temperature: 7, Vignette: -14,
                PresetName: "matte_film"),
            "bw_dramatic" => new PhotoGradeSpec(
                Contrast: 32, Highlights: -22, Shadows: 14, Whites: 18, Blacks: -24,
                Clarity: 26, Dehaze: 12, Vignette: -20, Grayscale: true, PresetName: "bw_dramatic"),
            "clean_studio" => new PhotoGradeSpec(
                Exposure: 0.2, Contrast: 10, Highlights: -15, Shadows: 20, Whites: 12, Blacks: -6,
                Clarity: 8, Texture: 8, Vibrance: 8, Sharpness: 45, LuminanceSmoothing: 12,
                PresetName: "clean_studio"),
            _ => null,
        };

    public bool HasAnyAdjustment =>
        Exposure.HasValue || Contrast.HasValue || Highlights.HasValue || Shadows.HasValue ||
        Whites.HasValue || Blacks.HasValue || Clarity.HasValue || Texture.HasValue ||
        Dehaze.HasValue || Vibrance.HasValue || Saturation.HasValue || Temperature.HasValue ||
        Tint.HasValue || Sharpness.HasValue || LuminanceSmoothing.HasValue || Vignette.HasValue ||
        Grayscale.HasValue || SmoothSkin.HasValue;

    public string Summary()
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(PresetName)) parts.Add($"preset={PresetName}");
        if (Exposure is { } ex) parts.Add($"exp={ex.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}");
        if (Contrast is { } cr) parts.Add($"contrast={cr}");
        if (Highlights is { } hi) parts.Add($"highlights={hi}");
        if (Shadows is { } sh) parts.Add($"shadows={sh}");
        if (Whites is { } wh) parts.Add($"whites={wh}");
        if (Blacks is { } bk) parts.Add($"blacks={bk}");
        if (Clarity is { } cl) parts.Add($"clarity={cl}");
        if (Texture is { } tx) parts.Add($"texture={tx}");
        if (Dehaze is { } dh) parts.Add($"dehaze={dh}");
        if (Vibrance is { } vb) parts.Add($"vibrance={vb}");
        if (Saturation is { } st) parts.Add($"saturation={st}");
        if (Temperature is { } tm) parts.Add($"temp={tm}");
        if (Tint is { } tn) parts.Add($"tint={tn}");
        if (Sharpness is { } sp) parts.Add($"sharpness={sp}");
        if (LuminanceSmoothing is { } ls) parts.Add($"denoise={ls}");
        if (Vignette is { } vg) parts.Add($"vignette={vg}");
        if (Grayscale == true) parts.Add("bw=true");
        if (SmoothSkin is { } sm) parts.Add($"smooth={sm}");
        return parts.Count == 0 ? "(none)" : string.Join(", ", parts);
    }

    /// <summary>
    /// Parses space-separated key=value pairs (with optional quoted values containing spaces)
    /// or a bare preset name. Known grading parameters fill the returned spec; all other pairs go to <paramref name="extras"/>.
    /// </summary>
    public static PhotoGradeSpec ParseArgs(string? args, out Dictionary<string, string> extras)
    {
        extras = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var spec = new PhotoGradeSpec();
        if (string.IsNullOrWhiteSpace(args)) return spec;

        var tokens = Tokenize(args);
        foreach (var tok in tokens)
        {
            var eq = tok.IndexOf('=');
            if (eq <= 0)
            {
                if (Preset(tok) is { } p) spec = p;
                else extras["value"] = UnquoteToken(tok);
                continue;
            }
            var key = tok[..eq].Trim().ToLowerInvariant();
            var val = UnquoteToken(tok[(eq + 1)..].Trim());
            if (key == "preset" || key == "look")
            {
                if (Preset(val) is { } p) spec = p;
                else extras[key] = val;
                continue;
            }
            extras[key] = val;
        }

        // Overlay explicit numeric/bool slider overrides on top of any base preset.
        foreach (var (key, val) in extras.ToList())
        {
            bool consumed = true;
            switch (key)
            {
                case "exposure" or "exp" or "ev":
                    if (TryDouble(val, out var ev)) spec = spec with { Exposure = Math.Clamp(ev, -5.0, 5.0) };
                    break;
                case "contrast":
                    if (TryInt(val, out var cr)) spec = spec with { Contrast = Math.Clamp(cr, -100, 100) };
                    break;
                case "highlights" or "highlight":
                    if (TryInt(val, out var hi)) spec = spec with { Highlights = Math.Clamp(hi, -100, 100) };
                    break;
                case "shadows" or "shadow":
                    if (TryInt(val, out var sh)) spec = spec with { Shadows = Math.Clamp(sh, -100, 100) };
                    break;
                case "whites" or "white":
                    if (TryInt(val, out var wh)) spec = spec with { Whites = Math.Clamp(wh, -100, 100) };
                    break;
                case "blacks" or "black":
                    if (TryInt(val, out var bk)) spec = spec with { Blacks = Math.Clamp(bk, -100, 100) };
                    break;
                case "clarity":
                    if (TryInt(val, out var cl)) spec = spec with { Clarity = Math.Clamp(cl, -100, 100) };
                    break;
                case "texture":
                    if (TryInt(val, out var tx)) spec = spec with { Texture = Math.Clamp(tx, -100, 100) };
                    break;
                case "dehaze":
                    if (TryInt(val, out var dh)) spec = spec with { Dehaze = Math.Clamp(dh, -100, 100) };
                    break;
                case "vibrance":
                    if (TryInt(val, out var vb)) spec = spec with { Vibrance = Math.Clamp(vb, -100, 100) };
                    break;
                case "saturation" or "sat":
                    if (TryInt(val, out var st)) spec = spec with { Saturation = Math.Clamp(st, -100, 100) };
                    break;
                case "temperature" or "temp" or "warmth":
                    if (TryInt(val, out var tm))
                        spec = spec with { Temperature = tm >= 2000 ? Math.Clamp(tm, 2000, 50000) : Math.Clamp(tm, -100, 100) };
                    break;
                case "tint":
                    if (TryInt(val, out var tn)) spec = spec with { Tint = Math.Clamp(tn, -150, 150) };
                    break;
                case "sharpness" or "sharpen":
                    if (TryInt(val, out var sp)) spec = spec with { Sharpness = Math.Clamp(sp, 0, 150) };
                    break;
                case "denoise" or "luminancesmoothing" or "noise":
                    if (TryInt(val, out var ls)) spec = spec with { LuminanceSmoothing = Math.Clamp(ls, 0, 100) };
                    break;
                case "vignette":
                    if (TryInt(val, out var vg)) spec = spec with { Vignette = Math.Clamp(vg, -100, 100) };
                    break;
                case "grayscale" or "bw" or "monochrome":
                    if (TryBool(val, out var bw)) spec = spec with { Grayscale = bw };
                    break;
                case "smooth" or "skin" or "smoothskin":
                    if (TryInt(val, out var sm)) spec = spec with { SmoothSkin = Math.Clamp(sm, 0, 100) };
                    break;
                default:
                    consumed = false;
                    break;
            }
            if (consumed) extras.Remove(key);
        }

        return spec;
    }

    public static List<string> Tokenize(string input)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        char quoteChar = '"';
        for (int i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (inQuotes)
            {
                if (c == '\\' && i + 1 < input.Length && (input[i + 1] == quoteChar || input[i + 1] == '\\'))
                {
                    sb.Append(input[++i]);
                }
                else if (c == quoteChar)
                {
                    inQuotes = false;
                    sb.Append(c);
                }
                else sb.Append(c);
            }
            else if (c is '"' or '\'')
            {
                inQuotes = true;
                quoteChar = c;
                sb.Append(c);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); }
            }
            else sb.Append(c);
        }
        if (sb.Length > 0) list.Add(sb.ToString());
        return list;
    }

    private static string UnquoteToken(string s)
    {
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            return s[1..^1];
        return s;
    }

    private static bool TryDouble(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static bool TryInt(string s, out int value)
    {
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
        if (TryDouble(s, out var d)) { value = (int)Math.Round(d); return true; }
        value = 0;
        return false;
    }

    private static bool TryBool(string s, out bool value)
    {
        var low = s.Trim().ToLowerInvariant();
        if (low is "true" or "1" or "yes" or "on") { value = true; return true; }
        if (low is "false" or "0" or "no" or "off") { value = false; return true; }
        value = false;
        return false;
    }
}

public sealed record XmpResult(string XmpPath, bool Created, string Summary);
public sealed record XmpBatchResult(string DirectoryPath, int UpdatedCount, int CreatedCount, int SkippedCount, IReadOnlyList<string> SamplePaths);

/// <summary>
/// Standards-compliant Adobe XMP sidecar (.xmp) reader and non-destructive editor
/// for Lightroom Classic, Lightroom CC, and Adobe Camera Raw. Zero external dependencies.
/// </summary>
public static class XmpSidecar
{
    public static readonly XNamespace XNs = "adobe:ns:meta/";
    public static readonly XNamespace RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    public static readonly XNamespace CrsNs = "http://ns.adobe.com/camera-raw-settings/1.0/";

    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cr2", ".cr3", ".nef", ".arw", ".dng", ".raf", ".orf", ".rw2", ".pef",
        ".jpg", ".jpeg", ".png", ".tif", ".tiff",
    };

    private const int MaxBatchFiles = 200;

    public static string SidecarPathFor(string imagePath)
    {
        var full = Path.GetFullPath(imagePath);
        if (full.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase)) return full;
        var dir = Path.GetDirectoryName(full) ?? "";
        var stem = Path.GetFileNameWithoutExtension(full);
        return Path.Combine(dir, stem + ".xmp");
    }

    public static XmpResult ApplyToFile(string imagePath, PhotoGradeSpec spec)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
            throw new ArgumentException("Image path is required.", nameof(imagePath));

        var xmpPath = SidecarPathFor(imagePath);
        bool created = !File.Exists(xmpPath);
        XDocument doc;
        XElement desc;

        if (!created)
        {
            doc = XDocument.Load(xmpPath, LoadOptions.PreserveWhitespace);
            var rdf = doc.Descendants(RdfNs + "RDF").FirstOrDefault();
            if (rdf is null)
            {
                doc = CreateEmptyDocument();
                rdf = doc.Descendants(RdfNs + "RDF").First();
            }
            desc = rdf.Elements(RdfNs + "Description").FirstOrDefault()!;
            if (desc is null)
            {
                desc = new XElement(RdfNs + "Description", new XAttribute(RdfNs + "about", ""));
                rdf.Add(desc);
            }
            if (desc.Attribute(XNamespace.Xmlns + "crs") is null && doc.Root?.DescendantsAndSelf().Any(e => e.Attribute(XNamespace.Xmlns + "crs") is not null) != true)
                desc.SetAttributeValue(XNamespace.Xmlns + "crs", CrsNs.NamespaceName);
        }
        else
        {
            doc = CreateEmptyDocument();
            desc = doc.Descendants(RdfNs + "Description").First();
        }

        // Ensure Adobe Camera Raw process defaults.
        if (desc.Attribute(CrsNs + "ProcessVersion") is null)
            desc.SetAttributeValue(CrsNs + "ProcessVersion", "15.4");
        if (desc.Attribute(CrsNs + "Version") is null)
            desc.SetAttributeValue(CrsNs + "Version", "15.4");
        desc.SetAttributeValue(CrsNs + "HasSettings", "True");

        if (spec.Exposure is { } ex)
            desc.SetAttributeValue(CrsNs + "Exposure2012", ex.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture));
        if (spec.Contrast is { } cr)
            desc.SetAttributeValue(CrsNs + "Contrast2012", FormatSigned(cr));
        if (spec.Highlights is { } hi)
            desc.SetAttributeValue(CrsNs + "Highlights2012", FormatSigned(hi));
        if (spec.Shadows is { } sh)
            desc.SetAttributeValue(CrsNs + "Shadows2012", FormatSigned(sh));
        if (spec.Whites is { } wh)
            desc.SetAttributeValue(CrsNs + "Whites2012", FormatSigned(wh));
        if (spec.Blacks is { } bk)
            desc.SetAttributeValue(CrsNs + "Blacks2012", FormatSigned(bk));
        if (spec.Clarity is { } cl)
            desc.SetAttributeValue(CrsNs + "Clarity2012", FormatSigned(cl));
        if (spec.Texture is { } tx)
            desc.SetAttributeValue(CrsNs + "Texture", FormatSigned(tx));
        if (spec.Dehaze is { } dh)
            desc.SetAttributeValue(CrsNs + "Dehaze", FormatSigned(dh));
        if (spec.Vibrance is { } vb)
            desc.SetAttributeValue(CrsNs + "Vibrance", FormatSigned(vb));
        if (spec.Saturation is { } st)
            desc.SetAttributeValue(CrsNs + "Saturation", FormatSigned(st));
        if (spec.Temperature is { } tm)
        {
            if (tm >= 2000)
                desc.SetAttributeValue(CrsNs + "Temperature", tm.ToString(CultureInfo.InvariantCulture));
            else
                desc.SetAttributeValue(CrsNs + "IncrementalTemperature", FormatSigned(tm));
        }
        if (spec.Tint is { } tn)
        {
            if (desc.Attribute(CrsNs + "Temperature") is not null)
                desc.SetAttributeValue(CrsNs + "Tint", FormatSigned(tn));
            else
                desc.SetAttributeValue(CrsNs + "IncrementalTint", FormatSigned(tn));
        }
        if (spec.Sharpness is { } sp)
            desc.SetAttributeValue(CrsNs + "Sharpness", sp.ToString(CultureInfo.InvariantCulture));
        if (spec.LuminanceSmoothing is { } ls)
            desc.SetAttributeValue(CrsNs + "LuminanceSmoothing", ls.ToString(CultureInfo.InvariantCulture));
        if (spec.Vignette is { } vg)
            desc.SetAttributeValue(CrsNs + "PostCropVignetteAmount", FormatSigned(vg));
        if (spec.Grayscale is { } bw)
            desc.SetAttributeValue(CrsNs + "ConvertToGrayscale", bw ? "True" : "False");

        var dir = Path.GetDirectoryName(xmpPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(xmpPath, doc.ToString(), utf8NoBom);

        return new XmpResult(xmpPath, created, spec.Summary());
    }

    public static XmpBatchResult ApplyToDirectory(string directoryPath, PhotoGradeSpec spec)
    {
        if (!Directory.Exists(directoryPath))
            throw new DirectoryNotFoundException($"Directory not found: {directoryPath}");

        var files = Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly)
            .Where(f => SupportedExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Take(MaxBatchFiles + 1)
            .ToList();

        int skipped = files.Count > MaxBatchFiles ? files.Count - MaxBatchFiles : 0;
        var targets = files.Take(MaxBatchFiles).ToList();

        // Deduplicate stems (e.g., RAW + JPG pair shares one sidecar).
        var seenStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int updated = 0, created = 0;
        var samples = new List<string>(5);
        foreach (var file in targets)
        {
            var sidecar = SidecarPathFor(file);
            if (!seenStems.Add(sidecar)) { skipped++; continue; }
            var res = ApplyToFile(file, spec);
            if (res.Created) created++;
            else updated++;
            if (samples.Count < 5) samples.Add(Path.GetFileName(res.XmpPath));
        }

        return new XmpBatchResult(Path.GetFullPath(directoryPath), updated, created, skipped, samples);
    }

    private static XDocument CreateEmptyDocument() =>
        new(
            new XElement(XNs + "xmpmeta",
                new XAttribute(XNamespace.Xmlns + "x", XNs.NamespaceName),
                new XElement(RdfNs + "RDF",
                    new XAttribute(XNamespace.Xmlns + "rdf", RdfNs.NamespaceName),
                    new XElement(RdfNs + "Description",
                        new XAttribute(RdfNs + "about", ""),
                        new XAttribute(XNamespace.Xmlns + "crs", CrsNs.NamespaceName)))));

    private static string FormatSigned(int v) =>
        v > 0 ? "+" + v.ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);
}
