using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Cursor-centered 8-slice Stark Arc-Reactor Radial Command Wheel.
/// Click any slice or press 1-8 for instant action; Esc or clicking outside closes cleanly.
/// </summary>
internal sealed class RadialWheelOverlay : Window
{
    private const double SizeDip = 340;
    private const double Center = SizeDip * 0.5;
    private const double InnerR = 46;
    private const double OuterR = 148;

    private static readonly (string Id, string Label)[] Slices =
    {
        ("snip", "1 · Snip"),
        ("translate", "2 · Translate"),
        ("meeting", "3 · Meeting"),
        ("subtitles", "4 · Subtitles"),
        ("clipboard", "5 · Clipboard"),
        ("timeline", "6 · Recall"),
        ("browser", "7 · Browser"),
        ("directive", "8 · Directive"),
    };

    private Action<string>? onCommand;

    public RadialWheelOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = SizeDip;
        Height = SizeDip;
        Title = "JARVIS Radial Wheel";

        var canvas = new Canvas { Width = SizeDip, Height = SizeDip, Background = Brushes.Transparent };
        double stepDeg = 360.0 / Slices.Length;

        for (int i = 0; i < Slices.Length; i++)
        {
            var idx = i;
            var (id, label) = Slices[i];
            double startDeg = -90.0 - stepDeg * 0.5 + i * stepDeg;
            double endDeg = startDeg + stepDeg;

            var sector = BuildSectorPath(Center, Center, InnerR, OuterR, startDeg, endDeg);
            sector.Fill = new SolidColorBrush(Color.FromArgb(0xCE, 0x07, 0x15, 0x26));
            sector.Stroke = new SolidColorBrush(Color.FromArgb(0x88, 0x00, 0xE5, 0xFF));
            sector.StrokeThickness = 1.0;
            sector.Cursor = Cursors.Hand;

            sector.MouseEnter += (_, _) =>
            {
                sector.Fill = new SolidColorBrush(Color.FromArgb(0xEB, 0x0B, 0x45, 0x62));
                sector.Stroke = Look.Accent;
                sector.StrokeThickness = 1.8;
            };
            sector.MouseLeave += (_, _) =>
            {
                sector.Fill = new SolidColorBrush(Color.FromArgb(0xCE, 0x07, 0x15, 0x26));
                sector.Stroke = new SolidColorBrush(Color.FromArgb(0x88, 0x00, 0xE5, 0xFF));
                sector.StrokeThickness = 1.0;
            };
            sector.MouseLeftButtonUp += (_, _) => Fire(id);
            canvas.Children.Add(sector);

            double midRad = (startDeg + stepDeg * 0.5) * Math.PI / 180.0;
            double textR = (InnerR + OuterR) * 0.5 + 4;
            var tb = new TextBlock
            {
                Text = label,
                Foreground = Look.Ink,
                FontFamily = Look.Mono,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                IsHitTestVisible = false,
                TextAlignment = TextAlignment.Center,
            };
            tb.Measure(new Size(120, 40));
            Canvas.SetLeft(tb, Center + Math.Cos(midRad) * textR - tb.DesiredSize.Width * 0.5);
            Canvas.SetTop(tb, Center + Math.Sin(midRad) * textR - tb.DesiredSize.Height * 0.5);
            canvas.Children.Add(tb);
            _ = idx;
        }

        // Center Arc-Reactor close orb
        var orb = new Ellipse
        {
            Width = InnerR * 1.72,
            Height = InnerR * 1.72,
            Fill = new SolidColorBrush(Color.FromArgb(0xEC, 0x05, 0x11, 0x20)),
            Stroke = Look.Accent,
            StrokeThickness = 1.8,
            Cursor = Cursors.Hand,
            Effect = Look.CyanGlow(14, 0.55),
        };
        Canvas.SetLeft(orb, Center - orb.Width * 0.5);
        Canvas.SetTop(orb, Center - orb.Height * 0.5);
        orb.MouseLeftButtonUp += (_, _) => Hide();
        canvas.Children.Add(orb);

        var centerText = new TextBlock
        {
            Text = "J.A.R.V.I.S",
            FontFamily = Look.Mono,
            FontSize = 8.5,
            FontWeight = FontWeights.Bold,
            Foreground = Look.Accent,
            IsHitTestVisible = false,
        };
        centerText.Measure(new Size(100, 20));
        Canvas.SetLeft(centerText, Center - centerText.DesiredSize.Width * 0.5);
        Canvas.SetTop(centerText, Center - centerText.DesiredSize.Height * 0.5);
        canvas.Children.Add(centerText);

        Content = canvas;
        SourceInitialized += (_, _) => Look.Protect(this);
        Deactivated += (_, _) => Hide();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); return; }
            int num = e.Key switch
            {
                Key.D1 or Key.NumPad1 => 0,
                Key.D2 or Key.NumPad2 => 1,
                Key.D3 or Key.NumPad3 => 2,
                Key.D4 or Key.NumPad4 => 3,
                Key.D5 or Key.NumPad5 => 4,
                Key.D6 or Key.NumPad6 => 5,
                Key.D7 or Key.NumPad7 => 6,
                Key.D8 or Key.NumPad8 => 7,
                _ => -1,
            };
            if (num >= 0 && num < Slices.Length)
                Fire(Slices[num].Id);
        };
    }

    public void OpenAtCursor(Action<string> onCommand)
    {
        this.onCommand = onCommand;
        var ptr = Input.Pointer;
        var (mx, my) = DeviceToDipScaleAt(ptr);
        var cx = ptr.X * mx;
        var cy = ptr.Y * my;

        Left = Math.Clamp(cx - SizeDip * 0.5, SystemParameters.VirtualScreenLeft + 6, Math.Max(6, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - SizeDip - 6));
        Top = Math.Clamp(cy - SizeDip * 0.5, SystemParameters.VirtualScreenTop + 6, Math.Max(6, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - SizeDip - 6));
        Show();
        Activate();
        Focus();
    }

    private void Fire(string id)
    {
        Hide();
        onCommand?.Invoke(id);
    }

    private static (double Mx, double My) DeviceToDipScaleAt(PointD pt)
    {
        try
        {
            var mon = MonitorFromPoint(new POINT { X = (int)Math.Round(pt.X), Y = (int)Math.Round(pt.Y) }, MONITOR_DEFAULTTONEAREST);
            if (GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out var dx, out var dy) == 0 && dx > 0 && dy > 0)
                return (96.0 / dx, 96.0 / dy);
        }
        catch { }
        return (1.0, 1.0);
    }

    private static Path BuildSectorPath(double cx, double cy, double rIn, double rOut, double startDeg, double endDeg)
    {
        const double gap = 1.6;
        double a0 = (startDeg + gap) * Math.PI / 180.0;
        double a1 = (endDeg - gap) * Math.PI / 180.0;

        Point P(double r, double a) => new(cx + Math.Cos(a) * r, cy + Math.Sin(a) * r);
        var pOuterStart = P(rOut, a0);
        var pOuterEnd = P(rOut, a1);
        var pInnerEnd = P(rIn, a1);
        var pInnerStart = P(rIn, a0);

        var fig = new PathFigure { StartPoint = pOuterStart, IsClosed = true };
        fig.Segments.Add(new ArcSegment(pOuterEnd, new Size(rOut, rOut), 0, false, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(pInnerEnd, true));
        fig.Segments.Add(new ArcSegment(pInnerStart, new Size(rIn, rIn), 0, false, SweepDirection.Counterclockwise, true));

        return new Path { Data = new PathGeometry(new[] { fig }) };
    }
}
