using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace JARVIS.App;

internal enum HologramMode
{
    Idle,
    Listening,
    Thinking,
    Acting,
    Speaking,
    Confirm,
    LiveSkyDive,
}

/// <summary>Color profiles for the Tony Stark holographic AI core and vocal waveform.</summary>
internal readonly record struct HologramPalette(
    Color Primary,
    Color Secondary,
    Color Hot,
    Color Glow)
{
    public static HologramPalette For(string themeId, HologramMode mode)
    {
        var (basePrimary, baseSecondary, baseHot) = themeId switch
        {
            "gold" => (Color.FromRgb(0xFF, 0xB8, 0x30), Color.FromRgb(0xFF, 0x8A, 0x00), Color.FromRgb(0xFF, 0xF1, 0xC2)),
            "cyan" => (Color.FromRgb(0x00, 0xE5, 0xFF), Color.FromRgb(0x38, 0xBD, 0xF8), Color.FromRgb(0xE6, 0xFD, 0xFF)),
            "emerald" => (Color.FromRgb(0x2C, 0xE5, 0x9B), Color.FromRgb(0x00, 0xD4, 0xFF), Color.FromRgb(0xDC, 0xFF, 0xF0)),
            // "stark" default: cyan HUD + iconic MCU warm amber-gold vocal core when speaking
            _ => (Color.FromRgb(0x00, 0xE5, 0xFF), Color.FromRgb(0xFF, 0xB8, 0x30), Color.FromRgb(0xFF, 0xF4, 0xD6)),
        };

        return mode switch
        {
            HologramMode.Speaking => themeId switch
            {
                "cyan" => new(Color.FromRgb(0x00, 0xE5, 0xFF), Color.FromRgb(0x9C, 0xF8, 0xFF), Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x00, 0xE5, 0xFF)),
                "emerald" => new(Color.FromRgb(0x2C, 0xE5, 0x9B), Color.FromRgb(0x7C, 0xFF, 0xE0), Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x2C, 0xE5, 0x9B)),
                // Iconic Stark warm amber-gold voice synthesis
                _ => new(Color.FromRgb(0xFF, 0xB8, 0x30), Color.FromRgb(0x00, 0xE5, 0xFF), Color.FromRgb(0xFF, 0xF6, 0xDC), Color.FromRgb(0xFF, 0xB0, 0x20)),
            },
            HologramMode.Listening => new(Color.FromRgb(0xFF, 0x4D, 0x6D), basePrimary, Color.FromRgb(0xFF, 0xE6, 0xEB), Color.FromRgb(0xFF, 0x4D, 0x6D)),
            HologramMode.Confirm => new(Color.FromRgb(0xFF, 0xB0, 0x20), Color.FromRgb(0xFF, 0x6B, 0x00), Color.FromRgb(0xFF, 0xF4, 0xD2), Color.FromRgb(0xFF, 0xB0, 0x20)),
            HologramMode.LiveSkyDive => new(Color.FromRgb(0xA7, 0x8B, 0xFA), Color.FromRgb(0x00, 0xE5, 0xFF), Color.FromRgb(0xF5, 0xF0, 0xFF), Color.FromRgb(0x8B, 0x5C, 0xF6)),
            HologramMode.Thinking => new(basePrimary, Color.FromRgb(0x6C, 0xB8, 0xFF), baseHot, basePrimary),
            HologramMode.Acting => new(basePrimary, baseSecondary, baseHot, basePrimary),
            _ => new(basePrimary, baseSecondary, baseHot, basePrimary),
        };
    }

    public static Color Alpha(Color c, double a) =>
        Color.FromArgb((byte)Math.Clamp((int)Math.Round(a * 255), 0, 255), c.R, c.G, c.B);

    internal static SolidColorBrush FrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    internal static Pen FrozenPen(Brush brush, double thickness, bool roundCaps = false, DashStyle? dash = null)
    {
        var p = new Pen(brush, thickness);
        if (roundCaps)
        {
            p.StartLineCap = PenLineCap.Round;
            p.EndLineCap = PenLineCap.Round;
            p.LineJoin = PenLineJoin.Round;
        }
        if (dash is not null) p.DashStyle = dash;
        p.Freeze();
        return p;
    }
}

/// <summary>
/// Tony Stark's multi-ring holographic J.A.R.V.I.S. AI core.
/// Draws precision rotating telemetry arcs, counter-rotating gyroscope ring, orbital micro-nodes,
/// a 24-ray audio-reactive radial corona, and a breathing plasma nucleus with zero per-frame allocations.
/// </summary>
internal sealed class HologramOrb : FrameworkElement
{
    private const int RayCount = 24;
    private const int TickCount = 24;
    private const int EnergyBuckets = 16;
    private const int AngleSteps = 720; // 0.5° step table — sub-pixel smooth, shared process-wide

    private static readonly RotateTransform[] SharedRotations = BuildRotations();
    private static readonly DashStyle InnerDash = BuildInnerDash();
    private static readonly (double Cos, double Sin)[] RayDirs = BuildDirections(RayCount, -90.0);
    private static readonly (double Cos, double Sin)[] NodeDirs = BuildDirections(3, 0.0);

