using System.Xml.Linq;
using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class Track4DrawTests
{
    [Fact]
    public void ColorPaletteEngine_ContrastHarmoniesMoodsAndSwatchSvg()
    {
        Assert.Equal(21.0, ColorPaletteEngine.ContrastRatio("#000000", "#FFFFFF"), precision: 1);
        Assert.Equal(1.0, ColorPaletteEngine.ContrastRatio("#123456", "#123456"), precision: 2);

        var triadic = ColorPaletteEngine.GenerateHarmony("#00D4FF", "triadic");
        Assert.Equal(3, triadic.HexColors.Count);
        Assert.Equal("#00D4FF", triadic.HexColors[0]);

        var comp = ColorPaletteEngine.GenerateHarmony("#FF0000", "complementary");
        Assert.Equal(4, comp.HexColors.Count);

        var analog = ColorPaletteEngine.GenerateHarmony("#3366FF", "analogous");
        Assert.Equal(5, analog.HexColors.Count);

        var stark = ColorPaletteEngine.GetMood("stark");
        Assert.Equal(5, stark.HexColors.Count);
        Assert.Equal("#FFFFFF", stark.RecommendedTextHex);

        var svg = ColorPaletteEngine.BuildSwatchSvg(stark);
        var doc = XDocument.Parse(svg);
        Assert.Equal("svg", doc.Root?.Name.LocalName);
        Assert.Equal(5, doc.Descendants(XName.Get("rect", "http://www.w3.org/2000/svg")).Count());
    }

    [Fact]
    public void SvgEngine_BuildInspectRecolorAndClean()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "jarvis_svg_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var badge = SvgEngine.BuildGraphic("badge", 600, 300, "JARVIS", "Track 4", "#0A111F", "#00D4FF", "#FFFFFF");
            var path = Path.Combine(tempDir, "badge.svg");
            File.WriteAllText(path, badge);

            var report = SvgEngine.Inspect(path);
            Assert.Equal("600", report.Width);
            Assert.Equal("300", report.Height);
            Assert.Contains("#00D4FF", report.UniqueColors);
            Assert.Equal(2, report.TextNodes);

            var recolored = SvgEngine.Recolor(badge, new Dictionary<string, string> { ["#00D4FF"] = "#FF5500" });
            Assert.Contains("#FF5500", recolored);
            Assert.DoesNotContain("#00D4FF", recolored);

            var custom = SvgEngine.BuildFromShapes(200, 200, "#000000", new[]
            {
                new VectorShape("circle", "#00FF00", "none", 0, 100, 100, 40, 40),
                new VectorShape("text", "#FFFFFF", "none", 0, 20, 40, 0, 18, Text: "Hi"),
            });
            Assert.Contains("circle", custom);
            Assert.Contains("Hi", custom);

            var dirty = """
                <svg xmlns="http://www.w3.org/2000/svg"
                     xmlns:inkscape="http://www.inkscape.org/namespaces/inkscape"
                     xmlns:sodipodi="http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd"
                     width="100" height="100">
                  <!-- comment to strip -->
                  <metadata><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"/></metadata>
                  <sodipodi:namedview id="base"/>
                  <rect x="0" y="0" width="100" height="100" inkscape:label="bg" fill="#123456"/>
                </svg>
                """;
            var clean = SvgEngine.CleanSvg(dirty);
            Assert.True(clean.Length < dirty.Length);
            Assert.DoesNotContain("inkscape", clean, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sodipodi", clean, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("metadata", clean, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("comment to strip", clean);
            Assert.Contains("#123456", clean);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AppExpertiseAndSafety_Track4DrawDomain()
    {
        Assert.Equal("mspaint", AppExpertise.DetectProfileKey("Paint", "mspaint.exe"));
        Assert.Equal("paintdotnet", AppExpertise.DetectProfileKey("paint.net", "paintdotnet.exe"));
        Assert.Equal("illustrator", AppExpertise.DetectProfileKey("Adobe Illustrator 2025", "Illustrator.exe"));
        Assert.Equal("artcraft", AppExpertise.DetectProfileKey("ArtCraft", "ArtCraft.exe"));
        Assert.Equal("canva", AppExpertise.DetectProfileKey("Google Chrome", "chrome.exe", "Poster - Canva", "Browser URL: https://www.canva.com/design/abc"));
        Assert.Equal("canva", AppExpertise.DetectProfileKey("Canva", "Canva.exe"));
        Assert.Equal("inkscape", AppExpertise.DetectProfileKey("Inkscape", "inkscape.exe"));
        Assert.Equal("krita", AppExpertise.DetectProfileKey("Krita", "krita.exe"));
        Assert.Equal("affinity-designer", AppExpertise.DetectProfileKey("Affinity Designer 2", "Designer.exe"));
        Assert.Equal("figma", AppExpertise.DetectProfileKey("Google Chrome", "chrome.exe", "App - Figma", "Browser URL: https://www.figma.com/file/xyz"));
        Assert.Equal("figma", AppExpertise.DetectProfileKey("Figma", "Figma.exe"));

        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("draw", "svg_info", "path=a.svg"), null, null, "inkscape.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("draw", "palette_swatch", "color=#00D4FF"), null, null, "mspaint.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("draw", "ai_info", ""), null, null, "Illustrator.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("draw", "svg_create", "template=badge"), null, null, "inkscape.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("draw", "canvas_render", "width=800 height=600"), null, null, "mspaint.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("draw", "ai_shape", "kind=rect"), null, null, "Illustrator.exe"));

        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("draw", "ai_export", "format=svg"), null, null, "Illustrator.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("draw", "ai_jsx", "app.activeDocument.name"), null, null, "Illustrator.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.AppTool("draw", "svg_clean", "path=a.svg overwrite=true"), null, null, "inkscape.exe"));

        Assert.IsType<Verdict.Deny>(Safety.Check(new Step.AppTool("draw", "ai_jsx", "app.system('calc')"), null, null, "Illustrator.exe"));
    }
}
