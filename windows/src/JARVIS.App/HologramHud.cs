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
}

/// <summary>
/// Tony Stark's multi-ring holographic J.A.R.V.I.S. AI core.
/// Draws precision rotating telemetry arcs, counter-rotating gyroscope ring, orbital micro-nodes,
/// a 24-ray audio-reactive radial corona, and a breathing plasma nucleus.
/// </summary>
internal sealed class HologramOrb : FrameworkElement
{
    private const int RayCount = 24;
    private const int TickCount = 24;

    private readonly double[] smoothBands = new double[RayCount];
    private readonly DispatcherTimer? selfTimer;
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
        var changed = mode != nextMode || themeId != nextTheme || animationsEnabled != nextAnimations;
        mode = nextMode;
        themeId = string.IsNullOrWhiteSpace(nextTheme) ? "stark" : nextTheme;
        animationsEnabled = nextAnimations;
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
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 10) return;

        var cx = ActualWidth * 0.5;
        var cy = ActualHeight * 0.5;
        var center = new Point(cx, cy);
        var r = size * 0.46;
        var pal = HologramPalette.For(themeId, mode);
        var breathe = animationsEnabled ? 0.5 + 0.5 * Math.Sin(phase * (mode == HologramMode.Idle ? 1.8 : 4.2)) : 0.6;
        var energy = Math.Clamp(liveLevel + (mode == HologramMode.Idle ? 0.05 * breathe : 0.14 * breathe), 0, 1);

        // 1. Soft radial bloom halo (expands smoothly with speech energy)
        var haloR = r * (1.05 + energy * 0.28);
        var haloBrush = new RadialGradientBrush(
            HologramPalette.Alpha(pal.Glow, 0.34 + energy * 0.36),
            HologramPalette.Alpha(pal.Glow, 0.0));
        dc.DrawEllipse(haloBrush, null, center, haloR, haloR);

        // 2. Outer rotating segmented telemetry ring + micro ticks
        var outerPen = new Pen(new SolidColorBrush(HologramPalette.Alpha(pal.Primary, 0.55 + energy * 0.30)), Math.Max(1.0, size * 0.025))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        for (int s = 0; s < 3; s++)
        {
            var a0 = outerAngle + s * 120.0;
            DrawArc(dc, outerPen, center, r * 0.96, a0, a0 + 78.0);
        }

        if (size >= 28)
        {
            var tickPen = new Pen(new SolidColorBrush(HologramPalette.Alpha(pal.Primary, 0.42)), Math.Max(0.7, size * 0.015));
            for (int i = 0; i < TickCount; i++)
            {
                var rad = (outerAngle * 0.35 + i * (360.0 / TickCount)) * Math.PI / 180.0;
                var major = i % 3 == 0;
                var rIn = r * (major ? 0.80 : 0.84);
                var rOut = r * 0.91;
                dc.DrawLine(tickPen,
                    new Point(cx + Math.Cos(rad) * rIn, cy + Math.Sin(rad) * rIn),
                    new Point(cx + Math.Cos(rad) * rOut, cy + Math.Sin(rad) * rOut));
            }
        }

        // 3. Counter-rotating inner dashed gyroscope ring + 3 orbital nodes
        var innerPen = new Pen(new SolidColorBrush(HologramPalette.Alpha(pal.Secondary, 0.58 + energy * 0.30)), Math.Max(0.9, size * 0.022))
        {
            DashStyle = new DashStyle(new[] { 3.5, 2.5 }, 0),
        };
        var innerR = r * 0.72;
        dc.PushTransform(new RotateTransform(innerAngle, cx, cy));
        dc.DrawEllipse(null, innerPen, center, innerR, innerR);
        var nodeBrush = new SolidColorBrush(HologramPalette.Alpha(pal.Hot, 0.90));
        for (int k = 0; k < 3; k++)
        {
            var rad = k * 2.0 * Math.PI / 3.0;
            dc.DrawEllipse(nodeBrush, null,
                new Point(cx + Math.Cos(rad) * innerR, cy + Math.Sin(rad) * innerR),
                Math.Max(1.3, size * 0.028),
                Math.Max(1.3, size * 0.028));
        }
        dc.Pop();

        // 4. 24-ray audio-reactive radial corona (Tony Stark vocal core petals)
        var rayBase = r * 0.39;
        var rayMax = r * 0.34;
        var rayPen = new Pen(new SolidColorBrush(HologramPalette.Alpha(pal.Primary, 0.72 + energy * 0.25)), Math.Max(1.0, size * 0.024))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        var rayHotPen = new Pen(new SolidColorBrush(HologramPalette.Alpha(pal.Hot, 0.55 + energy * 0.40)), Math.Max(0.7, size * 0.013))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        for (int i = 0; i < RayCount; i++)
        {
            var val = animationsEnabled ? smoothBands[i] : 0.14;
            var ang = (i * (360.0 / RayCount) - 90.0) * Math.PI / 180.0;
            var len = rayBase + val * rayMax;
            var p0 = new Point(cx + Math.Cos(ang) * (rayBase - 1.2), cy + Math.Sin(ang) * (rayBase - 1.2));
            var p1 = new Point(cx + Math.Cos(ang) * len, cy + Math.Sin(ang) * len);
            dc.DrawLine(rayPen, p0, p1);
            if (val > 0.38 && size >= 30)
                dc.DrawLine(rayHotPen, p0, p1);
        }

        // 5. Living plasma nucleus
        var coreR = r * (0.28 + energy * 0.11);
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
        dc.DrawEllipse(coreGrad, null, center, coreR, coreR);

        // Specular containment ring around nucleus
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(HologramPalette.Alpha(pal.Hot, 0.50 + energy * 0.45)), Math.Max(0.8, size * 0.016)),
            center, r * 0.38, r * 0.38);
    }

    private static void DrawArc(DrawingContext dc, Pen pen, Point center, double radius, double startDeg, double endDeg)
    {
        var s = startDeg * Math.PI / 180.0;
        var e = endDeg * Math.PI / 180.0;
        var p0 = new Point(center.X + Math.Cos(s) * radius, center.Y + Math.Sin(s) * radius);
        var p1 = new Point(center.X + Math.Cos(e) * radius, center.Y + Math.Sin(e) * radius);
        var large = (endDeg - startDeg) > 180.0;

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(p0, isFilled: false, isClosed: false);
            ctx.ArcTo(p1, new Size(radius, radius), 0, large, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geom.Freeze();
        dc.DrawGeometry(null, pen, geom);
    }
}

