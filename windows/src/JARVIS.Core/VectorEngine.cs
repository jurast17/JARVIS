using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace JARVIS.Core;

public sealed record PaletteResult(
    string Name,
    IReadOnlyList<string> HexColors,
    double BestTextContrastOnFirst,
    string RecommendedTextHex);

/// <summary>
/// Pure color harmony, curated mood palette, WCAG 2.1 contrast ratio, and swatch SVG generator.
/// </summary>
public static class ColorPaletteEngine
{
    public static readonly IReadOnlyList<string> HarmonyNames = new[]
    {
        "complementary", "analogous", "triadic", "split_complementary", "tetradic", "monochromatic",
    };

    private static readonly Dictionary<string, string[]> MoodPalettes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stark"] = new[] { "#0A111F", "#00D4FF", "#38BDF8", "#F59E0B", "#E2E8F0" },
        ["sunset"] = new[] { "#1E1B4B", "#9D174D", "#EA580C", "#F59E0B", "#FEF3C7" },
        ["cyberpunk"] = new[] { "#090418", "#FF2A85", "#00F5D4", "#FEE440", "#9B5DE5" },
        ["pastel"] = new[] { "#FDE2E4", "#E2ECE9", "#DFE7FD", "#F0EFEB", "#CDDAFD" },
        ["editorial"] = new[] { "#111827", "#374151", "#9CA3AF", "#B91C1C", "#F9FAFB" },
        ["earth"] = new[] { "#2C261F", "#5C4738", "#8F6B4A", "#C4A484", "#EFE6D8" },
        ["monochrome"] = new[] { "#0F172A", "#334155", "#64748B", "#CBD5E1", "#F8FAFC" },
        ["neon"] = new[] { "#05070D", "#39FF14", "#00E5FF", "#FF00E5", "#FFFFFF" },
    };

    public static IReadOnlyList<string> MoodNames => MoodPalettes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    public static bool TryParseHex(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 3)
            s = $"{s[0]}{s[0]}{s[1]}{s[1]}{s[2]}{s[2]}";
        if (s.Length != 6) return false;
        return byte.TryParse(s[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    public static string ToHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

    public static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Lin(byte ch)
        {
            var s = ch / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    public static double ContrastRatio(string hexA, string hexB)
    {
        if (!TryParseHex(hexA, out var r1, out var g1, out var b1) || !TryParseHex(hexB, out var r2, out var g2, out var b2))
            return 1.0;
        var l1 = RelativeLuminance(r1, g1, b1);
        var l2 = RelativeLuminance(r2, g2, b2);
        var light = Math.Max(l1, l2);
        var dark = Math.Min(l1, l2);
        return (light + 0.05) / (dark + 0.05);
    }

    public static PaletteResult GetMood(string mood)
    {
        var key = mood?.Trim().ToLowerInvariant() ?? "stark";
        if (!MoodPalettes.TryGetValue(key, out var colors))
            throw new ArgumentException($"Unknown mood '{mood}'. Available: {string.Join(", ", MoodNames)}");
        return BuildResult(key, colors);
    }

    public static PaletteResult GenerateHarmony(string baseHex, string harmony)
    {
        if (!TryParseHex(baseHex, out var r, out var g, out var b))
            throw new ArgumentException($"Invalid hex color '{baseHex}'. Expected #RRGGBB or #RGB.");
        var (h, s, l) = RgbToHsl(r, g, b);
        var norm = (harmony ?? "triadic").Trim().ToLowerInvariant().Replace('-', '_');

        var colors = norm switch
        {
            "complementary" => new[] { HslHex(h, s, l), HslHex(h + 180, s, l), HslHex(h, s, Math.Min(0.9, l + 0.2)), HslHex(h + 180, s, Math.Max(0.15, l - 0.2)) },
            "analogous" => new[] { HslHex(h - 30, s, l), HslHex(h - 15, s, l), HslHex(h, s, l), HslHex(h + 15, s, l), HslHex(h + 30, s, l) },
            "triadic" => new[] { HslHex(h, s, l), HslHex(h + 120, s, l), HslHex(h + 240, s, l) },
            "split_complementary" => new[] { HslHex(h, s, l), HslHex(h + 150, s, l), HslHex(h + 210, s, l) },
            "tetradic" => new[] { HslHex(h, s, l), HslHex(h + 90, s, l), HslHex(h + 180, s, l), HslHex(h + 270, s, l) },
            "monochromatic" => new[] { HslHex(h, s, 0.16), HslHex(h, s, 0.34), HslHex(h, s, Math.Clamp(l, 0.3, 0.7)), HslHex(h, s, 0.74), HslHex(h, s, 0.90) },
            _ => throw new ArgumentException($"Unknown harmony '{harmony}'. Available: {string.Join(", ", HarmonyNames)}"),
        };
        return BuildResult($"{norm} ({ToHex(r, g, b)})", colors);
    }

    public static string BuildSwatchSvg(PaletteResult palette, int width = 900, int height = 260)
    {
        XNamespace svg = "http://www.w3.org/2000/svg";
        var count = Math.Max(1, palette.HexColors.Count);
        double sw = (double)width / count;

        var elements = new List<XElement>();
        for (int i = 0; i < count; i++)
        {
            var hex = palette.HexColors[i];
            var fg = ContrastRatio(hex, "#FFFFFF") >= ContrastRatio(hex, "#111827") ? "#FFFFFF" : "#111827";
            double x = i * sw;
            elements.Add(new XElement(svg + "rect",
                new XAttribute("x", x.ToString("0.#", CultureInfo.InvariantCulture)),
                new XAttribute("y", "0"),
                new XAttribute("width", (sw + 0.5).ToString("0.#", CultureInfo.InvariantCulture)),
                new XAttribute("height", height),
                new XAttribute("fill", hex)));
            elements.Add(new XElement(svg + "text",
                new XAttribute("x", (x + sw * 0.5).ToString("0.#", CultureInfo.InvariantCulture)),
                new XAttribute("y", (height - 28).ToString("0.#", CultureInfo.InvariantCulture)),
                new XAttribute("fill", fg),
                new XAttribute("font-family", "Segoe UI, sans-serif"),
                new XAttribute("font-size", "18"),
                new XAttribute("font-weight", "600"),
                new XAttribute("text-anchor", "middle"),
                hex));
        }
        elements.Add(new XElement(svg + "text",
            new XAttribute("x", "20"), new XAttribute("y", "34"),
            new XAttribute("fill", palette.RecommendedTextHex),
            new XAttribute("font-family", "Segoe UI, sans-serif"),
            new XAttribute("font-size", "20"),
            new XAttribute("font-weight", "700"),
            palette.Name));

        var doc = new XDocument(
            new XElement(svg + "svg",
                new XAttribute("width", width),
                new XAttribute("height", height),
                new XAttribute("viewBox", $"0 0 {width} {height}"),
                elements));
        return doc.ToString();
    }

    private static PaletteResult BuildResult(string name, IReadOnlyList<string> colors)
    {
        var first = colors.Count > 0 ? colors[0] : "#000000";
        double cw = ContrastRatio(first, "#FFFFFF");
        double cb = ContrastRatio(first, "#111827");
        return new PaletteResult(name, colors, Math.Max(cw, cb), cw >= cb ? "#FFFFFF" : "#111827");
    }

    private static (double H, double S, double L) RgbToHsl(byte rByte, byte gByte, byte bByte)
    {
        double r = rByte / 255.0, g = gByte / 255.0, b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s, l = (max + min) / 2.0;
        if (Math.Abs(max - min) < 1e-6) { s = 0; }
        else
        {
            double d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (Math.Abs(max - r) < 1e-6) h = (g - b) / d + (g < b ? 6 : 0);
            else if (Math.Abs(max - g) < 1e-6) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60.0;
        }
        return (h, s, l);
    }

    private static string HslHex(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0, 1);
        l = Math.Clamp(l, 0, 1);
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c / 2.0;
        var (r1, g1, b1) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ToHex(
            (byte)Math.Clamp((int)Math.Round((r1 + m) * 255), 0, 255),
            (byte)Math.Clamp((int)Math.Round((g1 + m) * 255), 0, 255),
            (byte)Math.Clamp((int)Math.Round((b1 + m) * 255), 0, 255));
    }
}

public sealed record SvgReport(
    string FileName,
    long FileSizeBytes,
    string Width,
    string Height,
    string ViewBox,
    int Paths,
    int Primitives,
    int TextNodes,
    int Groups,
    IReadOnlyList<string> UniqueColors)
{
    public string Summary()
    {
        var cols = UniqueColors.Count > 0 ? string.Join(", ", UniqueColors.Take(10)) : "(none)";
        return $"SVG: {FileName} ({FileSizeBytes / 1024.0:F1} KB) | {Width}x{Height} (viewBox: {ViewBox}) | Paths:{Paths} Primitives:{Primitives} Text:{TextNodes} Groups:{Groups} | Colors ({UniqueColors.Count}): {cols}";
    }
}

public sealed record VectorShape(
    string Kind,
    string Fill,
    string Stroke,
    double StrokeWidth,
    double X,
    double Y,
    double W,
    double H,
    string Data = "",
    string Text = "");

/// <summary>
/// Pure XML SVG inspector, recolorer, metadata cleaner (Plain SVG), and template/shape generator.
/// </summary>
public static class SvgEngine
{
    private static readonly XNamespace SvgNs = "http://www.w3.org/2000/svg";
    private static readonly XNamespace InkscapeNs = "http://www.inkscape.org/namespaces/inkscape";
    private static readonly XNamespace SodipodiNs = "http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd";
    private static readonly Regex HexRx = new(@"#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static readonly IReadOnlyList<string> Templates = new[]
    {
        "badge", "logo_emblem", "poster", "banner", "flowchart", "grid_guide",
    };

    public static SvgReport Inspect(string svgPath)
    {
        var full = Path.GetFullPath(svgPath);
        var fi = new FileInfo(full);
        var doc = XDocument.Load(full);
        var root = doc.Root ?? throw new InvalidDataException("Invalid SVG document.");

        int paths = 0, prims = 0, texts = 0, groups = 0;
        var colors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var el in root.DescendantsAndSelf())
        {
            switch (el.Name.LocalName.ToLowerInvariant())
            {
                case "path": paths++; break;
                case "rect" or "circle" or "ellipse" or "polygon" or "polyline" or "line": prims++; break;
                case "text": texts++; break;
                case "g": groups++; break;
            }
            foreach (var attrName in new[] { "fill", "stroke", "stop-color", "style" })
            {
                var val = el.Attribute(attrName)?.Value;
                if (string.IsNullOrEmpty(val)) continue;
                foreach (Match m in HexRx.Matches(val))
                    colors.Add(m.Value.ToUpperInvariant());
            }
        }

        return new SvgReport(
            fi.Name, fi.Length,
            root.Attribute("width")?.Value ?? "auto",
            root.Attribute("height")?.Value ?? "auto",
            root.Attribute("viewBox")?.Value ?? "(none)",
            paths, prims, texts, groups,
            colors.OrderBy(c => c, StringComparer.Ordinal).ToList());
    }

    public static string Recolor(string svgContent, IReadOnlyDictionary<string, string> colorMap)
    {
        if (string.IsNullOrEmpty(svgContent) || colorMap.Count == 0) return svgContent;
        var normMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in colorMap)
        {
            var nk = k.Trim().StartsWith('#') ? k.Trim() : "#" + k.Trim();
            var nv = v.Trim().StartsWith('#') ? v.Trim() : "#" + v.Trim();
            normMap[nk] = nv;
        }
        return HexRx.Replace(svgContent, m => normMap.TryGetValue(m.Value, out var rep) ? rep : m.Value);
    }

    public static string CleanSvg(string svgContent)
    {
        var doc = XDocument.Parse(svgContent, LoadOptions.None);
        foreach (var comment in doc.DescendantNodes().OfType<XComment>().ToList())
            comment.Remove();

        foreach (var el in doc.Descendants().ToList())
        {
            if (el.Name.LocalName.Equals("metadata", StringComparison.OrdinalIgnoreCase)
                || el.Name.Namespace == InkscapeNs
                || el.Name.Namespace == SodipodiNs)
            {
                el.Remove();
                continue;
            }
            foreach (var attr in el.Attributes().ToList())
            {
                if (attr.Name.Namespace == InkscapeNs || attr.Name.Namespace == SodipodiNs
                    || (attr.IsNamespaceDeclaration && (attr.Value == InkscapeNs.NamespaceName || attr.Value == SodipodiNs.NamespaceName)))
                    attr.Remove();
            }
        }

        if (doc.Root is not null)
        {
            foreach (var attr in doc.Root.Attributes().ToList())
            {
                if (attr.Name.Namespace == InkscapeNs || attr.Name.Namespace == SodipodiNs
                    || (attr.IsNamespaceDeclaration && (attr.Value == InkscapeNs.NamespaceName || attr.Value == SodipodiNs.NamespaceName)))
                    attr.Remove();
            }
        }

        return doc.ToString(SaveOptions.DisableFormatting);
    }

    public static string BuildGraphic(
        string template,
        int width = 1000,
        int height = 600,
        string title = "J.A.R.V.I.S",
        string subtitle = "Design Studio",
        string bgHex = "#0A111F",
        string accentHex = "#00D4FF",
        string fgHex = "#F8FAFC")
    {
        width = Math.Clamp(width, 64, 8000);
        height = Math.Clamp(height, 64, 8000);
        var els = new List<XElement>();

        switch ((template ?? "badge").Trim().ToLowerInvariant().Replace('-', '_'))
        {
            case "logo_emblem":
            {
                double cx = width / 2.0, cy = height / 2.0, r = Math.Min(width, height) * 0.36;
                els.Add(Rect(0, 0, width, height, bgHex, "none", 0));
                els.Add(new XElement(SvgNs + "circle", new XAttribute("cx", cx), new XAttribute("cy", cy), new XAttribute("r", r),
                    new XAttribute("fill", "none"), new XAttribute("stroke", accentHex), new XAttribute("stroke-width", Math.Max(3, r * 0.08))));
                els.Add(new XElement(SvgNs + "circle", new XAttribute("cx", cx), new XAttribute("cy", cy), new XAttribute("r", r * 0.72),
                    new XAttribute("fill", "none"), new XAttribute("stroke", accentHex), new XAttribute("stroke-width", Math.Max(2, r * 0.03)),
                    new XAttribute("stroke-dasharray", "14 8")));
                els.Add(new XElement(SvgNs + "circle", new XAttribute("cx", cx), new XAttribute("cy", cy), new XAttribute("r", r * 0.28),
                    new XAttribute("fill", accentHex), new XAttribute("opacity", "0.9")));
                els.Add(TextEl(cx, cy + r * 1.24, fgHex, Math.Max(18, r * 0.24), title, "middle", "700"));
                break;
            }
            case "poster":
            {
                els.Add(Rect(0, 0, width, height, bgHex, "none", 0));
                els.Add(new XElement(SvgNs + "circle", new XAttribute("cx", width * 0.8), new XAttribute("cy", height * 0.25),
                    new XAttribute("r", Math.Min(width, height) * 0.28), new XAttribute("fill", accentHex), new XAttribute("opacity", "0.18")));
                els.Add(Rect(width * 0.08, height * 0.12, width * 0.84, 6, accentHex, "none", 0));
                els.Add(TextEl(width * 0.08, height * 0.48, fgHex, Math.Max(28, width * 0.09), title, "start", "800"));
                els.Add(TextEl(width * 0.08, height * 0.56, accentHex, Math.Max(16, width * 0.036), subtitle, "start", "500"));
                els.Add(Rect(width * 0.08, height * 0.86, width * 0.84, 2, accentHex, "none", 0));
                break;
            }
            case "banner":
            {
                els.Add(Rect(0, 0, width, height, bgHex, "none", 0));
                els.Add(Rect(0, 0, 14, height, accentHex, "none", 0));
                els.Add(TextEl(56, height * 0.48, fgHex, Math.Max(24, height * 0.22), title, "start", "700"));
                els.Add(TextEl(56, height * 0.72, accentHex, Math.Max(14, height * 0.1), subtitle, "start", "500"));
                break;
            }
            case "flowchart":
            {
                els.Add(Rect(0, 0, width, height, bgHex, "none", 0));
                var labels = new[] { "1. Brief", "2. Sketch", "3. Refine", "4. Export" };
                double boxW = width * 0.18, boxH = height * 0.24, y = height * 0.4;
                double gap = (width - boxW * 4) / 5.0;
                for (int i = 0; i < 4; i++)
                {
                    double x = gap + i * (boxW + gap);
                    els.Add(new XElement(SvgNs + "rect", new XAttribute("x", x), new XAttribute("y", y),
                        new XAttribute("width", boxW), new XAttribute("height", boxH), new XAttribute("rx", 14),
                        new XAttribute("fill", "#111C33"), new XAttribute("stroke", accentHex), new XAttribute("stroke-width", 2.5)));
                    els.Add(TextEl(x + boxW / 2, y + boxH / 2 + 6, fgHex, Math.Max(14, boxH * 0.2), labels[i], "middle", "600"));
                    if (i < 3)
                        els.Add(new XElement(SvgNs + "line", new XAttribute("x1", x + boxW), new XAttribute("y1", y + boxH / 2),
                            new XAttribute("x2", x + boxW + gap), new XAttribute("y2", y + boxH / 2),
                            new XAttribute("stroke", accentHex), new XAttribute("stroke-width", 2.5)));
                }
                els.Add(TextEl(width / 2.0, height * 0.22, fgHex, Math.Max(20, height * 0.06), title, "middle", "700"));
                break;
            }
            case "grid_guide":
            {
                els.Add(Rect(0, 0, width, height, bgHex, "none", 0));
                for (int x = 0; x <= width; x += Math.Max(20, width / 12))
                    els.Add(new XElement(SvgNs + "line", new XAttribute("x1", x), new XAttribute("y1", 0), new XAttribute("x2", x), new XAttribute("y2", height),
                        new XAttribute("stroke", accentHex), new XAttribute("stroke-opacity", "0.25"), new XAttribute("stroke-width", 1)));
                for (int y = 0; y <= height; y += Math.Max(20, height / 12))
                    els.Add(new XElement(SvgNs + "line", new XAttribute("x1", 0), new XAttribute("y1", y), new XAttribute("x2", width), new XAttribute("y2", y),
                        new XAttribute("stroke", accentHex), new XAttribute("stroke-opacity", "0.25"), new XAttribute("stroke-width", 1)));
                // Rule of thirds emphasis lines.
                els.Add(new XElement(SvgNs + "rect", new XAttribute("x", width / 3.0), new XAttribute("y", 0), new XAttribute("width", width / 3.0), new XAttribute("height", height),
                    new XAttribute("fill", "none"), new XAttribute("stroke", accentHex), new XAttribute("stroke-width", 2)));
                els.Add(new XElement(SvgNs + "rect", new XAttribute("x", 0), new XAttribute("y", height / 3.0), new XAttribute("width", width), new XAttribute("height", height / 3.0),
                    new XAttribute("fill", "none"), new XAttribute("stroke", accentHex), new XAttribute("stroke-width", 2)));
                break;
            }
            default: // badge
            {
                els.Add(new XElement(SvgNs + "rect",
                    new XAttribute("x", 8), new XAttribute("y", 8), new XAttribute("width", width - 16), new XAttribute("height", height - 16),
                    new XAttribute("rx", Math.Min(width, height) * 0.16), new XAttribute("fill", bgHex),
                    new XAttribute("stroke", accentHex), new XAttribute("stroke-width", 4)));
                els.Add(TextEl(width / 2.0, height * 0.48, fgHex, Math.Max(20, height * 0.24), title, "middle", "700"));
                if (!string.IsNullOrWhiteSpace(subtitle))
                    els.Add(TextEl(width / 2.0, height * 0.72, accentHex, Math.Max(14, height * 0.12), subtitle, "middle", "500"));
                break;
            }
        }

        var doc = new XDocument(
            new XElement(SvgNs + "svg",
                new XAttribute("width", width),
                new XAttribute("height", height),
                new XAttribute("viewBox", $"0 0 {width} {height}"),
                els));
        return doc.ToString();
    }

    public static string BuildFromShapes(int width, int height, string bgHex, IReadOnlyList<VectorShape> shapes)
    {
        var els = new List<XElement> { Rect(0, 0, width, height, bgHex, "none", 0) };
        foreach (var s in shapes)
        {
            var fill = string.IsNullOrWhiteSpace(s.Fill) ? "none" : s.Fill;
            var stroke = string.IsNullOrWhiteSpace(s.Stroke) ? "none" : s.Stroke;
            switch (s.Kind.ToLowerInvariant())
            {
                case "rect":
                    els.Add(Rect(s.X, s.Y, s.W, s.H, fill, stroke, s.StrokeWidth));
                    break;
                case "circle":
                    els.Add(new XElement(SvgNs + "circle",
                        new XAttribute("cx", s.X), new XAttribute("cy", s.Y), new XAttribute("r", s.W),
                        new XAttribute("fill", fill), new XAttribute("stroke", stroke), new XAttribute("stroke-width", s.StrokeWidth)));
                    break;
                case "ellipse":
                    els.Add(new XElement(SvgNs + "ellipse",
                        new XAttribute("cx", s.X), new XAttribute("cy", s.Y), new XAttribute("rx", s.W / 2), new XAttribute("ry", s.H / 2),
                        new XAttribute("fill", fill), new XAttribute("stroke", stroke), new XAttribute("stroke-width", s.StrokeWidth)));
                    break;
                case "line":
                    els.Add(new XElement(SvgNs + "line",
                        new XAttribute("x1", s.X), new XAttribute("y1", s.Y), new XAttribute("x2", s.W), new XAttribute("y2", s.H),
                        new XAttribute("stroke", stroke == "none" ? fill : stroke), new XAttribute("stroke-width", Math.Max(1, s.StrokeWidth))));
                    break;
                case "path":
                    els.Add(new XElement(SvgNs + "path",
                        new XAttribute("d", s.Data), new XAttribute("fill", fill), new XAttribute("stroke", stroke), new XAttribute("stroke-width", s.StrokeWidth)));
                    break;
                case "polygon":
                    els.Add(new XElement(SvgNs + "polygon",
                        new XAttribute("points", s.Data), new XAttribute("fill", fill), new XAttribute("stroke", stroke), new XAttribute("stroke-width", s.StrokeWidth)));
                    break;
                case "text":
                    els.Add(TextEl(s.X, s.Y, fill, Math.Max(10, s.H > 0 ? s.H : 24), s.Text, "start", "600"));
                    break;
            }
        }
        return new XDocument(
            new XElement(SvgNs + "svg",
                new XAttribute("width", width),
                new XAttribute("height", height),
                new XAttribute("viewBox", $"0 0 {width} {height}"),
                els)).ToString();
    }

    private static XElement Rect(double x, double y, double w, double h, string fill, string stroke, double sw) =>
        new(SvgNs + "rect",
            new XAttribute("x", x), new XAttribute("y", y), new XAttribute("width", w), new XAttribute("height", h),
            new XAttribute("fill", fill), new XAttribute("stroke", stroke), new XAttribute("stroke-width", sw));

    private static XElement TextEl(double x, double y, string fill, double size, string text, string anchor, string weight) =>
        new(SvgNs + "text",
            new XAttribute("x", x), new XAttribute("y", y),
            new XAttribute("fill", fill),
            new XAttribute("font-family", "Segoe UI, sans-serif"),
            new XAttribute("font-size", size.ToString("0.#", CultureInfo.InvariantCulture)),
            new XAttribute("font-weight", weight),
            new XAttribute("text-anchor", anchor),
            text);
}
