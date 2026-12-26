using System.Globalization;
using System.Text;

namespace JARVIS.Core;

public sealed record PainterOptions(
    string Style = "oil",
    int MaxStrokes = 900,
    int PaletteLimit = 0,
    bool ClusterByColor = false,
    double DetailBias = 0.65,
    int Seed = 42);

public sealed record PaintStroke(
    IReadOnlyList<PointD> Points,
    double Radius,
    byte R,
    byte G,
    byte B,
    double Opacity,
    int LayerIndex)
{
    public string ColorHex => $"#{R:X2}{G:X2}{B:X2}";
}

public sealed record BrushstrokePlan(
    int Width,
    int Height,
    string Style,
    string BackgroundHex,
    byte BgR,
    byte BgG,
    byte BgB,
    int LayerCount,
    IReadOnlyList<string> PaletteHexes,
    IReadOnlyList<PaintStroke> Strokes,
    double InitialMeanError,
    double FinalMeanError);

/// <summary>
/// Pure, zero-dependency coarse-to-fine algorithmic brushstroke planner (Hertzmann-style curved spline painting).
/// Computes 3x3 Sobel contour tangents, multi-scale error maps, optional k-means palette quantization,
/// color clustering for live brush tools, and standalone SVG export.
/// </summary>
public static class BrushstrokePlanner
{
    public static readonly string[] Styles = { "oil", "watercolor", "impressionist", "sketch", "realistic" };

    private sealed record LayerSpec(double RadiusFraction, double MinRadius, double Opacity, double ErrorThreshold, double GridFactor, int MaxSteps, double BudgetWeight, double Curvature, double ColorTolerance);

    private static string NormalizeStyle(string? style)
    {
        var s = (style ?? "oil").Trim().ToLowerInvariant();
        return Styles.Contains(s, StringComparer.Ordinal) ? s : "oil";
    }

    private static LayerSpec[] GetLayers(string style) => style switch
    {
        "watercolor" => new[]
        {
            new LayerSpec(0.075, 2.5, 0.42, 10.0, 1.05, 12, 0.25, 0.65, 58.0),
            new LayerSpec(0.036, 2.0, 0.38, 12.0, 1.10, 12, 0.35, 0.65, 48.0),
            new LayerSpec(0.016, 1.5, 0.45, 14.0, 1.20, 10, 0.40, 0.70, 42.0),
        },
        "impressionist" => new[]
        {
            new LayerSpec(0.045, 2.0, 0.85, 8.0, 1.00, 6, 0.16, 0.85, 56.0),
            new LayerSpec(0.024, 1.8, 0.80, 11.0, 1.05, 6, 0.22, 0.85, 46.0),
            new LayerSpec(0.013, 1.5, 0.78, 13.0, 1.15, 5, 0.28, 0.85, 40.0),
            new LayerSpec(0.007, 1.2, 0.75, 15.0, 1.30, 5, 0.34, 0.85, 36.0),
        },
        "sketch" => new[]
        {
            new LayerSpec(0.014, 1.2, 0.55, 8.0, 1.50, 14, 0.26, 0.78, 95.0),
            new LayerSpec(0.008, 1.1, 0.75, 10.0, 1.65, 14, 0.34, 0.82, 85.0),
            new LayerSpec(0.0045, 0.9, 0.90, 12.0, 1.85, 12, 0.40, 0.85, 75.0),
        },
        "realistic" => new[]
        {
            new LayerSpec(0.055, 2.0, 0.95, 6.0, 0.95, 9, 0.10, 0.72, 52.0),
            new LayerSpec(0.028, 1.8, 0.88, 8.0, 1.00, 9, 0.15, 0.72, 44.0),
            new LayerSpec(0.014, 1.5, 0.82, 10.0, 1.10, 8, 0.21, 0.74, 38.0),
            new LayerSpec(0.0075, 1.2, 0.80, 12.0, 1.25, 7, 0.25, 0.75, 34.0),
            new LayerSpec(0.004, 1.0, 0.85, 13.0, 1.40, 6, 0.29, 0.75, 30.0),
        },
        _ => new[] // oil
        {
            new LayerSpec(0.055, 2.0, 0.92, 7.0, 0.95, 10, 0.14, 0.75, 56.0),
            new LayerSpec(0.028, 1.8, 0.85, 10.0, 1.05, 10, 0.20, 0.75, 46.0),
            new LayerSpec(0.014, 1.5, 0.80, 12.0, 1.15, 9, 0.29, 0.76, 40.0),
            new LayerSpec(0.007, 1.2, 0.78, 14.0, 1.30, 8, 0.37, 0.78, 35.0),
        },
    };

