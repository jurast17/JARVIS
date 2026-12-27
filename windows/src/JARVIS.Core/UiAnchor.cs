using System.Numerics;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public enum UiAnchorTier
{
    None = 0,
    T1AutomationId = 1,
    T2ParentLandmarkRole = 2,
    T3RelativeRect = 3,
    T4VisualPatch = 4,
}

/// <summary>
/// Multi-anchor resilient UI control signature surviving app updates, window resizes, and EN↔UA localization switches.
/// </summary>
public sealed record UiAnchor(
    string AutomationId = "",
    string ControlType = "",
    string Name = "",
    string ParentLandmark = "",
    double RelX = 0,
    double RelY = 0,
    double RelW = 0,
    double RelH = 0,
    string? Patch16x16Base64 = null)
{
    public bool HasPatch => !string.IsNullOrEmpty(Patch16x16Base64);

    public bool HasRelativeRect =>
        double.IsFinite(RelX) && double.IsFinite(RelY)
        && double.IsFinite(RelW) && double.IsFinite(RelH)
        && RelW > 0 && RelH > 0
        && RelX >= 0 && RelX <= 1 && RelY >= 0 && RelY <= 1;

    public byte[]? DecodePatch()
    {
        if (string.IsNullOrWhiteSpace(Patch16x16Base64)) return null;
        try
        {
            var bytes = Convert.FromBase64String(Patch16x16Base64);
            return bytes.Length == UiAnchorMatcher.PatchLength ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string EncodePatch(ReadOnlySpan<byte> patch16x16)
    {
        if (patch16x16.Length != UiAnchorMatcher.PatchLength)
            throw new ArgumentException($"Patch must be exactly {UiAnchorMatcher.PatchLength} bytes (16x16 grayscale).", nameof(patch16x16));
        return Convert.ToBase64String(patch16x16);
    }

    /// <summary>Projects relative coordinates back into physical window coordinates.</summary>
    public RectD ProjectToWindow(RectD windowRect) =>
        new(
            windowRect.X + RelX * windowRect.Width,
            windowRect.Y + RelY * windowRect.Height,
            RelW * windowRect.Width,
            RelH * windowRect.Height);

    /// <summary>Computes normalized [0..1] relative coordinates of an element inside its host window.</summary>
    public static (double RelX, double RelY, double RelW, double RelH) NormalizeRect(RectD elementRect, RectD windowRect)
    {
        if (windowRect.Width <= 0 || windowRect.Height <= 0) return (0, 0, 0, 0);
        var rx = Math.Clamp((elementRect.X - windowRect.X) / windowRect.Width, 0.0, 1.0);
        var ry = Math.Clamp((elementRect.Y - windowRect.Y) / windowRect.Height, 0.0, 1.0);
        var rw = Math.Clamp(elementRect.Width / windowRect.Width, 0.0, 1.0);
        var rh = Math.Clamp(elementRect.Height / windowRect.Height, 0.0, 1.0);
        return (rx, ry, rw, rh);
    }
}

public sealed record UiAnchorCandidate(
    int Index,
    string AutomationId,
    string ControlType,
    string Name,
    string ParentLandmark,
    RectD Rect,
    double RelX = 0,
    double RelY = 0,
    double RelW = 0,
    double RelH = 0,
    byte[]? Patch16x16 = null);

public sealed record UiAnchorMatch(
    int CandidateIndex,
    UiAnchorTier Tier,
    double Score,
    RectD Rect,
    string Reason);

/// <summary>
/// Self-healing T1–T4 anchor resolver with SIMD-accelerated (<see cref="Vector{T}"/>) normalized cross-correlation
/// for 16×16 grayscale visual patches.
/// </summary>
public static class UiAnchorMatcher
{
    public const int PatchSize = 16;
    public const int PatchLength = PatchSize * PatchSize; // 256
    public const double DefaultNccThreshold = 0.78;

    private static readonly Regex TokenRx = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Computes zero-mean normalized cross-correlation (ZNCC in [-1, 1]) between two equal-length grayscale spans
    /// using hardware-accelerated <see cref="Vector{T}"/> SIMD instructions. Returns 0 for empty/mismatched/flat spans.
    /// </summary>
    public static double NormalizedCrossCorrelation(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int n = a.Length;
        if (n == 0 || n != b.Length) return 0.0;

        Span<float> fa = n <= 1024 ? stackalloc float[n] : new float[n];
        Span<float> fb = n <= 1024 ? stackalloc float[n] : new float[n];

        for (int i = 0; i < n; i++)
        {
            fa[i] = a[i];
            fb[i] = b[i];
        }

        int width = Vector<float>.Count;
        var vSumA = Vector<float>.Zero;
        var vSumB = Vector<float>.Zero;
        int idx = 0;
        for (; idx <= n - width; idx += width)
        {
            vSumA += new Vector<float>(fa.Slice(idx, width));
            vSumB += new Vector<float>(fb.Slice(idx, width));
        }

        double sumA = Vector.Sum(vSumA);
        double sumB = Vector.Sum(vSumB);
        for (; idx < n; idx++)
        {
            sumA += fa[idx];
            sumB += fb[idx];
        }

        float meanA = (float)(sumA / n);
        float meanB = (float)(sumB / n);
        var vMeanA = new Vector<float>(meanA);
        var vMeanB = new Vector<float>(meanB);

        var vDot = Vector<float>.Zero;
        var vSqA = Vector<float>.Zero;
        var vSqB = Vector<float>.Zero;
        idx = 0;
        for (; idx <= n - width; idx += width)
        {
            var da = new Vector<float>(fa.Slice(idx, width)) - vMeanA;
            var db = new Vector<float>(fb.Slice(idx, width)) - vMeanB;
            vDot += da * db;
            vSqA += da * da;
            vSqB += db * db;
        }

        double dot = Vector.Sum(vDot);
        double sqA = Vector.Sum(vSqA);
        double sqB = Vector.Sum(vSqB);
        for (; idx < n; idx++)
        {
            double da = fa[idx] - meanA;
            double db = fb[idx] - meanB;
            dot += da * db;
            sqA += da * da;
            sqB += db * db;
        }

        if (sqA < 1e-6 || sqB < 1e-6) return 0.0;
        return Math.Clamp(dot / Math.Sqrt(sqA * sqB), -1.0, 1.0);
    }

    /// <summary>
    /// Tiered self-healing match: T1 AutomationId -> T2 ParentLandmark+ControlType -> T3 RelRect -> T4 16×16 Patch NCC (&gt;= threshold).
    /// </summary>
    public static UiAnchorMatch? MatchBest(
        UiAnchor anchor,
        IReadOnlyList<UiAnchorCandidate> candidates,
        RectD? windowRect = null,
        double nccThreshold = DefaultNccThreshold)
    {
        if (anchor is null || candidates is null || candidates.Count == 0) return null;

        // T1: Exact AutomationId match (tie-break by ControlType, Name similarity, and RelRect closeness).
        if (!string.IsNullOrWhiteSpace(anchor.AutomationId))
        {
            UiAnchorCandidate? best = null;
            double bestScore = -1.0;
            foreach (var c in candidates)
            {
                if (!string.Equals(c.AutomationId, anchor.AutomationId, StringComparison.OrdinalIgnoreCase))
                    continue;
                double s = 0.95;
                if (RoleMatches(anchor.ControlType, c.ControlType)) s += 0.02;
                s += 0.02 * TokenSimilarity(anchor.Name, c.Name);
                s += 0.01 * RelativeProximity(anchor, c, windowRect);
                if (s > bestScore) { bestScore = s; best = c; }
            }
            if (best is not null)
                return new UiAnchorMatch(best.Index, UiAnchorTier.T1AutomationId, Math.Min(1.0, bestScore), best.Rect, $"T1 AutomationId '{anchor.AutomationId}'");
        }

        // T2: ParentLandmark + ControlType (survives localization and AutomationId churn).
        if (!string.IsNullOrWhiteSpace(anchor.ParentLandmark) && !string.IsNullOrWhiteSpace(anchor.ControlType))
        {
            UiAnchorCandidate? best = null;
            double bestScore = -1.0;
            foreach (var c in candidates)
            {
                if (!RoleMatches(anchor.ControlType, c.ControlType)) continue;
                double parentSim = ParentSimilarity(anchor.ParentLandmark, c.ParentLandmark);
                if (parentSim < 0.70) continue;

                double nameSim = TokenSimilarity(anchor.Name, c.Name);
                double posSim = RelativeProximity(anchor, c, windowRect);
                double s = 0.70 + 0.12 * parentSim + 0.07 * nameSim + 0.05 * posSim;
                if (s > bestScore) { bestScore = s; best = c; }
            }
            if (best is not null && bestScore >= 0.78)
                return new UiAnchorMatch(best.Index, UiAnchorTier.T2ParentLandmarkRole, Math.Min(0.94, bestScore), best.Rect, $"T2 ParentLandmark '{anchor.ParentLandmark}' + '{anchor.ControlType}'");
        }

        // T3: Relative window geometry (RelX, RelY, RelW, RelH) with optional ControlType agreement.
        if (anchor.HasRelativeRect)
        {
            UiAnchorCandidate? best = null;
            double bestScore = -1.0;
            foreach (var c in candidates)
            {
                bool roleKnown = !string.IsNullOrWhiteSpace(anchor.ControlType) && !string.IsNullOrWhiteSpace(c.ControlType);
                bool roleOk = !roleKnown || RoleMatches(anchor.ControlType, c.ControlType);
                var (rx, ry, rw, rh) = ResolveRelativeRect(c, windowRect);
                if (rw <= 0 || rh <= 0) continue;

                double iou = RectIoU(anchor.RelX, anchor.RelY, anchor.RelW, anchor.RelH, rx, ry, rw, rh);
                double cxA = anchor.RelX + anchor.RelW * 0.5;
                double cyA = anchor.RelY + anchor.RelH * 0.5;
                double cxC = rx + rw * 0.5;
                double cyC = ry + rh * 0.5;
                double dist = double.Hypot(cxA - cxC, cyA - cyC);

                if (dist > 0.08 && iou < 0.35) continue;
                if (!roleOk && iou < 0.60) continue;

                double prox = Math.Clamp(1.0 - dist / 0.12, 0.0, 1.0);
                double s = 0.55 + 0.20 * Math.Max(iou, prox) + (roleOk ? 0.08 : 0.0) + 0.05 * TokenSimilarity(anchor.Name, c.Name);
                if (s > bestScore) { bestScore = s; best = c; }
            }
            if (best is not null && bestScore >= 0.65)
                return new UiAnchorMatch(best.Index, UiAnchorTier.T3RelativeRect, Math.Min(0.88, bestScore), best.Rect, "T3 RelativeRect proximity");
        }

        // T4: 16×16 grayscale visual patch NCC >= threshold.
        if (anchor.DecodePatch() is { } template)
        {
            UiAnchorCandidate? best = null;
            double bestNcc = nccThreshold;
            foreach (var c in candidates)
            {
                if (c.Patch16x16 is null || c.Patch16x16.Length != PatchLength) continue;
                double ncc = NormalizedCrossCorrelation(template, c.Patch16x16);
                if (best is null ? ncc >= bestNcc : ncc > bestNcc)
                {
                    bestNcc = ncc;
                    best = c;
                }
            }
            if (best is not null)
                return new UiAnchorMatch(best.Index, UiAnchorTier.T4VisualPatch, bestNcc, best.Rect, $"T4 VisualPatch NCC={bestNcc:F2}");
        }

        return null;
    }

    /// <summary>
    /// Searches a grayscale image region for the best 16×16 patch match above <paramref name="nccThreshold"/>
    /// using coarse stride search followed by 1px local refinement. Returns top-left offset in search coordinates.
    /// </summary>
    public static (int BestX, int BestY, double Score)? FindBestPatchOffset(
        ReadOnlySpan<byte> template16x16,
        ReadOnlySpan<byte> searchGray,
        int searchWidth,
        int searchHeight,
        int stride = 2,
        double nccThreshold = DefaultNccThreshold)
    {
        if (template16x16.Length != PatchLength) return null;
        if (searchWidth < PatchSize || searchHeight < PatchSize) return null;
        if (searchGray.Length < searchWidth * searchHeight) return null;

        stride = Math.Clamp(stride, 1, 8);
        int maxX = searchWidth - PatchSize;
        int maxY = searchHeight - PatchSize;

        Span<byte> crop = stackalloc byte[PatchLength];
        int bestX = -1, bestY = -1;
        double bestScore = double.NegativeInfinity;

        for (int y = 0; y <= maxY; y += stride)
        {
            for (int x = 0; x <= maxX; x += stride)
            {
                Extract16x16(searchGray, searchWidth, x, y, crop);
                double ncc = NormalizedCrossCorrelation(template16x16, crop);
                if (ncc > bestScore)
                {
                    bestScore = ncc;
                    bestX = x;
                    bestY = y;
                }
            }
        }

        if (bestX < 0) return null;

        // 1-pixel fine refinement around coarse peak.
        if (stride > 1)
        {
            int x0 = Math.Max(0, bestX - stride);
            int x1 = Math.Min(maxX, bestX + stride);
            int y0 = Math.Max(0, bestY - stride);
            int y1 = Math.Min(maxY, bestY + stride);
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    Extract16x16(searchGray, searchWidth, x, y, crop);
                    double ncc = NormalizedCrossCorrelation(template16x16, crop);
                    if (ncc > bestScore)
                    {
                        bestScore = ncc;
                        bestX = x;
                        bestY = y;
                    }
                }
            }

            // If coarse stride missed a sharp high-frequency peak, fall back to exhaustive 1px scan (still <0.2ms with SIMD).
            if (bestScore < nccThreshold)
            {
                for (int y = 0; y <= maxY; y++)
                {
                    for (int x = 0; x <= maxX; x++)
                    {
                        if (x % stride == 0 && y % stride == 0) continue;
                        Extract16x16(searchGray, searchWidth, x, y, crop);
                        double ncc = NormalizedCrossCorrelation(template16x16, crop);
                        if (ncc > bestScore)
                        {
                            bestScore = ncc;
                            bestX = x;
                            bestY = y;
                        }
                    }
                }
            }
        }

        return bestScore >= nccThreshold ? (bestX, bestY, bestScore) : null;
    }

    /// <summary>Downsamples an arbitrary grayscale crop into a normalized 16×16 (256-byte) patch via area averaging.</summary>
    public static byte[] DownsampleGrayTo16x16(ReadOnlySpan<byte> gray, int width, int height)
    {
        var patch = new byte[PatchLength];
        if (width <= 0 || height <= 0 || gray.Length < width * height) return patch;

        for (int py = 0; py < PatchSize; py++)
        {
            int y0 = (py * height) / PatchSize;
            int y1 = Math.Max(y0 + 1, ((py + 1) * height) / PatchSize);
            y1 = Math.Min(y1, height);

            for (int px = 0; px < PatchSize; px++)
            {
                int x0 = (px * width) / PatchSize;
                int x1 = Math.Max(x0 + 1, ((px + 1) * width) / PatchSize);
                x1 = Math.Min(x1, width);

                int sum = 0, count = 0;
                for (int y = y0; y < y1; y++)
                {
                    int row = y * width;
                    for (int x = x0; x < x1; x++)
                    {
                        sum += gray[row + x];
                        count++;
                    }
                }
                patch[py * PatchSize + px] = count > 0 ? (byte)(sum / count) : (byte)0;
            }
        }
        return patch;
    }

    private static void Extract16x16(ReadOnlySpan<byte> img, int imgWidth, int x, int y, Span<byte> dst)
    {
        for (int row = 0; row < PatchSize; row++)
            img.Slice((y + row) * imgWidth + x, PatchSize).CopyTo(dst.Slice(row * PatchSize, PatchSize));
    }

    private static (double RelX, double RelY, double RelW, double RelH) ResolveRelativeRect(UiAnchorCandidate c, RectD? windowRect)
    {
        if (c.RelW > 0 && c.RelH > 0)
            return (c.RelX, c.RelY, c.RelW, c.RelH);
        if (windowRect is { } wr && wr.Width > 0 && wr.Height > 0 && c.Rect.Width > 0 && c.Rect.Height > 0)
            return UiAnchor.NormalizeRect(c.Rect, wr);
        return (0, 0, 0, 0);
    }

    private static double RelativeProximity(UiAnchor a, UiAnchorCandidate c, RectD? windowRect)
    {
        if (!a.HasRelativeRect) return 0.5;
        var (rx, ry, rw, rh) = ResolveRelativeRect(c, windowRect);
        if (rw <= 0 || rh <= 0) return 0.5;
        double dist = double.Hypot((a.RelX + a.RelW * 0.5) - (rx + rw * 0.5), (a.RelY + a.RelH * 0.5) - (ry + rh * 0.5));
        return Math.Clamp(1.0 - dist * 2.5, 0.0, 1.0);
    }

    private static bool RoleMatches(string? a, string? b)
    {
        var na = (a ?? "").Trim().ToLowerInvariant();
        var nb = (b ?? "").Trim().ToLowerInvariant();
        if (na.Length == 0 || nb.Length == 0) return false;
        if (na == nb) return true;
        // Map common UIA ControlType aliases cleanly (e.g., "Edit" <-> "field", "Hyperlink" <-> "link").
        static string Canon(string r) => r switch
        {
            "edit" or "textbox" or "document" => "field",
            "hyperlink" => "link",
            "menuitem" => "menu",
            "tabitem" => "tab",
            "listitem" or "treeitem" or "dataitem" => "row",
            _ => r,
        };
        return Canon(na) == Canon(nb);
    }

    private static double ParentSimilarity(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return 0.0;
        if (string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase)) return 1.0;
        return TokenSimilarity(a, b);
    }

    private static double TokenSimilarity(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return 0.0;
        if (string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase)) return 1.0;
        var ta = TokenRx.Matches(a.ToLowerInvariant()).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var tb = TokenRx.Matches(b.ToLowerInvariant()).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        if (ta.Count == 0 || tb.Count == 0) return 0.0;
        int inter = ta.Count(tb.Contains);
        return (double)inter / (ta.Count + tb.Count - inter);
    }

    private static double RectIoU(double x1, double y1, double w1, double h1, double x2, double y2, double w2, double h2)
    {
        double ix1 = Math.Max(x1, x2);
        double iy1 = Math.Max(y1, y2);
        double ix2 = Math.Min(x1 + w1, x2 + w2);
        double iy2 = Math.Min(y1 + h1, y2 + h2);
        double iw = Math.Max(0.0, ix2 - ix1);
        double ih = Math.Max(0.0, iy2 - iy1);
        double inter = iw * ih;
        double union = w1 * h1 + w2 * h2 - inter;
        return union > 1e-9 ? inter / union : 0.0;
    }
}
