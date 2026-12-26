using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace JARVIS.App;

/// <summary>
/// Subtle hi-tech J.A.R.V.I.S. PCB/HUD circuit trace layer with calm electric energy pulses
/// and a faint rotating Arc-Reactor reticle watermark. Consumes 0% CPU when hidden or disabled.
/// </summary>
internal sealed class CircuitCanvas : FrameworkElement
{
    private sealed class Trace
    {
        public required Point[] Points { get; init; }
        public required double[] CumLen { get; init; }
        public required double TotalLen { get; init; }
        public required bool StartNode { get; init; }
        public required bool EndNode { get; init; }
    }

    private sealed class Node
    {
        public Point Pos;
        public double Glow; // 0..1 fading shimmer when a jolt passes
    }

    private sealed class Pulse
    {
        public int TraceIndex;
        public double Dist;
        public double Speed;
        public double TailLen;
    }

    private readonly DispatcherTimer timer;
    private readonly Random rng = new();
    private readonly List<Trace> traces = new();
    private readonly List<Node> nodes = new();
    private readonly List<Pulse> pulses = new();
    private bool animationsEnabled = true;
    private int transparencyPct = 55;
    private double reticleAngle;
    private double nextSpawnIn = 0.6;
    private DateTime lastTickUtc = DateTime.UtcNow;
    private Size lastSize;

    // Reusable pens/brushes
    private Pen tracePen = MakePen(Color.FromArgb(0x3D, 0x00, 0xEA, 0xFF), 1.1);
    private Pen gridPen = MakePen(Color.FromArgb(0x1C, 0x00, 0xEA, 0xFF), 0.75);
    private Pen reticlePen = MakePen(Color.FromArgb(0x31, 0x00, 0xEA, 0xFF), 1.1);
    private Pen reticleDashPen = MakeDashPen(Color.FromArgb(0x37, 0x7C, 0xF5, 0xFF));
    private Pen reticleArcPen = MakePen(Color.FromArgb(0x52, 0xFF, 0xB8, 0x30), 1.4);
    private Brush nodeBaseBrush = MakeBrush(Color.FromArgb(0x5D, 0x00, 0xEA, 0xFF));
    private readonly Brush goldGlowBrush = MakeBrush(Color.FromArgb(0xB8, 0xFF, 0xC8, 0x57));
    private readonly Brush haloBrush = MakeBrush(Color.FromArgb(0x99, 0x7C, 0xF8, 0xFF));
    private readonly Brush coreBrush = MakeBrush(Color.FromArgb(0xFF, 0xF5, 0xFF, 0xFF));
    private static readonly Pen[] TrailPens = BuildTrailPens();
    private static readonly Brush[] GlowBrushes = BuildGlowBrushes();

    private static Pen[] BuildTrailPens()
    {
        var arr = new Pen[16];
        for (int i = 0; i < arr.Length; i++)
        {
            var strength = (i + 1.0) / arr.Length;
            var alpha = (byte)Math.Clamp((int)(strength * strength * 220), 0, 255);
            arr[i] = MakePen(Color.FromArgb(alpha, 0x00, 0xEA, 0xFF), 1.3 + strength * 1.1);
        }
        return arr;
    }

    private static Brush[] BuildGlowBrushes()
    {
        var arr = new Brush[16];
        for (int i = 0; i < arr.Length; i++)
        {
            var ga = (byte)Math.Clamp((int)(((i + 1.0) / arr.Length) * 225), 0, 255);
            arr[i] = MakeBrush(Color.FromArgb(ga, 0x8A, 0xFA, 0xFF));
        }
        return arr;
    }

    public CircuitCanvas()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        SetTransparency(55);

        timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33), // ~30 FPS
        };
        timer.Tick += OnTick;

        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - lastSize.Width) > 1 || Math.Abs(e.NewSize.Height - lastSize.Height) > 1)
            {
                RebuildTopology(e.NewSize.Width, e.NewSize.Height);
                InvalidateVisual();
            }
        };
        IsVisibleChanged += (_, _) => SyncTimer();
        Loaded += (_, _) =>
        {
            RebuildTopology(ActualWidth, ActualHeight);
            SyncTimer();
        };
        Unloaded += (_, _) => timer.Stop();
    }

    public void SetAnimationsEnabled(bool enabled)
    {
        if (animationsEnabled == enabled) return;
        animationsEnabled = enabled;
        if (!enabled)
        {
            pulses.Clear();
            foreach (var n in nodes) n.Glow = 0;
        }
        else
        {
            lastTickUtc = DateTime.UtcNow;
            nextSpawnIn = 0.25;
        }
        SyncTimer();
        InvalidateVisual();
    }

    public void SetTransparency(int transparency)
    {
        var clamped = Math.Clamp(transparency, 0, 100);
        transparencyPct = clamped;
        var t = clamped / 100.0;
        // Keep etched traces, solder nodes, and HUD reticle vivid even at 100% crystal transparency
        var traceAlpha = (byte)Math.Round(0x28 + t * (0x52 - 0x28));
        var nodeAlpha = (byte)Math.Round(0x42 + t * (0x78 - 0x42));
        var retAlpha = (byte)Math.Round(0x20 + t * (0x42 - 0x20));
        var dashAlpha = (byte)Math.Round(0x26 + t * (0x48 - 0x26));
        var gridAlpha = (byte)Math.Round(0x12 + t * (0x24 - 0x12));
        tracePen = MakePen(Color.FromArgb(traceAlpha, 0x00, 0xEA, 0xFF), 1.1);
        gridPen = MakePen(Color.FromArgb(gridAlpha, 0x00, 0xEA, 0xFF), 0.75);
        nodeBaseBrush = MakeBrush(Color.FromArgb(nodeAlpha, 0x00, 0xEA, 0xFF));
        reticlePen = MakePen(Color.FromArgb(retAlpha, 0x00, 0xEA, 0xFF), 1.1);
        reticleDashPen = MakeDashPen(Color.FromArgb(dashAlpha, 0x7C, 0xF5, 0xFF));
        reticleArcPen = MakePen(Color.FromArgb((byte)Math.Round(0x34 + t * 0x26), 0xFF, 0xB8, 0x30), 1.4);
        InvalidateVisual();
    }

    private void SyncTimer()
    {
        if (animationsEnabled && IsVisible && IsLoaded)
        {
            lastTickUtc = DateTime.UtcNow;
            if (!timer.IsEnabled) timer.Start();
        }
        else
        {
            timer.Stop();
        }
    }

    private static SolidColorBrush MakeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen MakePen(Color c, double thickness)
    {
        var p = new Pen(MakeBrush(c), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        p.Freeze();
        return p;
    }

    private static Pen MakeDashPen(Color c)
    {
        var p = new Pen(MakeBrush(c), 1.05)
        {
            DashStyle = new DashStyle(new[] { 8.0, 6.0, 2.0, 6.0 }, 0),
        };
        p.Freeze();
        return p;
    }

    private void RebuildTopology(double w, double h)
    {
        lastSize = new Size(w, h);
        traces.Clear();
        nodes.Clear();
        pulses.Clear();
        if (w < 120 || h < 120) return;

        // 8 balanced orthogonal + 45-degree micro-circuit traces tucked cleanly around the HUD
        AddTrace(new[]
        {
            new Point(w * 0.62, 0),
            new Point(w * 0.62, h * 0.08),
            new Point(w * 0.68, h * 0.14),
            new Point(w * 0.86, h * 0.14),
            new Point(w * 0.90, h * 0.18),
            new Point(w, h * 0.18),
        }, startNode: false, endNode: false);

        AddTrace(new[]
        {
            new Point(w * 0.72, 0),
            new Point(w * 0.72, h * 0.055),
            new Point(w * 0.76, h * 0.095),
            new Point(w * 0.94, h * 0.095),
        }, startNode: false, endNode: true);

        // Sidebar-adjacent vertical buses
        AddTrace(new[]
        {
            new Point(178, h * 0.13),
            new Point(178, h * 0.36),
            new Point(164, h * 0.39),
            new Point(164, h * 0.56),
            new Point(182, h * 0.59),
            new Point(182, h * 0.82),
        }, startNode: true, endNode: true);

        AddTrace(new[]
        {
            new Point(14, h * 0.22),
            new Point(42, h * 0.22),
            new Point(58, h * 0.26),
            new Point(58, h * 0.44),
            new Point(40, h * 0.48),
        }, startNode: true, endNode: true);

        // Lower-left corner PCB traces
        AddTrace(new[]
        {
            new Point(0, h * 0.74),
            new Point(w * 0.08, h * 0.74),
            new Point(w * 0.13, h * 0.79),
            new Point(w * 0.13, h * 0.91),
            new Point(w * 0.21, h * 0.91),
        }, startNode: false, endNode: true);

        AddTrace(new[]
        {
            new Point(0, h * 0.84),
            new Point(w * 0.05, h * 0.84),
            new Point(w * 0.09, h * 0.88),
            new Point(w * 0.09, h),
        }, startNode: false, endNode: false);

        // Right-edge HUD conduits
        AddTrace(new[]
        {
            new Point(w, h * 0.38),
            new Point(w * 0.93, h * 0.38),
            new Point(w * 0.89, h * 0.42),
            new Point(w * 0.89, h * 0.59),
            new Point(w * 0.94, h * 0.64),
            new Point(w, h * 0.64),
        }, startNode: false, endNode: false);

        // Lower-right diagonal bus feeding the Arc-Reactor watermark
        AddTrace(new[]
        {
            new Point(w * 0.50, h),
            new Point(w * 0.55, h * 0.93),
            new Point(w * 0.72, h * 0.93),
            new Point(w * 0.78, h * 0.87),
            new Point(w * 0.88, h * 0.87),
        }, startNode: false, endNode: true);

        nextSpawnIn = 0.25;
    }

    private void AddTrace(Point[] pts, bool startNode, bool endNode)
    {
        var cum = new double[pts.Length];
        double total = 0;
        for (int i = 1; i < pts.Length; i++)
        {
            total += (pts[i] - pts[i - 1]).Length;
            cum[i] = total;
        }
        traces.Add(new Trace { Points = pts, CumLen = cum, TotalLen = total, StartNode = startNode, EndNode = endNode });

        if (startNode) nodes.Add(new Node { Pos = pts[0] });
        for (int i = 1; i < pts.Length - 1; i++)
            nodes.Add(new Node { Pos = pts[i] });
        if (endNode) nodes.Add(new Node { Pos = pts[^1] });
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!animationsEnabled || !IsVisible || traces.Count == 0) return;

        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - lastTickUtc).TotalSeconds, 0.001, 0.1);
        lastTickUtc = now;

        // Calm Arc-Reactor watermark rotation (~3.5 deg/sec)
        reticleAngle = (reticleAngle + 3.5 * dt) % 360.0;

        // Decay solder node shimmer (~0.35s)
        var decay = dt / 0.35;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Glow > 0)
                nodes[i].Glow = Math.Max(0, nodes[i].Glow - decay);
        }

        // Advance active electric jolts
        for (int i = pulses.Count - 1; i >= 0; i--)
        {
            var p = pulses[i];
            var tr = traces[p.TraceIndex];
            p.Dist += p.Speed * dt;

            var head = PointAlong(tr, Math.Clamp(p.Dist, 0, tr.TotalLen));
            for (int n = 0; n < nodes.Count; n++)
            {
                if ((nodes[n].Pos - head).LengthSquared < 64.0) // within 8px
                    nodes[n].Glow = Math.Max(nodes[n].Glow, 0.9);
            }

            if (p.Dist - p.TailLen > tr.TotalLen)
                pulses.RemoveAt(i);
        }

        // Maintain 2-3 calm electric jolts spaced apart
        nextSpawnIn -= dt;
        if (nextSpawnIn <= 0 && pulses.Count < 3)
        {
            var idx = rng.Next(traces.Count);
            if (!pulses.Any(p => p.TraceIndex == idx))
            {
                pulses.Add(new Pulse
                {
                    TraceIndex = idx,
                    Dist = 0,
                    Speed = 95.0 + rng.NextDouble() * 60.0,
                    TailLen = 58.0 + rng.NextDouble() * 20.0,
                });
            }
            nextSpawnIn = 1.45 + rng.NextDouble() * 1.55;
        }

        InvalidateVisual();
    }

    private static Point PointAlong(Trace tr, double dist)
    {
        if (dist <= 0) return tr.Points[0];
        if (dist >= tr.TotalLen) return tr.Points[^1];
        for (int i = 1; i < tr.CumLen.Length; i++)
        {
            if (dist <= tr.CumLen[i])
            {
                var segStart = tr.CumLen[i - 1];
                var segLen = tr.CumLen[i] - segStart;
                var f = segLen > 0.0001 ? (dist - segStart) / segLen : 0;
                var a = tr.Points[i - 1];
                var b = tr.Points[i];
                return new Point(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
            }
        }
        return tr.Points[^1];
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;

        // 0. Ultra-faint holographic telemetry crosshair grid (44px pitch)
        const double pitch = 44.0;
        for (double gx = pitch; gx < w; gx += pitch)
        {
            for (double gy = pitch; gy < h; gy += pitch)
            {
                dc.DrawLine(gridPen, new Point(gx - 2.2, gy), new Point(gx + 2.2, gy));
                dc.DrawLine(gridPen, new Point(gx, gy - 2.2), new Point(gx, gy + 2.2));
            }
        }

        // 1. 3-ring counter-rotating Stark telemetry compass watermark (bottom-right)
        var center = new Point(w - 64, h - 58);
        dc.DrawEllipse(null, reticlePen, center, 114, 114);
        dc.PushTransform(new RotateTransform(reticleAngle, center.X, center.Y));
        dc.DrawEllipse(null, reticleDashPen, center, 92, 92);
        // 36 subtle degree ticks
        for (int tIdx = 0; tIdx < 36; tIdx++)
        {
            var rad = tIdx * (Math.PI * 2.0 / 36.0);
            var len = tIdx % 3 == 0 ? 7.0 : 3.5;
            dc.DrawLine(reticlePen,
                new Point(center.X + Math.Cos(rad) * (104 - len), center.Y + Math.Sin(rad) * (104 - len)),
                new Point(center.X + Math.Cos(rad) * 104, center.Y + Math.Sin(rad) * 104));
        }
        dc.Pop();
        dc.PushTransform(new RotateTransform(-reticleAngle * 0.72, center.X, center.Y));
        dc.DrawEllipse(null, reticleDashPen, center, 66, 66);
        for (int a = 0; a < 3; a++)
        {
            var a0 = a * 120.0 * Math.PI / 180.0;
            var a1 = (a * 120.0 + 48.0) * Math.PI / 180.0;
            var p0 = new Point(center.X + Math.Cos(a0) * 78, center.Y + Math.Sin(a0) * 78);
            var p1 = new Point(center.X + Math.Cos(a1) * 78, center.Y + Math.Sin(a1) * 78);
            var arc = new StreamGeometry();
            using (var ctx = arc.Open())
            {
                ctx.BeginFigure(p0, false, false);
                ctx.ArcTo(p1, new Size(78, 78), 0, false, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            dc.DrawGeometry(null, reticleArcPen, arc);
        }
        dc.Pop();
        dc.DrawEllipse(null, reticlePen, center, 34, 34);

        // 2. Etched orthogonal + 45° PCB circuit traces
        for (int i = 0; i < traces.Count; i++)
        {
            var pts = traces[i].Points;
            for (int j = 1; j < pts.Length; j++)
                dc.DrawLine(tracePen, pts[j - 1], pts[j]);
        }

        // 3. Solder nodes & vias (with vivid shimmer when a pulse crosses)
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            dc.DrawEllipse(nodeBaseBrush, null, n.Pos, 2.2, 2.2);
            if (n.Glow > 0.02)
            {
                var gi = Math.Clamp((int)(n.Glow * (GlowBrushes.Length - 1)), 0, GlowBrushes.Length - 1);
                var brush = (i % 4 == 0) ? goldGlowBrush : GlowBrushes[gi];
                dc.DrawEllipse(brush, null, n.Pos, 2.8 + n.Glow * 3.6, 2.8 + n.Glow * 3.6);
            }
        }

        // 4. Slow electric jolts gliding along trace polylines
        for (int i = 0; i < pulses.Count; i++)
        {
            var p = pulses[i];
            var tr = traces[p.TraceIndex];
            const int segments = 10;
            for (int s = 0; s < segments; s++)
            {
                var d0 = p.Dist - p.TailLen * ((double)(s + 1) / segments);
                var d1 = p.Dist - p.TailLen * ((double)s / segments);
                if (d1 <= 0 || d0 >= tr.TotalLen) continue;
                var a = PointAlong(tr, Math.Clamp(d0, 0, tr.TotalLen));
                var b = PointAlong(tr, Math.Clamp(d1, 0, tr.TotalLen));
                var strength = 1.0 - (double)s / segments; // 1.0 at head -> 0.1 at tail
                var pi = Math.Clamp((int)(strength * (TrailPens.Length - 1)), 0, TrailPens.Length - 1);
                dc.DrawLine(TrailPens[pi], a, b);
            }

            if (p.Dist >= 0 && p.Dist <= tr.TotalLen)
            {
                var head = PointAlong(tr, p.Dist);
                dc.DrawEllipse(haloBrush, null, head, 5.2, 5.2);
                dc.DrawEllipse(coreBrush, null, head, 2.0, 2.0);
            }
        }
    }
}