    private sealed class OrbRenderCache
    {
        public required HologramMode Mode { get; init; }
        public required string ThemeId { get; init; }
        public required int WidthKey { get; init; }
        public required int HeightKey { get; init; }
        public required TranslateTransform CenterTranslate { get; init; }
        public required RadialGradientBrush[] HaloBrushes { get; init; }
        public required Pen[] OuterPens { get; init; }
        public required Pen TickPen { get; init; }
        public required Pen[] InnerPens { get; init; }
        public required SolidColorBrush NodeBrush { get; init; }
        public required Pen[] RayPens { get; init; }
        public required Pen[] RayHotPens { get; init; }
        public required RadialGradientBrush CoreGrad { get; init; }
        public required Pen[] SpecularRingPens { get; init; }
        public required StreamGeometry OuterArcsGeometry { get; init; }
        public required StreamGeometry? TicksGeometry { get; init; }
    }

    private readonly double[] smoothBands = new double[RayCount];
    private readonly DispatcherTimer? selfTimer;
    private OrbRenderCache? renderCache;
    private HologramMode mode = HologramMode.Idle;
    private string themeId = "stark";
    private bool animationsEnabled = true;
    private bool selfAnimate;
    private double outerAngle;
    private double innerAngle;
    private double phase;
    private double liveLevel;
    private DateTime lastSelfTick = DateTime.UtcNow;

    public bool SelfAnimate
    {
        get => selfAnimate;
        set
        {
            if (selfAnimate == value) return;
            selfAnimate = value;
            SyncSelfTimer();
        }
    }