    public static BrushstrokePlan Plan(byte[] rgb, int width, int height, PainterOptions? options = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        int pixelCount = width * height;
        if (rgb is null || rgb.Length < pixelCount * 3)
            throw new ArgumentException($"RGB buffer must contain at least {pixelCount * 3} bytes.", nameof(rgb));

        var opts = options ?? new PainterOptions();
        var style = NormalizeStyle(opts.Style);
        var maxStrokes = Math.Clamp(opts.MaxStrokes, 50, 4000);
        var detailBias = Math.Clamp(opts.DetailBias, 0.0, 1.5);
        var rng = new Random(opts.Seed);
        var layers = GetLayers(style);

        // Background color: warm paper for sketch/watercolor, image mean for oil/impressionist/realistic.
        byte bgR, bgG, bgB;
        if (style is "sketch" or "watercolor")
        {
            bgR = 250; bgG = 248; bgB = 244;
        }
        else
        {
            long sumR = 0, sumG = 0, sumB = 0;
            for (int i = 0; i < pixelCount * 3; i += 3)
            {
                sumR += rgb[i];
                sumG += rgb[i + 1];
                sumB += rgb[i + 2];
            }
            bgR = (byte)(sumR / pixelCount);
            bgG = (byte)(sumG / pixelCount);
            bgB = (byte)(sumB / pixelCount);
        }

        var canvas = new byte[pixelCount * 3];
        for (int i = 0; i < canvas.Length; i += 3)
        {
            canvas[i] = bgR;
            canvas[i + 1] = bgG;
            canvas[i + 2] = bgB;
        }

        double initialErr = MeanRgbError(rgb, canvas, pixelCount);

        // Optional deterministic k-means palette quantization.
        (byte R, byte G, byte B)[]? palette = null;
        if (opts.PaletteLimit >= 2)
            palette = BuildPalette(rgb, pixelCount, Math.Min(opts.PaletteLimit, 64), rng);

        // Grayscale luminance + 3x3 Sobel gradients for contour-following brushstrokes.
        var luma = new float[pixelCount];
        for (int i = 0; i < pixelCount; i++)
        {
            int idx = i * 3;
            luma[i] = 0.299f * rgb[idx] + 0.587f * rgb[idx + 1] + 0.114f * rgb[idx + 2];
        }

        var gx = new float[pixelCount];
        var gy = new float[pixelCount];
        var mag = new float[pixelCount];
        float maxMag = 1e-4f;
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            for (int x = 1; x < width - 1; x++)
            {
                float tl = luma[row - width + x - 1], tc = luma[row - width + x], tr = luma[row - width + x + 1];
                float ml = luma[row + x - 1], mr = luma[row + x + 1];
                float bl = luma[row + width + x - 1], bc = luma[row + width + x], br = luma[row + width + x + 1];
                float dx = -tl + tr - 2f * ml + 2f * mr - bl + br;
                float dy = -tl - 2f * tc - tr + bl + 2f * bc + br;
                float m = MathF.Sqrt(dx * dx + dy * dy);
                gx[row + x] = dx;
                gy[row + x] = dy;
                mag[row + x] = m;
                if (m > maxMag) maxMag = m;
            }
        }
        float invMaxMag = 1f / maxMag;

        int minDim = Math.Min(width, height);
        var strokes = new List<PaintStroke>(maxStrokes);
        var colorFreq = new Dictionary<string, int>(StringComparer.Ordinal);
        int remainingBudget = maxStrokes;

