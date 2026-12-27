using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Transparent, click-through, capture-excluded overlay for SkyDive-style freehand sketching,
/// translucent marker highlighting, multi-color shapes, translation pills, and floating callout notes
/// directly on screen across mixed-DPI multi-monitor desktops via <see cref="DpiSpace"/>.
/// </summary>
internal sealed class AnnotationOverlay : Window
{
    public const int DefaultTtlMs = 90_000;
    private static readonly Color DefaultCyan = Color.FromRgb(0x00, 0xE5, 0xFF);
    private static readonly Brush TranslationPillBg = HologramPalette.FrozenBrush(Color.FromArgb(0xE8, 0x07, 0x13, 0x22));
    private static readonly Brush TranslationPillBorder = HologramPalette.FrozenBrush(Color.FromArgb(0xB8, 0x00, 0xE5, 0xFF));

    private sealed record Entry(UIElement Element, DateTimeOffset ExpiresAt)
    {
        public DateTimeOffset ExpiresAt { get; set; } = ExpiresAt;
    }

    private readonly Canvas canvas = new() { IsHitTestVisible = false, Background = Brushes.Transparent };
    private readonly List<Entry> entries = new();
    private readonly DispatcherTimer timer;
    private nint hwnd;

    /// <summary>Controls subtle live ink-flow stroke animations.</summary>
    public bool AnimationsEnabled { get; set; } = true;