    public HologramOrb(bool selfAnimate = false)
    {
        IsHitTestVisible = false;
        this.selfAnimate = selfAnimate;
        selfTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33), // ~30 FPS for standalone orbs
        };
        selfTimer.Tick += OnSelfTick;
        IsVisibleChanged += (_, _) => SyncSelfTimer();
        Loaded += (_, _) => SyncSelfTimer();
        Unloaded += (_, _) => selfTimer.Stop();
    }

    public void SetState(HologramMode nextMode, string nextTheme, bool nextAnimations)
    {
        var normalizedTheme = string.IsNullOrWhiteSpace(nextTheme) ? "stark" : nextTheme;
        var paletteChanged = mode != nextMode || !string.Equals(themeId, normalizedTheme, StringComparison.Ordinal);
        var changed = paletteChanged || animationsEnabled != nextAnimations;
        mode = nextMode;
        themeId = normalizedTheme;
        animationsEnabled = nextAnimations;
        if (paletteChanged) renderCache = null;
        if (!animationsEnabled)
        {
            liveLevel = 0;
            Array.Clear(smoothBands);
        }
        SyncSelfTimer();
        if (changed) InvalidateVisual();
    }

    public void Tick(double dt, double level, ReadOnlySpan<double> bands)
    {
        if (!animationsEnabled) return;
        dt = Math.Clamp(dt, 0.001, 0.1);
        phase += dt;

        var speedMul = mode switch
        {
            HologramMode.Speaking => 2.2 + level * 1.8,
            HologramMode.Listening => 1.6 + level * 1.4,
            HologramMode.LiveSkyDive => 2.4 + level * 1.8,
            HologramMode.Thinking => 2.8,
            HologramMode.Acting => 2.0,
            HologramMode.Confirm => 1.5,
            _ => 0.55,
        };

        outerAngle = (outerAngle + 28.0 * speedMul * dt) % 360.0;
        innerAngle = (innerAngle - 42.0 * speedMul * dt + 360.0) % 360.0;

        liveLevel = level > liveLevel
            ? liveLevel * 0.25 + level * 0.75
            : liveLevel * 0.78 + level * 0.22;

        for (int i = 0; i < RayCount; i++)
        {
            double target;
            if (bands.Length > 0 && (mode is HologramMode.Speaking or HologramMode.Listening or HologramMode.LiveSkyDive))
            {
                // Mirror across left/right for symmetrical Stark core corona
                var mirror = i < RayCount / 2 ? i : RayCount - 1 - i;
                var idx = Math.Min(bands.Length - 1, (int)(mirror * (bands.Length - 1) / (double)(RayCount / 2 - 1)));
                var synth = 0.08 + 0.07 * Math.Sin(phase * 5.2 + i * 0.7);
                target = Math.Clamp(bands[idx] * 0.92 + synth * (0.25 + liveLevel * 0.75), 0.05, 1.0);
            }
            else if (mode is HologramMode.Thinking or HologramMode.Acting)
            {
                var wave = 0.5 + 0.5 * Math.Sin(phase * 4.8 - i * (Math.PI * 2.0 / RayCount) * 2.0);
                target = 0.14 + wave * 0.42;
            }
            else if (mode == HologramMode.Confirm)
            {
                var pulse = 0.5 + 0.5 * Math.Sin(phase * 4.0);
                target = 0.16 + pulse * 0.30;
            }
            else
            {
                var idle = 0.5 + 0.5 * Math.Sin(phase * 1.9 + i * 0.52);
                target = 0.06 + idle * 0.09;
            }

            smoothBands[i] = target > smoothBands[i]
                ? smoothBands[i] * 0.24 + target * 0.76
                : smoothBands[i] * 0.74 + target * 0.26;
        }

        InvalidateVisual();
    }

    private void SyncSelfTimer()
    {
        if (selfTimer is null) return;
        if (selfAnimate && animationsEnabled && IsVisible && IsLoaded)
        {
            lastSelfTick = DateTime.UtcNow;
            if (!selfTimer.IsEnabled) selfTimer.Start();
        }
        else
        {
            selfTimer.Stop();
        }
    }

    private void OnSelfTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = (now - lastSelfTick).TotalSeconds;
        lastSelfTick = now;
        Span<double> tmp = stackalloc double[AudioMeter.BandCount];
        double lvl = 0;
        if (mode == HologramMode.Speaking) lvl = AudioMeter.Sample(true, tmp);
        else if (mode == HologramMode.Listening) lvl = AudioMeter.Sample(false, tmp);
        else if (mode == HologramMode.LiveSkyDive)
        {
            Span<double> mic = stackalloc double[AudioMeter.BandCount];
            var v = AudioMeter.Sample(true, tmp);
            var m = AudioMeter.Sample(false, mic);
            lvl = Math.Max(v, m);
            for (int i = 0; i < tmp.Length; i++) tmp[i] = Math.Max(tmp[i], mic[i]);
        }
        Tick(dt, lvl, tmp);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var size = Math.Min(w, h);
        if (size < 10) return;

        var cache = EnsureRenderCache(w, h, size);
        var r = size * 0.46;
        var breathe = animationsEnabled ? 0.5 + 0.5 * Math.Sin(phase * (mode == HologramMode.Idle ? 1.8 : 4.2)) : 0.6;
        var energy = Math.Clamp(liveLevel + (mode == HologramMode.Idle ? 0.05 * breathe : 0.14 * breathe), 0, 1);
        var eb = Math.Clamp((int)Math.Round(energy * (EnergyBuckets - 1)), 0, EnergyBuckets - 1);

        dc.PushTransform(cache.CenterTranslate);

        // 1. Soft radial bloom halo (expands smoothly with speech energy)
        var haloR = r * (1.05 + energy * 0.28);
        dc.DrawEllipse(cache.HaloBrushes[eb], null, default, haloR, haloR);

        // 2. Outer rotating segmented telemetry ring + micro ticks (cached frozen geometries)
        dc.PushTransform(SharedRotations[AngleIndex(outerAngle)]);
        dc.DrawGeometry(null, cache.OuterPens[eb], cache.OuterArcsGeometry);
        dc.Pop();

        if (cache.TicksGeometry is not null)
        {
            dc.PushTransform(SharedRotations[AngleIndex(outerAngle * 0.35)]);
            dc.DrawGeometry(null, cache.TickPen, cache.TicksGeometry);
            dc.Pop();
        }

        // 3. Counter-rotating inner dashed gyroscope ring + 3 orbital nodes
        var innerR = r * 0.72;
        var nodeR = Math.Max(1.3, size * 0.028);
        dc.PushTransform(SharedRotations[AngleIndex(innerAngle)]);
        dc.DrawEllipse(null, cache.InnerPens[eb], default, innerR, innerR);
        for (int k = 0; k < NodeDirs.Length; k++)
        {
            var (cos, sin) = NodeDirs[k];
            dc.DrawEllipse(cache.NodeBrush, null, new Point(cos * innerR, sin * innerR), nodeR, nodeR);
        }
        dc.Pop();

        // 4. 24-ray audio-reactive radial corona (Tony Stark vocal core petals)
        var rayBase = r * 0.39;
        var rayInner = rayBase - 1.2;
        var rayMax = r * 0.34;
        var rayPen = cache.RayPens[eb];
        var rayHotPen = cache.RayHotPens[eb];
        var drawHot = size >= 30;
        for (int i = 0; i < RayCount; i++)
        {
            var val = animationsEnabled ? smoothBands[i] : 0.14;
            var (cos, sin) = RayDirs[i];
            var len = rayBase + val * rayMax;
            var p0 = new Point(cos * rayInner, sin * rayInner);
            var p1 = new Point(cos * len, sin * len);
            dc.DrawLine(rayPen, p0, p1);
            if (drawHot && val > 0.38)
                dc.DrawLine(rayHotPen, p0, p1);
        }

        // 5. Living plasma nucleus + specular containment ring
        var coreR = r * (0.28 + energy * 0.11);
        dc.DrawEllipse(cache.CoreGrad, null, default, coreR, coreR);
        dc.DrawEllipse(null, cache.SpecularRingPens[eb], default, r * 0.38, r * 0.38);

        dc.Pop();
    }

    private OrbRenderCache EnsureRenderCache(double w, double h, double size)
    {
        int wk = (int)Math.Round(w * 2.0);
        int hk = (int)Math.Round(h * 2.0);
        if (renderCache is { } existing
            && existing.Mode == mode
            && string.Equals(existing.ThemeId, themeId, StringComparison.Ordinal)
            && existing.WidthKey == wk
            && existing.HeightKey == hk)
        {
            return existing;
        }

        var pal = HologramPalette.For(themeId, mode);
        var r = size * 0.46;

        var centerTranslate = new TranslateTransform(w * 0.5, h * 0.5);
        centerTranslate.Freeze();

        var haloBrushes = new RadialGradientBrush[EnergyBuckets];
        var outerPens = new Pen[EnergyBuckets];
        var innerPens = new Pen[EnergyBuckets];
        var rayPens = new Pen[EnergyBuckets];
        var rayHotPens = new Pen[EnergyBuckets];
        var specPens = new Pen[EnergyBuckets];

        var outerThickness = Math.Max(1.0, size * 0.025);
        var innerThickness = Math.Max(0.9, size * 0.022);
        var rayThickness = Math.Max(1.0, size * 0.024);
        var rayHotThickness = Math.Max(0.7, size * 0.013);
        var specThickness = Math.Max(0.8, size * 0.016);

        for (int b = 0; b < EnergyBuckets; b++)
        {
            var e = b / (double)(EnergyBuckets - 1);

            var halo = new RadialGradientBrush(
                HologramPalette.Alpha(pal.Glow, 0.34 + e * 0.36),
                HologramPalette.Alpha(pal.Glow, 0.0));
            halo.Freeze();
            haloBrushes[b] = halo;

            outerPens[b] = HologramPalette.FrozenPen(
                HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Primary, 0.55 + e * 0.30)),
                outerThickness,
                roundCaps: true);

            innerPens[b] = HologramPalette.FrozenPen(
                HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Secondary, 0.58 + e * 0.30)),
                innerThickness,
                roundCaps: false,
                dash: InnerDash);

            rayPens[b] = HologramPalette.FrozenPen(
                HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Primary, 0.72 + e * 0.25)),
                rayThickness,
                roundCaps: true);

            rayHotPens[b] = HologramPalette.FrozenPen(
                HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Hot, 0.55 + e * 0.40)),
                rayHotThickness,
                roundCaps: true);

            specPens[b] = HologramPalette.FrozenPen(
                HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Hot, 0.50 + e * 0.45)),
                specThickness);
        }

        var tickPen = HologramPalette.FrozenPen(
            HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Primary, 0.42)),
            Math.Max(0.7, size * 0.015));

        var nodeBrush = HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Hot, 0.90));

        var coreGrad = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.42, 0.38),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.65,
            RadiusY = 0.65,
        };
        coreGrad.GradientStops.Add(new GradientStop(HologramPalette.Alpha(Colors.White, 0.96), 0.0));
        coreGrad.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Hot, 0.92), 0.35));
        coreGrad.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.85), 0.72));
        coreGrad.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.10), 1.0));
        coreGrad.Freeze();

        var outerArcs = BuildOuterArcsGeometry(r * 0.96);
        var ticksGeom = size >= 28 ? BuildTicksGeometry(r) : null;

        renderCache = new OrbRenderCache
        {
            Mode = mode,
            ThemeId = themeId,
            WidthKey = wk,
            HeightKey = hk,
            CenterTranslate = centerTranslate,
            HaloBrushes = haloBrushes,
            OuterPens = outerPens,
            TickPen = tickPen,
            InnerPens = innerPens,
            NodeBrush = nodeBrush,
            RayPens = rayPens,
            RayHotPens = rayHotPens,
            CoreGrad = coreGrad,
            SpecularRingPens = specPens,
            OuterArcsGeometry = outerArcs,
            TicksGeometry = ticksGeom,
        };
        return renderCache;
    }

    private static StreamGeometry BuildOuterArcsGeometry(double radius)
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            var arcSize = new Size(radius, radius);
            for (int s = 0; s < 3; s++)
            {
                var startRad = (s * 120.0) * Math.PI / 180.0;
                var endRad = (s * 120.0 + 78.0) * Math.PI / 180.0;
                var p0 = new Point(Math.Cos(startRad) * radius, Math.Sin(startRad) * radius);
                var p1 = new Point(Math.Cos(endRad) * radius, Math.Sin(endRad) * radius);
                ctx.BeginFigure(p0, isFilled: false, isClosed: false);
                ctx.ArcTo(p1, arcSize, 0, isLargeArc: false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            }
        }
        geom.Freeze();
        return geom;
    }

    private static StreamGeometry BuildTicksGeometry(double r)
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            for (int i = 0; i < TickCount; i++)
            {
                var rad = (i * (360.0 / TickCount)) * Math.PI / 180.0;
                var cos = Math.Cos(rad);
                var sin = Math.Sin(rad);
                var rIn = r * (i % 3 == 0 ? 0.80 : 0.84);
                var rOut = r * 0.91;
                ctx.BeginFigure(new Point(cos * rIn, sin * rIn), isFilled: false, isClosed: false);
                ctx.LineTo(new Point(cos * rOut, sin * rOut), isStroked: true, isSmoothJoin: false);
            }
        }
        geom.Freeze();
        return geom;
    }

    private static RotateTransform[] BuildRotations()
    {
        var arr = new RotateTransform[AngleSteps];
        for (int i = 0; i < AngleSteps; i++)
        {
            var rt = new RotateTransform(i * (360.0 / AngleSteps));
            rt.Freeze();
            arr[i] = rt;
        }
        return arr;
    }

    private static DashStyle BuildInnerDash()
    {
        var ds = new DashStyle(new[] { 3.5, 2.5 }, 0);
        ds.Freeze();
        return ds;
    }

    private static (double Cos, double Sin)[] BuildDirections(int count, double offsetDeg)
    {
        var arr = new (double, double)[count];
        for (int i = 0; i < count; i++)
        {
            var rad = (i * (360.0 / count) + offsetDeg) * Math.PI / 180.0;
            arr[i] = (Math.Cos(rad), Math.Sin(rad));
        }
        return arr;
    }

    private static int AngleIndex(double deg)
    {
        var norm = deg % 360.0;
        if (norm < 0) norm += 360.0;
        var idx = (int)Math.Round(norm * (AngleSteps / 360.0));
        return idx >= AngleSteps ? 0 : idx;
    }
}