        for (int li = 0; li < layers.Length && remainingBudget > 0; li++)
        {
            var spec = layers[li];
            double radius = Math.Max(spec.MinRadius, spec.RadiusFraction * minDim);
            int step = Math.Max(2, (int)Math.Round(radius * spec.GridFactor));
            int layerBudget = li == layers.Length - 1
                ? remainingBudget
                : Math.Max(12, Math.Min(remainingBudget, (int)Math.Round(maxStrokes * spec.BudgetWeight)));

            var candidates = new List<(int X, int Y, double Priority, double Err)>();
            for (int cy = 0; cy < height; cy += step)
            {
                int yEnd = Math.Min(height, cy + step);
                for (int cx = 0; cx < width; cx += step)
                {
                    int xEnd = Math.Min(width, cx + step);
                    double errSum = 0;
                    double edgeSum = 0;
                    double maxPixErr = -1;
                    int bestX = cx, bestY = cy;
                    int count = 0;

                    for (int py = cy; py < yEnd; py++)
                    {
                        int row = py * width;
                        for (int px = cx; px < xEnd; px++)
                        {
                            int pi = row + px;
                            int bi = pi * 3;
                            double dr = rgb[bi] - canvas[bi];
                            double dg = rgb[bi + 1] - canvas[bi + 1];
                            double db = rgb[bi + 2] - canvas[bi + 2];
                            double e = Math.Sqrt(dr * dr + dg * dg + db * db);
                            errSum += e;
                            edgeSum += mag[pi] * invMaxMag;
                            if (e > maxPixErr)
                            {
                                maxPixErr = e;
                                bestX = px;
                                bestY = py;
                            }
                            count++;
                        }
                    }

                    if (count == 0) continue;
                    double cellErr = errSum / count;
                    double edgeScore = edgeSum / count;
                    double priority;
                    if (style == "sketch")
                    {
                        float lum = luma[bestY * width + bestX];
                        double darkScore = Math.Max(0, (195.0 - lum) / 195.0);
                        priority = cellErr * (0.45 + 0.9 * edgeScore + 0.65 * darkScore);
                        if (edgeScore < 0.08 && lum > 185f) continue;
                    }
                    else
                    {
                        double detailBoost = li == 0 ? 1.0 : (1.0 + detailBias * edgeScore);
                        priority = cellErr * detailBoost;
                    }

                    // Keep coarse base coverage generous while skipping already-matched flat cells.
                    double effThreshold = li == 0 ? spec.ErrorThreshold * 0.65 : spec.ErrorThreshold;
                    if (cellErr < effThreshold) continue;
                    candidates.Add((bestX, bestY, priority, cellErr));
                }
            }

            if (candidates.Count == 0) continue;
            candidates.Sort((a, b) => b.Priority.CompareTo(a.Priority));

            var layerStrokes = new List<PaintStroke>(Math.Min(layerBudget, candidates.Count));
            int limit = Math.Min(layerBudget, candidates.Count);

            for (int ci = 0; ci < limit; ci++)
            {
                var (sx, sy, _, cellErr) = candidates[ci];
                int sbi = (sy * width + sx) * 3;
                byte sr = rgb[sbi], sg = rgb[sbi + 1], sb = rgb[sbi + 2];

                if (style == "sketch")
                {
                    // Charcoal / graphite ink tone biased darker by local luminance.
                    float lum = luma[sy * width + sx];
                    byte ink = (byte)Math.Clamp((int)(lum * 0.42f + 16f), 14, 118);
                    sr = ink; sg = ink; sb = (byte)Math.Min(255, ink + 4);
                }
                else if (palette is not null)
                {
                    (sr, sg, sb) = NearestColor(palette, sr, sg, sb);
                }

                // Only skip if canvas already improved below threshold from an earlier overlapping stroke in this layer.
                double curPixErr = PixelDiff(rgb, canvas, sbi);
                if (li > 0 && curPixErr < spec.ErrorThreshold * 0.55 && cellErr < spec.ErrorThreshold * 1.4)
                    continue;

                var pts = TraceCurvedStroke(
                    rgb, canvas, gx, gy, mag, invMaxMag,
                    width, height, sx, sy, sr, sg, sb,
                    radius, spec.MaxSteps, spec.Curvature, spec.ColorTolerance, rng);

                if (pts.Count < 2)
                {
                    if (radius >= 1.5 && curPixErr >= spec.ErrorThreshold)
                        pts = new List<PointD> { new(sx, sy), new(Math.Clamp(sx + 0.6, 0, width - 1), Math.Clamp(sy + 0.4, 0, height - 1)) };
                    else
                        continue;
                }

                var stroke = new PaintStroke(pts, radius, sr, sg, sb, spec.Opacity, li);
                layerStrokes.Add(stroke);
                CompositeStroke(canvas, width, height, stroke);
            }

            if (opts.ClusterByColor && layerStrokes.Count > 1)
            {
                layerStrokes.Sort((a, b) =>
                {
                    int c = string.CompareOrdinal(a.ColorHex, b.ColorHex);
                    return c != 0 ? c : b.Radius.CompareTo(a.Radius);
                });
            }

            foreach (var st in layerStrokes)
            {
                strokes.Add(st);
                var hex = st.ColorHex;
                colorFreq[hex] = colorFreq.TryGetValue(hex, out var cnt) ? cnt + 1 : 1;
            }
            remainingBudget -= layerStrokes.Count;
        }

