using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public sealed class BrushstrokePlannerTests
{
    private static byte[] MakeTestImage(int width, int height)
    {
        var rgb = new byte[width * height * 3];
        double cx = width * 0.5, cy = height * 0.5;
        double r = Math.Min(width, height) * 0.28;
        double r2 = r * r;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 3;
                double dx = x - cx, dy = y - cy;
                if (dx * dx + dy * dy <= r2)
                {
                    // Warm orange-red contrasting circle
                    rgb[i] = 235;
                    rgb[i + 1] = 95;
                    rgb[i + 2] = 45;
                }
                else if (x < width / 2)
                {
                    // Deep navy left half
                    rgb[i] = 24;
                    rgb[i + 1] = 52;
                    rgb[i + 2] = 110;
                }
                else
                {
                    // Bright sky-teal right half
                    rgb[i] = 65;
                    rgb[i + 1] = 185;
                    rgb[i + 2] = 210;
                }
            }
        }
        return rgb;
    }

    [Fact]
    public void Plan_ProducesCoarseToFineLayeredStrokesAndReducesError()
    {
        const int w = 120, h = 90;
        var img = MakeTestImage(w, h);
        var plan = BrushstrokePlanner.Plan(img, w, h, new PainterOptions(Style: "oil", MaxStrokes: 400));

        Assert.NotEmpty(plan.Strokes);
        Assert.True(plan.FinalMeanError < plan.InitialMeanError, $"Expected error reduction: {plan.InitialMeanError} -> {plan.FinalMeanError}");
        Assert.True(plan.LayerCount >= 3);

        var layer0 = plan.Strokes.Where(s => s.LayerIndex == 0).ToList();
        var finestLayerIdx = plan.Strokes.Max(s => s.LayerIndex);
        var finest = plan.Strokes.Where(s => s.LayerIndex == finestLayerIdx).ToList();
        Assert.NotEmpty(layer0);
        Assert.NotEmpty(finest);
        Assert.True(layer0.Average(s => s.Radius) > finest.Average(s => s.Radius));

        foreach (var st in plan.Strokes)
        {
            Assert.True(st.Points.Count >= 2);
            foreach (var p in st.Points)
            {
                Assert.InRange(p.X, 0, w - 1);
                Assert.InRange(p.Y, 0, h - 1);
            }
        }
    }

    [Fact]
    public void Plan_SupportsAllStylesWithExpectedOpacityCharacteristics()
    {
        const int w = 96, h = 72;
        var img = MakeTestImage(w, h);
        BrushstrokePlan? oil = null;
        BrushstrokePlan? watercolor = null;

        foreach (var style in BrushstrokePlanner.Styles)
        {
            var plan = BrushstrokePlanner.Plan(img, w, h, new PainterOptions(Style: style, MaxStrokes: 250));
            Assert.Equal(style, plan.Style);
            Assert.NotEmpty(plan.Strokes);
            Assert.NotEmpty(plan.PaletteHexes);
            if (style == "oil") oil = plan;
            if (style == "watercolor") watercolor = plan;
        }

        Assert.NotNull(oil);
        Assert.NotNull(watercolor);
        Assert.True(watercolor!.Strokes.Average(s => s.Opacity) < oil!.Strokes.Average(s => s.Opacity));
    }

    [Fact]
    public void Plan_RespectsPaletteLimitAndClustersByColorPerLayer()
    {
        const int w = 120, h = 90;
        var img = MakeTestImage(w, h);
        var plan = BrushstrokePlanner.Plan(img, w, h, new PainterOptions(
            Style: "impressionist",
            MaxStrokes: 300,
            PaletteLimit: 4,
            ClusterByColor: true));

        var distinctColors = plan.Strokes.Select(s => s.ColorHex).Distinct(StringComparer.Ordinal).ToList();
        Assert.InRange(distinctColors.Count, 1, 4);

        foreach (var layer in plan.Strokes.GroupBy(s => s.LayerIndex))
        {
            var hexes = layer.Select(s => s.ColorHex).ToList();
            for (int i = 1; i < hexes.Count; i++)
                Assert.True(string.CompareOrdinal(hexes[i - 1], hexes[i]) <= 0, $"Layer {layer.Key} strokes not clustered by color.");
        }
    }

    [Fact]
    public void ExportSvg_EmitsValidSvgWithRoundedPaths()
    {
        const int w = 100, h = 80;
        var img = MakeTestImage(w, h);
        var plan = BrushstrokePlanner.Plan(img, w, h, new PainterOptions(Style: "oil", MaxStrokes: 120));
        var svg = BrushstrokePlanner.ExportSvg(plan);

        Assert.StartsWith("<svg ", svg);
        Assert.Contains($"viewBox=\"0 0 {w} {h}\"", svg);
        Assert.Contains("<path ", svg);
        Assert.Contains("stroke-linecap=\"round\"", svg);
        Assert.Contains("</svg>", svg);
    }

    [Fact]
    public void Safety_AllowsPaintImageAndPaintLive()
    {
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("draw", "paint_image", "path=C:\\ref.jpg style=oil"), null, null, "mspaint.exe"));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.AppTool("draw", "paint_live", "path=C:\\ref.jpg style=sketch strokes=200"), null, null, "mspaint.exe"));
    }
}