/// <summary>
/// Interactive holographic vocal spectrum &amp; glowing dual-phase waveform ribbon.
/// Renders 28 symmetrical mirrored capsule bars with peak-hold sparks + smooth wave ribbon
/// using pre-frozen quantized brushes and pens (zero per-frame Brush/Pen allocation).
/// </summary>
internal sealed class VoiceWaveCanvas : FrameworkElement
{
    private const int BarCount = 28;
    private const int LevelBuckets = 16;

    private static readonly SolidColorBrush SparkBrush =
        HologramPalette.FrozenBrush(HologramPalette.Alpha(Colors.White, 0.78));

    private sealed class WaveRenderCache
    {
        public required HologramMode Mode { get; init; }
        public required string ThemeId { get; init; }
        public required Pen[] HorizonPens { get; init; }
        public required SolidColorBrush[] BarBrushes { get; init; }
        public required SolidColorBrush HotBrush { get; init; }
        public required Pen PrimaryRibbonPen { get; init; }
        public required Pen SecondaryRibbonPen { get; init; }
    }

    private readonly double[] bars = new double[BarCount];
    private readonly double[] peaks = new double[BarCount];
    private WaveRenderCache? renderCache;
    private HologramMode mode = HologramMode.Idle;
    private string themeId = "stark";
    private bool animationsEnabled = true;
    private double phase;
    private double liveLevel;