        double finalErr = MeanRgbError(rgb, canvas, pixelCount);
        var topPalette = colorFreq
            .OrderByDescending(kv => kv.Value)
            .Take(16)
            .Select(kv => kv.Key)
            .ToList();

        return new BrushstrokePlan(
            width,
            height,
            style,
            $"#{bgR:X2}{bgG:X2}{bgB:X2}",
            bgR, bgG, bgB,
            layers.Length,
            topPalette,
            strokes,
            initialErr,
            finalErr);
    }

    private static List<PointD> TraceCurvedStroke(
        byte[] rgb,
        byte[] canvas,
        float[] gx,
        float[] gy,
        float[] mag,
        float invMaxMag,
        int width,
        int height,
        int startX,
        int startY,
        byte sr,
        byte sg,
        byte sb,
        double radius,
        int maxSteps,
        double curvature,
        double colorTolerance,
        Random rng)
    {
        var pts = new List<PointD>(maxSteps + 1) { new(startX, startY) };
        double x = startX, y = startY;
        double stepLen = Math.Max(1.5, radius * 0.85);
        double lastDx = 0, lastDy = 0;

        for (int step = 0; step < maxSteps; step++)
        {
            int ix = Math.Clamp((int)Math.Round(x), 0, width - 1);
            int iy = Math.Clamp((int)Math.Round(y), 0, height - 1);
            int pi = iy * width + ix;

            float gxv = gx[pi], gyv = gy[pi];
            double normMag = mag[pi] * invMaxMag;
            double ndx, ndy;

            if (normMag < 0.035)
            {
                if (step == 0)
                {
                    double ang = rng.NextDouble() * Math.PI * 2.0;
                    ndx = Math.Cos(ang);
                    ndy = Math.Sin(ang);
                }
                else
                {
                    double jitter = (rng.NextDouble() - 0.5) * 0.18;
                    double c = Math.Cos(jitter), s = Math.Sin(jitter);
                    ndx = lastDx * c - lastDy * s;
                    ndy = lastDx * s + lastDy * c;
                }
            }
            else
            {
                // Tangent perpendicular to Sobel gradient follows object edges naturally.
                double len = Math.Sqrt(gxv * gxv + gyv * gyv);
                ndx = -gyv / len;
                ndy = gxv / len;
                if (step > 0 && ndx * lastDx + ndy * lastDy < 0)
                {
                    ndx = -ndx;
                    ndy = -ndy;
                }
            }

            if (step > 0)
            {
                ndx = curvature * ndx + (1.0 - curvature) * lastDx;
                ndy = curvature * ndy + (1.0 - curvature) * lastDy;
                double nlen = Math.Sqrt(ndx * ndx + ndy * ndy);
                if (nlen > 1e-6) { ndx /= nlen; ndy /= nlen; }
            }

            double nx = Math.Clamp(x + ndx * stepLen, 0, width - 1);
            double ny = Math.Clamp(y + ndy * stepLen, 0, height - 1);
            if (Math.Abs(nx - x) < 0.25 && Math.Abs(ny - y) < 0.25) break;

            int nix = (int)Math.Round(nx);
            int niy = (int)Math.Round(ny);
            int nbi = (niy * width + nix) * 3;

            double refToStroke = ColorDist(rgb[nbi], rgb[nbi + 1], rgb[nbi + 2], sr, sg, sb);
            if (step >= 1 && refToStroke > colorTolerance) break;

            double refToCanvas = PixelDiff(rgb, canvas, nbi);
            if (step >= 2 && refToCanvas < refToStroke) break;

            pts.Add(new PointD(nx, ny));
            x = nx; y = ny;
            lastDx = ndx; lastDy = ndy;
        }

        return pts;
    }

    private static void CompositeStroke(byte[] canvas, int width, int height, PaintStroke stroke)
    {
        double r = Math.Max(0.8, stroke.Radius);
        double r2 = r * r;
        double alpha = Math.Clamp(stroke.Opacity, 0.05, 1.0);
        double invAlpha = 1.0 - alpha;
        int ri = (int)Math.Ceiling(r);
        double stampSpacing = Math.Max(0.9, r * 0.55);

        for (int s = 0; s < stroke.Points.Count - 1; s++)
        {
            var p0 = stroke.Points[s];
            var p1 = stroke.Points[s + 1];
            double segLen = Math.Sqrt((p1.X - p0.X) * (p1.X - p0.X) + (p1.Y - p0.Y) * (p1.Y - p0.Y));
            int steps = Math.Max(1, (int)Math.Ceiling(segLen / stampSpacing));

            for (int t = 0; t <= steps; t++)
            {
                double u = (double)t / steps;
                double cx = p0.X + (p1.X - p0.X) * u;
                double cy = p0.Y + (p1.Y - p0.Y) * u;
                int minX = Math.Max(0, (int)Math.Floor(cx) - ri);
                int maxX = Math.Min(width - 1, (int)Math.Ceiling(cx) + ri);
                int minY = Math.Max(0, (int)Math.Floor(cy) - ri);
                int maxY = Math.Min(height - 1, (int)Math.Ceiling(cy) + ri);

                for (int y = minY; y <= maxY; y++)
                {
                    double dy = y - cy;
                    double dy2 = dy * dy;
                    int row = y * width;
                    for (int x = minX; x <= maxX; x++)
                    {
                        double dx = x - cx;
                        if (dx * dx + dy2 > r2) continue;
                        int bi = (row + x) * 3;
                        canvas[bi] = (byte)(stroke.R * alpha + canvas[bi] * invAlpha);
                        canvas[bi + 1] = (byte)(stroke.G * alpha + canvas[bi + 1] * invAlpha);
                        canvas[bi + 2] = (byte)(stroke.B * alpha + canvas[bi + 2] * invAlpha);
                    }
                }
            }
        }
    }

    private static (byte R, byte G, byte B)[] BuildPalette(byte[] rgb, int pixelCount, int k, Random rng)
    {
        int stride = Math.Max(1, pixelCount / 1600);
        var samples = new List<(byte R, byte G, byte B)>(Math.Min(pixelCount, 1600));
        for (int i = 0; i < pixelCount; i += stride)
        {
            int bi = i * 3;
            samples.Add((rgb[bi], rgb[bi + 1], rgb[bi + 2]));
        }
        if (samples.Count <= k) return samples.ToArray();

        // Deterministic evenly-spaced + jittered k-means++ seeding.
        var centers = new (double R, double G, double B)[k];
        var first = samples[rng.Next(samples.Count)];
        centers[0] = (first.R, first.G, first.B);
        var minDist = new double[samples.Count];

        for (int c = 1; c < k; c++)
        {
            double bestD = -1;
            int bestIdx = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                var p = samples[i];
                double d = DistSq(p.R, p.G, p.B, centers[c - 1].R, centers[c - 1].G, centers[c - 1].B);
                if (c == 1 || d < minDist[i]) minDist[i] = d;
                if (minDist[i] > bestD) { bestD = minDist[i]; bestIdx = i; }
            }
            var chosen = samples[bestIdx];
            centers[c] = (chosen.R, chosen.G, chosen.B);
        }

        var sumR = new double[k];
        var sumG = new double[k];
        var sumB = new double[k];
        var cnt = new int[k];

        for (int iter = 0; iter < 8; iter++)
        {
            Array.Clear(sumR); Array.Clear(sumG); Array.Clear(sumB); Array.Clear(cnt);
            foreach (var p in samples)
            {
                int best = 0;
                double bd = double.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    double d = DistSq(p.R, p.G, p.B, centers[c].R, centers[c].G, centers[c].B);
                    if (d < bd) { bd = d; best = c; }
                }
                sumR[best] += p.R; sumG[best] += p.G; sumB[best] += p.B; cnt[best]++;
            }
            for (int c = 0; c < k; c++)
            {
                if (cnt[c] == 0) continue;
                centers[c] = (sumR[c] / cnt[c], sumG[c] / cnt[c], sumB[c] / cnt[c]);
            }
        }

        return centers
            .Select(c => ((byte)Math.Clamp(Math.Round(c.R), 0, 255), (byte)Math.Clamp(Math.Round(c.G), 0, 255), (byte)Math.Clamp(Math.Round(c.B), 0, 255)))
            .ToArray();
    }

    private static (byte R, byte G, byte B) NearestColor((byte R, byte G, byte B)[] palette, byte r, byte g, byte b)
    {
        int best = 0;
        double bd = double.MaxValue;
        for (int i = 0; i < palette.Length; i++)
        {
            double d = DistSq(r, g, b, palette[i].R, palette[i].G, palette[i].B);
            if (d < bd) { bd = d; best = i; }
        }
        return palette[best];
    }

    private static double MeanRgbError(byte[] rgb, byte[] canvas, int pixelCount)
    {
        double total = 0;
        for (int i = 0; i < pixelCount * 3; i += 3)
            total += PixelDiff(rgb, canvas, i);
        return total / Math.Max(1, pixelCount);
    }

    private static double PixelDiff(byte[] a, byte[] b, int bi)
    {
        double dr = a[bi] - b[bi];
        double dg = a[bi + 1] - b[bi + 1];
        double db = a[bi + 2] - b[bi + 2];
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    private static double ColorDist(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
    {
        double dr = r1 - r2, dg = g1 - g2, db = b1 - b2;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    private static double DistSq(double r1, double g1, double b1, double r2, double g2, double b2)
    {
        double dr = r1 - r2, dg = g1 - g2, db = b1 - b2;
        return dr * dr + dg * dg + db * db;
    }

    /// <summary>Exports a <see cref="BrushstrokePlan"/> as a standalone smooth-curve vector SVG.</summary>
    public static string ExportSvg(BrushstrokePlan plan)
    {
        var sb = new StringBuilder(plan.Strokes.Count * 120 + 256);
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {plan.Width} {plan.Height}\" width=\"{plan.Width}\" height=\"{plan.Height}\">"));
        sb.AppendLine($"  <rect width=\"100%\" height=\"100%\" fill=\"{plan.BackgroundHex}\" />");

        foreach (var st in plan.Strokes)
        {
            if (st.Points.Count < 2) continue;
            var d = new StringBuilder();
            d.Append(string.Create(CultureInfo.InvariantCulture, $"M {st.Points[0].X:0.#} {st.Points[0].Y:0.#}"));
            if (st.Points.Count == 2)
            {
                d.Append(string.Create(CultureInfo.InvariantCulture, $" L {st.Points[1].X:0.#} {st.Points[1].Y:0.#}"));
            }
            else
            {
                for (int i = 1; i < st.Points.Count - 1; i++)
                {
                    var cur = st.Points[i];
                    var next = st.Points[i + 1];
                    double mx = (cur.X + next.X) * 0.5;
                    double my = (cur.Y + next.Y) * 0.5;
                    d.Append(string.Create(CultureInfo.InvariantCulture, $" Q {cur.X:0.#} {cur.Y:0.#} {mx:0.#} {my:0.#}"));
                }
                var last = st.Points[^1];
                d.Append(string.Create(CultureInfo.InvariantCulture, $" L {last.X:0.#} {last.Y:0.#}"));
            }

            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  <path d=\"{d}\" fill=\"none\" stroke=\"{st.ColorHex}\" stroke-width=\"{Math.Max(1.0, st.Radius * 2.0):0.#}\" stroke-opacity=\"{Math.Clamp(st.Opacity, 0.05, 1.0):0.##}\" stroke-linecap=\"round\" stroke-linejoin=\"round\" />"));
        }

        sb.AppendLine("</svg>");
        return sb.ToString();
    }
}
