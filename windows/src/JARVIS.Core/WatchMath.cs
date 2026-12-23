namespace JARVIS.Core;

/// <summary>Difference metrics between two downscaled grayscale window thumbnails.</summary>
public sealed record FrameChange(double MeanDelta, double ChangedFraction);

/// <summary>
/// Spatial 8x6 tile-grid difference metrics between two 64x36 grayscale thumbnails.
/// Captures both localized corner motion and uniform global auto-exposure/lighting flicker.
/// </summary>
public sealed record TileChange(
    double GlobalMeanDelta,
    double ChangedFraction,
    double MaxTileDelta,
    int ActiveTiles,
    bool LooksLikeGlobalFlicker);

/// <summary>
/// Lightweight local pixel-diff helper for Watch Mode.
/// Zero cloud calls occur while a watched window remains visually static.
/// </summary>
public static class WatchMath
{
    public const int ThumbWidth = 64;
    public const int ThumbHeight = 36;
    public const int TileCols = 8;
    public const int TileRows = 6;
    public const int TileWidth = ThumbWidth / TileCols;
    public const int TileHeight = ThumbHeight / TileRows;
    public const byte PixelDeltaCutoff = 16;
    public const double DefaultMeanThreshold = 0.028;
    public const double DefaultFractionThreshold = 0.045;
    public const double DefaultMaxTileThreshold = 0.075;
    public const double DefaultActiveTileDelta = 0.05;
    public const int DefaultActiveTilesThreshold = 2;

    private const double FlickerMinMeanShift = 0.015;
    private const double FlickerTileMajority = 0.80;

    public static FrameChange Compare(ReadOnlySpan<byte> prev, ReadOnlySpan<byte> curr)
    {
        if (prev.Length == 0 || prev.Length != curr.Length)
            return new FrameChange(0, 0);

        long totalDelta = 0;
        int changedPixels = 0;
        for (int i = 0; i < prev.Length; i++)
        {
            var d = Math.Abs(curr[i] - prev[i]);
            totalDelta += d;
            if (d >= PixelDeltaCutoff) changedPixels++;
        }
        var mean = totalDelta / (255.0 * prev.Length);
        var frac = (double)changedPixels / prev.Length;
        return new FrameChange(mean, frac);
    }

    public static bool Significant(
        FrameChange change,
        double meanThreshold = DefaultMeanThreshold,
        double fractionThreshold = DefaultFractionThreshold) =>
        change.MeanDelta >= meanThreshold || change.ChangedFraction >= fractionThreshold;

    /// <summary>
    /// Compares two 64x36 grayscale thumbnails across an 8x6 tile grid (48 tiles of 8x6 pixels).
    /// Detects localized changes (e.g. hand gestures, progress bars, toast alerts) while identifying
    /// uniform global exposure/lighting flicker so auto-exposure shifts do not spam Gemini.
    /// </summary>
    public static TileChange CompareTiles(ReadOnlySpan<byte> prev, ReadOnlySpan<byte> curr)
    {
        if (prev.Length == 0 || prev.Length != curr.Length)
            return new TileChange(0, 0, 0, 0, false);

        const int expectedLength = ThumbWidth * ThumbHeight;
        if (prev.Length != expectedLength)
        {
            var fallback = Compare(prev, curr);
            return new TileChange(
                fallback.MeanDelta,
                fallback.ChangedFraction,
                fallback.MeanDelta,
                fallback.MeanDelta >= DefaultActiveTileDelta ? 1 : 0,
                false);
        }

        const int tileCount = TileCols * TileRows;
        const int tilePixels = TileWidth * TileHeight;
        const double tileNorm = 255.0 * tilePixels;

        Span<double> tileSigned = stackalloc double[tileCount];

        long globalAbsSum = 0;
        int changedPixels = 0;
        double maxTileDelta = 0;
        int activeTiles = 0;
        double signedSumAllTiles = 0;

        for (int tr = 0; tr < TileRows; tr++)
        {
            int yStart = tr * TileHeight;
            for (int tc = 0; tc < TileCols; tc++)
            {
                int xStart = tc * TileWidth;
                int tileAbsSum = 0;
                int tileSignedSum = 0;

                for (int dy = 0; dy < TileHeight; dy++)
                {
                    int rowOffset = (yStart + dy) * ThumbWidth + xStart;
                    for (int dx = 0; dx < TileWidth; dx++)
                    {
                        int idx = rowOffset + dx;
                        int signed = curr[idx] - prev[idx];
                        int abs = Math.Abs(signed);
                        tileAbsSum += abs;
                        tileSignedSum += signed;
                        if (abs >= PixelDeltaCutoff) changedPixels++;
                    }
                }

                globalAbsSum += tileAbsSum;
                double meanAbs = tileAbsSum / tileNorm;
                double meanSigned = tileSignedSum / tileNorm;

                tileSigned[tr * TileCols + tc] = meanSigned;
                signedSumAllTiles += meanSigned;

                if (meanAbs > maxTileDelta) maxTileDelta = meanAbs;
                if (meanAbs >= DefaultActiveTileDelta) activeTiles++;
            }
        }

        double globalMeanDelta = globalAbsSum / (255.0 * expectedLength);
        double changedFraction = (double)changedPixels / expectedLength;

        double avgSignedShift = signedSumAllTiles / tileCount;
        double absAvgSigned = Math.Abs(avgSignedShift);
        bool looksLikeGlobalFlicker = false;

        if (absAvgSigned >= FlickerMinMeanShift)
        {
            double shiftTolerance = Math.Max(0.025, absAvgSigned * 0.35);
            int matchingTiles = 0;
            double varianceSum = 0;

            for (int i = 0; i < tileCount; i++)
            {
                double s = tileSigned[i];
                double diffFromMean = s - avgSignedShift;
                varianceSum += diffFromMean * diffFromMean;

                bool sameDirection = (avgSignedShift > 0 && s > 0) || (avgSignedShift < 0 && s < 0);
                if (sameDirection && Math.Abs(diffFromMean) <= shiftTolerance)
                    matchingTiles++;
            }

            double matchingFraction = (double)matchingTiles / tileCount;
            double spatialStdDev = Math.Sqrt(varianceSum / tileCount);
            double maxAllowedStdDev = Math.Max(0.025, absAvgSigned * 0.45);
            double cancellation = globalMeanDelta - absAvgSigned;
            double maxAllowedCancellation = Math.Max(0.02, absAvgSigned * 0.35);
            double maxAllowedTilePeak = absAvgSigned + Math.Max(0.04, absAvgSigned * 0.55);

            looksLikeGlobalFlicker =
                matchingFraction > FlickerTileMajority &&
                spatialStdDev <= maxAllowedStdDev &&
                cancellation <= maxAllowedCancellation &&
                maxTileDelta <= maxAllowedTilePeak;
        }

        return new TileChange(
            globalMeanDelta,
            changedFraction,
            maxTileDelta,
            activeTiles,
            looksLikeGlobalFlicker);
    }

    public static bool SignificantTile(TileChange c) =>
        !c.LooksLikeGlobalFlicker &&
        (c.MaxTileDelta >= DefaultMaxTileThreshold ||
         c.ActiveTiles >= DefaultActiveTilesThreshold ||
         c.GlobalMeanDelta >= DefaultMeanThreshold ||
         c.ChangedFraction >= DefaultFractionThreshold);
}