    public VoiceWaveCanvas()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public void SetState(HologramMode nextMode, string nextTheme, bool nextAnimations)
    {
        var normalizedTheme = string.IsNullOrWhiteSpace(nextTheme) ? "stark" : nextTheme;
        var paletteChanged = mode != nextMode || !string.Equals(themeId, normalizedTheme, StringComparison.Ordinal);
        var changed = paletteChanged || animationsEnabled != nextAnimations;
        mode = nextMode;
        themeId = normalizedTheme;
        animationsEnabled = nextAnimations;
        if (paletteChanged) renderCache = null;
        if (!animationsEnabled)
        {
            liveLevel = 0;
            Array.Clear(bars);
            Array.Clear(peaks);
        }
        if (changed) InvalidateVisual();
    }

    public void Tick(double dt, double level, ReadOnlySpan<double> bands)
    {
        if (!animationsEnabled) return;
        dt = Math.Clamp(dt, 0.001, 0.1);
        phase += dt * (mode is HologramMode.Speaking or HologramMode.LiveSkyDive ? 6.5 : mode == HologramMode.Thinking ? 5.2 : 3.2);
        liveLevel = level > liveLevel
            ? liveLevel * 0.22 + level * 0.78
            : liveLevel * 0.76 + level * 0.24;

        for (int i = 0; i < BarCount; i++)
        {
            var nx = i / (double)(BarCount - 1); // 0..1
            var distCenter = Math.Abs(nx - 0.5) * 2.0; // 0 at center, 1 at edges
            var window = Math.Max(0.18, Math.Cos(distCenter * Math.PI * 0.46)); // smooth bell envelope

            double target;
            if (bands.Length > 0 && mode is HologramMode.Speaking or HologramMode.Listening or HologramMode.LiveSkyDive)
            {
                var bandIdx = Math.Min(bands.Length - 1, (int)(distCenter * (bands.Length - 1)));
                var shimmer = 0.06 + 0.05 * Math.Sin(phase * 1.4 + i * 0.65);
                var combined = bands[bandIdx] * 0.90 + shimmer * (0.35 + liveLevel * 0.65);
                target = Math.Clamp(combined * window, 0.05, 1.0);
            }
            else if (mode is HologramMode.Thinking or HologramMode.Acting)
            {
                var scan = 0.5 + 0.5 * Math.Sin(nx * Math.PI * 3.0 - phase * 1.3);
                var scan2 = 0.5 + 0.5 * Math.Cos(nx * Math.PI * 2.0 + phase * 0.9);
                target = Math.Clamp((0.12 + 0.55 * scan * scan2) * window, 0.06, 0.9);
            }
            else if (mode == HologramMode.Confirm)
            {
                var pulse = 0.5 + 0.5 * Math.Sin(phase * 0.9);
                target = Math.Clamp((0.10 + pulse * 0.26) * window, 0.05, 0.55);
            }
            else
            {
                target = Math.Clamp((0.06 + 0.06 * Math.Sin(phase * 0.6 + i * 0.45)) * window, 0.04, 0.20);
            }

            bars[i] = target > bars[i]
                ? bars[i] * 0.22 + target * 0.78
                : bars[i] * 0.72 + target * 0.28;

            if (bars[i] >= peaks[i]) peaks[i] = bars[i];
            else peaks[i] = Math.Max(bars[i], peaks[i] - dt * 0.55);
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 8) return;

        var cache = EnsureRenderCache();
        var midY = h * 0.5;
        var maxHalf = h * 0.44;
        var lb = Math.Clamp((int)Math.Round(liveLevel * (LevelBuckets - 1)), 0, LevelBuckets - 1);

        // Glowing holographic horizon baseline
        dc.DrawLine(cache.HorizonPens[lb], new Point(0, midY), new Point(w, midY));

        // 28 symmetrical mirrored capsule bars + hot peak sparks
        var step = w / BarCount;
        var barW = Math.Max(2.0, step * 0.46);
        var coreW = Math.Max(1.0, barW * 0.42);
        var barBrush = cache.BarBrushes[lb];
        var hotBrush = cache.HotBrush;

        for (int i = 0; i < BarCount; i++)
        {
            var cx = step * (i + 0.5);
            var amp = animationsEnabled ? bars[i] : 0.12;
            var half = Math.Max(1.4, amp * maxHalf);
            var rect = new Rect(cx - barW * 0.5, midY - half, barW, half * 2.0);
            dc.DrawRoundedRectangle(barBrush, null, rect, barW * 0.5, barW * 0.5);

            if (amp > 0.28)
            {
                var innerHalf = half * 0.62;
                var innerRect = new Rect(cx - coreW * 0.5, midY - innerHalf, coreW, innerHalf * 2.0);
                dc.DrawRoundedRectangle(hotBrush, null, innerRect, coreW * 0.5, coreW * 0.5);
            }

            if (animationsEnabled && peaks[i] > 0.35)
            {
                var pyTop = midY - peaks[i] * maxHalf - 1.5;
                var pyBot = midY + peaks[i] * maxHalf + 1.5;
                dc.DrawEllipse(SparkBrush, null, new Point(cx, Math.Max(1.5, pyTop)), 1.2, 1.2);
                dc.DrawEllipse(SparkBrush, null, new Point(cx, Math.Min(h - 1.5, pyBot)), 1.2, 1.2);
            }
        }

        // Smooth glowing harmonic wave ribbon across the bars (using pre-frozen pens)
        var ribbonAmp = animationsEnabled
            ? (mode is HologramMode.Speaking or HologramMode.Listening or HologramMode.LiveSkyDive
                ? maxHalf * (0.20 + liveLevel * 0.72)
                : mode is HologramMode.Thinking or HologramMode.Acting ? maxHalf * 0.42 : maxHalf * 0.15)
            : maxHalf * 0.10;

        DrawWaveRibbon(dc, w, midY, ribbonAmp, phase, 2.2, cache.PrimaryRibbonPen);
        if (mode is HologramMode.Speaking or HologramMode.LiveSkyDive)
            DrawWaveRibbon(dc, w, midY, ribbonAmp * 0.72, -phase * 1.25 + 1.1, 3.1, cache.SecondaryRibbonPen);
    }

