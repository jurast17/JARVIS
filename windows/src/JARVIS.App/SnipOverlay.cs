using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Full-virtual-screen Stark visual region lasso ("Snip &amp; Ask").
/// Lets the owner drag a cyan marquee over any region on any monitor (mixed-DPI accurate via DpiSpace),
/// captures a crisp 1:1 physical-pixel crop + OCR, and shows quick action chips plus custom question input.
/// </summary>
internal sealed class SnipOverlay : Window
{
    private readonly Canvas canvas = new() { Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x55, 0x04, 0x0A, 0x14)) };
    private readonly Border marquee = new()
    {
        BorderBrush = Look.Accent,
        BorderThickness = new Thickness(1.6),
        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1E, 0x00, 0xE5, 0xFF)),
        CornerRadius = new CornerRadius(6),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock sizeBadge = new()
    {
        Foreground = Look.Ink,
        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xDD, 0x06, 0x12, 0x20)),
        FontFamily = Look.Mono,
        FontSize = 10,
        Padding = new Thickness(6, 2, 6, 2),
        Visibility = Visibility.Collapsed,
    };
    private readonly HudGlassCard promptCard = new()
    {
        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xF2, 0x07, 0x12, 0x20)),
        BorderBrush = Look.Accent,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(12, 10, 12, 10),
        Width = 390,
        Visibility = Visibility.Collapsed,
        Effect = Look.CyanGlow(16, 0.36),
    };
    private readonly TextBlock cardHeader = new()
    {
        FontFamily = Look.Mono,
        FontSize = 10,
        FontWeight = FontWeights.Bold,
        Foreground = Look.Accent,
        Margin = new Thickness(0, 0, 0, 6),
    };
    private readonly Button explainBtn;
    private readonly Button copyOcrBtn;
    private readonly TextBlock hintLabel = new()
    {
        FontFamily = Look.Mono,
        FontSize = 9,
        Foreground = Look.Soft,
        Margin = new Thickness(0, 4, 0, 0),
    };
    private readonly Border statusToast = new()
    {
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(8, 4, 8, 4),
        Margin = new Thickness(0, 6, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock statusToastText = new()
    {
        FontFamily = Look.Mono,
        FontSize = 10,
        TextWrapping = TextWrapping.Wrap,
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
    private readonly DispatcherTimer closeDelayTimer;

    private System.Windows.Point dragStart;
    private bool dragging;
    private RectD capturedPhys;
    private Front? capturedFront;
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
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Look.Styles() is { } styles) Resources.MergedDictionaries.Add(styles);

        canvas.Children.Add(marquee);
        canvas.Children.Add(sizeBadge);
        canvas.Children.Add(promptCard);

        var cardStack = new StackPanel();
        cardStack.Children.Add(cardHeader);

        var chips = new WrapPanel();
        Button AddQuick(string label, Action click)
        {
            var b = new Button { Content = label, Padding = new Thickness(9, 3, 9, 3), FontSize = 11, Margin = new Thickness(0, 0, 6, 4) };
            b.Click += (_, _) => click();
            chips.Children.Add(b);
            return b;
        }
        explainBtn = AddQuick("", () => Submit("Explain what is shown in this snipped region concisely."));
        AddQuick("→ UA", () => Translate("uk"));
        AddQuick("→ EN", () => Translate("en"));
        copyOcrBtn = AddQuick("", CopyOcrToClipboard);
        cardStack.Children.Add(chips);

        statusToast.Child = statusToastText;
        cardStack.Children.Add(statusToast);
        cardStack.Children.Add(askInput);
        cardStack.Children.Add(hintLabel);

        promptCard.Child = cardStack;
        Content = canvas;

        closeDelayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        closeDelayTimer.Tick += (_, _) =>
        {
            closeDelayTimer.Stop();
            CloseQuiet();
        };

        ApplyAppearance(55, "stark");
        RefreshLocale();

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

    public void ApplyAppearance(int transparency, string hudTheme = "stark")
    {
        var accent = HudChrome.AccentColorForTheme(hudTheme);
        var accentBrush = new SolidColorBrush(accent);
        accentBrush.Freeze();

        marquee.BorderBrush = accentBrush;
        marquee.Background = HologramPalette.FrozenBrush(HologramPalette.Alpha(accent, 0.14));
        cardHeader.Foreground = accentBrush;
        askInput.CaretBrush = accentBrush;
        promptCard.Background = Look.FloatingPanelBrush(Math.Min(transparency, 60));
        promptCard.BorderBrush = Look.CardBorderBrush(transparency);
        promptCard.SetReticleStyle(accent, 0.78, 10);
    }

    public void RefreshLocale()
    {
        cardHeader.Text = L.T("SNIP & ASK // REGION CAPTURED", "ВИДІЛЕНА ОБЛАСТЬ // ЩО ЗРОБИТИ?");
        explainBtn.Content = L.T("Explain", "Поясни");
        copyOcrBtn.Content = L.T("Copy OCR", "Копіювати текст");
        hintLabel.Text = L.T("Enter to ask · Esc to cancel", "Enter — запитати · Esc — скасувати");
    }

    public void OpenLasso(nint targetHwnd, Action<string, Glimpse> onSubmit, Action<RectD, string> onTranslate)
    {
        // Capture real target foreground window BEFORE activating SnipOverlay so it never captures itself!
        capturedFront = (targetHwnd != 0 ? Front.Of(targetHwnd) : null)
            ?? Front.Current()
            ?? new Front(0, 0, 0, "explorer.exe", "Desktop");

        closeDelayTimer.Stop();
        this.onSubmit = onSubmit;
        this.onTranslate = onTranslate;
        capturedGlimpse = null;
        capturedOcr = "";
        askInput.Clear();
        HideToast();
        promptCard.Visibility = Visibility.Collapsed;
        marquee.Visibility = Visibility.Collapsed;
        sizeBadge.Visibility = Visibility.Collapsed;
        Cursor = Cursors.Cross;
        dragging = false;

        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        var dipVirtual = DpiSpace.PhysicalRectToDip(vx, vy, vw, vh);

        Left = dipVirtual.X;
        Top = dipVirtual.Y;
        Width = Math.Max(1, dipVirtual.Width);
        Height = Math.Max(1, dipVirtual.Height);
        Opacity = 1;
        Show();
        DpiSpace.PositionWindowPhysical(this, vx, vy, vw, vh, noActivate: false);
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

        var (px1, py1) = DpiSpace.LocalDipToPhysical(x, y, canvas);
        var (px2, py2) = DpiSpace.LocalDipToPhysical(x + w, y + h, canvas);
        sizeBadge.Text = $"{Math.Abs(px2 - px1)} × {Math.Abs(py2 - py1)} px";
        Canvas.SetLeft(sizeBadge, x);
        Canvas.SetTop(sizeBadge, Math.Max(4, y - 22));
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
        if (w < 16 || h < 16)
        {
            CloseQuiet();
            return;
        }

        // Convert marquee corners directly via DpiSpace so mixed-DPI multi-monitor coordinates match exact physical pixels.
        var (px1, py1) = DpiSpace.LocalDipToPhysical(x, y, canvas);
        var (px2, py2) = DpiSpace.LocalDipToPhysical(x + w, y + h, canvas);
        var leftPx = Math.Min(px1, px2);
        var topPx = Math.Min(py1, py2);
        var widthPx = Math.Max(8, Math.Abs(px2 - px1));
        var heightPx = Math.Max(8, Math.Abs(py2 - py1));
        capturedPhys = new RectD(leftPx, topPx, widthPx, heightPx);

        // Hide overlay momentarily so the captured pixels are completely clean.
        Opacity = 0;
        await Task.Delay(55);

        try
        {
            var front = capturedFront ?? new Front(0, 0, 0, "explorer.exe", "Desktop");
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
        HideToast();
        promptCard.Visibility = Visibility.Visible;

        var canvasW = canvas.ActualWidth > 1 ? canvas.ActualWidth : ActualWidth;
        var canvasH = canvas.ActualHeight > 1 ? canvas.ActualHeight : ActualHeight;
        const double estCardH = 156;
        var cardX = Math.Clamp(x, 12, Math.Max(12, canvasW - promptCard.Width - 16));
        var belowY = y + h + 10;
        var cardY = belowY + estCardH <= canvasH - 12
            ? belowY
            : Math.Clamp(y - estCardH - 10, 12, Math.Max(12, canvasH - estCardH - 12));
        Canvas.SetLeft(promptCard, cardX);
        Canvas.SetTop(promptCard, cardY);
        askInput.Focus();
    }

    private void CopyOcrToClipboard()
    {
        closeDelayTimer.Stop();
        if (string.IsNullOrWhiteSpace(capturedOcr))
        {
            ShowToast(
                L.T("No readable text detected in this region.", "У виділеній області текст не знайдено."),
                isWarning: true);
            askInput.Focus();
            return;
        }

        try
        {
            Clipboard.SetText(capturedOcr);
            ShowToast(
                L.T($"Copied {capturedOcr.Length} chars to clipboard.", $"Скопійовано символів: {capturedOcr.Length}."),
                isWarning: false);
            closeDelayTimer.Start();
        }
        catch (Exception ex)
        {
            Native.Log("snip clipboard", ex);
            ShowToast(
                L.T("Clipboard busy — try again.", "Буфер обміну зайнятий — спробуйте ще раз."),
                isWarning: true);
        }
    }

    private void ShowToast(string message, bool isWarning)
    {
        statusToastText.Text = message;
        if (isWarning)
        {
            statusToastText.Foreground = Look.Warn;
            statusToast.BorderBrush = Look.Warn;
            statusToast.Background = HologramPalette.FrozenBrush(System.Windows.Media.Color.FromArgb(0x36, 0xFF, 0xB0, 0x20));
        }
        else
        {
            statusToastText.Foreground = Look.Good;
            statusToast.BorderBrush = Look.Good;
            statusToast.Background = HologramPalette.FrozenBrush(System.Windows.Media.Color.FromArgb(0x34, 0x2C, 0xE5, 0x9B));
        }
        statusToast.Visibility = Visibility.Visible;
    }

    private void HideToast()
    {
        statusToast.Visibility = Visibility.Collapsed;
        statusToastText.Text = "";
    }

    private void Submit(string prompt)
    {
        closeDelayTimer.Stop();
        var g = capturedGlimpse;
        CloseQuiet();
        if (g is not null) onSubmit?.Invoke(prompt, g);
    }

    private void Translate(string targetLang)
    {
        closeDelayTimer.Stop();
        var r = capturedPhys;
        CloseQuiet();
        onTranslate?.Invoke(r, targetLang);
    }

    private void CloseQuiet()
    {
        closeDelayTimer.Stop();
        dragging = false;
        HideToast();
        promptCard.Visibility = Visibility.Collapsed;
        marquee.Visibility = Visibility.Collapsed;
        sizeBadge.Visibility = Visibility.Collapsed;
        Hide();
    }
}
