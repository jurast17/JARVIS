using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Draggable, capture-excluded floating Liquid-Glass live subtitle bar.
/// Displays real-time loopback/mic captions plus optional EN &lt;-&gt; UA translation line.
/// </summary>
internal sealed class SubtitleOverlay : Window
{
    private readonly HudGlassCard shell;
    private readonly TextBlock speakerText = new() { FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Accent };
    private readonly TextBlock captionText = new() { FontFamily = Look.Font, FontSize = 16, FontWeight = FontWeights.Medium, Foreground = Look.Ink, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock translatedText = new() { FontFamily = Look.Font, FontSize = 14, Foreground = Look.Accent, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer fadeTimer;
    private readonly Action<string> onModeChange;
    private readonly Action onCloseRequested;

    public SubtitleOverlay(Action<string> onModeChange, Action onCloseRequested)
    {
        this.onModeChange = onModeChange;
        this.onCloseRequested = onCloseRequested;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 760;
        SizeToContent = SizeToContent.Height;
        Title = "JARVIS Live Subtitles";

        Left = Math.Max(16, (SystemParameters.PrimaryScreenWidth - Width) * 0.5);
        Top = Math.Max(16, SystemParameters.PrimaryScreenHeight - 170);

        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.SizeAll };
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (id, lbl) in new[] { ("off", "Orig"), ("to_uk", "→ UA"), ("to_en", "→ EN") })
        {
            var modeCopy = id;
            var btn = new Button { Content = lbl, Padding = new Thickness(6, 1, 6, 1), FontSize = 9, Margin = new Thickness(3, 0, 0, 0) };
            btn.Click += (_, _) => onModeChange(modeCopy);
            controls.Children.Add(btn);
        }
        var closeBtn = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 1), FontSize = 11, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(4, 0, 0, 0) };
        closeBtn.Click += (_, _) => onCloseRequested();
        controls.Children.Add(closeBtn);
        DockPanel.SetDock(controls, Dock.Right);
        topBar.Children.Add(controls);
        topBar.Children.Add(speakerText);
        topBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                try { DragMove(); } catch { }
        };

        var stack = new StackPanel();
        stack.Children.Add(topBar);
        stack.Children.Add(captionText);
        stack.Children.Add(translatedText);

        shell = new HudGlassCard
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 10, 16, 12),
            Margin = new Thickness(8),
            Effect = Look.CyanGlow(14, 0.32),
            Child = stack,
        };
        Content = shell;
        speakerText.Text = L.T("LIVE SUBTITLES", "СУБТИТРИ");
        captionText.Text = L.T("Listening for speech...", "Очікування мовлення...");
        ApplyAppearance(45, "stark");
        SourceInitialized += (_, _) => Look.Protect(this);

        fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        fadeTimer.Tick += (_, _) =>
        {
            fadeTimer.Stop();
            captionText.Text = "";
            translatedText.Text = "";
            translatedText.Visibility = Visibility.Collapsed;
        };
    }

    public void ApplyAppearance(int transparency, string hudTheme = "stark")
    {
        shell.Background = Look.FloatingPanelBrush(Math.Min(transparency, 65));
        shell.BorderBrush = Look.CardBorderBrush(transparency);
        shell.SetReticleStyle(HudChrome.AccentColorForTheme(hudTheme), 0.72, 10);
    }

    public void ShowCaption(string speaker, string text, string? translated = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            speakerText.Text = string.Equals(speaker, "You", StringComparison.OrdinalIgnoreCase)
                ? L.T("YOU", "ВИ")
                : L.T("SYSTEM AUDIO", "ЗВУК ПК");
            captionText.Text = text.Trim();
            if (!string.IsNullOrWhiteSpace(translated))
            {
                translatedText.Text = translated.Trim();
                translatedText.Visibility = Visibility.Visible;
            }
            else
            {
                translatedText.Text = "";
                translatedText.Visibility = Visibility.Collapsed;
            }
            fadeTimer.Stop();
            fadeTimer.Start();
            if (!IsVisible) Show();
        });
    }
}