    private WaveRenderCache EnsureRenderCache()
    {
        if (renderCache is { } existing
            && existing.Mode == mode
            && string.Equals(existing.ThemeId, themeId, StringComparison.Ordinal))
        {
            return existing;
        }

        var pal = HologramPalette.For(themeId, mode);
        var horizonPens = new Pen[LevelBuckets];
        var barBrushes = new SolidColorBrush[LevelBuckets];

        for (int b = 0; b < LevelBuckets; b++)
        {
            var lvl = b / (double)(LevelBuckets - 1);

            var hb = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
            };
            hb.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.0), 0.0));
            hb.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.40), 0.2));
            hb.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Hot, 0.55 + lvl * 0.35), 0.5));
            hb.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.40), 0.8));
            hb.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.0), 1.0));
            hb.Freeze();
            horizonPens[b] = HologramPalette.FrozenPen(hb, 1.0);

            barBrushes[b] = HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Primary, 0.55 + lvl * 0.35));
        }

        renderCache = new WaveRenderCache
        {
            Mode = mode,
            ThemeId = themeId,
            HorizonPens = horizonPens,
            BarBrushes = barBrushes,
            HotBrush = HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Hot, 0.82)),
            PrimaryRibbonPen = HologramPalette.FrozenPen(
                HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Secondary, 0.75)),
                1.4,
                roundCaps: true),
            SecondaryRibbonPen = HologramPalette.FrozenPen(
                HologramPalette.FrozenBrush(HologramPalette.Alpha(pal.Hot, 0.60)),
                1.0,
                roundCaps: true),
        };
        return renderCache;
    }

    private static void DrawWaveRibbon(DrawingContext dc, double w, double midY, double amp, double ph, double freq, Pen pen)
    {
        const int segs = 40;
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            for (int i = 0; i <= segs; i++)
            {
                var t = i / (double)segs;
                var env = Math.Sin(t * Math.PI); // pin smoothly to 0 at left & right edges
                var y = midY + Math.Sin(t * Math.PI * 2.0 * freq + ph) * amp * env;
                var pt = new Point(t * w, y);
                if (i == 0) ctx.BeginFigure(pt, false, false);
                else ctx.LineTo(pt, true, true);
            }
        }
        geom.Freeze();
        dc.DrawGeometry(null, pen, geom);
    }
}