    public AnnotationOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "JARVIS Screen Overlay";
        Content = canvas;

        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => Prune();

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0)
            {
                var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE)
                         | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)ex);
                Look.Protect(this);
            }
        };
    }

    private static Color ParseColor(string? name, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        var key = name.Trim().ToLowerInvariant();
        if (key[0] == '#')
        {
            try
            {
                if (key.Length == 7)
                {
                    var r = Convert.ToByte(key.Substring(1, 2), 16);
                    var g = Convert.ToByte(key.Substring(3, 2), 16);
                    var b = Convert.ToByte(key.Substring(5, 2), 16);
                    return Color.FromRgb(r, g, b);
                }
                if (key.Length == 9)
                {
                    var a = Convert.ToByte(key.Substring(1, 2), 16);
                    var r = Convert.ToByte(key.Substring(3, 2), 16);
                    var g = Convert.ToByte(key.Substring(5, 2), 16);
                    var b = Convert.ToByte(key.Substring(7, 2), 16);
                    return Color.FromArgb(a, r, g, b);
                }
            }
            catch { }
            return fallback;
        }
        return key switch
        {
            "red" or "crimson" => Color.FromRgb(0xFF, 0x47, 0x57),
            "orange" or "amber" => Color.FromRgb(0xFF, 0x9F, 0x43),
            "yellow" => Color.FromRgb(0xFF, 0xE6, 0x00),
            "green" or "lime" => Color.FromRgb(0x2E, 0xD5, 0x73),
            "cyan" => DefaultCyan,
            "blue" => Color.FromRgb(0x3B, 0x82, 0xF6),
            "purple" or "violet" => Color.FromRgb(0xA8, 0x55, 0xF7),
            "pink" or "magenta" => Color.FromRgb(0xFF, 0x6B, 0x9D),
            "white" => Color.FromRgb(0xFF, 0xFF, 0xFF),
            "black" => Color.FromRgb(0x11, 0x18, 0x27),
            "gray" or "grey" => Color.FromRgb(0x94, 0xA3, 0xB8),
            _ => fallback,
        };
    }

    private static DropShadowEffect SoftGlow(Color color, double blur = 12, double opacity = 0.65) => new()
    {
        Color = color,
        BlurRadius = blur,
        ShadowDepth = 0,
        Opacity = opacity,
    };

    private static DropShadowEffect InkContrastShadow() => new()
    {
        Color = Colors.Black,
        BlurRadius = 5,
        ShadowDepth = 0,
        Opacity = 0.58,
    };

    private void EnsureVisible()
    {
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

        if (!IsVisible)
        {
            var dipBounds = DpiSpace.PhysicalRectToDip(vx, vy, vw, vh);
            Left = dipBounds.X;
            Top = dipBounds.Y;
            Width = Math.Max(1, dipBounds.Width);
            Height = Math.Max(1, dipBounds.Height);
            Show();
        }
        if (hwnd == 0) hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0) SetWindowPos(hwnd, HWND_TOPMOST, vx, vy, vw, vh, SWP_NOACTIVATE);
        if (!timer.IsEnabled) timer.Start();
    }

    private (double Width, double Height) CanvasBounds()
    {
        var w = canvas.ActualWidth > 1 ? canvas.ActualWidth : (ActualWidth > 1 ? ActualWidth : Math.Max(1, Width));
        var h = canvas.ActualHeight > 1 ? canvas.ActualHeight : (ActualHeight > 1 ? ActualHeight : Math.Max(1, Height));
        return (w, h);
    }

    private Point ToDip(double physX, double physY)
    {
        try
        {
            if (PresentationSource.FromVisual(canvas) is not null)
                return canvas.PointFromScreen(new Point(physX, physY));
        }
        catch { }

        var dipPt = DpiSpace.PhysicalToDip(physX, physY);
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var origin = DpiSpace.PhysicalToDip(vx, vy);
        return new Point(dipPt.X - origin.X, dipPt.Y - origin.Y);
    }

    /// <summary>
    /// Draws a smooth freehand pen sketch or translucent highlighter marker stroke directly on screen.
    /// </summary>
    public void AddSketch(IReadOnlyList<PointD> physicalPoints, string? colorName, double width, bool marker, int ttlMs = DefaultTtlMs)
    {
        if (physicalPoints is null || physicalPoints.Count < 2) return;
        Dispatcher.BeginInvoke(() =>
        {
            EnsureVisible();
            var sampled = physicalPoints.Count >= 3
                ? PathMath.SampleCatmullRom(physicalPoints, spacingPx: 3.0)
                : PathMath.SamplePolyline(physicalPoints, spacingPx: 3.0);
            if (sampled.Count < 2) return;

            var dipPts = new Point[sampled.Count];
            double totalLen = 0;
            for (int i = 0; i < sampled.Count; i++)
            {
                dipPts[i] = ToDip(sampled[i].X, sampled[i].Y);
                if (i > 0) totalLen += (dipPts[i] - dipPts[i - 1]).Length;
            }

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(dipPts[0], isFilled: false, isClosed: false);
                ctx.PolyLineTo(dipPts.Skip(1).ToList(), isStroked: true, isSmoothJoin: true);
            }
            geo.Freeze();

            var baseColor = ParseColor(colorName, marker ? Color.FromRgb(0xFF, 0xE6, 0x00) : DefaultCyan);
            var thickness = marker ? Math.Clamp(width, 12.0, 42.0) : Math.Clamp(width, 1.5, 28.0);
            var strokeBrush = new SolidColorBrush(marker
                ? Color.FromArgb(0x5E, baseColor.R, baseColor.G, baseColor.B)
                : baseColor);
            strokeBrush.Freeze();

            var path = new Path
            {
                Data = geo,
                Stroke = strokeBrush,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
                Effect = marker ? null : InkContrastShadow(),
            };

            if (AnimationsEnabled && totalLen > 10.0)
            {
                // WPF StrokeDashArray & StrokeDashOffset are in multiples of StrokeThickness!
                var dashUnits = totalLen / Math.Max(1.0, thickness);
                path.StrokeDashArray = new DoubleCollection { dashUnits, dashUnits };
                path.StrokeDashOffset = dashUnits;
                var ms = Math.Clamp(totalLen * 0.45, 120.0, 240.0);
                var anim = new DoubleAnimation(dashUnits, 0.0, TimeSpan.FromMilliseconds(ms))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                };
                Timeline.SetDesiredFrameRate(anim, 30);
                path.BeginAnimation(Shape.StrokeDashOffsetProperty, anim);
            }

            AddEntry(path, ttlMs);
        });
    }

    /// <summary>Places a crisp, readable floating text callout pill directly on screen.</summary>
    public void AddText(PointD physicalPos, string? colorName, string text, int ttlMs = DefaultTtlMs)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Dispatcher.BeginInvoke(() =>
        {
            EnsureVisible();
            var pt = ToDip(physicalPos.X, physicalPos.Y);
            var (cw, ch) = CanvasBounds();
            var col = ParseColor(colorName, DefaultCyan);
            var accentBrush = new SolidColorBrush(col);
            accentBrush.Freeze();

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xDE, 0x08, 0x11, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xB8, col.R, col.G, col.B)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Effect = InkContrastShadow(),
                IsHitTestVisible = false,
                Child = new DockPanel
                {
                    Children =
                    {
                        new Border { Width = 3, Background = accentBrush, CornerRadius = new CornerRadius(2, 0, 0, 2) },
                        new TextBlock
                        {
                            Text = text.Trim(),
                            Foreground = Brushes.White,
                            FontFamily = Look.Font,
                            FontSize = 13.5,
                            FontWeight = FontWeights.SemiBold,
                            TextWrapping = TextWrapping.Wrap,
                            MaxWidth = 340,
                            Margin = new Thickness(9, 5, 10, 5),
                        },
                    },
                },
            };

            var clampedX = Math.Clamp(pt.X, 6, Math.Max(6, cw - 220));
            var clampedY = Math.Clamp(pt.Y, 6, Math.Max(6, ch - 60));
            Canvas.SetLeft(card, clampedX);
            Canvas.SetTop(card, clampedY);
            AddEntry(card, ttlMs);
        });
    }

    public void AddBox(RectD physicalRect, string label, string? colorName = null, int ttlMs = DefaultTtlMs)
    {
        Dispatcher.BeginInvoke(() =>
        {
            EnsureVisible();
            var tl = ToDip(physicalRect.MinX, physicalRect.MinY);
            var br = ToDip(physicalRect.MaxX, physicalRect.MaxY);
            var dipRect = DpiSpace.PhysicalRectToDip(physicalRect);
            var w = Math.Max(12, br.X > tl.X ? br.X - tl.X : dipRect.Width);
            var h = Math.Max(12, br.Y > tl.Y ? br.Y - tl.Y : dipRect.Height);
            var col = ParseColor(colorName, DefaultCyan);
            var strokeBrush = new SolidColorBrush(col);
            strokeBrush.Freeze();

            var group = new Canvas { IsHitTestVisible = false };
            var fill = new SolidColorBrush(Color.FromArgb(0x20, col.R, col.G, col.B));
            fill.Freeze();

            var rect = new Rectangle
            {
                Width = w,
                Height = h,
                Fill = fill,
                Stroke = new SolidColorBrush(Color.FromArgb(0xAA, col.R, col.G, col.B)),
                StrokeThickness = 1.6,
                RadiusX = 4,
                RadiusY = 4,
                Effect = SoftGlow(col, 12, 0.55),
            };
            Canvas.SetLeft(rect, tl.X);
            Canvas.SetTop(rect, tl.Y);
            group.Children.Add(rect);

            // Clean corner brackets
            var cornerLen = Math.Min(16, Math.Min(w, h) * 0.35);
            void Corner(double x, double y, double dx, double dy)
            {
                var p = new Polyline
                {
                    Stroke = strokeBrush,
                    StrokeThickness = 2.6,
                    Points = new PointCollection { new(x + dx, y), new(x, y), new(x, y + dy) },
                    Effect = SoftGlow(col, 9, 0.75),
                };
                group.Children.Add(p);
            }
            Corner(tl.X, tl.Y, cornerLen, cornerLen);
            Corner(tl.X + w, tl.Y, -cornerLen, cornerLen);
            Corner(tl.X, tl.Y + h, cornerLen, -cornerLen);
            Corner(tl.X + w, tl.Y + h, -cornerLen, -cornerLen);

            if (!string.IsNullOrWhiteSpace(label))
            {
                var tag = MakeTag(label, col);
                Canvas.SetLeft(tag, Math.Max(4, tl.X));
                Canvas.SetTop(tag, Math.Max(4, tl.Y - 26));
                group.Children.Add(tag);
            }

            AddEntry(group, ttlMs);
        });
    }

    public void AddLineOrArrow(bool arrow, PointD from, PointD to, string label, string? colorName = null, int ttlMs = DefaultTtlMs)
    {
        Dispatcher.BeginInvoke(() =>
        {
            EnsureVisible();
            var p1 = ToDip(from.X, from.Y);
            var p2 = ToDip(to.X, to.Y);
            var col = ParseColor(colorName, DefaultCyan);
            var strokeBrush = new SolidColorBrush(col);
            strokeBrush.Freeze();
            var group = new Canvas { IsHitTestVisible = false };

            var line = new Line
            {
                X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y,
                Stroke = strokeBrush,
                StrokeThickness = 3.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Effect = InkContrastShadow(),
            };
            group.Children.Add(line);

            if (arrow)
            {
                var angle = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);
                const double head = 15;
                var a1 = new Point(p2.X - head * Math.Cos(angle - 0.45), p2.Y - head * Math.Sin(angle - 0.45));
                var a2 = new Point(p2.X - head * Math.Cos(angle + 0.45), p2.Y - head * Math.Sin(angle + 0.45));
                var poly = new Polygon
                {
                    Fill = strokeBrush,
                    Points = new PointCollection { p2, a1, a2 },
                    Effect = InkContrastShadow(),
                };
                group.Children.Add(poly);
            }

            if (!string.IsNullOrWhiteSpace(label))
            {
                var tag = MakeTag(label, col);
                Canvas.SetLeft(tag, Math.Max(4, (p1.X + p2.X) / 2 - 20));
                Canvas.SetTop(tag, Math.Max(4, (p1.Y + p2.Y) / 2 - 28));
                group.Children.Add(tag);
            }

            AddEntry(group, ttlMs);
        });
    }

    public void AddCircle(PointD center, double radiusPx, string label, string? colorName = null, int ttlMs = DefaultTtlMs)
    {
        Dispatcher.BeginInvoke(() =>
        {
            EnsureVisible();
            var c = ToDip(center.X, center.Y);
            var (sx, _) = DpiSpace.GetScaleForVisual(canvas);
            var r = Math.Max(14, radiusPx / Math.Max(0.1, sx));
            var hasCustomColor = !string.IsNullOrWhiteSpace(colorName);
            var col = ParseColor(colorName, DefaultCyan);
            var strokeBrush = new SolidColorBrush(col);
            strokeBrush.Freeze();
            var group = new Canvas { IsHitTestVisible = false };

            var outer = new Ellipse
            {
                Width = r * 2,
                Height = r * 2,
                Stroke = strokeBrush,
                StrokeThickness = hasCustomColor ? 3.2 : 2.6,
                Fill = new SolidColorBrush(Color.FromArgb(hasCustomColor ? (byte)0x12 : (byte)0x18, col.R, col.G, col.B)),
                Effect = hasCustomColor ? InkContrastShadow() : SoftGlow(col, 14, 0.8),
            };
            Canvas.SetLeft(outer, c.X - r);
            Canvas.SetTop(outer, c.Y - r);
            group.Children.Add(outer);

            if (!hasCustomColor)
            {
                var inner = new Ellipse
                {
                    Width = r * 1.45,
                    Height = r * 1.45,
                    Stroke = new SolidColorBrush(Color.FromArgb(0xAA, 0x99, 0xF6, 0xFF)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                };
                Canvas.SetLeft(inner, c.X - r * 0.725);
                Canvas.SetTop(inner, c.Y - r * 0.725);
                group.Children.Add(inner);
            }

            if (!string.IsNullOrWhiteSpace(label))
            {
                var tag = MakeTag(label, col);
                Canvas.SetLeft(tag, Math.Max(4, c.X - r));
                Canvas.SetTop(tag, Math.Max(4, c.Y - r - 28));
                group.Children.Add(tag);
            }

            AddEntry(group, ttlMs);
        });
    }

    public void ClearAll()
    {
        Dispatcher.BeginInvoke(() =>
        {
            entries.Clear();
            canvas.Children.Clear();
            timer.Stop();
            Hide();
        });
    }

    /// <summary>
    /// Renders a sleek translucent Liquid-Glass translated text pill directly over an OCR bounding box.
    /// Uses <see cref="DpiSpace.PhysicalRectToDip(RectD)"/> and local canvas projection so pills align
    /// pixel-accurately across mixed-DPI multi-monitor setups (including negative left/top monitors).
    /// </summary>
    public void AddTranslationPill(RectD physRect, string translatedText, int ttlMs = 35_000)
    {
        if (string.IsNullOrWhiteSpace(translatedText)) return;
        Dispatcher.BeginInvoke(() =>
        {
            EnsureVisible();
            var dipRect = DpiSpace.PhysicalRectToDip(physRect);
            var tl = ToDip(physRect.MinX, physRect.MinY);
            var br = ToDip(physRect.MaxX, physRect.MaxY);
            var w = Math.Max(40, br.X > tl.X ? br.X - tl.X : dipRect.Width);
            var (cw, ch) = CanvasBounds();

            var maxW = Math.Clamp(Math.Max(w + 60, 260), 120, Math.Max(120, cw - 12));
            var pill = new Border
            {
                Background = TranslationPillBg,
                BorderBrush = TranslationPillBorder,
                BorderThickness = new Thickness(0.9),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 2, 5, 2),
                MaxWidth = maxW,
                Effect = InkContrastShadow(),
                Child = new TextBlock
                {
                    Text = translatedText.Trim(),
                    Foreground = Look.Ink,
                    FontFamily = Look.Font,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            Canvas.SetLeft(pill, Math.Clamp(tl.X - 3, 4, Math.Max(4, cw - 64)));
            Canvas.SetTop(pill, Math.Clamp(tl.Y - 2, 4, Math.Max(4, ch - 28)));
            AddEntry(pill, ttlMs);
        });
    }

    private void AddEntry(UIElement el, int ttlMs)
    {
        var until = DateTimeOffset.UtcNow.AddMilliseconds(Math.Max(1500, ttlMs));
        // Cohesive TTL: adding a new stroke keeps earlier strokes of the same sketch alive together.
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].ExpiresAt < until) entries[i].ExpiresAt = until;
        canvas.Children.Add(el);
        entries.Add(new Entry(el, until));
    }

    private void Prune()
    {
        var now = DateTimeOffset.UtcNow;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].ExpiresAt <= now)
            {
                canvas.Children.Remove(entries[i].Element);
                entries.RemoveAt(i);
            }
        }
        if (entries.Count == 0)
        {
            timer.Stop();
            Hide();
        }
    }

    private static Border MakeTag(string label, Color col) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x07, 0x10, 0x1D)),
        BorderBrush = new SolidColorBrush(col),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(8, 2, 8, 2),
        Effect = SoftGlow(col, 8, 0.45),
        Child = new TextBlock
        {
            Text = label,
            Foreground = Look.Ink,
            FontFamily = Look.Mono,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
        },
    };
}
