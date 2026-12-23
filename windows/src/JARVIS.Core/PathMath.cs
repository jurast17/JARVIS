namespace JARVIS.Core;

/// <summary>Continuous path resampling helpers for polylines and centripetal Catmull-Rom curves.</summary>
public static class PathMath
{
    private const double MinSpacing = 0.25;

    /// <summary>
    /// Linearly resamples a multi-point polyline at approximately <paramref name="spacingPx"/> intervals.
    /// Always preserves the first and last point and safely handles 0, 1, or 2+ points.
    /// </summary>
    public static List<PointD> SamplePolyline(IReadOnlyList<PointD> points, double spacingPx = 3.5)
    {
        if (points is null || points.Count == 0) return new List<PointD>();
        if (points.Count == 1) return new List<PointD> { points[0] };

        var spacing = NormalizeSpacing(spacingPx);
        var result = new List<PointD> { points[0] };
        for (int i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) continue;

            var steps = Math.Max(1, (int)Math.Ceiling(len / spacing));
            for (int s = 1; s <= steps; s++)
            {
                if (s == steps) result.Add(b);
                else
                {
                    var t = (double)s / steps;
                    result.Add(new PointD(a.X + dx * t, a.Y + dy * t));
                }
            }
        }

        if (result.Count == 1) result.Add(points[^1]);
        return result;
    }

    /// <summary>
    /// Evaluates a centripetal Catmull-Rom spline (alpha = 0.5) with reflected virtual endpoints
    /// and resamples it by arc length at approximately <paramref name="spacingPx"/> intervals.
    /// Falls back to <see cref="SamplePolyline"/> when fewer than 3 distinct control points exist.
    /// </summary>
    public static List<PointD> SampleCatmullRom(IReadOnlyList<PointD> points, double spacingPx = 3.5)
    {
        if (points is null || points.Count <= 2) return SamplePolyline(points ?? Array.Empty<PointD>(), spacingPx);

        var spacing = NormalizeSpacing(spacingPx);
        var dedup = new List<PointD>(points.Count) { points[0] };
        for (int i = 1; i < points.Count; i++)
        {
            if (Dist(dedup[^1], points[i]) >= 1e-6) dedup.Add(points[i]);
        }

        if (dedup.Count <= 2) return SamplePolyline(points, spacing);

        int n = dedup.Count;
        var ctrl = new PointD[n + 2];
        ctrl[0] = new PointD(2 * dedup[0].X - dedup[1].X, 2 * dedup[0].Y - dedup[1].Y);
        for (int i = 0; i < n; i++) ctrl[i + 1] = dedup[i];
        ctrl[n + 1] = new PointD(2 * dedup[n - 1].X - dedup[n - 2].X, 2 * dedup[n - 1].Y - dedup[n - 2].Y);

        var dense = new List<PointD> { dedup[0] };
        var fineStep = Math.Min(spacing, 2.0);
        for (int i = 0; i < n - 1; i++)
        {
            var p0 = ctrl[i];
            var p1 = ctrl[i + 1];
            var p2 = ctrl[i + 2];
            var p3 = ctrl[i + 3];

            var chord = Dist(p1, p2);
            var subSteps = Math.Clamp((int)Math.Ceiling(chord / fineStep) * 2, 8, 256);

            double t0 = 0.0;
            double t1 = t0 + Math.Max(1e-6, Math.Sqrt(Dist(p0, p1)));
            double t2 = t1 + Math.Max(1e-6, Math.Sqrt(chord));
            double t3 = t2 + Math.Max(1e-6, Math.Sqrt(Dist(p2, p3)));

            for (int s = 1; s <= subSteps; s++)
            {
                if (s == subSteps) dense.Add(p2);
                else
                {
                    var t = t1 + (t2 - t1) * s / subSteps;
                    dense.Add(EvalCatmullRom(p0, p1, p2, p3, t0, t1, t2, t3, t));
                }
            }
        }

        return ResampleByArcLength(dense, dedup[0], dedup[^1], spacing);
    }

    private static PointD EvalCatmullRom(PointD p0, PointD p1, PointD p2, PointD p3,
                                         double t0, double t1, double t2, double t3, double t)
    {
        var a1 = Lerp(p0, p1, (t - t0) / (t1 - t0));
        var a2 = Lerp(p1, p2, (t - t1) / (t2 - t1));
        var a3 = Lerp(p2, p3, (t - t2) / (t3 - t2));
        var b1 = Lerp(a1, a2, (t - t0) / (t2 - t0));
        var b2 = Lerp(a2, a3, (t - t1) / (t3 - t1));
        return Lerp(b1, b2, (t - t1) / (t2 - t1));
    }

    private static List<PointD> ResampleByArcLength(List<PointD> dense, PointD first, PointD last, double spacing)
    {
        int m = dense.Count;
        var cum = new double[m];
        for (int i = 1; i < m; i++) cum[i] = cum[i - 1] + Dist(dense[i - 1], dense[i]);

        var total = cum[m - 1];
        if (total < 1e-9) return new List<PointD> { first, last };

        var segments = Math.Max(1, (int)Math.Ceiling(total / spacing));
        var step = total / segments;
        var result = new List<PointD>(segments + 1) { first };

        int idx = 1;
        for (int k = 1; k < segments; k++)
        {
            var target = k * step;
            while (idx < m - 1 && cum[idx] < target) idx++;
            var segLen = cum[idx] - cum[idx - 1];
            var u = segLen > 1e-12 ? (target - cum[idx - 1]) / segLen : 0.0;
            result.Add(Lerp(dense[idx - 1], dense[idx], Math.Clamp(u, 0.0, 1.0)));
        }

        result.Add(last);
        return result;
    }

    private static double NormalizeSpacing(double spacingPx) =>
        double.IsFinite(spacingPx) && spacingPx > 0 ? Math.Max(MinSpacing, spacingPx) : 3.5;

    private static double Dist(PointD a, PointD b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static PointD Lerp(PointD a, PointD b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
}