/// <summary>
/// Interactive holographic vocal spectrum &amp; glowing dual-phase waveform ribbon.
/// Renders 28 symmetrical mirrored capsule bars with peak-hold sparks + smooth wave ribbon.
/// </summary>
internal sealed class VoiceWaveCanvas : FrameworkElement
{
    private const int BarCount = 28;
    private readonly double[] bars = new double[BarCount];
    private readonly double[] peaks = new double[BarCount];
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
        var changed = mode != nextMode || themeId != nextTheme || animationsEnabled != nextAnimations;
        mode = nextMode;
        themeId = string.IsNullOrWhiteSpace(nextTheme) ? "stark" : nextTheme;
        animationsEnabled = nextAnimations;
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

        var midY = h * 0.5;
        var maxHalf = h * 0.44;
        var pal = HologramPalette.For(themeId, mode);

        // Glowing holographic horizon baseline
        var horizonBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
        };
        horizonBrush.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.0), 0.0));
        horizonBrush.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.40), 0.2));
        horizonBrush.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Hot, 0.55 + liveLevel * 0.35), 0.5));
        horizonBrush.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.40), 0.8));
        horizonBrush.GradientStops.Add(new GradientStop(HologramPalette.Alpha(pal.Primary, 0.0), 1.0));
        dc.DrawLine(new Pen(horizonBrush, 1.0), new Point(0, midY), new Point(w, midY));

        // 28 symmetrical mirrored capsule bars + hot peak sparks
        var step = w / BarCount;
        var barW = Math.Max(2.0, step * 0.46);
        var coreW = Math.Max(1.0, barW * 0.42);
        var barBrush = new SolidColorBrush(HologramPalette.Alpha(pal.Primary, 0.55 + liveLevel * 0.35));
        var hotBrush = new SolidColorBrush(HologramPalette.Alpha(pal.Hot, 0.82));
        var sparkBrush = new SolidColorBrush(HologramPalette.Alpha(Colors.White, 0.78));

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
                dc.DrawEllipse(sparkBrush, null, new Point(cx, Math.Max(1.5, pyTop)), 1.2, 1.2);
                dc.DrawEllipse(sparkBrush, null, new Point(cx, Math.Min(h - 1.5, pyBot)), 1.2, 1.2);
            }
        }

        // Smooth glowing harmonic wave ribbon across the bars
        var ribbonAmp = animationsEnabled
            ? (mode is HologramMode.Speaking or HologramMode.Listening or HologramMode.LiveSkyDive
                ? maxHalf * (0.20 + liveLevel * 0.72)
                : mode is HologramMode.Thinking or HologramMode.Acting ? maxHalf * 0.42 : maxHalf * 0.15)
            : maxHalf * 0.10;

        DrawWaveRibbon(dc, w, midY, ribbonAmp, phase, 2.2, pal.Secondary, 1.4, 0.75);
        if (mode is HologramMode.Speaking or HologramMode.LiveSkyDive)
            DrawWaveRibbon(dc, w, midY, ribbonAmp * 0.72, -phase * 1.25 + 1.1, 3.1, pal.Hot, 1.0, 0.60);
    }

    private static void DrawWaveRibbon(DrawingContext dc, double w, double midY, double amp, double ph, double freq, Color color, double thickness, double alpha)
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
        var pen = new Pen(new SolidColorBrush(HologramPalette.Alpha(color, alpha)), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        dc.DrawGeometry(null, pen, geom);
    }
}