/// <summary>
/// Border subclass that draws crisp Tony Stark contour-matched L-shaped corner reticles
/// (seamlessly wrapping rounded borders with zero sharp corner protrusion) and a top specular rim.
/// </summary>
internal sealed class HudGlassCard : Border
{
    private double reticleLength = 10;
    private Color reticleColor = Color.FromRgb(0x1A, 0xEB, 0xFF);
    private double reticleAlpha = 0.70;

    private Pen? cachedSpecPen;
    private Pen? cachedReticlePen;
    private Pen? cachedReticleCorePen;
    private Color cachedColor;
    private double cachedAlpha = -1;

    private StreamGeometry? cachedReticleGeom;
    private double cachedW = -1, cachedH = -1, cachedLen = -1;
    private CornerRadius cachedRadius;

    public void SetReticleStyle(Color color, double alpha = 0.70, double length = 10)
    {
        var clampedAlpha = Math.Clamp(alpha, 0.0, 1.0);
        var clampedLen = Math.Clamp(length, 0.0, 48.0);
        if (reticleColor == color
            && Math.Abs(reticleAlpha - clampedAlpha) < 0.001
            && Math.Abs(reticleLength - clampedLen) < 0.01)
        {
            return;
        }
        reticleColor = color;
        reticleAlpha = clampedAlpha;
        reticleLength = clampedLen;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 32 || h < 24) return;

        EnsurePens();

        // Top specular liquid-glass highlight hairline cleanly inset inside the rounded top corners
        var specLeft = Math.Max(12.0, CornerRadius.TopLeft + 2.0);
        var specRight = w - Math.Max(12.0, CornerRadius.TopRight + 2.0);
        if (specRight > specLeft + 8.0 && cachedSpecPen is not null)
            dc.DrawLine(cachedSpecPen, new Point(specLeft, 0.8), new Point(specRight, 0.8));

