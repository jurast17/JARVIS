using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Full-virtual-screen Stark visual region lasso ("Snip &amp; Ask").
/// Lets the owner drag a cyan marquee over any region on screen, captures a crisp 1:1 crop + OCR,
/// and shows quick action chips (Explain, Translate UA/EN, Copy OCR) plus a custom question input.
/// </summary>
internal sealed class SnipOverlay : Window
{
    private readonly Canvas canvas = new() { Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x55, 0x04, 0x0A, 0x14)) };
    private readonly Border marquee = new()
    {
        BorderBrush = Look.Accent,
        BorderThickness = new Thickness(1.6),
        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1E, 0x00, 0xE5, 0xFF)),
        CornerRadius = new CornerRadius(4),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock sizeBadge = new()
    {
        Foreground = Look.Ink,
        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xDD, 0x06, 0x12, 0x20)),
        FontFamily = Look.Mono,
        FontSize = 10,
        Padding = new Thickness(5, 2, 5, 2),
        Visibility = Visibility.Collapsed,
    };
    private readonly Border promptCard = new()
    {
        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xF0, 0x07, 0x12, 0x20)),
        BorderBrush = Look.Accent,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(12, 10, 12, 10),
        Width = 380,
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBox askInput = new()
    {
        Foreground = Look.Ink,
        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xAA, 0x04, 0x0B, 0x14)),
        BorderBrush = Look.Line,
        BorderThickness = new Thickness(1),
        CaretBrush = Look.Accent,
        FontFamily = Look.Font,
        FontSize = 12,
        Padding = new Thickness(8, 5, 8, 5),
        Margin = new Thickness(0, 8, 0, 0),
    };

    private System.Windows.Point dragStart;
    private bool dragging;
    private RectD capturedPhys;
    private Glimpse? capturedGlimpse;
    private string capturedOcr = "";
    private Action<string, Glimpse>? onSubmit;
    private Action<RectD, string>? onTranslate;

    public SnipOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Cursor = Cursors.Cross;
        Title = "JARVIS Snip & Ask";

        canvas.Children.Add(marquee);
        canvas.Children.Add(sizeBadge);
        canvas.Children.Add(promptCard);

        var cardStack = new StackPanel();
        cardStack.Children.Add(new TextBlock
        {
            Text = L.T("SNIP & ASK // REGION CAPTURED", "ВИДІЛЕНА ОБЛАСТЬ // ЩО ЗРОБИТИ?"),
            FontFamily = Look.Mono,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = Look.Accent,
            Margin = new Thickness(0, 0, 0, 6),
        });
        var chips = new WrapPanel();
        void AddQuick(string label, Action click)
        {
            var b = new Button { Content = label, Padding = new Thickness(9, 3, 9, 3), FontSize = 11, Margin = new Thickness(0, 0, 6, 4) };
            b.Click += (_, _) => click();
            chips.Children.Add(b);
        }
        AddQuick(L.T("Explain", "Поясни"), () => Submit("Explain what is shown in this snipped region concisely."));
        AddQuick("→ UA", () => Translate("uk"));
        AddQuick("→ EN", () => Translate("en"));
        AddQuick(L.T("Copy OCR", "Копіювати текст"), () =>
        {
            if (!string.IsNullOrWhiteSpace(capturedOcr))
                try { Clipboard.SetText(capturedOcr); } catch { }
            CloseQuiet();
        });
        cardStack.Children.Add(chips);
        cardStack.Children.Add(askInput);
        cardStack.Children.Add(new TextBlock
        {
            Text = L.T("Enter to ask · Esc to cancel", "Enter — запитати · Esc — скасувати"),
            FontFamily = Look.Mono,
            FontSize = 9,
            Foreground = Look.Soft,
            Margin = new Thickness(0, 4, 0, 0),
        });
        promptCard.Child = cardStack;
        Content = canvas;

        SourceInitialized += (_, _) => Look.Protect(this);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseQuiet(); };
        askInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                var q = askInput.Text.Trim();
                Submit(q.Length > 0 ? q : "Explain what is shown in this snipped region.");
                e.Handled = true;
            }
        };
        canvas.MouseLeftButtonDown += OnDown;
        canvas.MouseMove += OnMove;
        canvas.MouseLeftButtonUp += OnUp;
    }

    public void OpenLasso(nint targetHwnd, Action<string, Glimpse> onSubmit, Action<RectD, string> onTranslate)
    {
        this.onSubmit = onSubmit;
        this.onTranslate = onTranslate;
        capturedGlimpse = null;
        capturedOcr = "";
        askInput.Clear();
        promptCard.Visibility = Visibility.Collapsed;
        marquee.Visibility = Visibility.Collapsed;
        sizeBadge.Visibility = Visibility.Collapsed;
        Cursor = Cursors.Cross;
        dragging = false;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = Math.Max(1, SystemParameters.VirtualScreenWidth);
        Height = Math.Max(1, SystemParameters.VirtualScreenHeight);
        Opacity = 1;
        Show();
        Activate();
        Focus();
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (promptCard.Visibility == Visibility.Visible) return;
        dragStart = e.GetPosition(canvas);
        dragging = true;
        marquee.Visibility = Visibility.Visible;
        sizeBadge.Visibility = Visibility.Visible;
        Canvas.SetLeft(marquee, dragStart.X);
        Canvas.SetTop(marquee, dragStart.Y);
        marquee.Width = 0;
        marquee.Height = 0;
        canvas.CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        var cur = e.GetPosition(canvas);
        var x = Math.Min(dragStart.X, cur.X);
        var y = Math.Min(dragStart.Y, cur.Y);
        var w = Math.Abs(cur.X - dragStart.X);
        var h = Math.Abs(cur.Y - dragStart.Y);
        Canvas.SetLeft(marquee, x);
        Canvas.SetTop(marquee, y);
        marquee.Width = w;
        marquee.Height = h;
        sizeBadge.Text = $"{(int)w} × {(int)h}";
        Canvas.SetLeft(sizeBadge, x);
        Canvas.SetTop(sizeBadge, Math.Max(4, y - 20));
    }

    private async void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        canvas.ReleaseMouseCapture();

        var cur = e.GetPosition(canvas);
        var x = Math.Min(dragStart.X, cur.X);
        var y = Math.Min(dragStart.Y, cur.Y);
        var w = Math.Abs(cur.X - dragStart.X);
        var h = Math.Abs(cur.Y - dragStart.Y);
        if (w < 20 || h < 20)
        {
            CloseQuiet();
            return;
        }

        // Convert DIP coordinates to physical pixels.
        var (sx, sy) = DipToDeviceScale();
        capturedPhys = new RectD(
            (Left + x) * sx,
            (Top + y) * sy,
            w * sx,
            h * sy);

        // Hide overlay momentarily so the captured pixels are completely clean.
        Opacity = 0;
        await Task.Delay(55);

        try
        {
            var front = Front.Current() ?? new Front(0, 0, 0, "explorer.exe", "Desktop");
            var (glimpse, ocrText) = await Task.Run(() =>
            {
                var g = ScreenLook.Crop(front, capturedPhys, grid: false);
                var pw = Math.Max(8, (int)Math.Round(capturedPhys.Width));
                var ph = Math.Max(8, (int)Math.Round(capturedPhys.Height));
                using var bmp = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var gr = Graphics.FromImage(bmp))
                    gr.CopyFromScreen((int)Math.Round(capturedPhys.X), (int)Math.Round(capturedPhys.Y), 0, 0, new System.Drawing.Size(pw, ph), CopyPixelOperation.SourceCopy);
                var lines = OcrFallback.RecognizeBitmap(bmp, capturedPhys).Select(it => it.Text);
                return (g, string.Join("\n", lines));
            });
            capturedGlimpse = glimpse;
            capturedOcr = ocrText;
        }
        catch (Exception ex)
        {
            Native.Log("snip capture", ex);
            CloseQuiet();
            return;
        }

        Opacity = 1;
        Cursor = Cursors.Arrow;
        sizeBadge.Visibility = Visibility.Collapsed;
        promptCard.Visibility = Visibility.Visible;
        var cardX = Math.Clamp(x, 12, Math.Max(12, ActualWidth - promptCard.Width - 16));
        var cardY = Math.Clamp(y + h + 10, 12, Math.Max(12, ActualHeight - 150));
        Canvas.SetLeft(promptCard, cardX);
        Canvas.SetTop(promptCard, cardY);
        askInput.Focus();
    }

    private void Submit(string prompt)
    {
        var g = capturedGlimpse;
        CloseQuiet();
        if (g is not null) onSubmit?.Invoke(prompt, g);
    }

    private void Translate(string targetLang)
    {
        var r = capturedPhys;
        CloseQuiet();
        onTranslate?.Invoke(r, targetLang);
    }

    private void CloseQuiet()
    {
        dragging = false;
        promptCard.Visibility = Visibility.Collapsed;
        marquee.Visibility = Visibility.Collapsed;
        sizeBadge.Visibility = Visibility.Collapsed;
        Hide();
    }

    private (double Sx, double Sy) DipToDeviceScale()
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is { } ct)
            return (ct.TransformToDevice.M11, ct.TransformToDevice.M22);
        return (1.0, 1.0);
    }
}