/// <summary>Border subclass that draws crisp Tony Stark L-shaped corner reticles and a top specular rim with zero extra visual-tree nesting.</summary>
internal sealed class HudGlassCard : Border
{
    private double reticleLength = 10;
    private Color reticleColor = Color.FromRgb(0x1A, 0xEB, 0xFF);
    private double reticleAlpha = 0.70;

    public void SetReticleStyle(Color color, double alpha = 0.70, double length = 10)
    {
        reticleColor = color;
        reticleAlpha = alpha;
        reticleLength = length;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 32 || h < 24) return;

        // Top specular liquid-glass highlight hairline
        var spec = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        spec.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE6, 0xFD, 0xFF), 0.0));
        spec.GradientStops.Add(new GradientStop(HologramPalette.Alpha(reticleColor, 0.55), 0.25));
        spec.GradientStops.Add(new GradientStop(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF), 0.50));
        spec.GradientStops.Add(new GradientStop(HologramPalette.Alpha(reticleColor, 0.55), 0.75));
        spec.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE6, 0xFD, 0xFF), 1.0));
        dc.DrawLine(new Pen(spec, 1.0), new Point(12, 0.8), new Point(w - 12, 0.8));

        // 4 Stark L-shaped corner reticles (slightly stronger diagonally for crisp asymmetry)
        var pen = new Pen(new SolidColorBrush(HologramPalette.Alpha(reticleColor, reticleAlpha)), 1.6)
        {
            StartLineCap = PenLineCap.Square,
            EndLineCap = PenLineCap.Square,
        };
        var dimPen = new Pen(new SolidColorBrush(HologramPalette.Alpha(reticleColor, reticleAlpha * 0.45)), 1.1)
        {
            StartLineCap = PenLineCap.Square,
            EndLineCap = PenLineCap.Square,
        };
        var l = Math.Min(reticleLength, Math.Min(w, h) * 0.28);
        const double pad = 0.8;

        // Top-left (bright)
        dc.DrawLine(pen, new Point(pad, pad + l), new Point(pad, pad));
        dc.DrawLine(pen, new Point(pad, pad), new Point(pad + l, pad));
        // Top-right (subtle)
        dc.DrawLine(dimPen, new Point(w - pad - l, pad), new Point(w - pad, pad));
        dc.DrawLine(dimPen, new Point(w - pad, pad), new Point(w - pad, pad + l));
        // Bottom-left (subtle)
        dc.DrawLine(dimPen, new Point(pad, h - pad - l), new Point(pad, h - pad));
        dc.DrawLine(dimPen, new Point(pad, h - pad), new Point(pad + l, h - pad));
        // Bottom-right (bright)
        dc.DrawLine(pen, new Point(w - pad - l, h - pad), new Point(w - pad, h - pad));
        dc.DrawLine(pen, new Point(w - pad, h - pad - l), new Point(w - pad, h - pad));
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