        // Contour-matched Stark L-shaped corner reticles hugging the card's CornerRadius
        if (reticleLength > 0.5 && reticleAlpha > 0.01 && cachedReticlePen is not null)
        {
            var geom = EnsureReticleGeometry(w, h);
            dc.DrawGeometry(null, cachedReticlePen, geom);
            if (cachedReticleCorePen is not null)
                dc.DrawGeometry(null, cachedReticleCorePen, geom);
        }
    }

    private void EnsurePens()
    {
        if (cachedSpecPen is not null
            && cachedColor == reticleColor
            && Math.Abs(cachedAlpha - reticleAlpha) < 0.001)
        {
            return;
        }

        cachedColor = reticleColor;
        cachedAlpha = reticleAlpha;

        var spec = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        spec.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE6, 0xFD, 0xFF), 0.0));
        spec.GradientStops.Add(new GradientStop(HologramPalette.Alpha(reticleColor, 0.55), 0.25));
        spec.GradientStops.Add(new GradientStop(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF), 0.50));
        spec.GradientStops.Add(new GradientStop(HologramPalette.Alpha(reticleColor, 0.55), 0.75));
        spec.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE6, 0xFD, 0xFF), 1.0));
        spec.Freeze();
        cachedSpecPen = HologramPalette.FrozenPen(spec, 1.0);

        cachedReticlePen = HologramPalette.FrozenPen(
            HologramPalette.FrozenBrush(HologramPalette.Alpha(reticleColor, reticleAlpha)),
            1.55,
            roundCaps: true);

        cachedReticleCorePen = HologramPalette.FrozenPen(
            HologramPalette.FrozenBrush(HologramPalette.Alpha(Colors.White, reticleAlpha * 0.42)),
            0.65,
            roundCaps: true);
    }

    private StreamGeometry EnsureReticleGeometry(double w, double h)
    {
        var rad = CornerRadius;
        if (cachedReticleGeom is not null
            && Math.Abs(cachedW - w) < 0.25
            && Math.Abs(cachedH - h) < 0.25
            && Math.Abs(cachedLen - reticleLength) < 0.05
            && cachedRadius == rad)
        {
            return cachedReticleGeom;
        }

        cachedW = w;
        cachedH = h;
        cachedLen = reticleLength;
        cachedRadius = rad;

        const double inset = 0.85;
        var innerW = Math.Max(4.0, w - inset * 2.0);
        var innerH = Math.Max(4.0, h - inset * 2.0);
        var maxR = Math.Min(innerW, innerH) * 0.42;

        double CornerR(double raw) => Math.Clamp(Math.Max(0.0, raw - inset * 0.6), 0.0, maxR);
        double Wing(double cr, double span) => Math.Clamp(reticleLength * 0.72, 2.0, Math.Max(2.0, span * 0.34 - cr));

        var rTL = CornerR(rad.TopLeft);
        var rTR = CornerR(rad.TopRight);
        var rBR = CornerR(rad.BottomRight);
        var rBL = CornerR(rad.BottomLeft);

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            // Top-Left corner bracket
            {
                var wx = Wing(rTL, innerW);
                var wy = Wing(rTL, innerH);
                ctx.BeginFigure(new Point(inset, inset + rTL + wy), isFilled: false, isClosed: false);
                if (rTL > 0.5)
                {
                    ctx.LineTo(new Point(inset, inset + rTL), isStroked: true, isSmoothJoin: true);
                    ctx.ArcTo(new Point(inset + rTL, inset), new Size(rTL, rTL), 0, false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: true);
                }
                else
                {
                    ctx.LineTo(new Point(inset, inset), isStroked: true, isSmoothJoin: true);
                }
                ctx.LineTo(new Point(inset + rTL + wx, inset), isStroked: true, isSmoothJoin: true);
            }

            // Top-Right corner bracket
            {
                var wx = Wing(rTR, innerW);
                var wy = Wing(rTR, innerH);
                var rx = w - inset;
                ctx.BeginFigure(new Point(rx - rTR - wx, inset), isFilled: false, isClosed: false);
                if (rTR > 0.5)
                {
                    ctx.LineTo(new Point(rx - rTR, inset), isStroked: true, isSmoothJoin: true);
                    ctx.ArcTo(new Point(rx, inset + rTR), new Size(rTR, rTR), 0, false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: true);
                }
                else
                {
                    ctx.LineTo(new Point(rx, inset), isStroked: true, isSmoothJoin: true);
                }
                ctx.LineTo(new Point(rx, inset + rTR + wy), isStroked: true, isSmoothJoin: true);
            }

            // Bottom-Right corner bracket
            {
                var wx = Wing(rBR, innerW);
                var wy = Wing(rBR, innerH);
                var rx = w - inset;
                var by = h - inset;
                ctx.BeginFigure(new Point(rx, by - rBR - wy), isFilled: false, isClosed: false);
                if (rBR > 0.5)
                {
                    ctx.LineTo(new Point(rx, by - rBR), isStroked: true, isSmoothJoin: true);
                    ctx.ArcTo(new Point(rx - rBR, by), new Size(rBR, rBR), 0, false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: true);
                }
                else
                {
                    ctx.LineTo(new Point(rx, by), isStroked: true, isSmoothJoin: true);
                }
                ctx.LineTo(new Point(rx - rBR - wx, by), isStroked: true, isSmoothJoin: true);
            }

            // Bottom-Left corner bracket
            {
                var wx = Wing(rBL, innerW);
                var wy = Wing(rBL, innerH);
                var by = h - inset;
                ctx.BeginFigure(new Point(inset + rBL + wx, by), isFilled: false, isClosed: false);
                if (rBL > 0.5)
                {
                    ctx.LineTo(new Point(inset + rBL, by), isStroked: true, isSmoothJoin: true);
                    ctx.ArcTo(new Point(inset, by - rBL), new Size(rBL, rBL), 0, false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: true);
                }
                else
                {
                    ctx.LineTo(new Point(inset, by), isStroked: true, isSmoothJoin: true);
                }
                ctx.LineTo(new Point(inset, by - rBL - wy), isStroked: true, isSmoothJoin: true);
            }
        }
        geom.Freeze();
        cachedReticleGeom = geom;
        return geom;
    }
}

/// <summary>Shared helpers for Stark corner reticle overlays.</summary>
internal static class HudChrome
{
    public static Color AccentColorForTheme(string themeId) => themeId switch
    {
        "gold" => Color.FromRgb(0xFF, 0xB8, 0x30),
        "emerald" => Color.FromRgb(0x2C, 0xE5, 0x9B),
        _ => Color.FromRgb(0x1A, 0xEB, 0xFF),
    };
}
