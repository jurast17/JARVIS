using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using JARVIS.Core;
using static JARVIS.App.Native;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace JARVIS.App;

/// <summary>J.A.R.V.I.S. Liquid-Glass Hi-Tech HUD palette (obsidian glass + Arc-Reactor cyan specular borders).</summary>
internal static class Look
{
    public static readonly Brush Ink = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
    public static readonly Brush Soft = Frozen(Color.FromRgb(0xC4, 0xDF, 0xF2));
    public static readonly Brush Panel = Frozen(Color.FromArgb(0xDC, 0x07, 0x0E, 0x1A));
    public static readonly Brush Ground = Frozen(Color.FromRgb(0x06, 0x0B, 0x14));
    public static readonly Brush Sidebar = Frozen(Color.FromArgb(0xCC, 0x05, 0x0B, 0x14));
    public static readonly Brush Card = Frozen(Color.FromArgb(0xBD, 0x0C, 0x17, 0x26));
    public static readonly Brush Line = Frozen(Color.FromArgb(0x99, 0x26, 0x5A, 0x82));
    public static readonly Brush Accent = Frozen(Color.FromRgb(0x1A, 0xEB, 0xFF));
    public static readonly Brush AccentSoft = Frozen(Color.FromArgb(0x28, 0x00, 0xE5, 0xFF));
    public static readonly Brush Good = Frozen(Color.FromRgb(0x2C, 0xE5, 0x9B));
    public static readonly Brush Warn = Frozen(Color.FromRgb(0xFF, 0xB0, 0x20));
    public static readonly Brush Alert = Frozen(Color.FromRgb(0xFF, 0x4D, 0x6D));
    public static readonly Brush SpecularBorder = FrozenGradient(Color.FromArgb(0x88, 0x00, 0xE5, 0xFF), Color.FromArgb(0x32, 0x1F, 0x48, 0x6B));
    public static readonly Brush WindowGlass = FrozenTriGradient(
        Color.FromRgb(0x0C, 0x1B, 0x2E),
        Color.FromRgb(0x07, 0x0F, 0x1B),
        Color.FromRgb(0x05, 0x0A, 0x12));
    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");

    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private static LinearGradientBrush FrozenGradient(Color a, Color b)
    {
        var g = new LinearGradientBrush(a, b, 45);
        g.Freeze();
        return g;
    }

    private static LinearGradientBrush FrozenTriGradient(Color a, Color b, Color c)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        g.GradientStops.Add(new GradientStop(a, 0.0));
        g.GradientStops.Add(new GradientStop(b, 0.45));
        g.GradientStops.Add(new GradientStop(c, 1.0));
        g.Freeze();
        return g;
    }

    public static void Protect(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd != 0) _ = SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
    }

    public static DropShadowEffect CyanGlow(double blur = 18, double opacity = 0.45) => new()
    {
        Color = Color.FromRgb(0x00, 0xE5, 0xFF),
        BlurRadius = blur,
        ShadowDepth = 0,
        Opacity = opacity,
    };

    private const string StylesXaml = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <!-- Custom slim glowing liquid-glass scrollbar -->
          <Style x:Key="GlassThumb" TargetType="Thumb">
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Thumb">
                  <Border x:Name="t" Background="#5A2F76A2" BorderBrush="#6600E5FF" BorderThickness="0.6" CornerRadius="4" Margin="1"/>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="t" Property="Background" Value="#AA00B8D4"/>
                      <Setter TargetName="t" Property="BorderBrush" Value="#CC00E5FF"/>
                    </Trigger>
                    <Trigger Property="IsDragging" Value="True">
                      <Setter TargetName="t" Property="Background" Value="#EE00E5FF"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style TargetType="ScrollBar">
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="Width" Value="8"/>
            <Setter Property="MinWidth" Value="8"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ScrollBar">
                  <Grid Background="#160B1A2B" Margin="0,2">
                    <Track x:Name="PART_Track" IsDirectionReversed="True">
                      <Track.Thumb>
                        <Thumb Style="{StaticResource GlassThumb}"/>
                      </Track.Thumb>
                    </Track>
                  </Grid>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
            <Style.Triggers>
              <Trigger Property="Orientation" Value="Horizontal">
                <Setter Property="Width" Value="Auto"/>
                <Setter Property="Height" Value="8"/>
                <Setter Property="MinHeight" Value="8"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="ScrollBar">
                      <Grid Background="#160B1A2B" Margin="2,0">
                        <Track x:Name="PART_Track" IsDirectionReversed="False">
                          <Track.Thumb>
                            <Thumb Style="{StaticResource GlassThumb}"/>
                          </Track.Thumb>
                        </Track>
                      </Grid>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Trigger>
            </Style.Triggers>
          </Style>

          <Style TargetType="Button">
            <Setter Property="Foreground" Value="#FFFFFF"/>
            <Setter Property="Background" Value="#DC0D2238"/>
            <Setter Property="BorderBrush" Value="#AA387CA8"/>
            <Setter Property="Padding" Value="14,6"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Border x:Name="b" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="7" Padding="{TemplateBinding Padding}">
                    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#EE163B5E"/>
                      <Setter TargetName="b" Property="BorderBrush" Value="#FF00E5FF"/>
                    </Trigger>
                    <Trigger Property="IsPressed" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#F50F4C69"/>
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="b" Property="BorderBrush" Value="#FF00E5FF"/>
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter Property="Opacity" Value="0.45"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style x:Key="Chip" TargetType="RadioButton">
            <Setter Property="Foreground" Value="#D4ECFC"/>
            <Setter Property="Margin" Value="0,0,7,7"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="RadioButton">
                  <Border x:Name="b" Background="#CC0B1D30" BorderBrush="#882E6491" BorderThickness="1" CornerRadius="6" Padding="11,5">
                    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#E0153655"/>
                      <Setter TargetName="b" Property="BorderBrush" Value="#CC48B8E8"/>
                    </Trigger>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#F2093E58"/>
                      <Setter TargetName="b" Property="BorderBrush" Value="#FF00E5FF"/>
                      <Setter Property="Foreground" Value="#FFFFFF"/>
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="b" Property="BorderBrush" Value="#FF00E5FF"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style x:Key="GlassSlider" TargetType="Slider">
            <Setter Property="Height" Value="24"/>
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Slider">
                  <Grid VerticalAlignment="Center" Background="Transparent">
                    <Track x:Name="PART_Track">
                      <Track.DecreaseRepeatButton>
                        <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                          <RepeatButton.Template>
                            <ControlTemplate TargetType="RepeatButton">
                              <Grid Background="Transparent" Height="20">
                                <Border Height="4" CornerRadius="2" VerticalAlignment="Center" Background="#CC00E5FF"/>
                              </Grid>
                            </ControlTemplate>
                          </RepeatButton.Template>
                        </RepeatButton>
                      </Track.DecreaseRepeatButton>
                      <Track.IncreaseRepeatButton>
                        <RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
                          <RepeatButton.Template>
                            <ControlTemplate TargetType="RepeatButton">
                              <Grid Background="Transparent" Height="20">
                                <Border Height="4" CornerRadius="2" VerticalAlignment="Center" Background="#441E4A6E"/>
                              </Grid>
                            </ControlTemplate>
                          </RepeatButton.Template>
                        </RepeatButton>
                      </Track.IncreaseRepeatButton>
                      <Track.Thumb>
                        <Thumb Focusable="False">
                          <Thumb.Template>
                            <ControlTemplate TargetType="Thumb">
                              <Grid Width="16" Height="16">
                                <Ellipse x:Name="orb" Fill="#EE0B2538" Stroke="#CC7CF6FF" StrokeThickness="1.6"/>
                                <Ellipse Width="6" Height="6" Fill="#EEFFFFFF" Opacity="0.72" Margin="-2,-3,0,0" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                              </Grid>
                              <ControlTemplate.Triggers>
                                <Trigger Property="IsMouseOver" Value="True">
                                  <Setter TargetName="orb" Property="Fill" Value="#FF0D3D5C"/>
                                  <Setter TargetName="orb" Property="Stroke" Value="#FF00E5FF"/>
                                </Trigger>
                                <Trigger Property="IsDragging" Value="True">
                                  <Setter TargetName="orb" Property="Fill" Value="#FF00B8D4"/>
                                  <Setter TargetName="orb" Property="Stroke" Value="#FFFFFFFF"/>
                                </Trigger>
                              </ControlTemplate.Triggers>
                            </ControlTemplate>
                          </Thumb.Template>
                        </Thumb>
                      </Track.Thumb>
                    </Track>
                  </Grid>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style x:Key="WinBtn" TargetType="Button">
            <Setter Property="Width" Value="30"/>
            <Setter Property="Height" Value="26"/>
            <Setter Property="Foreground" Value="#AFCDE3"/>
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="BorderThickness" Value="0"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="FontSize" Value="12"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Border x:Name="b" Background="{TemplateBinding Background}" CornerRadius="6">
                    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#3A00E5FF"/>
                      <Setter Property="Foreground" Value="#FFFFFF"/>
                    </Trigger>
                    <Trigger Property="IsPressed" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#5C00E5FF"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style x:Key="WinCloseBtn" TargetType="Button" BasedOn="{StaticResource WinBtn}">
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Border x:Name="b" Background="{TemplateBinding Background}" CornerRadius="6">
                    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#AAFF4D6D"/>
                      <Setter Property="Foreground" Value="#FFFFFF"/>
                    </Trigger>
                    <Trigger Property="IsPressed" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#DDFF4D6D"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style x:Key="NavTab" TargetType="RadioButton">
            <Setter Property="Foreground" Value="#D4ECFC"/>
            <Setter Property="Margin" Value="0,0,0,5"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="HorizontalContentAlignment" Value="Left"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="RadioButton">
                  <Border x:Name="b" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" CornerRadius="8" Padding="10,9">
                    <Grid>
                      <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="4"/>
                        <ColumnDefinition Width="*"/>
                      </Grid.ColumnDefinitions>
                      <Border x:Name="bar" Grid.Column="0" Background="Transparent" CornerRadius="2" Margin="0,1,0,1"/>
                      <ContentPresenter Grid.Column="1" Margin="8,0,0,0" HorizontalAlignment="Left" VerticalAlignment="Center"/>
                    </Grid>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#8812304C"/>
                      <Setter Property="Foreground" Value="#FFFFFF"/>
                    </Trigger>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#CC08344D"/>
                      <Setter TargetName="b" Property="BorderBrush" Value="#FF00E5FF"/>
                      <Setter TargetName="bar" Property="Background" Value="#FF00E5FF"/>
                      <Setter Property="Foreground" Value="#FFFFFF"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """;

    private static ResourceDictionary? styles;
    private static bool stylesFailed;
    private static ImageSource? appIcon;
    private static bool appIconTried;

    public static ImageSource? AppIcon()
    {
        if (appIconTried) return appIcon;
        appIconTried = true;
        try
        {
            using var stream = typeof(Look).Assembly.GetManifestResourceStream("JARVIS.ico");
            if (stream is not null)
            {
                var frame = System.Windows.Media.Imaging.BitmapFrame.Create(
                    stream,
                    System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                frame.Freeze();
                appIcon = frame;
            }
        }
        catch (Exception e) { Log("app icon", e); }
        return appIcon;
    }

    public static ResourceDictionary? Styles()
    {
        if (styles is not null || stylesFailed) return styles;
        try { styles = (ResourceDictionary)XamlReader.Parse(StylesXaml); }
        catch (Exception e) { stylesFailed = true; Log("styles", e); }
        return styles;
    }

    private static byte LerpByte(int from, int to, double t) => (byte)Math.Clamp((int)Math.Round(from + (to - from) * t), 0, 255);

    public static Brush ShellBrush(int transparency)
    {
        var t = Math.Clamp(transparency, 0, 100) / 100.0;
        var aTop = LerpByte(255, 16, t);
        var aMid = LerpByte(255, 20, t);
        var aBot = LerpByte(255, 14, t);
        return FrozenTriGradient(
            Color.FromArgb(aTop, 0x0C, 0x1D, 0x31),
            Color.FromArgb(aMid, 0x07, 0x10, 0x1C),
            Color.FromArgb(aBot, 0x05, 0x0A, 0x13));
    }

    public static Brush ChromeBrush(int transparency)
    {
        var t = Math.Clamp(transparency, 0, 100) / 100.0;
        var a = LerpByte(255, 54, t);
        return Frozen(Color.FromArgb(a, 0x05, 0x0C, 0x16));
    }

    public static Brush CardBrush(int transparency)
    {
        var t = Math.Clamp(transparency, 0, 100) / 100.0;
        // Smoked liquid-glass cards keep foreground text razor sharp even at 100% transparency
        var a1 = LerpByte(246, 112, t);
        var a2 = LerpByte(246, 124, t);
        return FrozenGradient(
            Color.FromArgb(a1, 0x0D, 0x1E, 0x30),
            Color.FromArgb(a2, 0x07, 0x11, 0x1F));
    }

    public static Brush CardBorderBrush(int transparency)
    {
        var t = Math.Clamp(transparency, 0, 100) / 100.0;
        var aTop = LerpByte(0x88, 0xE6, t);
        var aMid = LerpByte(0x52, 0x99, t);
        var aBot = LerpByte(0x36, 0x5E, t);
        return FrozenTriGradient(
            Color.FromArgb(aTop, 0xD2, 0xFC, 0xFF),
            Color.FromArgb(aMid, 0x00, 0xE2, 0xFF),
            Color.FromArgb(aBot, 0x1E, 0x54, 0x7A));
    }

    public static Brush WindowBorderBrush(int transparency)
    {
        var t = Math.Clamp(transparency, 0, 100) / 100.0;
        var aTop = LerpByte(0x66, 0xC4, t);
        var aBot = LerpByte(0x44, 0x72, t);
        return FrozenGradient(
            Color.FromArgb(aTop, 0xB8, 0xF7, 0xFF),
            Color.FromArgb(aBot, 0x1A, 0x5A, 0x82));
    }

    public static Brush FloatingPanelBrush(int transparency)
    {
        var t = Math.Clamp(transparency, 0, 100) / 100.0;
        // Floating overlays have no DWM blur behind them, so keep a rich dark glass floor for legibility
        var a = LerpByte(255, 172, t);
        return Frozen(Color.FromArgb(a, 0x06, 0x0E, 0x1A));
    }

    public static void Dark(Window w)
    {
        w.Background = WindowGlass;
        w.Foreground = Ink;
        w.FontFamily = Font;
        w.FontSize = 13;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        if (AppIcon() is { } ico) w.Icon = ico;
        if (Styles() is { } s) w.Resources.MergedDictionaries.Add(s);
        w.SourceInitialized += (_, _) =>
        {
            try { GlassWindow(new WindowInteropHelper(w).Handle, false); } catch (Exception e) { Log("glass title", e); }
        };
    }

    public static void ConfigureLiquidGlass(Window w, int transparency)
    {
        w.WindowStyle = WindowStyle.None;
        w.AllowsTransparency = false;
        w.Background = Brushes.Transparent;
        w.Foreground = Ink;
        w.FontFamily = Font;
        w.FontSize = 13;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        if (AppIcon() is { } ico) w.Icon = ico;
        if (Styles() is { } s) w.Resources.MergedDictionaries.Add(s);

        var chrome = new WindowChrome
        {
            CaptionHeight = 54,
            ResizeBorderThickness = new Thickness(7),
            GlassFrameThickness = new Thickness(-1),
            CornerRadius = new CornerRadius(12),
            UseAeroCaptionButtons = false,
        };
        WindowChrome.SetWindowChrome(w, chrome);

        w.SourceInitialized += (_, _) =>
        {
            try
            {
                var hwnd = new WindowInteropHelper(w).Handle;
                if (hwnd != 0 && HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } src)
                    src.CompositionTarget.BackgroundColor = Colors.Transparent;
                GlassWindow(hwnd, transparency > 0);
            }
            catch (Exception e) { Log("liquid glass", e); }
        };
    }

    public static Style? Chip => Styles()?["Chip"] as Style;
    public static Style? NavTab => Styles()?["NavTab"] as Style;
    public static Style? GlassSlider => Styles()?["GlassSlider"] as Style;
    public static Style? WinBtn => Styles()?["WinBtn"] as Style;
    public static Style? WinCloseBtn => Styles()?["WinCloseBtn"] as Style;
}

/// <summary>Tony Stark holographic floating speech &amp; voice HUD at the bottom center of the active monitor.</summary>
internal sealed class Overlay : Window
{
    private const double StripDip = 236;
    private readonly HologramOrb orb = new()
    {
        Width = 60,
        Height = 60,
        Margin = new Thickness(0, 0, 14, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly VoiceWaveCanvas wave = new()
    {
        Height = 32,
        Margin = new Thickness(0, 8, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock badge = new()
    {
        Text = "◉ J.A.R.V.I.S // STANDBY",
        Foreground = Look.Accent,
        FontFamily = Look.Mono,
        FontSize = 10.5,
        FontWeight = FontWeights.Bold,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock telemetryTag = new()
    {
        Text = "AUDIO SYNC · Ctrl+Alt+S",
        Foreground = Look.Soft,
        Opacity = 0.78,
        FontFamily = Look.Mono,
        FontSize = 9.5,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 0, 0),
    };
    private readonly TextBlock subCaption = new()
    {
        Foreground = Look.Soft,
        FontSize = 11.5,
        FontFamily = Look.Font,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 540,
        Margin = new Thickness(0, 3, 0, 1),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock text = new()
    {
        Foreground = Look.Ink,
        FontSize = 14.5,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 540,
        VerticalAlignment = VerticalAlignment.Center,
        FontFamily = Look.Font,
        Margin = new Thickness(0, 2, 0, 0),
    };
    private readonly HudGlassCard pillBorder;
    private readonly DropShadowEffect pillGlow;
    private readonly StackPanel buttons = new()
    {
        Orientation = Orientation.Horizontal,
        Margin = new Thickness(14, 0, 0, 0),
        Visibility = Visibility.Collapsed,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Button yesBtn, noBtn;
    private readonly System.Windows.Threading.DispatcherTimer animTimer;
    private readonly System.Windows.Threading.DispatcherTimer previewTimer;
    private nint hwnd;
    private bool clickable;
    private bool animationsEnabled = true;
    private string hudTheme = "stark";
    private HologramMode activeMode = HologramMode.Idle;
    private DateTime lastTickUtc = DateTime.UtcNow;
    private int currentTransparency = 55;
    private bool previewActive;
    private (RECT Work, uint Dpi)? locked;
    private (RECT Work, uint Dpi)? last;

    public event Action<bool>? Answered;

    private void SyncAnimation(bool shouldRun)
    {
        if (shouldRun && animationsEnabled)
        {
            lastTickUtc = DateTime.UtcNow;
            if (!animTimer.IsEnabled) animTimer.Start();
        }
        else
        {
            animTimer.Stop();
        }
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        if (!IsVisible || !animationsEnabled) { animTimer.Stop(); return; }
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - lastTickUtc).TotalSeconds, 0.001, 0.1);
        lastTickUtc = now;

        Span<double> bands = stackalloc double[AudioMeter.BandCount];
        double level = 0;
        if (activeMode == HologramMode.Speaking)
        {
            level = AudioMeter.Sample(true, bands);
            // If previewing with TTS muted, synthesize a clean vocal cadence so the user sees the wave move
            if (previewActive && level < 0.02)
            {
                var t = now.TimeOfDay.TotalSeconds;
                var env = Math.Max(0.18, 0.55 + 0.42 * Math.Sin(t * 7.4) * Math.Cos(t * 2.9));
                level = env;
                for (int i = 0; i < bands.Length; i++)
                    bands[i] = Math.Clamp(env * (0.45 + 0.55 * Math.Abs(Math.Sin(t * 6.2 + i * 0.55))), 0.08, 1.0);
            }
        }
        else if (activeMode == HologramMode.Listening)
        {
            level = AudioMeter.Sample(false, bands);
        }
        else if (activeMode == HologramMode.LiveSkyDive)
        {
            Span<double> mic = stackalloc double[AudioMeter.BandCount];
            var v = AudioMeter.Sample(true, bands);
            var m = AudioMeter.Sample(false, mic);
            level = Math.Max(v, m);
            for (int i = 0; i < bands.Length; i++) bands[i] = Math.Max(bands[i], mic[i]);
        }

        orb.Tick(dt, level, bands);
        if (wave.Visibility == Visibility.Visible)
            wave.Tick(dt, level, bands);
    }

    public void ApplyAppearance(int transparency, bool animations, string theme = "stark")
    {
        currentTransparency = Math.Clamp(transparency, 0, 100);
        animationsEnabled = animations;
        hudTheme = string.IsNullOrWhiteSpace(theme) ? "stark" : theme;
        pillBorder.Background = Look.FloatingPanelBrush(currentTransparency);
        var pal = HologramPalette.For(hudTheme, activeMode);
        pillBorder.SetReticleStyle(pal.Primary, 0.88, 14);
        orb.SetState(activeMode, hudTheme, animationsEnabled);
        wave.SetState(activeMode, hudTheme, animationsEnabled);
        SyncAnimation(IsVisible);
    }

    public Overlay()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.Manual;
        Width = 10; Height = 10; Left = -32000; Top = -32000;
        Title = "J.A.R.V.I.S HUD";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Look.Styles() is { } s) Resources.MergedDictionaries.Add(s);

        animTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(25), // 40 FPS lockstep orb + wave
        };
        animTimer.Tick += OnAnimTick;

        previewTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4.2),
        };
        previewTimer.Tick += (_, _) =>
        {
            previewTimer.Stop();
            previewActive = false;
            Hide();
            SyncAnimation(false);
        };

        Button Make(string label, bool yes)
        {
            var b = new Button
            {
                Content = label,
                Padding = new Thickness(14, 5, 14, 5),
                Margin = new Thickness(6, 0, 0, 0),
                Focusable = false,
                BorderBrush = yes ? Look.Accent : Look.Line,
            };
            b.Click += (_, _) => Answered?.Invoke(yes);
            return b;
        }
        yesBtn = Make(L.T("Authorize", "Дозволити"), true);
        noBtn = Make(L.T("Abort", "Скасувати"), false);
        buttons.Children.Add(yesBtn);
        buttons.Children.Add(noBtn);

        var hdr = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(telemetryTag, Dock.Right);
        hdr.Children.Add(telemetryTag);
        hdr.Children.Add(badge);

        var centerStack = new StackPanel { MinWidth = 300, MaxWidth = 540, VerticalAlignment = VerticalAlignment.Center };
        centerStack.Children.Add(hdr);
        centerStack.Children.Add(subCaption);
        centerStack.Children.Add(text);
        centerStack.Children.Add(wave);

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(orb);
        row.Children.Add(centerStack);
        row.Children.Add(buttons);

        pillGlow = Look.CyanGlow(28, 0.52);
        pillBorder = new HudGlassCard
        {
            Background = Look.FloatingPanelBrush(currentTransparency),
            BorderBrush = Look.SpecularBorder,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(18, 13, 18, 13),
            Child = row,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 26),
            MaxWidth = 820,
            Effect = pillGlow,
        };
        Content = new Grid { Background = Brushes.Transparent, Children = { pillBorder } };
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Restyle(false);
            Look.Protect(this);
            HwndSource.FromHwnd(hwnd)?.AddHook(OnMessage);
        };
        Closed += (_, _) => { animTimer.Stop(); previewTimer.Stop(); };
    }

    private nint OnMessage(nint h, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_DPICHANGED) Dispatcher.BeginInvoke(() => { if (last is { } a) Place(a, true); });
        return 0;
    }

    private void Restyle(bool click)
    {
        clickable = click;
        if (hwnd == 0) return;
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
        ex = click ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)ex);
    }

    private static (RECT Work, uint Dpi) AreaFor(Engine e)
    {
        var target = GetForegroundWindow();
        if (target == 0 || Pid(target) == Environment.ProcessId || Front.IsShell(target)) target = e.LastApp;
        nint mon;
        if (target != 0 && IsWindow(target)) mon = MonitorFromWindow(target, MONITOR_DEFAULTTONEAREST);
        else { GetCursorPos(out var p); mon = MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST); }
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        var work = GetMonitorInfoW(mon, ref info) ? info.rcWork : new RECT { Right = 1280, Bottom = 800 };
        uint dpi = 96;
        try { if (GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out var x, out _) == 0 && x > 0) dpi = x; } catch (Exception ex) { Log("dpi", ex); }
        return (work, dpi);
    }

    private void Place((RECT Work, uint Dpi) area, bool force = false)
    {
        if (hwnd == 0) return;
        last = area;
        var w = area.Work;
        var height = (int)Math.Ceiling(StripDip * area.Dpi / 96.0);
        int x = w.Left, y = w.Bottom - height, width = w.Right - w.Left;
        var me = Rect(hwnd);
        if (!force && me.Left == x && me.Top == y && me.Right - me.Left == width && me.Bottom - me.Top == height)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            return;
        }
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);
    }

    public void RefreshLocale()
    {
        yesBtn.Content = L.T("Authorize", "Дозволити");
        noBtn.Content = L.T("Abort", "Скасувати");
    }

    private void ApplyModeChrome(HologramMode mode, string label, string tagText, bool showWave)
    {
        activeMode = mode;
        var pal = HologramPalette.For(hudTheme, mode);
        var pBrush = new SolidColorBrush(pal.Primary);
        pBrush.Freeze();

        badge.Text = $"◉ {label}";
        badge.Foreground = pBrush;
        telemetryTag.Text = tagText;
        pillBorder.BorderBrush = new SolidColorBrush(HologramPalette.Alpha(pal.Primary, 0.72));
        pillBorder.SetReticleStyle(pal.Primary, 0.90, 14);
        pillGlow.Color = pal.Glow;
        pillGlow.Opacity = mode is HologramMode.Speaking or HologramMode.LiveSkyDive ? 0.65 : 0.48;
        wave.Visibility = showWave ? Visibility.Visible : Visibility.Collapsed;
        orb.SetState(mode, hudTheme, animationsEnabled);
        wave.SetState(mode, hudTheme, animationsEnabled);
    }

    private void Reveal()
    {
        if (!IsVisible)
        {
            if (animationsEnabled)
            {
                pillBorder.Opacity = 0;
                Show();
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                pillBorder.BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                pillBorder.Opacity = 1;
                Show();
            }
        }
        SyncAnimation(true);
    }

    public void ShowPreview(string message, string theme, bool animations)
    {
        hudTheme = theme;
        animationsEnabled = animations;
        previewActive = true;
        previewTimer.Stop();
        previewTimer.Start();

        subCaption.Visibility = Visibility.Collapsed;
        buttons.Visibility = Visibility.Collapsed;
        text.Text = message;
        ApplyModeChrome(
            HologramMode.Speaking,
            L.T("SPEAKING // VOCAL SYNTH", "ГОВОРЮ // СИНТЕЗ МОВЛЕННЯ"),
            L.T("PREVIEW · AUDIO SYNC", "ПОПЕРЕДНІЙ ПЕРЕГЛЯД"),
            showWave: true);

        if (hwnd == 0) new WindowInteropHelper(this).EnsureHandle();
        if (clickable) Restyle(false);
        GetCursorPos(out var p);
        var mon = MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        var work = GetMonitorInfoW(mon, ref info) ? info.rcWork : new RECT { Right = 1280, Bottom = 800 };
        uint dpi = 96;
        try { if (GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out var dx, out _) == 0 && dx > 0) dpi = dx; } catch { }
        Place((work, dpi));
        Reveal();
    }

    public void ShowLive(LiveStreamHost live, Engine e)
    {
        previewTimer.Stop();
        previewActive = false;
        if (!live.Active && !live.Connecting) { Show(e); return; }

        var uCap = live.UserCaption;
        var mCap = live.ModelCaption;
        if (!string.IsNullOrWhiteSpace(uCap))
        {
            subCaption.Text = $"{L.T("YOU", "ВИ")}: {uCap}";
            subCaption.Visibility = Visibility.Visible;
        }
        else
        {
            subCaption.Visibility = Visibility.Collapsed;
        }
        text.Text = !string.IsNullOrWhiteSpace(mCap)
            ? mCap
            : live.StatusText;
        buttons.Visibility = Visibility.Collapsed;

        ApplyModeChrome(
            HologramMode.LiveSkyDive,
            L.T("SKYDIVE // LIVE AV", "SKYDIVE // LIVE AV"),
            live.VideoActive ? L.T("1 FPS VIDEO · Ctrl+Alt+S", "1 FPS ВІДЕО · Ctrl+Alt+S") : L.T("LIVE AUDIO · Ctrl+Alt+S", "LIVE АУДІО · Ctrl+Alt+S"),
            showWave: true);

        if (hwnd == 0) new WindowInteropHelper(this).EnsureHandle();
        if (clickable) Restyle(false);
        Place(AreaFor(e));
        Reveal();
    }

    public void Show(Engine e)
    {
        if (!e.Visible && !e.Speaking)
        {
            if (previewActive) return;
            SyncAnimation(false);
            Hide();
            if (!e.Running) locked = null;
            return;
        }
        previewTimer.Stop();
        previewActive = false;
        subCaption.Visibility = Visibility.Collapsed;

        var asking = e.Question is not null && !e.Listening;
        HologramMode mode;
        string label, tagText;
        bool showWave;
        if (e.Speaking)
        {
            mode = HologramMode.Speaking;
            label = L.T("SPEAKING // VOCAL SYNTH", "ГОВОРЮ // СИНТЕЗ МОВЛЕННЯ");
            tagText = "AUDIO SYNC · Ctrl+Alt+S";
            showWave = true;
        }
        else if (asking)
        {
            mode = HologramMode.Confirm;
            label = L.T("AUTHORIZATION REQUIRED", "ПОТРІБНЕ ПІДТВЕРДЖЕННЯ");
            tagText = L.T("AWAITING INPUT", "ОЧІКУВАННЯ ВІДПОВІДІ");
            showWave = false;
        }
        else if (e.Listening)
        {
            mode = HologramMode.Listening;
            label = L.T("LISTENING // MIC ACTIVE", "СЛУХАЮ // МІКРОФОН АКТИВНИЙ");
            tagText = "MIC LIVE · Ctrl+Alt+S";
            showWave = true;
        }
        else if (e.Phase == Phase.Thinking)
        {
            mode = HologramMode.Thinking;
            label = L.T("THINKING // NEURAL CORE", "АНАЛІЗ // НЕЙРОЯДРО");
            tagText = "COMPUTING · Ctrl+Alt+S";
            showWave = true;
        }
        else if (e.Phase == Phase.Acting)
        {
            mode = HologramMode.Acting;
            label = L.T("EXECUTING // AUTONOMOUS", "ВИКОНАННЯ // АВТОНОМНО");
            tagText = "ACTIVE · Esc";
            showWave = true;
        }
        else
        {
            mode = HologramMode.Idle;
            label = "J.A.R.V.I.S // STANDBY";
            tagText = "SYSTEM NOMINAL";
            showWave = false;
        }

        ApplyModeChrome(mode, label, tagText, showWave);
        text.Text = e.Status;
        buttons.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        if (hwnd == 0) new WindowInteropHelper(this).EnsureHandle();
        if (asking != clickable) Restyle(asking);
        (RECT, uint) area;
        if (e.Running && locked is { } l) area = l;
        else
        {
            area = AreaFor(e);
            locked = e.Running ? area : null;
        }
        Place(area);
        Reveal();
    }
}

/// <summary>J.A.R.V.I.S. holographic directive console.</summary>
internal sealed class AskBox : Window
{
    private readonly TextBox box = new()
    {
        FontSize = 16,
        Padding = new Thickness(10, 8, 10, 8),
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = Look.Ink,
        CaretBrush = Look.Accent,
        FontFamily = Look.Font,
    };
    private readonly TextBlock header, hint;
    private readonly HudGlassCard rootBorder;
    private readonly HologramOrb miniOrb = new(selfAnimate: true) { Width = 24, Height = 24, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel attachRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 4), Visibility = Visibility.Collapsed };
    private readonly TextBlock attachLabel = new() { Foreground = Look.Accent, FontFamily = Look.Mono, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private string? attachedFile;
    private nint target;

    public event Action<string, nint>? Sent;
    public event Action<string, string?, nint>? SentWithFile;

    public void RefreshLocale()
    {
        Title = L.T("J.A.R.V.I.S Directive", "J.A.R.V.I.S Команда");
        header.Text = L.T("J.A.R.V.I.S // DIRECTIVE", "J.A.R.V.I.S // КОМАНДА");
        hint.Text = L.T(
            "Enter to execute · Esc to dismiss · EN & UA · click, type, drag, highlight, vision & system controls",
            "Enter — виконати · Esc — закрити · EN та UA · кліки, клавіші, малювання, підсвітка та система");
    }

    public void ApplyAppearance(int transparency, string hudTheme = "stark")
    {
        rootBorder.Background = Look.FloatingPanelBrush(transparency);
        rootBorder.BorderBrush = Look.CardBorderBrush(transparency);
        rootBorder.SetReticleStyle(HudChrome.AccentColorForTheme(hudTheme), 0.85, 13);
        miniOrb.SetState(HologramMode.Idle, hudTheme, true);
    }

    public AskBox()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize; Width = 660; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Title = L.T("J.A.R.V.I.S Directive", "J.A.R.V.I.S Команда");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Look.AppIcon() is { } ico) Icon = ico;

        header = new TextBlock
        {
            Text = L.T("J.A.R.V.I.S // DIRECTIVE", "J.A.R.V.I.S // КОМАНДА"),
            Foreground = Look.Accent,
            FontFamily = Look.Mono,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var hdrRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 4, 10, 2) };
        hdrRow.Children.Add(miniOrb);
        hdrRow.Children.Add(header);
        hint = new TextBlock
        {
            Text = L.T(
                "Enter to execute · Esc to dismiss · EN & UA · click, type, drag, highlight, vision & system controls",
                "Enter — виконати · Esc — закрити · EN та UA · кліки, клавіші, малювання, підсвітка та система"),
            Foreground = Look.Soft,
            FontSize = 11,
            FontFamily = Look.Mono,
            Margin = new Thickness(10, 2, 10, 6),
        };
        AllowDrop = true;
        var clearAttach = new Button { Content = "×", Padding = new Thickness(6, 1, 6, 1), FontSize = 11 };
        clearAttach.Click += (_, _) => SetAttachment(null);
        attachRow.Children.Add(attachLabel);
        attachRow.Children.Add(clearAttach);
        var divider = new Border { Height = 1, Background = Look.Line, Margin = new Thickness(8, 2, 8, 2) };
        var stack = new StackPanel();
        stack.Children.Add(hdrRow);
        stack.Children.Add(box);
        stack.Children.Add(attachRow);
        stack.Children.Add(divider);
        stack.Children.Add(hint);

        PreviewDragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                SetAttachment(files[0]);
                e.Handled = true;
            }
        };

        rootBorder = new HudGlassCard
        {
            Background = Look.Panel,
            BorderBrush = Look.SpecularBorder,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Margin = new Thickness(18),
            Effect = Look.CyanGlow(26, 0.55),
            Child = stack,
        };
        Content = rootBorder;
        Deactivated += (_, _) => Hide();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            else if (e.Key == Key.Enter && (box.Text.Trim().Length > 0 || attachedFile is not null))
            {
                var t = box.Text.Trim();
                var f = attachedFile;
                box.Clear();
                SetAttachment(null);
                e.Handled = true;
                if (SentWithFile is not null) SentWithFile.Invoke(t, f, target);
                else Sent?.Invoke(t, target);
            }
        };
    }

    private void SetAttachment(string? path)
    {
        attachedFile = path;
        if (string.IsNullOrWhiteSpace(path))
        {
            attachRow.Visibility = Visibility.Collapsed;
            attachLabel.Text = "";
        }
        else
        {
            attachLabel.Text = $"📎 {System.IO.Path.GetFileName(path)}";
            attachRow.Visibility = Visibility.Visible;
        }
    }

    public void Open(nint app)
    {
        target = app;
        Show();
        Activate();
        var me = new WindowInteropHelper(this).Handle;
        if (!IsActive && me != 0) Raise(me);
        box.Focus();
        Keyboard.Focus(box);
    }
}

/// <summary>Local STT setup panel supporting Parakeet v3 Multilingual (EN + UA), Parakeet v2 (EN), and Whisper.</summary>
internal sealed class SpeechSetupPanel : StackPanel
{
    private readonly Main main;
    private readonly TextBlock state = new() { Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock stage = new() { Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar bar = new() { Height = 6, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 8, 0, 0), Foreground = Look.Accent, Background = Look.Line, BorderThickness = new Thickness(0) };
    private readonly Button setup = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(18, 7, 18, 7), FontWeight = FontWeights.SemiBold, BorderBrush = Look.Accent };
    private readonly Button retry = new() { Content = L.T("Retry download", "Повторити завантаження"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button cancel = new() { Content = L.T("Cancel", "Скасувати"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button pruneBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly WrapPanel whisperChips;
    private CancellationTokenSource? install;

    public SpeechSetupPanel(Main main)
    {
        this.main = main;
        var s = main.Settings;
        Children.Add(state);
        Children.Add(new TextBlock { Text = L.T("Recognition engine", "Рушій розпізнавання"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var curIdx = s.Engine switch { "parakeet-v3" => 0, "parakeet" => 1, _ => 2 };
        Children.Add(SettingsWindow.Chips("stt-engine", new[] { "Parakeet v3 (EN + UA)", "Parakeet v2 (EN)", "Whisper" }, curIdx, i =>
        {
            var next = i switch { 0 => SpeechEngine.ParakeetMulti, 1 => SpeechEngine.Parakeet, _ => SpeechEngine.Whisper };
            SpeechSetup.Preferred = next;
            s.Engine = i switch { 0 => "parakeet-v3", 1 => "parakeet", _ => "whisper" };
            main.Save();
            if (!SpeechSetup.Installed(next)) Start(next);
            Refresh();
        }));
        Children.Add(setup);
        Children.Add(retry);
        Children.Add(bar);
        Children.Add(stage);
        Children.Add(cancel);

        var wModels = new[] { "base", "small", "base.en", "small.en" };
        var wLabels = new[] { "Base (EN+UA)", "Small (EN+UA)", "Base (EN)", "Small (EN)" };
        whisperChips = SettingsWindow.Chips("speech", wLabels, Math.Max(0, Array.IndexOf(wModels, s.Speech)), i =>
        {
            s.Speech = wModels[i];
            SpeechSetup.WhisperModel = s.Speech;
            main.Save();
            if (!SpeechSetup.Installed(SpeechEngine.Whisper, s.Speech)) Start(SpeechEngine.Whisper);
            Refresh();
        });
        whisperChips.Margin = new Thickness(0, 8, 0, 0);
        Children.Add(whisperChips);
        Children.Add(pruneBtn);
        Children.Add(SettingsWindow.Note(L.T(
            "Voice transcription runs 100% locally on this PC. Parakeet v3 automatically detects English and Ukrainian.",
            "Розпізнавання мовлення працює 100% локально на ПК. Parakeet v3 автоматично розпізнає англійську та українську.")));
        setup.Click += (_, _) => Start(SpeechSetup.Preferred);
        retry.Click += (_, _) => Start(SpeechSetup.Preferred);
        cancel.Click += (_, _) => SpeechSetup.Cancel();
        pruneBtn.Click += (_, _) => { SpeechSetup.PruneUnusedModels(); Refresh(); };
        Loaded += (_, _) => { SpeechSetup.Changed -= OnChanged; SpeechSetup.Changed += OnChanged; Refresh(); };
        Unloaded += (_, _) => SpeechSetup.Changed -= OnChanged;
        Refresh();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);
    public void Detach() => SpeechSetup.Changed -= OnChanged;

    private async void Start(SpeechEngine engine)
    {
        install?.Dispose();
        install = new CancellationTokenSource();
        try { await SpeechSetup.StartInstall(engine, new Progress<SpeechProgress>(_ => Refresh()), install.Token); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is DiveError) { }
        catch (Exception e) { Log("speech setup", e); }
        Refresh();
    }

    private static string EngineName(SpeechEngine e) => e switch
    {
        SpeechEngine.ParakeetMulti => "Parakeet v3 (EN + UA)",
        SpeechEngine.Parakeet => "Parakeet v2 (EN)",
        _ => "Whisper",
    };

    public void Refresh()
    {
        var st = SpeechSetup.Status;
        var pref = st.Preferred;
        var prefInstalled = pref switch
        {
            SpeechEngine.ParakeetMulti => st.ParakeetMultiInstalled,
            SpeechEngine.Parakeet => st.ParakeetInstalled,
            _ => st.WhisperInstalled,
        };
        var busy = st.Installing is not null;
        var ready = st.Active == pref;
        var errorText = busy ? null : st.Error;

        state.Text = errorText ?? (busy ? L.T($"Installing {EngineName(st.Installing!.Engine)}...", $"Встановлюю {EngineName(st.Installing!.Engine)}...") : ready ? L.T($"{EngineName(pref)} online.", $"{EngineName(pref)} онлайн.")
            : st.Active is { } a ? L.T($"{EngineName(a)} online. {EngineName(pref)} not installed yet.", $"{EngineName(a)} онлайн. {EngineName(pref)} ще не встановлено.")
            : L.T("Local speech recognition not installed yet.", "Локальне розпізнавання ще не встановлено."));
        state.Foreground = errorText is not null ? Look.Warn : ready || (st.Active is not null && !busy) ? Look.Good : busy ? Look.Soft : Look.Warn;

        setup.Content = L.T($"Install {EngineName(pref)} ({SpeechSetup.SizeText(pref)})", $"Встановити {EngineName(pref)} ({SpeechSetup.SizeText(pref)})");
        setup.Visibility = !prefInstalled && !busy && errorText is null ? Visibility.Visible : Visibility.Collapsed;
        retry.Visibility = errorText is not null ? Visibility.Visible : Visibility.Collapsed;

        bar.Visibility = stage.Visibility = cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (st.Installing is { } p)
        {
            bar.IsIndeterminate = p.Stage != SpeechStage.Downloading;
            bar.Value = p.Fraction * 100;
            stage.Text = p.Stage switch
            {
                SpeechStage.Downloading => L.T($"Downloading {(int)(p.Fraction * 100)}%", $"Завантаження {(int)(p.Fraction * 100)}%"),
                SpeechStage.Checking => L.T("Verifying SHA-256", "Перевірка SHA-256"),
                SpeechStage.Unpacking => L.T("Extracting archive", "Розпакування архіву"),
                SpeechStage.Loading => L.T("Initializing engine", "Ініціалізація рушія"),
                SpeechStage.Ready => L.T("Online", "Онлайн"),
                _ => L.T("Working", "Виконання"),
            };
        }

        whisperChips.Visibility = pref == SpeechEngine.Whisper ? Visibility.Visible : Visibility.Collapsed;
        var unused = SpeechSetup.UnusedModelBytes();
        if (!busy && unused >= 10L * 1024 * 1024)
        {
            pruneBtn.Content = L.T($"Clean unused models (free {unused / (1024 * 1024)} MB)", $"Очистити зайві моделі ({unused / (1024 * 1024)} МБ)");
            pruneBtn.Visibility = Visibility.Visible;
        }
        else
        {
            pruneBtn.Visibility = Visibility.Collapsed;
        }
    }
}

/// <summary>J.A.R.V.I.S. Liquid-Glass Hi-Tech Resizable Control Interface with clean tabbed navigation.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly Main main;
    private readonly bool welcome;
    private readonly Border rootShell;
    private readonly Border headerBar;
    private readonly Border sidebarBorder;
    private readonly Border footer;
    private readonly Border previewBox;
    private readonly Border pillBadge;
    private readonly Border topSpecularLine;
    private readonly CircuitCanvas circuitCanvas = new();
    private readonly HologramOrb headerOrb = new(selfAnimate: true)
    {
        Width = 34,
        Height = 34,
        Margin = new Thickness(0, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly HologramOrb deckOrb = new() { Width = 52, Height = 52, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly VoiceWaveCanvas deckWave = new() { Height = 28, Margin = new Thickness(0, 4, 0, 6) };
    private readonly TextBlock deckTelemetry = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Accent };
    private readonly System.Windows.Threading.DispatcherTimer deckTimer;
    private DateTime deckLastTick = DateTime.UtcNow;
    private readonly List<HudGlassCard> glassCards = new();
    private readonly Button maxBtn = new() { Content = "□", ToolTip = "Maximize / Restore" };
    private readonly TextBlock transparencyReadout = new() { FontFamily = Look.Mono, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Look.Accent, VerticalAlignment = VerticalAlignment.Center };
    private Slider transparencySlider = null!;
    private bool syncSlider;
    private bool transparencyDirty;
    private bool? lastTranslucent;
    private readonly TextBlock brainStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock statusPill = new() { FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Accent };
    private readonly TextBlock mediaPill = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock muteOthersStatus = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button muteOthersBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Accent };
    private readonly TextBlock muteComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock stopComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock snipComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock radialComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock meetingStatusText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button meetingToggleBtn = new() { Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
    private readonly Button subtitlesToggleBtn = new() { Margin = new Thickness(0, 0, 8, 6) };
    private readonly TextBlock timelineStatusText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel automationsList = new();
    private readonly TextBlock remoteWebStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) };
    private readonly TextBlock remotePinText = new() { Foreground = Look.Accent, FontFamily = Look.Mono, FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 6) };
    private readonly TextBlock telegramStatusText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
    private int lastAutoVer = -1;
    private readonly Button checkBrain = new() { Content = L.T("Re-check core", "Перевірити ядро"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0) };
    private readonly Button signInBtn = new() { Content = L.T("Sign in", "Увійти"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0), BorderBrush = Look.Accent };
    private readonly Button getAgyBtn = new() { Content = L.T("Get Antigravity CLI", "Завантажити Antigravity CLI"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    // Phase 4: multi-provider & Gemini Live controls
    private readonly Button headerLiveBtn = new() { Content = "Live", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent, Visibility = Visibility.Collapsed };
    private readonly StackPanel agyPanel = new();
    private readonly StackPanel claudePanel = new();
    private readonly StackPanel codexPanel = new();
    private readonly StackPanel serverPanel = new();
    private readonly StackPanel serverKeyRow = new();
    private readonly StackPanel localPresetRow = new();
    private readonly StackPanel apiPresetRow = new();
    private readonly TextBox serverUrlBox = new();
    private readonly TextBox serverFastBox = new();
    private readonly TextBox serverStrongBox = new();
    private readonly PasswordBox serverKeyBox = new();
    private readonly TextBlock serverKeyStatus = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 0) };
    private readonly ComboBox serverModelPick = new() { MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock serverFetchNote = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private bool fillingServerModels;
    private readonly TextBlock liveStatusText = new() { FontFamily = Look.Mono, FontSize = 11, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Border liveCaptionsBox = new() { Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)), BorderBrush = Look.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock liveUserCaption = new() { FontSize = 11, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock liveModelCaption = new() { FontSize = 12, Foreground = Look.Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock liveKeyStatus = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock liveBudgetText = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Accent, Margin = new Thickness(0, 8, 0, 4) };
    private readonly Button liveStartBtn = new() { Content = L.T("Start Live Stream", "Запустити Live Stream"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0), BorderBrush = Look.Accent };
    private readonly TextBlock updateStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button checkUpdateBtn = new() { Content = L.T("Check now", "Перевірити"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0) };
    private readonly Button installUpdateBtn = new() { Content = L.T("Install update & restart", "Оновити й перезапустити"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Good };
    private readonly Action onUpdaterChanged;
    private readonly TextBlock mic = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly ComboBox micPick = new() { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
    private bool fillingMics;
    private readonly TextBlock typed = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock hooks = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Warn, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button listenBtn = new() { Padding = new Thickness(12, 5, 12, 5), BorderBrush = Look.Accent, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock memoryInfo = new() { Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock memoryPreview = new() { Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock playbookInfo = new() { Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock playbookPreview = new() { Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock knowledgeInfo = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock knowledgeFoldersPreview = new() { Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock workflowInfo = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock workflowPreview = new() { Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button recordWorkflowBtn = new() { Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
    private readonly TextBlock clipboardRingInfo = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock piperStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button piperInstallBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), BorderBrush = Look.Accent };
    private readonly TextBlock wakePackStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button wakePackBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), BorderBrush = Look.Accent };
    private readonly TextBlock watchStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button stopWatchBtn = new() { Content = L.T("Stop watching", "Зупинити") };
    // Phase 2 dynamic panels
    private readonly TextBlock lastAnswerText = new() { Foreground = Look.Ink, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel historyList = new();
    private readonly TextBlock historyNote = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel todoList = new();
    private readonly StackPanel scheduleList = new();
    private readonly TextBlock instrStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock tutorialStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock tutorialFilesText = new() { Foreground = Look.Accent, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly List<string> tutorialFiles = new();
    private readonly TextBlock schedFeedback = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    // Phase 3 dynamic panels
    private readonly StackPanel connectedConnectorsList = new();
    private readonly StackPanel availableConnectorsList = new();
    private readonly StackPanel notifFeedList = new();
    private readonly Button widgetToggleBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, BorderBrush = Look.Accent };
    private readonly TextBlock missionsSummary = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, Margin = new Thickness(0, 0, 0, 6) };
    private readonly StackPanel missionsList = new();
    private readonly Button browserPopBtn = new() { BorderBrush = Look.Accent };
    private readonly StackPanel undoList = new();
    private readonly TextBlock undoFeedback = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, Margin = new Thickness(0, 6, 0, 0) };
    private int lastHistoryVer = -1, lastTodoVer = -1, lastScheduleVer = -1, lastConnVer = -1, lastNotifVer = -1, lastMissionVer = -1, lastUndoVer = -1;
    private readonly SpeechSetupPanel speech;
    private readonly List<UIElement> pages = new();
    private readonly List<RadioButton> navButtons = new();
    private Action<int>? selectTabAction;
    public int ActiveTabIndex { get; private set; }
    public void SelectTab(int idx) => selectTabAction?.Invoke(Math.Clamp(idx, 0, Math.Max(0, pages.Count - 1)));

    public SettingsWindow(Main main, bool welcome, int initialTab = 1)
    {
        this.main = main; this.welcome = welcome;
        onUpdaterChanged = () => Dispatcher.BeginInvoke(Refresh);
        ActiveTabIndex = Math.Clamp(initialTab, 0, 8);
        var settings = main.Settings;
        var caps = main.Engine.Capabilities;
        Look.ConfigureLiquidGlass(this, settings.UiTransparency);
        Title = L.T("JARVIS // Control Interface", "JARVIS // Панель керування");
        Width = 840;
        Height = 630;
        MinWidth = 660;
        MinHeight = 480;
        ResizeMode = ResizeMode.CanResize;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        speech = new SpeechSetupPanel(main);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Top Liquid-Glass Draggable Header Bar (WindowChrome CaptionHeight = 54)
        headerBar = new Border
        {
            Background = Look.ChromeBrush(settings.UiTransparency),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 12, 12, 10),
        };
        var topDock = new DockPanel { LastChildFill = true };
        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        listenBtn.Click += (_, _) => main.ToggleContinuousVoice();
        WindowChrome.SetIsHitTestVisibleInChrome(listenBtn, true);
        headerLiveBtn.Click += (_, _) => main.ToggleLiveStream();
        WindowChrome.SetIsHitTestVisibleInChrome(headerLiveBtn, true);
        var consoleBtn = new Button { Content = L.T("Directive", "Команда"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        consoleBtn.Click += (_, _) => main.OpenAsk();
        WindowChrome.SetIsHitTestVisibleInChrome(consoleBtn, true);
        var uiLangBtn = new Button
        {
            Content = L.IsUk ? "UA" : "EN",
            ToolTip = L.T("Switch interface language (EN / UA)", "Змінити мову інтерфейсу (EN / UA)"),
            Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(0, 0, 8, 0),
            FontFamily = Look.Mono,
            FontWeight = FontWeights.Bold,
        };
        uiLangBtn.Click += (_, _) => main.SetUiLanguage(L.IsUk ? "en" : "uk");
        WindowChrome.SetIsHitTestVisibleInChrome(uiLangBtn, true);
        pillBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x09, 0x26, 0x38)),
            BorderBrush = Look.CardBorderBrush(settings.UiTransparency),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = statusPill,
        };
        var minBtn = new Button { Content = "—", ToolTip = "Minimize", Margin = new Thickness(0, 0, 2, 0) };
        if (Look.WinBtn is { } wb) { minBtn.Style = wb; maxBtn.Style = wb; }
        minBtn.Click += (_, _) => WindowState = WindowState.Minimized;
        maxBtn.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        var closeBtn = new Button { Content = "×", ToolTip = "Close", FontSize = 15, Margin = new Thickness(2, 0, 0, 0) };
        if (Look.WinCloseBtn is { } wcb) closeBtn.Style = wcb;
        closeBtn.Click += (_, _) => Close();
        WindowChrome.SetIsHitTestVisibleInChrome(minBtn, true);
        WindowChrome.SetIsHitTestVisibleInChrome(maxBtn, true);
        WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);

        rightActions.Children.Add(headerLiveBtn);
        rightActions.Children.Add(listenBtn);
        rightActions.Children.Add(consoleBtn);
        rightActions.Children.Add(uiLangBtn);
        rightActions.Children.Add(pillBadge);
        rightActions.Children.Add(minBtn);
        rightActions.Children.Add(maxBtn);
        rightActions.Children.Add(closeBtn);
        DockPanel.SetDock(rightActions, Dock.Right);
        topDock.Children.Add(rightActions);

        var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headerLeft.Children.Add(headerOrb);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "J.A.R.V.I.S",
            FontFamily = Look.Mono,
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = Look.Ink,
        });
        headerLeft.Children.Add(titleStack);
        topDock.Children.Add(headerLeft);
        headerBar.Child = topDock;
        Grid.SetRow(headerBar, 0);
        root.Children.Add(headerBar);

        // Main 2-column Body: Sidebar Navigation + Clean Viewport
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(218) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        sidebarBorder = new Border
        {
            Background = Look.ChromeBrush(settings.UiTransparency),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(12, 16, 12, 16),
        };
        var navStack = new StackPanel();
        var navTitles = new[]
        {
            L.T("00  CONSOLE", "00  КОНСОЛЬ"),
            L.T("01  CORE & VISION", "01  ЯДРО ТА ЗІР"),
            L.T("02  VOICE & AUDIO", "02  ГОЛОС ТА ЗВУК"),
            L.T("03  INPUT & LANG", "03  КЛАВІШІ Й МОВА"),
            L.T("04  BRAIN & MEMORY", "04  МОЗОК І ПАМ'ЯТЬ"),
            L.T("05  SCHEDULER", "05  ПЛАНУВАЛЬНИК"),
            L.T("06  CONNECTORS & LIVE", "06  КОНЕКТОРИ Й LIVE"),
            L.T("07  APPEARANCE", "07  ВИГЛЯД"),
            L.T("08  SYSTEM", "08  СИСТЕМА"),
        };
        var navIcons = new[]
        {
            "M4,5 H20 A2,2 0 0 1 22,7 V17 A2,2 0 0 1 20,19 H4 A2,2 0 0 1 2,17 V7 A2,2 0 0 1 4,5 Z M7,10 L10,12.5 L7,15 M12,15 H16",
            "M2,12 C5,7 9,5 12,5 C15,5 19,7 22,12 C19,17 15,19 12,19 C9,19 5,17 2,12 Z M12,9 A3,3 0 1 1 11.99,9 Z",
            "M12,3 A3,3 0 0 1 15,6 V11 A3,3 0 0 1 9,11 V6 A3,3 0 0 1 12,3 Z M6,11 A6,6 0 0 0 18,11 M12,17 V21 M9,21 H15",
            "M3,6 H21 A2,2 0 0 1 23,8 V16 A2,2 0 0 1 21,18 H3 A2,2 0 0 1 1,16 V8 A2,2 0 0 1 3,6 Z M6,10 H7.5 M10.5,10 H12 M15,10 H16.5 M7,14 H17",
            "M7,7 H17 V17 H7 Z M10,10 H14 V14 H10 Z M9,3 V7 M15,3 V7 M9,17 V21 M15,17 V21 M3,9 H7 M3,15 H7 M17,9 H21 M17,15 H21",
            "M12,3 A9,9 0 1 1 11.99,3 Z M12,7 V12 L15.5,14",
            "M9,3 V8 M15,3 V8 M6,8 H18 V11 A6,6 0 0 1 6,11 Z M12,17 V21",
            "M12,3 L14.3,9.7 L21,12 L14.3,14.3 L12,21 L9.7,14.3 L3,12 L9.7,9.7 Z",
            "M12,2.5 L20,7 V17 L12,21.5 L4,17 V7 Z M12,8.5 A3.5,3.5 0 1 1 11.99,8.5 Z",
        };
        var tabHost = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(20, 16, 20, 18),
        };

        void SyncDeckTimer()
        {
            if (IsVisible && ActiveTabIndex == 0 && main.Settings.UiAnimations)
            {
                deckLastTick = DateTime.UtcNow;
                if (!deckTimer.IsEnabled) deckTimer.Start();
            }
            else
            {
                deckTimer.Stop();
            }
        }

        deckTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33), // 30 FPS only while visible on Console tab
        };
        deckTimer.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            var dt = Math.Clamp((now - deckLastTick).TotalSeconds, 0.001, 0.1);
            deckLastTick = now;
            var e = main.Engine;
            var dMode = main.LiveStreamActive ? HologramMode.LiveSkyDive
                : e.Speaking ? HologramMode.Speaking
                : e.Listening || main.ContinuousActive ? HologramMode.Listening
                : e.Phase == Phase.Thinking ? HologramMode.Thinking
                : e.Phase == Phase.Acting ? HologramMode.Acting
                : HologramMode.Idle;
            deckOrb.SetState(dMode, main.Settings.HudTheme, main.Settings.UiAnimations);
            deckWave.SetState(dMode, main.Settings.HudTheme, main.Settings.UiAnimations);
            Span<double> b = stackalloc double[AudioMeter.BandCount];
            double lvl = 0;
            if (dMode == HologramMode.Speaking) lvl = AudioMeter.Sample(true, b);
            else if (dMode == HologramMode.Listening) lvl = AudioMeter.Sample(false, b);
            else if (dMode == HologramMode.LiveSkyDive)
            {
                Span<double> mic = stackalloc double[AudioMeter.BandCount];
                var v = AudioMeter.Sample(true, b);
                var m = AudioMeter.Sample(false, mic);
                lvl = Math.Max(v, m);
                for (int i = 0; i < b.Length; i++) b[i] = Math.Max(b[i], mic[i]);
            }
            deckOrb.Tick(dt, lvl, b);
            deckWave.Tick(dt, lvl, b);
        };

        void ShowPage(int idx)
        {
            ActiveTabIndex = idx;
            for (int i = 0; i < pages.Count; i++)
                pages[i].Visibility = i == idx ? Visibility.Visible : Visibility.Collapsed;
            if (idx >= 0 && idx < navButtons.Count && navButtons[idx].IsChecked != true)
                navButtons[idx].IsChecked = true;
            tabHost.ScrollToTop();
            SyncDeckTimer();
        }
        selectTabAction = ShowPage;

        static UIElement MakeNavIcon(string pathData)
        {
            var iconPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                StrokeThickness = 1.85,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
            };
            iconPath.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(
                    System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(RadioButton), 1),
            });
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(iconPath);
            return new Viewbox
            {
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = canvas,
            };
        }

        for (int i = 0; i < navTitles.Length; i++)
        {
            var idx = i;
            var itemPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            itemPanel.Children.Add(MakeNavIcon(navIcons[i]));
            itemPanel.Children.Add(new TextBlock
            {
                Text = navTitles[i],
                FontFamily = Look.Mono,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var rb = new RadioButton
            {
                Content = itemPanel,
                GroupName = "jarvis-nav",
                IsChecked = i == ActiveTabIndex,
                Style = Look.NavTab,
            };
            rb.Checked += (_, _) => ShowPage(idx);
            navButtons.Add(rb);
            navStack.Children.Add(rb);
        }
        sidebarBorder.Child = navStack;
        Grid.SetColumn(sidebarBorder, 0);
        body.Children.Add(sidebarBorder);

        // ---- Page 0: Console & History ----
        var pageConsole = new StackPanel();
        var deckCard = Card(L.T("COMMAND DECK // HOLOGRAPHIC CORE", "КОМАНДНИЙ ЦЕНТР // ГОЛОГРАФІЧНЕ ЯДРО"));
        var deckDock = new DockPanel { LastChildFill = true };
        var deckPreviewBtn = new Button
        {
            Content = L.T("Preview HUD", "Тест HUD"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            BorderBrush = Look.Accent,
        };
        deckPreviewBtn.Click += (_, _) => main.PreviewSpeechHud();
        DockPanel.SetDock(deckPreviewBtn, Dock.Right);
        DockPanel.SetDock(deckOrb, Dock.Left);
        deckDock.Children.Add(deckPreviewBtn);
        deckDock.Children.Add(deckOrb);
        var deckCenter = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        deckCenter.Children.Add(deckWave);
        deckCenter.Children.Add(deckTelemetry);
        deckDock.Children.Add(deckCenter);
        deckCard.Children.Add(deckDock);
        pageConsole.Children.Add(deckCard.Parent as UIElement);

        var cmdCard = Card(L.T("DIRECTIVE CONSOLE // QUICK COMMAND", "КОНСОЛЬ КОМАНД // ШВИДКИЙ ЗАПИТ"));
        var cmdBox = GlassTextBox(L.T("Type a directive or question (Enter to run)...", "Введіть команду або питання..."), multiLine: false);
        var cmdRun = new Button { Content = L.T("Execute", "Виконати"), Margin = new Thickness(8, 0, 0, 0), BorderBrush = Look.Accent };
        void SendConsoleCmd()
        {
            var t = cmdBox.Text.Trim();
            if (t.Length == 0) return;
            cmdBox.Clear();
            main.Engine.Handle(t);
        }
        cmdRun.Click += (_, _) => SendConsoleCmd();
        cmdBox.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { SendConsoleCmd(); ke.Handled = true; } };
        var cmdRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(cmdRun, Dock.Right);
        cmdRow.Children.Add(cmdRun);
        cmdRow.Children.Add(cmdBox);
        cmdCard.Children.Add(cmdRow);
        pageConsole.Children.Add(cmdCard.Parent as UIElement);

        var missionCard = Card(L.T("MISSION CONTROL // PARALLEL AGENTS", "ЦЕНТР МІСІЙ // ПАРАЛЕЛЬНІ АГЕНТИ"));
        var missionHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        browserPopBtn.Content = L.T("Pop out Invisible Browser", "Відкрити фоновий браузер");
        browserPopBtn.Click += (_, _) => main.ToggleInvisibleBrowser();
        DockPanel.SetDock(browserPopBtn, Dock.Right);
        missionHdr.Children.Add(browserPopBtn);
        missionHdr.Children.Add(missionsSummary);
        missionCard.Children.Add(missionHdr);
        missionCard.Children.Add(missionsList);
        pageConsole.Children.Add(missionCard.Parent as UIElement);

        var undoCard = Card(L.T("UNDO JOURNAL // REVERSIBLE FILE ACTIONS", "ЖУРНАЛ ВІДМІНИ // ЗВОРОТНІ ДІЇ З ФАЙЛАМИ"));
        var undoBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var undoLastBtn = new Button { Content = L.T("Undo Last", "Скасувати останню"), Margin = new Thickness(0, 0, 8, 4), BorderBrush = Look.Accent };
        undoLastBtn.Click += (_, _) =>
        {
            var (ok, msg) = UndoBridge.Revert();
            undoFeedback.Text = msg;
            undoFeedback.Foreground = ok ? Look.Good : Look.Warn;
            Refresh();
        };
        var undoClearBtn = new Button { Content = L.T("Clear journal", "Очистити журнал"), Margin = new Thickness(0, 0, 0, 4), BorderBrush = Look.Line };
        undoClearBtn.Click += (_, _) =>
        {
            UndoBridge.Clear();
            undoFeedback.Text = L.T("Undo journal cleared.", "Журнал очищено.");
            undoFeedback.Foreground = Look.Soft;
            Refresh();
        };
        undoBtns.Children.Add(undoLastBtn);
        undoBtns.Children.Add(undoClearBtn);
        undoCard.Children.Add(undoBtns);
        undoCard.Children.Add(undoList);
        undoCard.Children.Add(undoFeedback);
        pageConsole.Children.Add(undoCard.Parent as UIElement);

        var lastCard = Card(L.T("LATEST RESPONSE // QUICK ACTIONS", "ОСТАННЯ ВІДПОВІДЬ // ШВИДКІ ДІЇ"));
        lastCard.Children.Add(lastAnswerText);
        var lastBtns = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var repeatBtn = new Button { Content = L.T("Repeat aloud", "Повторити вголос"), Margin = new Thickness(0, 0, 8, 4), BorderBrush = Look.Accent };
        repeatBtn.Click += (_, _) => main.Engine.RepeatLastAnswer();
        var copyBtn = new Button { Content = L.T("Copy last answer", "Копіювати відповідь"), Margin = new Thickness(0, 0, 8, 4) };
        copyBtn.Click += (_, _) => { var m = main.Engine.CopyLastAnswer(); historyNote.Text = m; };
        var clearHistBtn = new Button { Content = L.T("Clear history", "Очистити історію"), Margin = new Thickness(0, 0, 0, 4), BorderBrush = Look.Line };
        clearHistBtn.Click += (_, _) => main.Engine.ClearHistory();
        lastBtns.Children.Add(repeatBtn);
        lastBtns.Children.Add(copyBtn);
        lastBtns.Children.Add(clearHistBtn);
        lastCard.Children.Add(lastBtns);
        lastCard.Children.Add(historyNote);
        pageConsole.Children.Add(lastCard.Parent as UIElement);

        var histCard = Card(L.T("TRANSCRIPT // RECENT HISTORY", "ЖУРНАЛ // ОСТАННІ ЗАПИТИ"));
        histCard.Children.Add(historyList);
        pageConsole.Children.Add(histCard.Parent as UIElement);

        // ---- Page 1: Core & Vision ----
        var pageCore = new StackPanel();
        if (welcome)
        {
            var setupBanner = Card(L.T("QUICK START // 2-CLICK SETUP", "ШВИДКИЙ СТАРТ // 2 КРОКИ"));
            setupBanner.Children.Add(Note(L.T(
                "1) Sign in with your Google account via Antigravity CLI (zero API keys).\n2) Install local Parakeet v3 voice recognition (EN + UA) under Input & Lang.\n3) Click Initialize J.A.R.V.I.S at the bottom right when ready.",
                "1) Увійдіть через Google у Antigravity CLI (без API-ключів).\n2) Встановіть локальне розпізнавання Parakeet v3 (EN + UA) у розділі «Клавіші й мова».\n3) Натисніть «Запустити J.A.R.V.I.S» унизу праворуч.")));
            var quickRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var qSignIn = new Button { Content = L.T("1. Sign in (agy login)", "1. Увійти (agy login)"), Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
            qSignIn.Click += (_, _) => main.LaunchAgyLogin();
            var qVoice = new Button { Content = L.T("2. Setup Local Voice", "2. Налаштувати голос"), Margin = new Thickness(0, 0, 8, 6) };
            qVoice.Click += (_, _) => ShowPage(3);
            quickRow.Children.Add(qSignIn);
            quickRow.Children.Add(qVoice);
            setupBanner.Children.Add(quickRow);
            pageCore.Children.Add(setupBanner.Parent as UIElement);
        }
        var brainCard = Card(L.T("NEURAL CORE // MULTI-PROVIDER", "НЕЙРОЯДРО // МУЛЬТИПРОВАЙДЕР"));
        var provKinds = new[] { ModelKind.Antigravity, ModelKind.Claude, ModelKind.ChatGpt, ModelKind.Local, ModelKind.Api };
        var provLabels = new[]
        {
            L.T("Antigravity (Zero Keys)", "Antigravity (без ключів)"),
            "Claude Code",
            "GPT Codex",
            L.T("Local (LM Studio/Ollama)", "Локальна модель"),
            L.T("API Key", "API-ключ"),
        };
        void SyncProviderPanels()
        {
            var k = settings.Model.Kind;
            agyPanel.Visibility = k == ModelKind.Antigravity ? Visibility.Visible : Visibility.Collapsed;
            claudePanel.Visibility = k == ModelKind.Claude ? Visibility.Visible : Visibility.Collapsed;
            codexPanel.Visibility = k == ModelKind.ChatGpt ? Visibility.Visible : Visibility.Collapsed;
            serverPanel.Visibility = k is ModelKind.Local or ModelKind.Api ? Visibility.Visible : Visibility.Collapsed;
            localPresetRow.Visibility = k == ModelKind.Local ? Visibility.Visible : Visibility.Collapsed;
            apiPresetRow.Visibility = k == ModelKind.Api ? Visibility.Visible : Visibility.Collapsed;
            serverKeyRow.Visibility = k == ModelKind.Api ? Visibility.Visible : Visibility.Collapsed;
        }
        brainCard.Children.Add(Chips("provider", provLabels, Math.Max(0, Array.IndexOf(provKinds, settings.Model.Kind)), i =>
        {
            var next = provKinds[i];
            if (settings.Model.Kind == next) return;
            settings.Model.Kind = next;
            if (next == ModelKind.Antigravity)
            {
                settings.Model.Address = "";
                settings.Model.Model = AntigravitySession.DefaultFastModel;
                settings.Model.Strong = AntigravitySession.DefaultStrongModel;
            }
            else if (next == ModelKind.Claude)
            {
                settings.Model.Address = "";
                settings.Model.Model = "claude-sonnet-5-5";
                settings.Model.Strong = "claude-opus-5-5";
            }
            else if (next == ModelKind.ChatGpt)
            {
                settings.Model.Address = "";
                settings.Model.Model = CodexSession.DefaultFastModel;
                settings.Model.Strong = CodexSession.DefaultStrongModel;
            }
            else if (next == ModelKind.Local)
            {
                if (string.IsNullOrWhiteSpace(settings.Model.Address) || !settings.Model.Address.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
                    settings.Model.Address = "http://localhost:1234/v1";
                settings.Model.Model = "";
                settings.Model.Strong = "";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(settings.Model.Address) || settings.Model.Address.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
                    settings.Model.Address = "https://generativelanguage.googleapis.com/v1beta/openai";
                settings.Model.Model = "gemini-2.5-flash";
                settings.Model.Strong = "";
            }
            serverUrlBox.Text = settings.Model.Address;
            serverFastBox.Text = settings.Model.Model;
            serverStrongBox.Text = settings.Model.Strong;
            serverModelPick.Visibility = Visibility.Collapsed;
            serverFetchNote.Text = "";
            SyncProviderPanels();
            main.ReloadModel();
        }));
        brainStatus.Margin = new Thickness(0, 8, 0, 0);
        brainCard.Children.Add(brainStatus);

        // Antigravity panel
        agyPanel.Children.Add(new TextBlock { Text = L.T("Fast planner model", "Швидка модель планування"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        var fastIdx = Math.Max(0, caps.FastModels.ToList().FindIndex(m => m.Id == settings.Model.Model));
        agyPanel.Children.Add(Chips("fast-model", caps.FastModels.Select(m => m.Label).ToArray(), fastIdx, i =>
        {
            var chosen = caps.FastModels[i].Id;
            if (settings.Model.Model == chosen) return;
            settings.Model.Model = chosen;
            main.ReloadModel();
        }));
        agyPanel.Children.Add(new TextBlock { Text = L.T("Heavy reasoning model (escalation)", "Складна модель (ескалація)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var strongIdx = Math.Max(0, caps.StrongModels.ToList().FindIndex(m => m.Id == settings.Model.Strong));
        agyPanel.Children.Add(Chips("strong-model", caps.StrongModels.Select(m => m.Label).ToArray(), strongIdx, i =>
        {
            var chosen = caps.StrongModels[i].Id;
            if (settings.Model.Strong == chosen) return;
            settings.Model.Strong = chosen;
            main.ReloadModel();
        }));
        brainCard.Children.Add(agyPanel);

        // Claude Code panel
        var claudeFast = new[] { "claude-sonnet-5-5", "claude-sonnet-4-6" };
        var claudeStrong = new[] { "claude-opus-5-5", "claude-opus-4-6" };
        claudePanel.Children.Add(new TextBlock { Text = L.T("Fast planner model", "Швидка модель"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        claudePanel.Children.Add(Chips("claude-fast", claudeFast, Math.Max(0, Array.IndexOf(claudeFast, settings.Model.Model)), i => { settings.Model.Model = claudeFast[i]; main.ReloadModel(); }));
        claudePanel.Children.Add(new TextBlock { Text = L.T("Heavy reasoning model", "Складна модель"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        claudePanel.Children.Add(Chips("claude-strong", claudeStrong, Math.Max(0, Array.IndexOf(claudeStrong, settings.Model.Strong)), i => { settings.Model.Strong = claudeStrong[i]; main.ReloadModel(); }));
        claudePanel.Children.Add(Note(L.T("Uses your local Claude Code login (zero API keys). Strips ANTHROPIC_API_KEY.", "Використовує ваш локальний вхід Claude Code (без API-ключів).")));
        brainCard.Children.Add(claudePanel);

        // GPT Codex panel
        var codexFast = new[] { "auto", "gpt-6-luna", "gpt-5.4" };
        var codexFastLabels = new[] { L.T("Auto (Account Default)", "Авто (за акаунтом)"), "gpt-6-luna", "gpt-5.4" };
        var codexStrong = new[] { "auto", "gpt-6-luna", "gpt-5.4", "o3" };
        var codexStrongLabels = new[] { L.T("Auto (Account Default)", "Авто (за акаунтом)"), "gpt-6-luna", "gpt-5.4", "o3" };
        codexPanel.Children.Add(new TextBlock { Text = L.T("Fast planner model", "Швидка модель"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        codexPanel.Children.Add(Chips("codex-fast", codexFastLabels, Math.Max(0, Array.IndexOf(codexFast, settings.Model.Model)), i => { settings.Model.Model = codexFast[i]; main.ReloadModel(); }));
        codexPanel.Children.Add(new TextBlock { Text = L.T("Heavy reasoning model", "Складна модель"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        codexPanel.Children.Add(Chips("codex-strong", codexStrongLabels, Math.Max(0, Array.IndexOf(codexStrong, settings.Model.Strong)), i => { settings.Model.Strong = codexStrong[i]; main.ReloadModel(); }));
        codexPanel.Children.Add(Note(L.T("Uses your ChatGPT Codex CLI login (npm i -g @openai/codex && codex login). Strips OPENAI_API_KEY and auto-picks a model supported by your account.", "Використовує ваш вхід ChatGPT Codex CLI (без API-ключів) та автоматично обирає доступну модель.")));
        brainCard.Children.Add(codexPanel);

        // Local / API server panel
        localPresetRow.Margin = new Thickness(0, 10, 0, 6);
        var lmBtn = new Button { Content = "LM Studio (:1234)", Margin = new Thickness(0, 0, 8, 0) };
        lmBtn.Click += (_, _) => { serverUrlBox.Text = "http://localhost:1234/v1"; settings.Model.Address = serverUrlBox.Text; main.ReloadModel(); };
        var ollamaBtn = new Button { Content = "Ollama (:11434)" };
        ollamaBtn.Click += (_, _) => { serverUrlBox.Text = "http://localhost:11434/v1"; settings.Model.Address = serverUrlBox.Text; main.ReloadModel(); };
        localPresetRow.Orientation = Orientation.Horizontal;
        localPresetRow.Children.Add(lmBtn);
        localPresetRow.Children.Add(ollamaBtn);
        serverPanel.Children.Add(localPresetRow);

        apiPresetRow.Margin = new Thickness(0, 10, 0, 6);
        apiPresetRow.Orientation = Orientation.Horizontal;
        foreach (var (pName, pAddr, pModel) in new[]
        {
            ("Gemini AI Studio", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash"),
            ("OpenAI", "https://api.openai.com/v1", "gpt-4.1-mini"),
            ("OpenRouter", "https://openrouter.ai/api/v1", "google/gemini-2.5-flash"),
        })
        {
            var pb = new Button { Content = pName, Margin = new Thickness(0, 0, 8, 0) };
            pb.Click += (_, _) =>
            {
                serverUrlBox.Text = pAddr;
                serverFastBox.Text = pModel;
                serverStrongBox.Text = "";
                settings.Model.Address = pAddr;
                settings.Model.Model = pModel;
                settings.Model.Strong = "";
                serverModelPick.Visibility = Visibility.Collapsed;
                main.ReloadModel();
            };
            apiPresetRow.Children.Add(pb);
        }
        serverPanel.Children.Add(apiPresetRow);

        void StyleBox(TextBox tb)
        {
            tb.Background = new SolidColorBrush(Color.FromArgb(0x99, 0x05, 0x0B, 0x15));
            tb.Foreground = Look.Ink;
            tb.CaretBrush = Look.Accent;
            tb.BorderBrush = Look.Line;
            tb.BorderThickness = new Thickness(1);
            tb.Padding = new Thickness(8, 5, 8, 5);
            tb.FontFamily = Look.Mono;
            tb.FontSize = 11;
        }
        StyleBox(serverUrlBox);
        StyleBox(serverFastBox);
        StyleBox(serverStrongBox);
        serverUrlBox.Text = settings.Model.Address;
        serverFastBox.Text = settings.Model.Model;
        serverStrongBox.Text = settings.Model.Strong;

        serverPanel.Children.Add(new TextBlock { Text = L.T("Server URL (OpenAI-compatible /v1)", "URL сервера (OpenAI-сумісний /v1)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 3) });
        serverPanel.Children.Add(serverUrlBox);

        var modelRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mf = new StackPanel();
        mf.Children.Add(new TextBlock { Text = L.T("Fast model ID", "Швидка модель"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        mf.Children.Add(serverFastBox);
        var ms = new StackPanel();
        ms.Children.Add(new TextBlock { Text = L.T("Strong model ID (optional)", "Складна модель (опційно)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        ms.Children.Add(serverStrongBox);
        Grid.SetColumn(mf, 0); Grid.SetColumn(ms, 2);
        modelRow.Children.Add(mf); modelRow.Children.Add(ms);
        serverPanel.Children.Add(modelRow);

        serverModelPick.SelectionChanged += (_, _) =>
        {
            if (fillingServerModels || serverModelPick.SelectedItem is not string chosen) return;
            serverFastBox.Text = chosen;
        };
        serverPanel.Children.Add(serverModelPick);

        serverKeyBox.Background = new SolidColorBrush(Color.FromArgb(0x99, 0x05, 0x0B, 0x15));
        serverKeyBox.Foreground = Look.Ink;
        serverKeyBox.CaretBrush = Look.Accent;
        serverKeyBox.BorderBrush = Look.Line;
        serverKeyBox.BorderThickness = new Thickness(1);
        serverKeyBox.Padding = new Thickness(8, 5, 8, 5);
        serverKeyBox.Width = 260;
        var saveKeyBtn = new Button { Content = L.T("Save key (DPAPI)", "Зберегти ключ"), Margin = new Thickness(8, 0, 6, 0), BorderBrush = Look.Accent };
        saveKeyBtn.Click += (_, _) =>
        {
            settings.Model.Address = serverUrlBox.Text.Trim();
            if (settings.Model.KeyName is not { } kn) { serverKeyStatus.Text = L.T("Enter a valid https URL first.", "Введіть коректний https URL."); return; }
            var secret = serverKeyBox.Password.Trim();
            if (secret.Length == 0) return;
            serverKeyBox.Clear();
            main.SaveProviderKey(kn, secret);
        };
        var delKeyBtn = new Button { Content = L.T("Delete key", "Видалити") };
        delKeyBtn.Click += (_, _) =>
        {
            settings.Model.Address = serverUrlBox.Text.Trim();
            if (settings.Model.KeyName is { } kn) main.DeleteProviderKey(kn);
        };
        serverKeyRow.Margin = new Thickness(0, 8, 0, 0);
        serverKeyRow.Children.Add(new TextBlock { Text = L.T("API key (encrypted with Windows DPAPI, never stored in plaintext)", "API-ключ (шифрується Windows DPAPI)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        var keyWrap = new WrapPanel();
        keyWrap.Children.Add(serverKeyBox);
        keyWrap.Children.Add(saveKeyBtn);
        keyWrap.Children.Add(delKeyBtn);
        serverKeyRow.Children.Add(keyWrap);
        serverKeyRow.Children.Add(serverKeyStatus);
        serverPanel.Children.Add(serverKeyRow);

        var serverActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var fetchModelsBtn = new Button { Content = L.T("Fetch models", "Отримати моделі"), Margin = new Thickness(0, 0, 8, 0) };
        fetchModelsBtn.Click += async (_, _) =>
        {
            settings.Model.Address = serverUrlBox.Text.Trim();
            serverFetchNote.Text = L.T("Fetching /models...", "Завантаження /models...");
            try
            {
                var models = await main.FetchServerModelsAsync();
                fillingServerModels = true;
                serverModelPick.Items.Clear();
                foreach (var m in models) serverModelPick.Items.Add(m);
                fillingServerModels = false;
                serverModelPick.Visibility = models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (models.Count > 0 && string.IsNullOrWhiteSpace(serverFastBox.Text)) serverFastBox.Text = models[0];
                serverFetchNote.Text = L.T($"Loaded {models.Count} models.", $"Завантажено {models.Count} моделей.");
            }
            catch (Exception ex)
            {
                fillingServerModels = false;
                serverFetchNote.Text = ex.Message;
            }
        };
        var applyServerBtn = new Button { Content = L.T("Apply & Check", "Застосувати"), BorderBrush = Look.Accent };
        applyServerBtn.Click += (_, _) =>
        {
            settings.Model.Address = serverUrlBox.Text.Trim();
            settings.Model.Model = serverFastBox.Text.Trim();
            settings.Model.Strong = serverStrongBox.Text.Trim();
            main.ReloadModel();
        };
        serverActions.Children.Add(fetchModelsBtn);
        serverActions.Children.Add(applyServerBtn);
        serverPanel.Children.Add(serverActions);
        serverPanel.Children.Add(serverFetchNote);
        brainCard.Children.Add(serverPanel);

        SyncProviderPanels();

        checkBrain.Click += (_, _) => _ = main.Engine.CheckBrain();
        signInBtn.Click += (_, _) => main.LaunchProviderLogin();
        getAgyBtn.Click += (_, _) => main.OpenAntigravityInstallPage();
        var brainBtns = new WrapPanel();
        brainBtns.Children.Add(checkBrain);
        brainBtns.Children.Add(signInBtn);
        brainBtns.Children.Add(getAgyBtn);
        brainCard.Children.Add(brainBtns);
        brainCard.Children.Add(Note(L.T(
            "Antigravity stays the zero-key default. Switch anytime to Claude Code, GPT Codex, local LM Studio/Ollama, or your own API key.",
            "Antigravity залишається за замовчуванням без API-ключів. Можна будь-коли перемкнутись на Claude Code, GPT Codex, LM Studio/Ollama або API-ключ.")));
        pageCore.Children.Add(brainCard.Parent as UIElement);

        var visionCard = Card(L.T("OPTICAL VISION & ON-SCREEN HUD", "ОПТИЧНИЙ ЗІР ТА HUD НА ЕКРАНІ"));
        var visionIds = new[] { "auto", "on", "off" };
        var visionLabels = new[] { L.T("Always look first", "Завжди дивитись"), L.T("Only when asked", "Лише за запитом"), L.T("Off (names only)", "Вимкнено") };
        visionCard.Children.Add(Chips("vision", visionLabels, Math.Max(0, Array.IndexOf(visionIds, settings.Pictures)), i =>
        {
            settings.Pictures = visionIds[i];
            main.Save();
        }));
        visionCard.Children.Add(new TextBlock { Text = L.T("Fresh-eyes visual critic (verify before done)", "Візуальний критик (перевірка перед завершенням)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        visionCard.Children.Add(Chips("visual-critic", new[] { L.T("On (auto-zoom & verify)", "Увімк. (перевірка з zoom)"), L.T("Off", "Вимк.") }, settings.VisualCritic ? 0 : 1, i =>
        {
            settings.VisualCritic = i == 0;
            main.Save();
        }));
        var hudBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var testHud = new Button { Content = L.T("Test HUD highlight", "Тест підсвітки"), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
        testHud.Click += (_, _) => main.TestHighlight();
        var clearHud = new Button { Content = L.T("Clear highlights", "Очистити позначки") };
        clearHud.Click += (_, _) => main.ClearHighlights();
        hudBtns.Children.Add(testHud);
        hudBtns.Children.Add(clearHud);
        visionCard.Children.Add(hudBtns);
        visionCard.Children.Add(Note(L.T(
            "DWM pixel-exact bounds + WinRT OCR + fast UIA3 FindAllBuildCache + Explorer COM context. On-screen sketches are excluded from screenshots.",
            "Точні межі DWM + WinRT OCR + швидкий UIA3 + контекст Explorer COM. Малюнки на екрані приховано зі скриншотів.")));
        pageCore.Children.Add(visionCard.Parent as UIElement);

        var watchCard = Card(L.T("WATCH MODE // CONTINUOUS VISUAL MONITOR", "РЕЖИМ СПОСТЕРЕЖЕННЯ // МОНІТОР ЕКРАНА"));
        watchCard.Children.Add(Chips("watch-mode", new[] { L.T("Enabled (pixel-diff + vision)", "Увімк. (порівняння пікселів)"), L.T("Off", "Вимк.") }, settings.WatchModeEnabled ? 0 : 1, i =>
        {
            settings.WatchModeEnabled = i == 0;
            main.Save();
        }));
        watchCard.Children.Add(new TextBlock { Text = L.T("Sampling interval", "Інтервал опитування"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        var wIntervals = new[] { 1000, 2000, 3000 };
        var wLabels = new[] { L.T("Fast (1s · webcam)", "Швидкий (1с)"), L.T("Balanced (2s)", "Баланс (2с)"), L.T("Calm (3s)", "Спокійний (3с)") };
        var wIdx = Math.Max(0, Array.FindIndex(wIntervals, v => Math.Abs(v - settings.WatchIntervalMs) <= 400));
        watchCard.Children.Add(Chips("watch-interval", wLabels, wIdx, i =>
        {
            settings.WatchIntervalMs = wIntervals[i];
            main.Save();
        }));
        watchCard.Children.Add(watchStatus);
        var watchBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var startWatchBtn = new Button { Content = L.T("Watch last window", "Стежити за вікном"), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
        startWatchBtn.Click += (_, _) => main.StartWatch();
        stopWatchBtn.Click += (_, _) => main.StopWatch();
        watchBtns.Children.Add(startWatchBtn);
        watchBtns.Children.Add(stopWatchBtn);
        watchCard.Children.Add(watchBtns);
        watchCard.Children.Add(Note(L.T(
            "Zero API keys: samples the window locally and only asks Gemini when pixels change. Say \"watch OBS and tell me when the fingers change\" or \"stop watching\".",
            "Без API-ключів: перевіряє вікно локально й запитує Gemini лише при зміні зображення.")));
        pageCore.Children.Add(watchCard.Parent as UIElement);

        // Optional Gemini Live / Duplex SkyDive card
        var geminiLiveCard = Card(L.T("GEMINI LIVE // SKYDIVE CONTINUOUS AV (OPTIONAL)", "GEMINI LIVE // SKYDIVE АУДІО Й ВІДЕО (ОПЦІЙНО)"));
        geminiLiveCard.Children.Add(liveStatusText);
        var capStack = new StackPanel();
        capStack.Children.Add(liveUserCaption);
        capStack.Children.Add(liveModelCaption);
        liveCaptionsBox.Child = capStack;
        geminiLiveCard.Children.Add(liveCaptionsBox);

        var liveKeyBox = new PasswordBox
        {
            Background = new SolidColorBrush(Color.FromArgb(0x99, 0x05, 0x0B, 0x15)),
            Foreground = Look.Ink,
            CaretBrush = Look.Accent,
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            Width = 260,
        };
        var saveLiveKeyBtn = new Button { Content = L.T("Save key (DPAPI)", "Зберегти ключ"), Margin = new Thickness(8, 0, 6, 0), BorderBrush = Look.Accent };
        saveLiveKeyBtn.Click += (_, _) =>
        {
            var s = liveKeyBox.Password.Trim();
            if (s.Length == 0) return;
            liveKeyBox.Clear();
            main.SaveLiveApiKey(s);
        };
        var delLiveKeyBtn = new Button { Content = L.T("Delete", "Видалити") };
        delLiveKeyBtn.Click += (_, _) => main.DeleteLiveApiKey();
        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Optional Google AI Studio API key (DPAPI-encrypted)", "Опційний ключ Google AI Studio (DPAPI)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 3) });
        var liveKeyWrap = new WrapPanel();
        liveKeyWrap.Children.Add(liveKeyBox);
        liveKeyWrap.Children.Add(saveLiveKeyBtn);
        liveKeyWrap.Children.Add(delLiveKeyBtn);
        geminiLiveCard.Children.Add(liveKeyWrap);
        geminiLiveCard.Children.Add(liveKeyStatus);

        var liveModels = new[] { GeminiLiveClient.Live1Model, GeminiLiveClient.Duplex1Model };
        var liveModelLabels = new[]
        {
            "gemini-live-1 (EN+UA · ~$0.038/min)",
            "gemini-live-duplex-1 (EN SkyDive · ~$0.105/min)",
        };
        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Live model", "Модель Live"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        geminiLiveCard.Children.Add(Chips("live-model", liveModelLabels, Math.Max(0, Array.IndexOf(liveModels, settings.LiveModel)), i =>
        {
            settings.LiveModel = liveModels[i];
            main.Save();
        }));

        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Continuous screen video", "Безперервне відео екрана"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        geminiLiveCard.Children.Add(Chips("live-video", new[] { L.T("On (pixel-diff 1 FPS)", "Увімк. (1 FPS)"), L.T("Audio only", "Лише аудіо") }, settings.LiveVideoEnabled ? 0 : 1, i =>
        {
            settings.LiveVideoEnabled = i == 0;
            main.Save();
        }));

        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Voice preset", "Голос"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        var voices = GeminiLiveClient.PresetVoices;
        geminiLiveCard.Children.Add(Chips("live-voice", voices, Math.Max(0, Array.IndexOf(voices, settings.LiveVoice)), i =>
        {
            settings.LiveVoice = voices[i];
            main.Save();
        }));

        var capsUsd = new[] { 4.0, 8.0, 10.0 };
        var capsLabels = new[] { "$4 / mo", "$8 / mo", "$10 / mo" };
        geminiLiveCard.Children.Add(new TextBlock { Text = L.T("Monthly spend guard", "Ліміт витрат на місяць"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        var capIdx = Math.Max(0, Array.FindIndex(capsUsd, v => Math.Abs(v - settings.LiveMonthlyBudgetUsd) < 0.5));
        geminiLiveCard.Children.Add(Chips("live-budget", capsLabels, capIdx, i =>
        {
            settings.LiveMonthlyBudgetUsd = capsUsd[i];
            main.Save();
        }));
        geminiLiveCard.Children.Add(liveBudgetText);

        var liveBtns = new WrapPanel();
        liveStartBtn.Click += (_, _) => main.ToggleLiveStream();
        liveBtns.Children.Add(liveStartBtn);
        geminiLiveCard.Children.Add(liveBtns);
        geminiLiveCard.Children.Add(Note(L.T(
            "Optional feature for Google AI Studio credits. gemini-live-1 auto-suspends during silence ($0 idle) and supports EN+UA. gemini-live-duplex-1 provides full-duplex overlapping SkyDive AV in English and auto-pauses after inactivity.",
            "Опційна функція для кредитів Google AI Studio. gemini-live-1 не витрачає токени в тиші (EN+UA). gemini-live-duplex-1 дає повний дуплекс SkyDive англійською з автопаузою.")));
        pageCore.Children.Add(geminiLiveCard.Parent as UIElement);

        // ---- Page 1: Voice & Audio ----
        var pageVoice = new StackPanel();
        var ttsCard = Card(L.T("VOICE RESPONSE // J.A.R.V.I.S SPEECH", "ГОЛОСОВА ВІДПОВІДЬ // МОВЛЕННЯ J.A.R.V.I.S"));
        var ttsIds = new[] { "cloud", "piper", "windows", "off" };
        var ttsLabels = new[] { L.T("Cloud Neural (EN+UA)", "Хмарний (EN+UA)"), L.T("Offline Neural (Piper)", "Офлайн (Piper)"), L.T("Windows Built-in", "Windows (офлайн)"), L.T("Muted", "Вимкнено") };
        ttsCard.Children.Add(Chips("tts-mode", ttsLabels, Math.Max(0, Array.IndexOf(ttsIds, settings.TtsMode)), i =>
        {
            settings.TtsMode = ttsIds[i];
            main.Save();
        }));
        ttsCard.Children.Add(piperStatus);
        piperInstallBtn.Content = L.T("Install Piper Offline Voices (EN-GB + UA, ~93 MB)", "Завантажити офлайн-голоси Piper (EN-GB + UA, ~93 МБ)");
        piperInstallBtn.Click += async (_, _) =>
        {
            piperInstallBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallPiperPackAsync(new Progress<string>(msg => Dispatcher.BeginInvoke(() => piperStatus.Text = msg)), CancellationToken.None);
            }
            catch (Exception ex) { piperStatus.Text = ex.Message; }
            finally { Refresh(); }
        };
        ttsCard.Children.Add(piperInstallBtn);
        ttsCard.Children.Add(new TextBlock { Text = L.T("English neural voice", "Англійський нейроголос"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var enVoices = EdgeTts.Voices.Where(v => !v.Id.StartsWith("uk-", StringComparison.OrdinalIgnoreCase)).ToList();
        var enIdx = Math.Max(0, enVoices.FindIndex(v => v.Id == settings.TtsVoice));
        ttsCard.Children.Add(Chips("tts-voice-en", enVoices.Select(v => v.Label).ToArray(), enIdx, i =>
        {
            settings.TtsVoice = enVoices[i].Id;
            main.Save();
        }));
        ttsCard.Children.Add(new TextBlock { Text = L.T("Ukrainian neural voice", "Український нейроголос"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var ukVoices = EdgeTts.Voices.Where(v => v.Id.StartsWith("uk-", StringComparison.OrdinalIgnoreCase)).ToList();
        var ukIdx = Math.Max(0, ukVoices.FindIndex(v => v.Id == settings.TtsUkrainianVoice));
        ttsCard.Children.Add(Chips("tts-voice-uk", ukVoices.Select(v => v.Label).ToArray(), ukIdx, i =>
        {
            settings.TtsUkrainianVoice = ukVoices[i].Id;
            main.Save();
        }));
        ttsCard.Children.Add(new TextBlock { Text = L.T("Real-time action commentary", "Коментування дій у реальному часі"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        ttsCard.Children.Add(Chips("comment-actions", new[] { L.T("On (narrate steps)", "Увімк. (озвучувати кроки)"), L.T("Off (replies only)", "Вимк. (лише відповіді)") }, settings.CommentActions ? 0 : 1, i =>
        {
            settings.CommentActions = i == 0;
            main.Save();
        }));
        var testVoice = new Button { Content = L.T("Test voice", "Перевірити голос"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Accent };
        testVoice.Click += (_, _) => main.TestVoice();
        ttsCard.Children.Add(testVoice);
        pageVoice.Children.Add(ttsCard.Parent as UIElement);

        var guardCard = Card(L.T("BARGE-IN, AUDIO FOCUS & MICROPHONE", "ПЕРЕБИВАННЯ, АУДІОФОКУС ТА МІКРОФОН"));
        guardCard.Children.Add(new TextBlock { Text = L.T("Auto-mute other PC apps during voice session (Whispr-style)", "Автоматично приглушати інші програми під час голосу"), Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 6) });
        guardCard.Children.Add(Chips("auto-mute", new[] { L.T("On (mute media, keep JARVIS)", "Увімк. (JARVIS чутно)"), L.T("Off", "Вимк.") }, settings.AutoMuteMedia ? 0 : 1, i =>
        {
            settings.AutoMuteMedia = i == 0;
            main.Save();
        }));
        guardCard.Children.Add(muteOthersStatus);
        muteOthersBtn.Click += (_, _) => main.ToggleMuteOtherApps();
        guardCard.Children.Add(muteOthersBtn);
        guardCard.Children.Add(new TextBlock { Text = L.T("Music / phone-call wake-word guard", "Захист від музики та дзвінків"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        var gIds = new[] { "auto", "always", "off" };
        var gLabels = new[] { L.T("Auto (when media plays)", "Авто (коли грає медіа)"), L.T("Always require \"Jarvis\"", "Завжди вимагати «Джарвіс»"), L.T("Off (open mic)", "Вимкнено") };
        guardCard.Children.Add(Chips("wake-guard", gLabels, Math.Max(0, Array.IndexOf(gIds, settings.WakeWordGuard)), i =>
        {
            settings.WakeWordGuard = gIds[i];
            main.Save();
        }));
        guardCard.Children.Add(new TextBlock { Text = L.T("Pause during calls / meetings", "Пауза під час дзвінків / мітингів"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        guardCard.Children.Add(Chips("call-auto-pause", new[] { L.T("On (require \"Jarvis\")", "Увімк. (лише «Джарвіс»)"), L.T("Off", "Вимк.") }, settings.CallAutoPause ? 0 : 1, i =>
        {
            settings.CallAutoPause = i == 0;
            main.Save();
        }));
        guardCard.Children.Add(new TextBlock { Text = L.T("Hardware echo cancellation (Win 11+)", "Апаратне шумозаглушення луни (Win 11+)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        guardCard.Children.Add(Chips("hardware-aec", new[] { L.T("Auto (Win 11 22H2+)", "Авто (Win 11 22H2+)"), L.T("Off (Win 10 / compat)", "Вимк. (Win 10 / сумісність)") }, settings.HardwareAec ? 0 : 1, i =>
        {
            settings.HardwareAec = i == 0;
            main.Save();
        }));
        guardCard.Children.Add(mediaPill);
        guardCard.Children.Add(mic);
        guardCard.Children.Add(micPick);
        micPick.SelectionChanged += (_, _) =>
        {
            if (fillingMics || micPick.SelectedItem is not ComboBoxItem { Tag: var tag }) return;
            main.SetMic(tag as string);
        };
        var micBtns = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var refreshMicsBtn = new Button { Content = L.T("Refresh mics", "Оновити мікрофони"), Margin = new Thickness(0, 0, 8, 0) };
        refreshMicsBtn.Click += (_, _) => RefreshMic();
        var privacy = new Button { Content = L.T("Windows microphone privacy", "Дозволи мікрофона Windows") };
        privacy.Click += (_, _) => Apps.Shell("ms-settings:privacy-microphone");
        micBtns.Children.Add(refreshMicsBtn);
        micBtns.Children.Add(privacy);
        guardCard.Children.Add(micBtns);
        guardCard.Children.Add(Note(L.T(
            "JARVIS tracks its own spoken output to filter echoes, ducks playback when you speak, and stops mid-sentence on barge-in.",
            "JARVIS фільтрує власну луну з динаміків і миттєво замовкає, коли ви перебиваєте або натискаєте Ctrl+Alt+S.")));
        pageVoice.Children.Add(guardCard.Parent as UIElement);

        var meetingCard = Card(L.T("MEETING CO-PILOT & LIVE SUBTITLES", "НОТАТКИ ЗУСТРІЧЕЙ ТА ЖИВІ СУБТИТРИ"));
        meetingCard.Children.Add(meetingStatusText);
        var meetBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        meetingToggleBtn.Click += (_, _) => main.ToggleMeetingNotes();
        var exportMeetBtn = new Button { Content = L.T("Export Notes (.md)", "Експортувати (.md)"), Margin = new Thickness(0, 0, 8, 6) };
        exportMeetBtn.Click += (_, _) =>
        {
            if (main.AudioHub is null) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var res = await main.AudioHub.ExportNotesAsync("md", null, main.Engine.TodosStore, addTodos: true);
                    _ = Dispatcher.BeginInvoke(() => main.Engine.Finish(res, longer: true));
                }
                catch (Exception ex) { _ = Dispatcher.BeginInvoke(() => main.Engine.Finish(ex.Message)); }
            });
        };
        subtitlesToggleBtn.Click += (_, _) => main.ToggleSubtitles();
        meetBtns.Children.Add(meetingToggleBtn);
        meetBtns.Children.Add(exportMeetBtn);
        meetBtns.Children.Add(subtitlesToggleBtn);
        meetingCard.Children.Add(meetBtns);
        meetingCard.Children.Add(new TextBlock { Text = L.T("Live subtitle translation", "Живий переклад субтитрів"), Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 5) });
        var subModes = new[] { "off", "to_uk", "to_en" };
        meetingCard.Children.Add(Chips("sub-tr", new[] { L.T("Off (original)", "Вимкнено (оригінал)"), "EN → UA", "UA → EN" }, Math.Max(0, Array.IndexOf(subModes, settings.SubtitleTranslate)), i =>
        {
            main.SetSubtitleTranslateMode(subModes[i]);
        }));
        meetingCard.Children.Add(Note(L.T(
            "Uses WASAPI loopback + your mic locally via Parakeet v3 (zero cloud audio uploads, zero API keys).",
            "Використовує звук ПК + мікрофон локально через Parakeet v3 (без хмари та без API-ключів).")));
        pageVoice.Children.Add(meetingCard.Parent as UIElement);

        // ---- Page 2: Input & Languages ----
        var pageInput = new StackPanel();
        var langCard = Card(L.T("LANGUAGE // ENGLISH & UKRAINIAN", "МОВА // АНГЛІЙСЬКА ТА УКРАЇНСЬКА"));
        langCard.Children.Add(new TextBlock { Text = L.T("Interface language", "Мова інтерфейсу"), Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 6) });
        langCard.Children.Add(Chips("ui-language", new[] { "English", "Українська" }, L.IsUk ? 1 : 0, i =>
        {
            main.SetUiLanguage(i == 1 ? "uk" : "en");
        }));
        langCard.Children.Add(new TextBlock { Text = L.T("Speech & assistant reply language", "Мова розпізнавання та відповідей"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var langIds = new[] { "auto", "en", "uk" };
        var langLabels = new[] { L.T("Auto (EN + UA)", "Авто (EN + UA)"), "English", "Українська" };
        langCard.Children.Add(Chips("language", langLabels, Math.Max(0, Array.IndexOf(langIds, settings.Language)), i =>
        {
            settings.Language = langIds[i];
            main.Save();
        }));
        langCard.Children.Add(Note(L.T(
            "Say \"перейди на українську\" / \"switch to english\" anytime. Say \"український інтерфейс\" to toggle the UI language by voice.",
            "Скажіть «перейди на українську» або «український інтерфейс» будь-коли.")));
        pageInput.Children.Add(langCard.Parent as UIElement);

        var speechCard = Card(L.T("LOCAL SPEECH RECOGNITION // STT", "ЛОКАЛЬНЕ РОЗПІЗНАВАННЯ МОВЛЕННЯ // STT"));
        speechCard.Children.Add(speech);
        pageInput.Children.Add(speechCard.Parent as UIElement);

        var talkCard = Card(L.T("HOTKEYS & ACTIVATION", "ГАРЯЧІ КЛАВІШІ ТА АКТИВАЦІЯ"));
        var keys = Desktop.TalkKeys.ToList();
        var main4 = keys.Take(4).ToList();
        var fkeys = keys.Skip(4).ToList();
        var fPick = new ComboBox { Width = 120, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var k in fkeys) fPick.Items.Add(new ComboBoxItem { Content = k.Name, Tag = k.Id });
        var current = fkeys.FindIndex(k => k.Id == settings.Hotkey);
        fPick.SelectedIndex = Math.Max(0, current);
        fPick.Visibility = current >= 0 ? Visibility.Visible : Visibility.Collapsed;
        fPick.SelectionChanged += (_, _) =>
        {
            if (fPick.SelectedItem is ComboBoxItem { Tag: string id } && fPick.IsVisible) { settings.Hotkey = id; main.Save(); }
        };
        void PickTalk(Desktop.TalkKey k) { settings.Hotkey = k.Id; main.Save(); }
        var names = main4.Select(k => Capital(k.Name)).Append(L.T("Other key", "Інша клавіша")).ToArray();
        talkCard.Children.Add(new TextBlock { Text = L.T("Talk key", "Клавіша мікрофона"), Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 6) });
        talkCard.Children.Add(Chips("talk", names, current >= 0 ? 4 : main4.FindIndex(k => k.Id == settings.Hotkey), i =>
        {
            if (i < 4) { fPick.Visibility = Visibility.Collapsed; PickTalk(main4[i]); }
            else { fPick.Visibility = Visibility.Visible; PickTalk(fkeys[Math.Max(0, fPick.SelectedIndex)]); }
        }));
        talkCard.Children.Add(fPick);
        talkCard.Children.Add(Chips("voicemode", new[] { L.T("Toggle (press once)", "Перемикач (1 натиск)"), L.T("Hold key to talk", "Утримувати") }, settings.VoiceMode == "hold" ? 1 : 0, i =>
        {
            settings.VoiceMode = i == 1 ? "hold" : "toggle";
            main.Save();
        }));
        talkCard.Children.Add(new TextBlock { Text = L.T("Wake-on-Word (\"Hey Jarvis\" / \"Джарвіс\")", "Активація за словом («Hey Jarvis» / «Джарвіс»)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        talkCard.Children.Add(Chips("wakeword", new[] { L.T("On (standby ready)", "Увімк. (режим очікування)"), L.T("Off (hotkey only)", "Вимк. (лише клавіша)") }, settings.WakeOnWord ? 0 : 1, i =>
        {
            settings.WakeOnWord = i == 0;
            main.Save();
        }));
        talkCard.Children.Add(wakePackStatus);
        wakePackBtn.Content = L.T("Install Low-CPU Wake Pack (TenVad + KWS, ~18 MB)", "Встановити легкий Wake Pack (TenVad + KWS, ~18 МБ)");
        wakePackBtn.Click += async (_, _) =>
        {
            wakePackBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallWakePackAsync(new Progress<string>(msg => Dispatcher.BeginInvoke(() => wakePackStatus.Text = msg)), CancellationToken.None);
                main.RestartOpenMicForNewModels();
            }
            catch (Exception ex) { wakePackStatus.Text = ex.Message; }
            finally { Refresh(); }
        };
        talkCard.Children.Add(wakePackBtn);
        talkCard.Children.Add(new TextBlock { Text = L.T("Directive console shortcut", "Гаряча клавіша консолі команд"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var combos = Desktop.TypeCombos.ToList();
        talkCard.Children.Add(Chips("typed", combos.Select(c => c.Name).ToArray(), combos.FindIndex(c => c.Id == settings.TypeHotkey), i =>
        {
            settings.TypeHotkey = combos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(typed);
        talkCard.Children.Add(new TextBlock { Text = L.T("Mute other apps shortcut (keeps JARVIS audible)", "Приглушити інші програми (JARVIS чутно)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var muteCombos = Desktop.MuteOthersCombos.ToList();
        talkCard.Children.Add(Chips("mute-others", muteCombos.Select(c => c.Name).ToArray(), Math.Max(0, muteCombos.FindIndex(c => c.Id == settings.MuteOthersHotkey)), i =>
        {
            settings.MuteOthersHotkey = muteCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(muteComboText);
        talkCard.Children.Add(new TextBlock { Text = L.T("Stop / silence response shortcut", "Зупинити / замовкнути JARVIS"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var stopCombos = Desktop.StopCombos.ToList();
        talkCard.Children.Add(Chips("stop-response", stopCombos.Select(c => c.Name).ToArray(), Math.Max(0, stopCombos.FindIndex(c => c.Id == settings.StopHotkey)), i =>
        {
            settings.StopHotkey = stopCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(stopComboText);
        talkCard.Children.Add(new TextBlock { Text = L.T("Snip & Ask visual lasso shortcut", "Гаряча клавіша «Виділити й запитати»"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var snipCombos = Desktop.SnipCombos.ToList();
        talkCard.Children.Add(Chips("snip-lasso", snipCombos.Select(c => c.Name).ToArray(), Math.Max(0, snipCombos.FindIndex(c => c.Id == settings.SnipHotkey)), i =>
        {
            settings.SnipHotkey = snipCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(snipComboText);
        talkCard.Children.Add(new TextBlock { Text = L.T("Stark Radial Command Wheel shortcut", "Радіальне меню JARVIS"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var radialCombos = Desktop.RadialCombos.ToList();
        talkCard.Children.Add(Chips("radial-wheel", radialCombos.Select(c => c.Name).ToArray(), Math.Max(0, radialCombos.FindIndex(c => c.Id == settings.RadialHotkey)), i =>
        {
            settings.RadialHotkey = radialCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(radialComboText);
        pageInput.Children.Add(talkCard.Parent as UIElement);

        // ---- Page 4: Brain, Instructions, To-Do, Tutorial Importer, Memory & Playbooks ----
        var pageMem = new StackPanel();

        var instrCard = Card(L.T("CUSTOM INSTRUCTIONS // PC RULES", "ВЛАСНІ ІНСТРУКЦІЇ // ПРАВИЛА ПК"));
        var instrBox = GlassTextBox("", multiLine: true, minHeight: 74);
        instrBox.Text = main.Engine.CustomInstructions;
        instrCard.Children.Add(instrBox);
        var saveInstrBtn = new Button { Content = L.T("Save instructions", "Зберегти інструкції"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Accent };
        saveInstrBtn.Click += (_, _) =>
        {
            main.Engine.SaveCustomInstructions(instrBox.Text);
            instrStatus.Text = L.T("Saved. Active for all new requests.", "Збережено. Діє для нових запитів.");
            instrStatus.Foreground = Look.Good;
        };
        instrCard.Children.Add(saveInstrBtn);
        instrCard.Children.Add(instrStatus);
        instrCard.Children.Add(Note(L.T(
            "Tell JARVIS how you like things done (preferred browser, folders, language tone, app rules). Max 2000 chars.",
            "Опишіть власні правила роботи JARVIS (браузер, папки, стиль відповідей). До 2000 символів.")));
        pageMem.Children.Add(instrCard.Parent as UIElement);

        var todoCard = Card(L.T("TO-DO LIST // TASKS", "СПИСОК СПРАВ // ЗАДАЧІ"));
        var todoInput = GlassTextBox("", multiLine: false);
        var todoAddBtn = new Button { Content = L.T("Add", "Додати"), Margin = new Thickness(8, 0, 0, 0), BorderBrush = Look.Accent };
        void SubmitTodo()
        {
            var t = todoInput.Text.Trim();
            if (t.Length == 0) return;
            todoInput.Clear();
            main.Engine.AddTodo(t);
        }
        todoAddBtn.Click += (_, _) => SubmitTodo();
        todoInput.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { SubmitTodo(); ke.Handled = true; } };
        var todoRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(todoAddBtn, Dock.Right);
        todoRow.Children.Add(todoAddBtn);
        todoRow.Children.Add(todoInput);
        todoCard.Children.Add(todoRow);
        todoCard.Children.Add(todoList);
        var clearTodosBtn = new Button { Content = L.T("Clear completed", "Прибрати виконані"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Line };
        clearTodosBtn.Click += (_, _) => main.Engine.ClearCompletedTodos();
        todoCard.Children.Add(clearTodosBtn);
        pageMem.Children.Add(todoCard.Parent as UIElement);

        var tutCard = Card(L.T("TUTORIAL IMPORTER // PHOTO & VIDEO → PLAYBOOK", "ІМПОРТ ТУТОРІАЛІВ // ФОТО Й ВІДЕО → ПЛЕЙБУК"));
        var tutAppBox = GlassTextBox("", multiLine: false);
        var tutGoalBox = GlassTextBox("", multiLine: false);
        var tutForm = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        tutForm.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        tutForm.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        tutForm.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var appWrap = new StackPanel();
        appWrap.Children.Add(new TextBlock { Text = L.T("App name", "Назва програми"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        appWrap.Children.Add(tutAppBox);
        var goalWrap = new StackPanel();
        goalWrap.Children.Add(new TextBlock { Text = L.T("Optional goal / workflow", "Ціль / опис (опційно)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        goalWrap.Children.Add(tutGoalBox);
        Grid.SetColumn(appWrap, 0);
        Grid.SetColumn(goalWrap, 2);
        tutForm.Children.Add(appWrap);
        tutForm.Children.Add(goalWrap);
        tutCard.Children.Add(tutForm);

        tutorialFilesText.Text = L.T("Drop screenshots (PNG/JPG/WEBP) or a screen recording (MP4/MOV/MKV) here", "Перетягніть скріншоти (PNG/JPG/WEBP) або запис екрана (MP4/MOV/MKV)");
        var dropZone = new Border
        {
            AllowDrop = true,
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 16, 14, 16),
            Child = tutorialFilesText,
        };
        void SetTutorialFiles(IEnumerable<string> paths)
        {
            tutorialFiles.Clear();
            foreach (var p in paths.Where(f => TutorialImporter.IsImage(f) || TutorialImporter.IsVideo(f)).Take(6))
                tutorialFiles.Add(p);
            tutorialFilesText.Text = tutorialFiles.Count == 0
                ? L.T("No supported media selected (PNG/JPG/WEBP/MP4/MOV/MKV).", "Немає підтримуваних файлів.")
                : string.Join(" · ", tutorialFiles.Select(System.IO.Path.GetFileName));
        }
        dropZone.PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        dropZone.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                SetTutorialFiles(files);
        };
        tutCard.Children.Add(dropZone);
        var tutBtns = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var browseBtn = new Button { Content = L.T("Browse files", "Вибрати файли"), Margin = new Thickness(0, 0, 8, 0) };
        browseBtn.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Filter = "Screenshots & Videos|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.mp4;*.mov;*.mkv;*.webm;*.avi;*.wmv|All files|*.*",
            };
            if (dlg.ShowDialog(this) == true) SetTutorialFiles(dlg.FileNames);
        };
        var extractBtn = new Button { Content = L.T("Extract Playbook", "Створити плейбук"), BorderBrush = Look.Accent };
        extractBtn.Click += async (_, _) =>
        {
            extractBtn.IsEnabled = false;
            tutorialStatus.Foreground = Look.Soft;
            try
            {
                var prog = new Progress<string>(msg => Dispatcher.BeginInvoke(() => tutorialStatus.Text = msg));
                var rules = await main.Engine.ImportTutorialAsync(tutorialFiles.ToArray(), tutAppBox.Text, tutGoalBox.Text, prog, CancellationToken.None);
                tutorialStatus.Foreground = rules.Count > 0 ? Look.Good : Look.Warn;
            }
            catch (Exception ex)
            {
                tutorialStatus.Text = ex.Message;
                tutorialStatus.Foreground = Look.Warn;
            }
            finally { extractBtn.IsEnabled = true; Refresh(); }
        };
        tutBtns.Children.Add(browseBtn);
        tutBtns.Children.Add(extractBtn);
        tutCard.Children.Add(tutBtns);
        tutCard.Children.Add(tutorialStatus);
        tutCard.Children.Add(Note(L.T(
            "Gemini analyzes 6 keyframes from your recording (or screenshots) and saves adaptive shortcuts & workflow steps into the app's Playbook.",
            "Gemini аналізує 6 кадрів із відео (або скріншоти) і зберігає адаптивні кроки у плейбук програми.")));
        pageMem.Children.Add(tutCard.Parent as UIElement);

        var memCard = Card(L.T("MEMORY // PERSISTENT CONTEXT & RECALL", "ПАМ'ЯТЬ // КОНТЕКСТ І СПОГАДИ"));
        memCard.Children.Add(Chips("memory", new[] { L.T("Enabled (session + saved facts)", "Увімк. (сесія + факти)"), L.T("Off (stateless)", "Вимкнено") }, settings.MemoryEnabled ? 0 : 1, i =>
        {
            settings.MemoryEnabled = i == 0;
            main.Save();
        }));
        memCard.Children.Add(memoryInfo);
        previewBox = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = memoryPreview,
        };
        memCard.Children.Add(previewBox);
        var memBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var openMem = new Button { Content = L.T("Open memory file", "Відкрити файл пам'яті"), Margin = new Thickness(0, 0, 8, 0) };
        openMem.Click += (_, _) => main.OpenMemory();
        var clearMem = new Button { Content = L.T("Clear memory", "Очистити пам'ять"), BorderBrush = Look.Line };
        clearMem.Click += (_, _) => main.ClearMemory();
        memBtns.Children.Add(openMem);
        memBtns.Children.Add(clearMem);
        memCard.Children.Add(memBtns);
        memCard.Children.Add(Note(L.T(
            "Say \"remember that ...\" to save facts across restarts, or \"forget ...\" to remove them.",
            "Скажіть «запам'ятай, що...», щоб зберегти факт, або «забудь...» для видалення.")));
        pageMem.Children.Add(memCard.Parent as UIElement);

        var playbookCard = Card(L.T("APP PLAYBOOKS // PROCEDURAL WORKFLOWS", "ПЛЕЙБУКИ ПРОГРАМ // НАВИЧКИ ТА ШОРТКАТИ"));
        playbookCard.Children.Add(playbookInfo);
        var pbBox = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = playbookPreview,
        };
        playbookCard.Children.Add(pbBox);
        var pbBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var openPb = new Button { Content = L.T("Open playbooks folder", "Відкрити папку плейбуків"), Margin = new Thickness(0, 0, 8, 0) };
        openPb.Click += (_, _) => main.OpenPlaybooks();
        var clearPb = new Button { Content = L.T("Clear playbooks", "Очистити плейбуки"), BorderBrush = Look.Line };
        clearPb.Click += (_, _) => main.ClearPlaybooks();
        pbBtns.Children.Add(openPb);
        pbBtns.Children.Add(clearPb);
        playbookCard.Children.Add(pbBtns);
        playbookCard.Children.Add(Note(L.T(
            "Per-app JSON files injected ONLY when that app is in front (e.g. \"learn that in CapCut Ctrl+B splits a clip\").",
            "Окремі файли для кожної програми: підставляються лише коли ця програма активна.")));
        pageMem.Children.Add(playbookCard.Parent as UIElement);

        var knowledgeCard = Card(L.T("LOCAL KNOWLEDGE INDEX // PRIVATE PC RAG", "ЛОКАЛЬНА БАЗА ЗНАНЬ // ПРИВАТНИЙ RAG"));
        knowledgeCard.Children.Add(knowledgeInfo);
        knowledgeCard.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = knowledgeFoldersPreview,
        });
        var kbBtns = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var addDocsBtn = new Button { Content = L.T("+ Documents", "+ Документи"), Margin = new Thickness(0, 0, 8, 6) };
        addDocsBtn.Click += (_, _) => main.AddKnowledgeFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        var addDeskBtn = new Button { Content = L.T("+ Desktop", "+ Робочий стіл"), Margin = new Thickness(0, 0, 8, 6) };
        addDeskBtn.Click += (_, _) => main.AddKnowledgeFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        var addBrowseBtn = new Button { Content = L.T("+ Browse...", "+ Обрати..."), Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
        addBrowseBtn.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Choose folder to index locally", "Оберіть папку для індексації") };
            if (dlg.ShowDialog(this) == true) main.AddKnowledgeFolder(dlg.FolderName);
        };
        var reindexBtn = new Button { Content = L.T("Re-index now", "Оновити індекс"), Margin = new Thickness(0, 0, 8, 6) };
        reindexBtn.Click += (_, _) => main.ReindexKnowledge();
        var clearKbBtn = new Button { Content = L.T("Clear index", "Очистити індекс"), Margin = new Thickness(0, 0, 0, 6), BorderBrush = Look.Line };
        clearKbBtn.Click += (_, _) => main.ClearKnowledgeIndex();
        kbBtns.Children.Add(addDocsBtn);
        kbBtns.Children.Add(addDeskBtn);
        kbBtns.Children.Add(addBrowseBtn);
        kbBtns.Children.Add(reindexBtn);
        kbBtns.Children.Add(clearKbBtn);
        knowledgeCard.Children.Add(kbBtns);
        knowledgeCard.Children.Add(Note(L.T(
            "100% local SQLite FTS5 search over .txt, .md, code, .docx, .xlsx, .pptx, .pdf & KiCad files. Nothing leaves your PC.",
            "100% локальний пошук SQLite FTS5 по файлах .txt, .md, коду, Office, .pdf та KiCad. Дані не залишають ваш ПК.")));
        pageMem.Children.Add(knowledgeCard.Parent as UIElement);

        var wfCard = Card(L.T("WATCH ME ONCE // SAVED WORKFLOWS", "ЗАПИС РУТИН // ЗБЕРЕЖЕНІ СЦЕНАРІЇ"));
        wfCard.Children.Add(workflowInfo);
        var wfNameBox = GlassTextBox(L.T("Routine name (e.g. Export Reel)", "Назва сценарію"), multiLine: false);
        wfNameBox.Margin = new Thickness(0, 8, 0, 8);
        wfCard.Children.Add(wfNameBox);
        var wfBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        recordWorkflowBtn.Content = L.T("Record routine", "Записати сценарій");
        recordWorkflowBtn.Click += (_, _) =>
        {
            var rec = main.Engine.Recorder;
            if (rec is null) return;
            if (rec.IsRecording)
            {
                var saved = rec.StopAndSave(wfNameBox.Text.Trim());
                if (saved is not null) wfNameBox.Text = "";
                main.Engine.Finish(saved is null
                    ? L.T("Recording stopped (no steps captured).", "Запис зупинено (дій не зафіксовано).")
                    : L.T($"Saved workflow '{saved.Name}' ({saved.Actions.Count} steps).", $"Збережено сценарій «{saved.Name}»."));
            }
            else
            {
                rec.Start(wfNameBox.Text.Trim());
            }
            Refresh();
        };
        var clearWfBtn = new Button { Content = L.T("Clear workflows", "Очистити сценарії"), BorderBrush = Look.Line };
        clearWfBtn.Click += (_, _) => { main.Engine.Workflows.Clear(); Refresh(); };
        wfBtns.Children.Add(recordWorkflowBtn);
        wfBtns.Children.Add(clearWfBtn);
        wfCard.Children.Add(wfBtns);
        wfCard.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = workflowPreview,
        });
        wfCard.Children.Add(Note(L.T(
            "Demonstrate clicks & shortcuts once (password fields are always ignored), then ask JARVIS to replay them by name.",
            "Покажіть кліки та клавіші один раз (поля паролів завжди ігноруються), і JARVIS повторюватиме їх за назвою.")));
        pageMem.Children.Add(wfCard.Parent as UIElement);

        var clipCard = Card(L.T("CLIPBOARD HISTORY RING", "ІСТОРІЯ БУФЕРА ОБМІНУ"));
        clipCard.Children.Add(Chips("clip-ring", new[]
        {
            L.T("Enabled (last 30, skips password apps)", "Увімк. (30 елементів, без паролів)"),
            L.T("Off", "Вимкнено"),
        }, settings.ClipboardHistoryEnabled ? 0 : 1, i =>
        {
            settings.ClipboardHistoryEnabled = i == 0;
            main.Save();
        }));
        clipCard.Children.Add(clipboardRingInfo);
        var clearClipBtn = new Button { Content = L.T("Clear clipboard history", "Очистити історію буфера"), Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Line, HorizontalAlignment = HorizontalAlignment.Left };
        clearClipBtn.Click += (_, _) => main.ClearClipboardHistory();
        clipCard.Children.Add(clearClipBtn);
        pageMem.Children.Add(clipCard.Parent as UIElement);

        var tlCard = Card(L.T("LOCAL VISUAL TIMELINE // PRIVATE RECALL (OPT-IN)", "ЛОКАЛЬНА ХРОНОЛОГІЯ // ПРИВАТНА ПАМ'ЯТЬ"));
        tlCard.Children.Add(Chips("timeline-on", new[]
        {
            L.T("Off (recommended default)", "Вимкнено (за замовчуванням)"),
            L.T("On (local SQLite FTS5)", "Увімк. (локальний SQLite FTS5)"),
        }, settings.TimelineEnabled ? 1 : 0, i =>
        {
            settings.TimelineEnabled = i == 1;
            main.Save();
        }));
        var retModes = new[] { "24h", "72h", "7d" };
        tlCard.Children.Add(new TextBlock { Text = L.T("Auto-prune retention", "Автоочищення"), Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 4) });
        tlCard.Children.Add(Chips("timeline-ret", new[] { "24h", "72h", "7d" }, Math.Max(0, Array.IndexOf(retModes, settings.TimelineRetention)), i =>
        {
            settings.TimelineRetention = retModes[i];
            main.Save();
        }));
        tlCard.Children.Add(timelineStatusText);
        var clearTlBtn = new Button { Content = L.T("Clear timeline", "Очистити хронологію"), Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Line, HorizontalAlignment = HorizontalAlignment.Left };
        clearTlBtn.Click += (_, _) => { main.Timeline?.Clear(); Refresh(); };
        tlCard.Children.Add(clearTlBtn);
        tlCard.Children.Add(Note(L.T(
            "Strictly skips password managers and incognito/private browser windows. Stored 100% locally in timeline.db.",
            "Завжди пропускає менеджери паролів та приватні вікна браузерів. Зберігається 100% локально.")));
        pageMem.Children.Add(tlCard.Parent as UIElement);

        // ---- Page 5: Timers & Task Scheduler ----
        var pageSched = new StackPanel();
        var newSchedCard = Card(L.T("NEW TIMER, REMINDER OR SCHEDULED TASK", "НОВИЙ ТАЙМЕР, НАГАДУВАННЯ АБО ЗАДАЧА"));
        bool schedIsDirective = false;
        var schedRec = ScheduleRecurrence.Once;
        newSchedCard.Children.Add(new TextBlock { Text = L.T("Type", "Тип"), Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 5) });
        newSchedCard.Children.Add(Chips("sched-kind", new[] { L.T("Reminder / Alarm", "Нагадування / будильник"), L.T("Auto-Directive (runs JARVIS)", "Авто-команда JARVIS") }, 0, i => schedIsDirective = i == 1));
        newSchedCard.Children.Add(new TextBlock { Text = L.T("Recurrence", "Повторення"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 5) });
        var recOrder = new[] { ScheduleRecurrence.Once, ScheduleRecurrence.Daily, ScheduleRecurrence.Weekdays, ScheduleRecurrence.IntervalMinutes, ScheduleRecurrence.Cron };
        newSchedCard.Children.Add(Chips("sched-rec", new[] { L.T("Once", "Одноразово"), L.T("Daily", "Щодня"), L.T("Weekdays", "Будні"), L.T("Every N min", "Кожні N хв"), "Cron" }, 0, i => schedRec = recOrder[i]));

        var schedWhenBox = GlassTextBox("", multiLine: false);
        var schedMsgBox = GlassTextBox("", multiLine: false);
        var schedGrid = new Grid { Margin = new Thickness(0, 10, 0, 8) };
        schedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        schedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        schedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var whenWrap = new StackPanel();
        whenWrap.Children.Add(new TextBlock { Text = L.T("When (10m / 09:00 / cron)", "Коли (10m / 09:00 / cron)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        whenWrap.Children.Add(schedWhenBox);
        var msgWrap = new StackPanel();
        msgWrap.Children.Add(new TextBlock { Text = L.T("Message or directive", "Текст або команда"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        msgWrap.Children.Add(schedMsgBox);
        Grid.SetColumn(whenWrap, 0);
        Grid.SetColumn(msgWrap, 2);
        schedGrid.Children.Add(whenWrap);
        schedGrid.Children.Add(msgWrap);
        newSchedCard.Children.Add(schedGrid);

        var schedBtns = new WrapPanel();
        var addSchedBtn = new Button { Content = L.T("Add schedule", "Додати в розклад"), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
        addSchedBtn.Click += (_, _) =>
        {
            var payload = schedMsgBox.Text.Trim();
            var whenRaw = schedWhenBox.Text.Trim();
            if (payload.Length == 0 || whenRaw.Length == 0)
            {
                schedFeedback.Text = L.T("Enter both time/schedule and message.", "Вкажіть час і текст.");
                schedFeedback.Foreground = Look.Warn;
                return;
            }
            var nowLocal = DateTimeOffset.Now;
            var kind = schedIsDirective ? ScheduleKind.Directive : ScheduleKind.Reminder;
            ScheduledItem? built = null;
            if (schedRec == ScheduleRecurrence.Cron)
            {
                if (CronParser.NextOccurrence(whenRaw, nowLocal) is { } next)
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), kind, schedRec, next.ToUniversalTime(), 0, null, whenRaw, payload, true, DateTimeOffset.UtcNow);
            }
            else if (schedRec == ScheduleRecurrence.IntervalMinutes)
            {
                if ((int.TryParse(whenRaw, out var m) && m >= 1) || (ScheduleParser.TryParseDuration(whenRaw, out var iv, out _) && (m = Math.Max(1, (int)Math.Ceiling(iv.TotalMinutes))) >= 1))
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), kind, schedRec, DateTimeOffset.UtcNow.AddMinutes(m), m, null, null, payload, true, DateTimeOffset.UtcNow);
            }
            else if (schedRec is ScheduleRecurrence.Daily or ScheduleRecurrence.Weekdays)
            {
                if (ScheduleParser.TryParseTimeOfDay(whenRaw, out var tod))
                {
                    var next = ScheduleParser.NextTimeOfDay(nowLocal, tod, weekdaysOnly: schedRec == ScheduleRecurrence.Weekdays);
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), kind, schedRec, next.ToUniversalTime(), 0, $"{tod.Hours:00}:{tod.Minutes:00}", null, payload, true, DateTimeOffset.UtcNow);
                }
            }
            else
            {
                if (ScheduleParser.TryParseDuration(whenRaw, out var span, out _))
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), schedIsDirective ? ScheduleKind.Directive : ScheduleKind.Timer, ScheduleRecurrence.Once, (nowLocal + span).ToUniversalTime(), 0, null, null, payload, true, DateTimeOffset.UtcNow);
                else if (ScheduleParser.TryParseTimeOfDay(whenRaw, out var tod))
                {
                    var next = ScheduleParser.NextTimeOfDay(nowLocal, tod);
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), schedIsDirective ? ScheduleKind.Directive : ScheduleKind.Alarm, ScheduleRecurrence.Once, next.ToUniversalTime(), 0, $"{tod.Hours:00}:{tod.Minutes:00}", null, payload, true, DateTimeOffset.UtcNow);
                }
            }
            if (built is null)
            {
                schedFeedback.Text = L.T("Invalid time. Examples: 10m, 09:00, 30, or 0 9 * * 1-5.", "Невірний формат. Приклади: 10m, 09:00, 30, або 0 9 * * 1-5.");
                schedFeedback.Foreground = Look.Warn;
                return;
            }
            main.Engine.AddSchedule(built);
            schedWhenBox.Clear();
            schedMsgBox.Clear();
            schedFeedback.Text = L.T($"Scheduled for {TimeZoneInfo.ConvertTime(built.NextRunUtc, TimeZoneInfo.Local):yyyy-MM-dd HH:mm}.", $"Заплановано на {TimeZoneInfo.ConvertTime(built.NextRunUtc, TimeZoneInfo.Local):yyyy-MM-dd HH:mm}.");
            schedFeedback.Foreground = Look.Good;
        };
        var testChimeBtn = new Button { Content = L.T("Test chime", "Тест сигналу") };
        testChimeBtn.Click += (_, _) => Chime.Play(subtle: false);
        schedBtns.Children.Add(addSchedBtn);
        schedBtns.Children.Add(testChimeBtn);
        newSchedCard.Children.Add(schedBtns);
        newSchedCard.Children.Add(schedFeedback);
        pageSched.Children.Add(newSchedCard.Parent as UIElement);

        var activeSchedCard = Card(L.T("ACTIVE TIMERS & SCHEDULES", "АКТИВНІ ТАЙМЕРИ ТА РОЗКЛАД"));
        activeSchedCard.Children.Add(scheduleList);
        activeSchedCard.Children.Add(Note(L.T(
            "Also works by voice with zero delay: \"set a timer for 10 minutes\", \"remind me at 18:30 to call mom\", \"таймер на 5 хвилин\".",
            "Працює миттєво голосом: «таймер на 10 хвилин», «нагадай о 18:30 подзвонити мамі», «будильник на 7:30».")));
        pageSched.Children.Add(activeSchedCard.Parent as UIElement);

        var autoCard = Card(L.T("EVENT-DRIVEN AUTOMATIONS // PC TRIGGERS", "ПОДІЄВІ АВТОМАТИЗАЦІЇ // ТРИГЕРИ ПК"));
        var presetRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var pDocs = new Button { Content = L.T("+ Reindex Documents", "+ Індекс Документів"), Margin = new Thickness(0, 0, 8, 6) };
        pDocs.Click += (_, _) =>
        {
            var preset = AutomationStore.BuiltInPresets(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))[0];
            main.Automations?.Store.Add(preset with { Id = "" });
            main.Automations?.RebuildWatchers();
            Refresh();
        };
        var pBat = new Button { Content = L.T("+ Low Battery (<20%)", "+ Батарея <20%"), Margin = new Thickness(0, 0, 8, 6) };
        pBat.Click += (_, _) =>
        {
            var preset = AutomationStore.BuiltInPresets("")[1];
            main.Automations?.Store.Add(preset with { Id = "" });
            Refresh();
        };
        var pRam = new Button { Content = L.T("+ High RAM (>90%)", "+ ОЗП >90%"), Margin = new Thickness(0, 0, 0, 6) };
        pRam.Click += (_, _) =>
        {
            var preset = AutomationStore.BuiltInPresets("")[2];
            main.Automations?.Store.Add(preset with { Id = "" });
            Refresh();
        };
        presetRow.Children.Add(pDocs);
        presetRow.Children.Add(pBat);
        presetRow.Children.Add(pRam);
        autoCard.Children.Add(presetRow);
        autoCard.Children.Add(automationsList);
        autoCard.Children.Add(Note(L.T(
            "Add custom rules anytime by voice: \"when I open CapCut mute Discord\" or via apptool automation add.",
            "Додавайте власні правила голосом або через apptool automation add.")));
        pageSched.Children.Add(autoCard.Parent as UIElement);

        // ---- Page 6: Connectors, MCP Bridge, Live App Tracking & HUD Widget ----
        var pageConn = new StackPanel();
        var mcpCard = Card(L.T("AGY CONNECTORS & MCP BRIDGE", "КОНЕКТОРИ AGY ТА MCP-МІСТ"));
        mcpCard.Children.Add(Chips("mcp-enabled", new[] { L.T("Enabled (reuse AGY MCPs)", "Увімк. (MCP з AGY)"), L.T("Off (GUI only)", "Вимк. (лише GUI)") }, settings.McpEnabled ? 0 : 1, i =>
        {
            settings.McpEnabled = i == 0;
            main.Save();
        }));
        var refreshConnBtn = new Button { Content = L.T("Refresh connectors", "Оновити конектори"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 8) };
        refreshConnBtn.Click += (_, _) => main.Engine.RefreshConnectors();
        mcpCard.Children.Add(refreshConnBtn);
        mcpCard.Children.Add(new TextBlock { Text = L.T("CONNECTED", "ПІДКЛЮЧЕНІ"), FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Good, Margin = new Thickness(0, 2, 0, 4) });
        mcpCard.Children.Add(connectedConnectorsList);
        mcpCard.Children.Add(new TextBlock { Text = L.T("RECOMMENDED / AVAILABLE", "РЕКОМЕНДОВАНІ / ДОСТУПНІ"), FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 4) });
        mcpCard.Children.Add(availableConnectorsList);
        mcpCard.Children.Add(Note(L.T(
            "Reuses your already-authenticated Antigravity plugins & MCP servers (no extra API keys). Read calls run silently; mutating actions ask confirmation in Confirm mode.",
            "Використовує вже підключені плагіни та MCP у вашому Antigravity без додаткових API-ключів.")));
        pageConn.Children.Add(mcpCard.Parent as UIElement);

        var liveCard = Card(L.T("LIVE APP TRACKING // NOTIFICATIONS", "LIVE-МОНІТОРИНГ // СПОВІЩЕННЯ"));
        liveCard.Children.Add(Chips("live-notif", new[] { L.T("On (Windows toast watcher)", "Увімк. (сповіщення Windows)"), L.T("Off", "Вимк.") }, settings.LiveNotifEnabled ? 0 : 1, i =>
        {
            settings.LiveNotifEnabled = i == 0;
            main.Save();
            main.Engine.SetLiveNotificationsEnabled(settings.LiveNotifEnabled);
        }));
        liveCard.Children.Add(new TextBlock { Text = L.T("Spoken announcements", "Голосові оголошення"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 5) });
        var alertModes = new[] { "off", "messages", "all" };
        liveCard.Children.Add(Chips("live-alerts-mode", new[] { L.T("Off (silent feed)", "Вимк. (тихо)"), L.T("Messages (TG/Gmail/Discord)", "Повідомлення (TG/Gmail/Discord)"), L.T("All apps", "Усі програми") }, Math.Max(0, Array.IndexOf(alertModes, settings.LiveAlertsMode)), i =>
        {
            settings.LiveAlertsMode = alertModes[i];
            main.Save();
        }));
        var notifBtns = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        var readNotifBtn = new Button { Content = L.T("Read latest aloud", "Озвучити останні"), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
        readNotifBtn.Click += (_, _) => main.Engine.ReadLatestNotifications();
        var clearNotifBtn = new Button { Content = L.T("Clear feed", "Очистити") };
        clearNotifBtn.Click += (_, _) => main.Engine.ClearNotifications();
        notifBtns.Children.Add(readNotifBtn);
        notifBtns.Children.Add(clearNotifBtn);
        liveCard.Children.Add(notifBtns);
        liveCard.Children.Add(notifFeedList);
        pageConn.Children.Add(liveCard.Parent as UIElement);

        var hudCard = Card(L.T("DESKTOP HUD STATUS WIDGET", "НАСТІЛЬНИЙ HUD-ВІДЖЕТ СТАТУСУ"));
        widgetToggleBtn.Click += (_, _) => main.ToggleHudWidget();
        hudCard.Children.Add(widgetToggleBtn);
        var pinKeyBox = GlassTextBox("", multiLine: false);
        var pinValBox = GlassTextBox("", multiLine: false);
        var pinGrid = new Grid { Margin = new Thickness(0, 10, 0, 6) };
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pkWrap = new StackPanel();
        pkWrap.Children.Add(new TextBlock { Text = L.T("Label", "Назва"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft });
        pkWrap.Children.Add(pinKeyBox);
        var pvWrap = new StackPanel();
        pvWrap.Children.Add(new TextBlock { Text = L.T("Value", "Значення"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft });
        pvWrap.Children.Add(pinValBox);
        var pinBtn = new Button { Content = L.T("Pin to HUD", "Закріпити"), VerticalAlignment = VerticalAlignment.Bottom };
        pinBtn.Click += (_, _) =>
        {
            var k = pinKeyBox.Text.Trim();
            var v = pinValBox.Text.Trim();
            if (k.Length == 0) return;
            main.Engine.PinWidget(k, v);
            main.SetHudWidgetVisible(true);
            pinKeyBox.Clear();
            pinValBox.Clear();
        };
        Grid.SetColumn(pkWrap, 0); Grid.SetColumn(pvWrap, 2); Grid.SetColumn(pinBtn, 4);
        pinGrid.Children.Add(pkWrap); pinGrid.Children.Add(pvWrap); pinGrid.Children.Add(pinBtn);
        hudCard.Children.Add(pinGrid);
        hudCard.Children.Add(Note(L.T(
            "Draggable, always-on-top Liquid-Glass widget (excluded from screenshots via WDA_EXCLUDEFROMCAPTURE). Say \"show widget\" or \"hide widget\" anytime.",
            "Перетягуваний прозорий віджет (невидимий на скріншотах). Скажіть «покажи віджет» або «сховай віджет».")));
        pageConn.Children.Add(hudCard.Parent as UIElement);

        var remoteCard = Card(L.T("REMOTE PHONE COMPANION // MOBILE PWA & TELEGRAM", "ДИСТАНЦІЙНЕ КЕРУВАННЯ // PWA ТА TELEGRAM"));
        remoteCard.Children.Add(Chips("remote-web", new[]
        {
            L.T("Mobile PWA Off", "Мобільний PWA вимк."),
            L.T("Mobile PWA On (LAN / Tailscale)", "Мобільний PWA увімк."),
        }, settings.RemoteWebEnabled ? 1 : 0, i =>
        {
            settings.RemoteWebEnabled = i == 1;
            main.Save();
        }));
        remoteCard.Children.Add(remoteWebStatus);
        remoteCard.Children.Add(remotePinText);
        var rwBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var regenPinBtn = new Button { Content = L.T("New PIN", "Новий PIN"), Margin = new Thickness(0, 0, 8, 6) };
        regenPinBtn.Click += (_, _) => { main.RemoteWeb?.RegeneratePin(); Refresh(); };
        var copyUrlBtn = new Button { Content = L.T("Copy Mobile URL", "Копіювати URL"), Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
        copyUrlBtn.Click += (_, _) =>
        {
            var url = main.RemoteWeb?.TailscaleUrl ?? main.RemoteWeb?.LanUrl ?? $"http://localhost:{settings.RemoteWebPort}";
            try { Clipboard.SetText(url); } catch { }
            main.Engine.Finish(L.T($"Copied {url}", $"Скопійовано {url}"));
        };
        var regenTokBtn = new Button { Content = L.T("Revoke Phones", "Скинути токени"), Margin = new Thickness(0, 0, 0, 6), BorderBrush = Look.Line };
        regenTokBtn.Click += (_, _) => { main.RemoteWeb?.RegenerateToken(); Refresh(); };
        rwBtns.Children.Add(regenPinBtn);
        rwBtns.Children.Add(copyUrlBtn);
        rwBtns.Children.Add(regenTokBtn);
        remoteCard.Children.Add(rwBtns);

        remoteCard.Children.Add(new TextBlock { Text = L.T("Optional Telegram Remote Bot (DPAPI token)", "Опційний Telegram-бот (токен у DPAPI)"), Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 5) });
        var tgBox = new PasswordBox
        {
            Foreground = Look.Ink,
            Background = new SolidColorBrush(Color.FromArgb(0x99, 0x05, 0x0C, 0x18)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 6),
        };
        remoteCard.Children.Add(tgBox);
        var tgBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var tgSave = new Button { Content = L.T("Save Bot Token", "Зберегти токен"), Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
        tgSave.Click += (_, _) =>
        {
            var tok = tgBox.Password.Trim();
            if (tok.Length == 0) return;
            main.Secrets.Set(TelegramRemoteBridge.TokenSecretKey, tok);
            tgBox.Clear();
            main.SyncRemoteServices();
            Refresh();
        };
        var tgUnpair = new Button { Content = L.T("Unpair Chat", "Відв'язати чат"), Margin = new Thickness(0, 0, 8, 6) };
        tgUnpair.Click += (_, _) =>
        {
            settings.TelegramChatId = 0;
            main.Save();
            Refresh();
        };
        var tgClear = new Button { Content = L.T("Clear Token", "Видалити токен"), Margin = new Thickness(0, 0, 0, 6), BorderBrush = Look.Line };
        tgClear.Click += (_, _) =>
        {
            main.Secrets.Delete(TelegramRemoteBridge.TokenSecretKey);
            settings.TelegramRemoteEnabled = false;
            main.Save();
            Refresh();
        };
        tgBtns.Children.Add(tgSave);
        tgBtns.Children.Add(tgUnpair);
        tgBtns.Children.Add(tgClear);
        remoteCard.Children.Add(tgBtns);
        remoteCard.Children.Add(Chips("tg-remote", new[]
        {
            L.T("Telegram Off", "Telegram вимк."),
            L.T("Telegram On", "Telegram увімк."),
        }, settings.TelegramRemoteEnabled ? 1 : 0, i =>
        {
            settings.TelegramRemoteEnabled = i == 1;
            main.Save();
        }));
        remoteCard.Children.Add(telegramStatusText);
        remoteCard.Children.Add(Note(L.T(
            "Pair your phone using the 6-digit PIN above (or send /pair <PIN> to your Telegram bot). Remote screenshots always skip password apps.",
            "Підключіть телефон через 6-значний PIN (або /pair <PIN> у Telegram-боті). Скріншоти завжди пропускають менеджери паролів.")));
        pageConn.Children.Add(remoteCard.Parent as UIElement);

        // ---- Page 7: Appearance (Liquid Glass & Circuit Animations) ----
        var pageLook = new StackPanel();
        var glassCard = Card(L.T("LIQUID GLASS // TRANSPARENCY", "РІДКЕ СКЛО // ПРОЗОРІСТЬ"));
        var readoutRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(transparencyReadout, Dock.Right);
        readoutRow.Children.Add(transparencyReadout);
        readoutRow.Children.Add(new TextBlock { Text = L.T("Backdrop see-through level", "Рівень прозорості фону"), Foreground = Look.Soft, VerticalAlignment = VerticalAlignment.Center });
        glassCard.Children.Add(readoutRow);

        transparencySlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = settings.UiTransparency,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
            Margin = new Thickness(0, 2, 0, 4),
        };
        if (Look.GlassSlider is { } gs) transparencySlider.Style = gs;
        transparencySlider.ValueChanged += (_, e) =>
        {
            if (syncSlider) return;
            settings.UiTransparency = (int)Math.Round(e.NewValue);
            transparencyDirty = true;
            UpdateTransparencyReadout(settings.UiTransparency);
            main.ApplyAppearance();
        };
        void CommitTransparency()
        {
            if (!transparencyDirty) return;
            transparencyDirty = false;
            main.Save();
        }
        transparencySlider.PreviewMouseUp += (_, _) => CommitTransparency();
        transparencySlider.LostMouseCapture += (_, _) => CommitTransparency();
        glassCard.Children.Add(transparencySlider);

        var scaleGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        scaleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scaleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scaleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l0 = new TextBlock { Text = L.T("Opaque (0%)", "Непрозорий (0%)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft };
        var l1 = new TextBlock { Text = L.T("Liquid Glass", "Рідке скло"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, HorizontalAlignment = HorizontalAlignment.Center };
        var l2 = new TextBlock { Text = L.T("Transparent (100%)", "Прозорий (100%)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(l0, 0); Grid.SetColumn(l1, 1); Grid.SetColumn(l2, 2);
        scaleGrid.Children.Add(l0); scaleGrid.Children.Add(l1); scaleGrid.Children.Add(l2);
        glassCard.Children.Add(scaleGrid);

        var presets = new WrapPanel();
        foreach (var (label, pct) in new[] { (L.T("Solid 0%", "Щільний 0%"), 0), (L.T("Frosted 40%", "Матовий 40%"), 40), (L.T("Liquid Glass 65%", "Рідке скло 65%"), 65), (L.T("Crystal 90%", "Кришталь 90%"), 90) })
        {
            var target = pct;
            var pb = new Button { Content = label, Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 7, 6) };
            pb.Click += (_, _) =>
            {
                syncSlider = true;
                transparencySlider.Value = target;
                syncSlider = false;
                settings.UiTransparency = target;
                transparencyDirty = false;
                UpdateTransparencyReadout(target);
                main.ApplyAppearance();
                main.Save();
            };
            presets.Children.Add(pb);
        }
        glassCard.Children.Add(presets);
        glassCard.Children.Add(Note(L.T(
            "Live preview adjusts edge-to-edge Windows 11 Acrylic translucency, specular rims, and HUD overlays. Slide to 0% for completely solid obsidian mode.",
            "Живий попередній перегляд налаштовує прозорість Windows 11 Acrylic. Перетягніть до 0% для повністю непрозорого режиму.")));
        pageLook.Children.Add(glassCard.Parent as UIElement);

        var animCard = Card(L.T("HOLOGRAPHIC MOTION // ANIMATIONS", "ГОЛОГРАФІЧНИЙ РУХ // АНІМАЦІЇ"));
        animCard.Children.Add(Chips("ui-animations", new[] { L.T("On (circuit jolts & pulse)", "Увімк. (імпульси та пульсація)"), L.T("Off (static)", "Вимк. (статично)") }, settings.UiAnimations ? 0 : 1, i =>
        {
            settings.UiAnimations = i == 0;
            main.ApplyAppearance();
            main.Save();
        }));
        animCard.Children.Add(Note(L.T(
            "Subtle electric jolts travel calmly along etched PCB traces with a gentle Arc-Reactor pulse. Automatically pauses when hidden or turned off (0% idle CPU).",
            "Легкі електричні імпульси пробігають по доріжках плати. Автоматично зупиняються, коли вікно приховане.")));
        pageLook.Children.Add(animCard.Parent as UIElement);

        var themeCard = Card(L.T("HOLOGRAM CORE // COLOR PROFILE", "ГОЛОГРАФІЧНЕ ЯДРО // КОЛІРНИЙ ПРОФІЛЬ"));
        var themeIds = new[] { "stark", "gold", "cyan", "emerald" };
        var themeLabels = new[]
        {
            L.T("Stark Cyan + Gold", "Старк (Бірюза + Золото)"),
            L.T("MCU Classic Gold", "Класичне золото"),
            L.T("Arc Reactor Cyan", "Реактор (Бірюза)"),
            L.T("Stealth Emerald", "Смарагд"),
        };
        themeCard.Children.Add(Chips("hud-theme", themeLabels, Math.Max(0, Array.IndexOf(themeIds, settings.HudTheme)), i =>
        {
            settings.HudTheme = themeIds[i];
            main.ApplyAppearance();
            main.Save();
        }));
        var previewHudBtn = new Button
        {
            Content = L.T("Preview Holographic Speech HUD", "Переглянути голосовий HUD"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0),
            BorderBrush = Look.Accent,
        };
        previewHudBtn.Click += (_, _) => main.PreviewSpeechHud();
        themeCard.Children.Add(previewHudBtn);
        themeCard.Children.Add(Note(L.T(
            "Changes the holographic AI orb, reactive speech waveform, and Stark corner reticles across the floating speech popup, Command Deck, Directive Console, and HUD widget.",
            "Змінює колір голографічного ядра, хвилі мовлення та кутових міток у всіх вікнах J.A.R.V.I.S.")));
        pageLook.Children.Add(themeCard.Parent as UIElement);

        // ---- Page 5: System & Safety ----
        var pageSys = new StackPanel();
        var bootCard = Card(L.T("STARTUP & SYSTEM", "ЗАПУСК ТА СИСТЕМА"));
        var bootNow = StartupManager.IsEnabled() || settings.BootWithPc;
        bootCard.Children.Add(Chips("boot", new[] { L.T("Boot with Windows (tray)", "Автозапуск з Windows"), L.T("Manual launch only", "Лише вручну") }, bootNow ? 0 : 1, i =>
        {
            main.SetBootWithPc(i == 0);
        }));
        bootCard.Children.Add(new TextBlock { Text = L.T("Microphone on Windows boot", "Мікрофон при старті Windows"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        bootCard.Children.Add(Chips("automic", new[] { L.T("Auto-start Active Mic at boot", "Авто-увімкнення мікрофона"), L.T("Standby only at boot", "Лише режим очікування") }, settings.AutoMicOnBoot ? 0 : 1, i =>
        {
            settings.AutoMicOnBoot = i == 0;
            main.Save();
        }));
        bootCard.Children.Add(Note(L.T(
            "Starts JARVIS silently in the system tray at Windows login (HKCU Run, no admin required), turns the microphone on automatically, and retries warming Antigravity CLI if the network is still coming up.",
            "Запускає JARVIS у треї при вході в Windows без прав адміністратора та автоматично готує Antigravity CLI.")));
        var logs = new Button { Content = L.T("Open diagnostics log", "Відкрити журнал діагностики"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        logs.Click += (_, _) => main.OpenLogs();
        bootCard.Children.Add(logs);
        pageSys.Children.Add(bootCard.Parent as UIElement);

        var modeCard = Card(L.T("SAFETY PROTOCOL", "ПРОТОКОЛ БЕЗПЕКИ"));
        modeCard.Children.Add(Chips("mode", new[] { L.T("Confirm risky actions", "Підтверджувати ризиковані дії"), L.T("Autonomous (never ask)", "Автономний (не питати)") }, settings.Asks ? 0 : 1, i => { settings.Asks = i == 0; main.Save(); }));
        modeCard.Children.Add(Note(L.T(
            "Password fields and destructive shell commands are blocked in both modes. Instant commands (mute, volume, time, dark mode) run in parallel even during longer GUI tasks.",
            "Поля паролів і небезпечні команди заблоковано в обох режимах. Швидкі команди працюють паралельно.")));
        pageSys.Children.Add(modeCard.Parent as UIElement);

        var updCard = Card(L.T("UPDATES // AUTO-UPDATER", "ОНОВЛЕННЯ // АВТООНОВЛЕННЯ"));
        updCard.Children.Add(updateStatus);
        var updBtns = new WrapPanel();
        checkUpdateBtn.Click += async (_, _) => { if (main.Updater is { } u) await u.CheckNowAsync(); };
        installUpdateBtn.Click += (_, _) => { if (main.Updater is { } u) _ = u.Update(); };
        updBtns.Children.Add(checkUpdateBtn);
        updBtns.Children.Add(installUpdateBtn);
        updCard.Children.Add(updBtns);
        updCard.Children.Add(new TextBlock { Text = L.T("Auto-check GitHub Releases daily", "Автоперевірка оновлень щодня"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        updCard.Children.Add(Chips("auto-updates", new[] { L.T("On (recommended)", "Увімк. (рекомендовано)"), L.T("Off", "Вимк.") }, settings.CheckUpdates ? 0 : 1, i =>
        {
            if (main.Updater is { } u) u.Enabled = i == 0;
            else { settings.CheckUpdates = i == 0; main.Save(); }
        }));
        updCard.Children.Add(Note(L.T(
            "Checks jurast17/JARVIS on GitHub Releases with SHA-256 verification and replaces files in place automatically. Zero personal data is sent.",
            "Перевіряє jurast17/JARVIS на GitHub Releases із перевіркою SHA-256 та оновлює програму автоматично.")));
        pageSys.Children.Add(updCard.Parent as UIElement);

        pages.Add(pageConsole);
        pages.Add(pageCore);
        pages.Add(pageVoice);
        pages.Add(pageInput);
        pages.Add(pageMem);
        pages.Add(pageSched);
        pages.Add(pageConn);
        pages.Add(pageLook);
        pages.Add(pageSys);

        var pageHolder = new StackPanel();
        foreach (var p in pages) pageHolder.Children.Add(p);
        pageHolder.Children.Add(hooks);
        tabHost.Content = pageHolder;
        Grid.SetColumn(tabHost, 1);
        body.Children.Add(tabHost);

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // Bottom Status Footer (only shown on first-run welcome)
        footer = new Border
        {
            Background = Look.ChromeBrush(settings.UiTransparency),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 10, 20, 10),
            Visibility = welcome ? Visibility.Visible : Visibility.Collapsed,
        };
        var footerDock = new DockPanel();
        if (welcome)
        {
            var done = new Button { Content = L.T("Initialize J.A.R.V.I.S", "Запустити J.A.R.V.I.S"), Padding = new Thickness(22, 6, 22, 6), BorderBrush = Look.Accent };
            done.Click += (_, _) => { settings.Welcomed = true; main.Save(); Close(); };
            DockPanel.SetDock(done, Dock.Right);
            footerDock.Children.Add(done);
        }
        footer.Child = footerDock;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        // Layered Liquid-Glass Shell: Circuit Canvas -> Specular Top Hairline -> Interactive UI
        var topSpecBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        topSpecBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
        topSpecBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0xC8, 0xFA, 0xFF), 0.5));
        topSpecBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
        topSpecBrush.Freeze();
        topSpecularLine = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Background = topSpecBrush,
        };

        var shellLayers = new Grid();
        shellLayers.Children.Add(circuitCanvas);
        shellLayers.Children.Add(topSpecularLine);
        shellLayers.Children.Add(root);

        rootShell = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0), // Win11 DWMWCP_ROUND clips corners natively
            Child = shellLayers,
        };
        Content = rootShell;

        StateChanged += (_, _) =>
        {
            var max = WindowState == WindowState.Maximized;
            rootShell.Margin = max ? new Thickness(7) : new Thickness(0);
            rootShell.BorderThickness = max ? new Thickness(0) : new Thickness(1);
            maxBtn.Content = max ? "❐" : "□";
        };
        ShowPage(ActiveTabIndex);
        UpdateTransparencyReadout(settings.UiTransparency);
        ApplyAppearance(settings.UiTransparency, settings.UiAnimations, settings.HudTheme);
        IsVisibleChanged += (_, _) => SyncDeckTimer();
        SourceInitialized += (_, _) =>
        {
            lastTranslucent = settings.UiTransparency > 0;
        };
        Activated += (_, _) => RefreshMic();
        if (main.Updater is not null) main.Updater.Changed += onUpdaterChanged;
        Closed += (_, _) =>
        {
            if (main.Updater is not null) main.Updater.Changed -= onUpdaterChanged;
            deckTimer.Stop();
            speech.Detach();
            circuitCanvas.SetAnimationsEnabled(false);
            headerOrb.SelfAnimate = false;
            if (transparencyDirty) { transparencyDirty = false; main.Save(); }
        };
        RefreshMic();
        Refresh();
    }

    private void UpdateTransparencyReadout(int pct)
    {
        transparencyReadout.Text = $"{pct}%  ·  {L.TransparencyLabel(pct)}";
    }

    public void ApplyAppearance(int transparency, bool animations, string hudTheme = "stark")
    {
        var clamped = Math.Clamp(transparency, 0, 100);
        var translucent = clamped > 0;
        if (lastTranslucent != translucent)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0)
            {
                try { GlassWindow(hwnd, translucent); lastTranslucent = translucent; }
                catch (Exception e) { Log("glass switch", e); }
            }
        }

        rootShell.Background = Look.ShellBrush(clamped);
        rootShell.BorderBrush = Look.WindowBorderBrush(clamped);
        var chrome = Look.ChromeBrush(clamped);
        headerBar.Background = chrome;
        sidebarBorder.Background = chrome;
        footer.Background = chrome;
        topSpecularLine.Opacity = clamped == 0 ? 0.25 : 0.45 + (clamped / 100.0) * 0.55;

        var reticleColor = HudChrome.AccentColorForTheme(hudTheme);
        var cardBg = Look.CardBrush(clamped);
        var cardRim = Look.CardBorderBrush(clamped);
        for (int i = 0; i < glassCards.Count; i++)
        {
            glassCards[i].Background = cardBg;
            glassCards[i].BorderBrush = cardRim;
            glassCards[i].SetReticleStyle(reticleColor, 0.72, 10);
        }
        pillBadge.BorderBrush = cardRim;
        var pvAlpha = (byte)Math.Round(0xDC + (clamped / 100.0) * (0x90 - 0xDC));
        previewBox.Background = new SolidColorBrush(Color.FromArgb(pvAlpha, 0x05, 0x0B, 0x15));

        circuitCanvas.SetTransparency(clamped);
        circuitCanvas.SetAnimationsEnabled(animations);

        headerOrb.SetState(main.Engine.Speaking ? HologramMode.Speaking : HologramMode.Idle, hudTheme, animations);
        headerOrb.SelfAnimate = animations;
        deckOrb.SetState(HologramMode.Idle, hudTheme, animations);
        deckWave.SetState(HologramMode.Idle, hudTheme, animations);
        if (animations && IsVisible && ActiveTabIndex == 0)
        {
            deckLastTick = DateTime.UtcNow;
            if (!deckTimer.IsEnabled) deckTimer.Start();
        }
        else
        {
            deckTimer.Stop();
        }
    }

    public void RefreshMics() => RefreshMic();

    private void RefreshMic()
    {
        List<MicDevice> devices = new();
        try { devices = main.MicDevices(); } catch (Exception ex) { Log("mic list", ex); }
        var count = devices.Count;
        fillingMics = true;
        try
        {
            micPick.Items.Clear();
            micPick.Items.Add(new ComboBoxItem { Content = L.T("Windows default (auto-switches headphones)", "Системний за замовчуванням (авто-навушники)"), Tag = null });
            foreach (var d in devices) micPick.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Id });
            var saved = main.Settings.MicDevice;
            var at = saved is null ? 0 : micPick.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => i.Tag as string == saved);
            micPick.SelectedIndex = Math.Max(0, at);
        }
        finally { fillingMics = false; }
        micPick.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        mic.Text = L.MicCount(count);
        mic.Foreground = count == 0 ? Look.Warn : Look.Good;
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private StackPanel Card(string head)
    {
        var inner = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
        titleRow.Children.Add(new Border
        {
            Width = 3,
            Height = 12,
            CornerRadius = new CornerRadius(1.5),
            Background = Look.Accent,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = head,
            FontFamily = Look.Mono,
            FontWeight = FontWeights.Bold,
            FontSize = 11,
            Foreground = Look.Accent,
            VerticalAlignment = VerticalAlignment.Center,
        });
        inner.Children.Add(titleRow);
        var border = new HudGlassCard
        {
            Background = Look.Card,
            BorderBrush = Look.SpecularBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 13, 16, 14),
            Margin = new Thickness(0, 0, 0, 12),
            Child = inner,
        };
        glassCards.Add(border);
        return inner;
    }

    private static TextBox GlassTextBox(string placeholder, bool multiLine, double minHeight = 0)
    {
        var tb = new TextBox
        {
            Foreground = Look.Ink,
            Background = new SolidColorBrush(Color.FromArgb(0x99, 0x05, 0x0C, 0x18)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CaretBrush = Look.Accent,
            FontFamily = Look.Font,
            FontSize = 12,
            Padding = new Thickness(9, 6, 9, 6),
            ToolTip = string.IsNullOrEmpty(placeholder) ? null : placeholder,
            AcceptsReturn = multiLine,
            TextWrapping = multiLine ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiLine ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        };
        if (minHeight > 0) tb.MinHeight = minHeight;
        return tb;
    }

    public static TextBlock Note(string t) => new() { Text = t, Foreground = Look.Soft, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

    public static WrapPanel Chips(string group, string[] items, int selected, Action<int> changed)
    {
        var panel = new WrapPanel();
        for (int i = 0; i < items.Length; i++)
        {
            var n = i;
            var r = new RadioButton { Content = items[i], GroupName = "jarvis-" + group, IsChecked = i == selected };
            if (Look.Chip is { } style) r.Style = style; else r.Margin = new Thickness(0, 0, 12, 6);
            if (Look.Chip is null) r.Foreground = Look.Ink;
            r.Checked += (_, _) => changed(n);
            panel.Children.Add(r);
        }
        return panel;
    }

    public void Refresh()
    {
        var e = main.Engine;
        brainStatus.Text = e.BrainStatus;
        brainStatus.Foreground = e.BrainReady ? Look.Good : e.BrainChecking ? Look.Soft : Look.Warn;
        statusPill.Text = e.BrainReady ? L.T("ONLINE", "ОНЛАЙН") : e.BrainChecking ? L.T("SYNCING", "СИНХР.") : L.T("OFFLINE", "ОФЛАЙН");
        statusPill.Foreground = e.BrainReady ? Look.Good : e.BrainChecking ? Look.Accent : Look.Warn;
        checkBrain.IsEnabled = !e.BrainChecking;
        var kind = main.Settings.Model.Kind;
        var hasCli = kind switch
        {
            ModelKind.Antigravity => AntigravitySession.Executable() is not null,
            ModelKind.Claude => ClaudeSession.Executable() is not null,
            ModelKind.ChatGpt => CodexSession.Executable() is not null,
            _ => true,
        };
        signInBtn.Content = kind switch
        {
            ModelKind.Claude => L.T("Sign in (claude)", "Увійти (claude)"),
            ModelKind.ChatGpt => L.T("Sign in (codex login)", "Увійти (codex login)"),
            _ => L.T("Sign in (agy login)", "Увійти (agy login)"),
        };
        signInBtn.Visibility = kind is ModelKind.Antigravity or ModelKind.Claude or ModelKind.ChatGpt && hasCli && !e.BrainReady
            ? Visibility.Visible
            : Visibility.Collapsed;
        getAgyBtn.Visibility = kind == ModelKind.Antigravity && !hasCli ? Visibility.Visible : Visibility.Collapsed;
        if (kind == ModelKind.Api && main.Settings.Model.KeyName is { } kn)
        {
            serverKeyStatus.Text = main.Secrets.Has(kn)
                ? L.T($"Key saved in Windows DPAPI for {kn}.", $"Ключ збережено в DPAPI для {kn}.")
                : L.T($"No key saved for {kn}.", $"Ключ для {kn} ще не збережено.");
            serverKeyStatus.Foreground = main.Secrets.Has(kn) ? Look.Good : Look.Soft;
        }

        // Gemini Live status & budget meter
        var liveActive = main.LiveStreamActive;
        var liveConn = main.LiveStreamConnecting;
        var hasLiveKey = main.Secrets.HasGeminiLiveKey();
        headerLiveBtn.Visibility = hasLiveKey || liveActive || liveConn ? Visibility.Visible : Visibility.Collapsed;
        headerLiveBtn.Content = liveActive ? L.T("Stop Live", "Стоп Live") : liveConn ? "..." : "Live";
        headerLiveBtn.BorderBrush = liveActive ? Look.Warn : Look.Accent;
        liveStartBtn.Content = liveActive ? L.T("Stop Live Stream", "Зупинити Live Stream") : liveConn ? L.T("Connecting...", "Підключення...") : L.T("Start Live Stream", "Запустити Live Stream");
        liveStartBtn.IsEnabled = !liveConn && (hasLiveKey || liveActive);
        liveStartBtn.BorderBrush = liveActive ? Look.Warn : Look.Accent;
        liveStatusText.Text = liveActive || liveConn
            ? (main.LiveStream?.StatusText ?? "LIVE")
            : (hasLiveKey ? L.T("Ready — click Start Live Stream.", "Готово — натисніть Запустити Live Stream.") : L.T("Save an optional Google AI Studio key to enable.", "Збережіть опційний ключ Google AI Studio."));
        liveStatusText.Foreground = liveActive ? Look.Good : liveConn ? Look.Accent : Look.Soft;
        liveKeyStatus.Text = main.Secrets.HasDedicatedGeminiLiveKey()
            ? L.T("Google AI Studio key saved in Windows DPAPI.", "Ключ Google AI Studio збережено в DPAPI.")
            : hasLiveKey
                ? L.T("Using saved Gemini API key from Neural Core.", "Використовується ключ Gemini із секції Нейроядро.")
                : L.T("No key saved (100% optional).", "Ключ не збережено (100% опційно).");
        liveKeyStatus.Foreground = hasLiveKey ? Look.Good : Look.Soft;
        var uSnap = main.LiveBudget.Snapshot();
        var totalMin = (int)((uSnap.AudioSeconds + 0.5) / 60);
        var remSec = (int)(uSnap.AudioSeconds % 60);
        liveBudgetText.Text = L.T(
            $"This month ({uSnap.Month}): {totalMin}m {remSec}s · est. ${uSnap.EstimatedUsd:F2} / ${main.Settings.LiveMonthlyBudgetUsd:F2}",
            $"Цього місяця ({uSnap.Month}): {totalMin}хв {remSec}с · ~${uSnap.EstimatedUsd:F2} / ${main.Settings.LiveMonthlyBudgetUsd:F2}");
        var uCap = main.LiveStream?.UserCaption ?? "";
        var mCap = main.LiveStream?.ModelCaption ?? "";
        liveCaptionsBox.Visibility = liveActive && (uCap.Length > 0 || mCap.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
        liveUserCaption.Text = uCap.Length > 0 ? $"You: {uCap}" : "";
        liveModelCaption.Text = mCap.Length > 0 ? $"J.A.R.V.I.S: {mCap}" : "";

        // Command Deck live telemetry
        var micTag = main.ContinuousActive ? L.T("MIC ACTIVE", "МІКР. АКТИВНИЙ")
            : main.StandbyActive ? L.T("STANDBY", "ОЧІКУВАННЯ")
            : L.T("MIC OFF", "МІКР. ВИМК.");
        var timersCount = e.ScheduledItems().Count(i => i.Enabled);
        deckTelemetry.Text = L.T(
            $"CORE: {(e.BrainReady ? "ONLINE" : "SYNC")}  ·  {micTag}  ·  MCP: {e.ConnectedConnectorCount}  ·  TIMERS: {timersCount}",
            $"ЯДРО: {(e.BrainReady ? "ОНЛАЙН" : "СИНХР.")}  ·  {micTag}  ·  MCP: {e.ConnectedConnectorCount}  ·  ТАЙМЕРИ: {timersCount}");
        var orbMode = main.LiveStreamActive ? HologramMode.LiveSkyDive
            : e.Speaking ? HologramMode.Speaking
            : e.Listening || main.ContinuousActive ? HologramMode.Listening
            : e.Phase == Phase.Thinking ? HologramMode.Thinking
            : e.Phase == Phase.Acting ? HologramMode.Acting
            : HologramMode.Idle;
        headerOrb.SetState(orbMode, main.Settings.HudTheme, main.Settings.UiAnimations);

        var upd = main.Updater;
        if (upd?.Available is { } avail)
        {
            updateStatus.Text = upd.Working
                ? L.T($"Downloading {avail.Tag}... JARVIS will restart automatically.", $"Завантаження {avail.Tag}... JARVIS перезапуститься автоматично.")
                : L.T($"Update available: {avail.Tag} (installed: v{Updater.Current}).", $"Доступне оновлення: {avail.Tag} (встановлено: v{Updater.Current}).");
            updateStatus.Foreground = Look.Good;
            installUpdateBtn.Visibility = Visibility.Visible;
            installUpdateBtn.IsEnabled = !upd.Working;
            checkUpdateBtn.IsEnabled = !upd.Working && !upd.Checking;
        }
        else
        {
            updateStatus.Text = upd?.Checking == true
                ? L.T("Checking GitHub Releases...", "Перевірка оновлень на GitHub...")
                : upd?.LastCheckNote ?? L.T($"J.A.R.V.I.S v{Updater.Current}.", $"J.A.R.V.I.S v{Updater.Current}.");
            updateStatus.Foreground = Look.Soft;
            installUpdateBtn.Visibility = Visibility.Collapsed;
            checkUpdateBtn.IsEnabled = upd is not null && !upd.Checking && !upd.Working;
        }
        typed.Text = main.TypeComboText;
        muteComboText.Text = main.MuteOthersComboText;
        stopComboText.Text = main.StopComboText;
        snipComboText.Text = main.SnipComboText;
        radialComboText.Text = main.RadialComboText;

        var meetOn = main.AudioHub?.MeetingActive == true;
        var subsOn = main.AudioHub?.SubtitlesActive == true;
        meetingToggleBtn.Content = meetOn ? L.T("Stop Meeting Notes", "Зупинити запис зустрічі") : L.T("Start Meeting Notes", "Почати запис зустрічі");
        meetingToggleBtn.BorderBrush = meetOn ? Look.Warn : Look.Accent;
        subtitlesToggleBtn.Content = subsOn ? L.T("Hide Live Subtitles", "Сховати субтитри") : L.T("Show Live Subtitles", "Показати субтитри");
        subtitlesToggleBtn.BorderBrush = subsOn ? Look.Good : Look.Line;
        meetingStatusText.Text = L.T(
            $"Meeting: {(meetOn ? "RECORDING" : "idle")} ({main.AudioHub?.Session.Count ?? 0} segments) · Subtitles: {(subsOn ? "ON" : "off")} ({main.Settings.SubtitleTranslate})",
            $"Зустріч: {(meetOn ? "ЗАПИС" : "очікування")} ({main.AudioHub?.Session.Count ?? 0} сегм.) · Субтитри: {(subsOn ? "УВІМК." : "вимк.")} ({main.Settings.SubtitleTranslate})");

        timelineStatusText.Text = main.Timeline?.Active == true
            ? L.T($"Active — {main.Timeline.Count()} snapshots (auto-pruned after {main.Settings.TimelineRetention})", $"Активно — {main.Timeline.Count()} записів (збереження {main.Settings.TimelineRetention})")
            : L.T($"Paused — {main.Timeline?.Count() ?? 0} snapshots saved locally.", $"На паузі — {main.Timeline?.Count() ?? 0} записів на диску.");

        if (main.Automations is { } autoEng && lastAutoVer != autoEng.Store.Version)
        {
            lastAutoVer = autoEng.Store.Version;
            automationsList.Children.Clear();
            var rules = autoEng.Store.Snapshot();
            if (rules.Count == 0)
            {
                automationsList.Children.Add(new TextBlock
                {
                    Text = L.T("(no automation rules yet)", "(правил ще немає)"),
                    Foreground = Look.Soft,
                    FontFamily = Look.Mono,
                    FontSize = 11,
                });
            }
            else
            {
                foreach (var r in rules)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                    var btns = new StackPanel { Orientation = Orientation.Horizontal };
                    var idCopy = r.Id;
                    var enCopy = r.Enabled;
                    var tBtn = new Button { Content = r.Enabled ? "ON" : "OFF", Padding = new Thickness(7, 1, 7, 1), FontSize = 9, Margin = new Thickness(4, 0, 3, 0), BorderBrush = r.Enabled ? Look.Good : Look.Line };
                    tBtn.Click += (_, _) => { autoEng.Store.SetEnabled(idCopy, !enCopy); autoEng.RebuildWatchers(); Refresh(); };
                    var dBtn = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 1), FontSize = 10, BorderBrush = Look.Line };
                    dBtn.Click += (_, _) => { autoEng.Store.Remove(idCopy); autoEng.RebuildWatchers(); Refresh(); };
                    btns.Children.Add(tBtn);
                    btns.Children.Add(dBtn);
                    DockPanel.SetDock(btns, Dock.Right);
                    row.Children.Add(btns);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{r.Name} ({r.Trigger} → {r.Action})",
                        Foreground = r.Enabled ? Look.Ink : Look.Soft,
                        FontFamily = Look.Mono,
                        FontSize = 10.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    automationsList.Children.Add(row);
                }
            }
        }

        if (main.RemoteWeb is { } rw)
        {
            if (rw.Running)
            {
                var urls = new List<string>();
                if (!string.IsNullOrEmpty(rw.LanUrl)) urls.Add($"LAN: {rw.LanUrl}");
                if (!string.IsNullOrEmpty(rw.TailscaleUrl)) urls.Add($"Tailscale: {rw.TailscaleUrl}");
                remoteWebStatus.Text = string.Join("  ·  ", urls);
                remoteWebStatus.Foreground = Look.Good;
            }
            else
            {
                remoteWebStatus.Text = rw.LastError is not null
                    ? L.T($"Error: {rw.LastError}", $"Помилка: {rw.LastError}")
                    : L.T("Mobile PWA server is stopped (opt-in).", "Сервер Mobile PWA зупинено (опційно).");
                remoteWebStatus.Foreground = rw.LastError is not null ? Look.Warn : Look.Soft;
            }
            remotePinText.Text = L.T($"Pairing PIN: {rw.PairingPin}", $"PIN-код підключення: {rw.PairingPin}");
        }
        var hasTgTok = main.Secrets.Has(TelegramRemoteBridge.TokenSecretKey);
        telegramStatusText.Text = !hasTgTok
            ? L.T("No Telegram bot token saved.", "Токен Telegram-бота ще не збережено.")
            : main.Settings.TelegramChatId == 0
                ? L.T($"Bot ready ({(main.TelegramBridge?.Running == true ? "polling" : "paused")}) — send /pair {main.RemoteWeb?.PairingPin} to lock your chat.", $"Бот готовий — надішліть /pair {main.RemoteWeb?.PairingPin} для прив'язки чату.")
                : L.T($"Paired to Chat ID {main.Settings.TelegramChatId} ({(main.TelegramBridge?.Running == true ? "active" : "paused")}).", $"Прив'язано до чату {main.Settings.TelegramChatId}.");
        muteOthersBtn.Content = main.MutingOthers
            ? L.T("Unmute other apps", "Повернути звук іншим програмам")
            : L.T("Mute other apps (keep JARVIS)", "Приглушити інші програми (JARVIS чутно)");
        muteOthersStatus.Text = main.ManualMuteOthers
            ? L.T("Audio focus: Manual mute ON (other PC apps muted, JARVIS audible)", "Аудіофокус: ручний режим (інші приглушено)")
            : main.MutingOthers
                ? L.T("Audio focus: Auto-muted for voice session (JARVIS audible)", "Аудіофокус: авто-приглушення під час голосу")
                : L.T("Audio focus: Normal (all apps audible)", "Аудіофокус: звичайний (усі програми чутно)");
        muteOthersStatus.Foreground = main.MutingOthers ? Look.Accent : Look.Soft;
        listenBtn.Content = main.ContinuousActive ? L.T("Stop Mic", "Стоп мікр.") : main.StandbyActive ? L.T("Wake Mic", "Активувати") : L.T("Start Mic", "Мікрофон");
        listenBtn.Visibility = main.Settings.VoiceMode == "toggle" ? Visibility.Visible : Visibility.Collapsed;
        if (main.ActiveCallApp is { } callApp)
        {
            mediaPill.Text = L.T($"Call/mic active ({callApp}) — wake-word only", $"Активний дзвінок ({callApp}) — лише «Джарвіс»");
            mediaPill.Foreground = Look.Warn;
        }
        else
        {
            mediaPill.Text = main.MediaDetected
                ? L.T("Speaker monitor: Active media/audio detected", "Монітор звуку: виявлено медіа/аудіо")
                : L.T("Speaker monitor: Quiet (normal conversation mode)", "Монітор звуку: тиша");
            mediaPill.Foreground = main.MediaDetected ? Look.Warn : Look.Soft;
        }
        watchStatus.Text = e.Watching
            ? $"{L.T("ACTIVE", "АКТИВНО")}: {e.WatchSummary}"
            : (main.Settings.WatchModeEnabled ? L.T("Idle — ready to watch any window.", "Очікування — готовий стежити за вікном.") : L.T("Disabled.", "Вимкнено."));
        watchStatus.Foreground = e.Watching ? Look.Good : Look.Soft;
        stopWatchBtn.IsEnabled = e.Watching;
        hooks.Text = main.HooksProblem ?? "";
        hooks.Visibility = main.HooksProblem is null ? Visibility.Collapsed : Visibility.Visible;

        var wakeReady = SpeechSetup.WakePackInstalled;
        wakePackStatus.Text = wakeReady
            ? L.T("Wake Pack: Installed (TenVad + KWS ultra-low-CPU standby active)", "Wake Pack: встановлено (низьке навантаження на ЦП)")
            : L.T("Wake Pack: Not installed (optional ~18 MB for ~95% lower standby CPU)", "Wake Pack: не встановлено (опційно ~18 МБ)");
        wakePackStatus.Foreground = wakeReady ? Look.Good : Look.Soft;
        wakePackBtn.Visibility = wakeReady ? Visibility.Collapsed : Visibility.Visible;
        wakePackBtn.IsEnabled = !SpeechSetup.AuxBusy;

        var piperReady = SpeechSetup.PiperPackInstalled;
        piperStatus.Text = piperReady
            ? L.T("Piper offline voices: Installed (EN-GB Alan + UA Lada)", "Офлайн-голоси Piper: встановлено (EN-GB Alan + UA Lada)")
            : L.T("Piper offline voices: Not installed (optional ~93 MB fallback)", "Офлайн-голоси Piper: не встановлено (опційно ~93 МБ)");
        piperStatus.Foreground = piperReady ? Look.Good : Look.Soft;
        piperInstallBtn.Visibility = piperReady ? Visibility.Collapsed : Visibility.Visible;
        piperInstallBtn.IsEnabled = !SpeechSetup.AuxBusy;

        if (!main.Settings.MemoryEnabled)
        {
            memoryInfo.Text = L.T("Memory paused (stateless mode). Saved facts remain on disk until cleared.", "Пам'ять на паузі. Збережені факти залишаються на диску.");
            memoryPreview.Text = L.T("(paused)", "(пауза)");
        }
        else
        {
            memoryInfo.Text = L.MemoryCounts(e.MemoryFactCount, e.MemoryRecentCount);
            var latest = e.MemoryFacts().TakeLast(8).Select(f => "• " + f.Text).ToList();
            memoryPreview.Text = latest.Count > 0 ? string.Join("\n", latest) : L.T("(no saved facts yet — say \"remember that ...\")", "(ще немає збережених фактів — скажіть «запам'ятай, що...»)");
        }

        playbookInfo.Text = L.PlaybookCounts(e.PlaybookRuleCount, e.PlaybookAppCount);
        var pbLatest = e.PlaybookEntries().Take(8).Select(r => $"• [{r.App}] {r.Rule}").ToList();
        playbookPreview.Text = pbLatest.Count > 0
            ? string.Join("\n", pbLatest)
            : L.T("(no app rules yet — say \"learn that in CapCut Ctrl+B splits a clip\")", "(правил ще немає — скажіть «запам'ятай для CapCut: Ctrl+B ріже кліп»)");

        var kbStats = e.Knowledge.Stats(main.Settings.KnowledgeFolders);
        knowledgeInfo.Text = e.Knowledge.Indexing
            ? L.T("Indexing folders locally...", "Локальна індексація...")
            : L.T($"Indexed: {kbStats.FileCount} files · {kbStats.ChunkCount} chunks", $"Проіндексовано: {kbStats.FileCount} файлів · {kbStats.ChunkCount} фрагментів");
        knowledgeFoldersPreview.Text = kbStats.Folders.Count > 0
            ? string.Join("\n", kbStats.Folders.Select(f => "• " + f))
            : L.T("(no folders added yet — click + Documents or + Browse...)", "(папки ще не додано — натисніть + Документи або + Обрати...)");

        var isRec = e.Recorder?.IsRecording == true;
        var savedWfs = e.Workflows.Snapshot();
        workflowInfo.Text = isRec
            ? L.T($"RECORDING — {e.Recorder!.RecordedCount} actions captured...", $"ЗАПИС — зафіксовано {e.Recorder!.RecordedCount} дій...")
            : L.T($"Saved routines: {savedWfs.Count}", $"Збережених сценаріїв: {savedWfs.Count}");
        workflowInfo.Foreground = isRec ? Look.Warn : Look.Soft;
        recordWorkflowBtn.Content = isRec ? L.T("Stop & save", "Зупинити й зберегти") : L.T("Record routine", "Записати сценарій");
        recordWorkflowBtn.BorderBrush = isRec ? Look.Warn : Look.Accent;
        workflowPreview.Text = savedWfs.Count > 0
            ? string.Join("\n", savedWfs.Take(8).Select(w => $"• {w.Name} ({w.App}, {w.Actions.Count} steps)"))
            : L.T("(no saved routines yet)", "(збережених сценаріїв ще немає)");

        clipboardRingInfo.Text = main.Settings.ClipboardHistoryEnabled
            ? L.T($"Cached items: {main.ClipboardHistoryCount} / 30", $"У буфері: {main.ClipboardHistoryCount} / 30")
            : L.T("Paused.", "На паузі.");

        // Mission Control & Autonomous Browser status
        var browserShown = main.Browser?.IsVisibleToUser == true;
        browserPopBtn.Content = browserShown
            ? L.T("Hide Browser", "Сховати браузер")
            : L.T("Pop out Invisible Browser", "Відкрити фоновий браузер");
        var fgState = e.ForegroundActive ? L.T("active", "активний") : L.T("idle", "вільний");
        missionsSummary.Text = L.T(
            $"Foreground: {fgState} · Background workers: {e.BackgroundActiveCount}/3",
            $"Основний: {fgState} · Фонові агенти: {e.BackgroundActiveCount}/3");

        if (lastMissionVer != e.Missions.Version)
        {
            lastMissionVer = e.Missions.Version;
            missionsList.Children.Clear();
            var activeMissions = e.Missions.SnapshotActive();
            if (activeMissions.Count == 0)
            {
                missionsList.Children.Add(new TextBlock
                {
                    Text = L.T("(no active missions — send parallel tasks anytime)", "(немає активних місій — можна давати паралельні задачі)"),
                    Foreground = Look.Soft,
                    FontFamily = Look.Mono,
                    FontSize = 11,
                });
            }
            else
            {
                foreach (var m in activeMissions)
                {
                    var cardBox = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
                        BorderBrush = m.State == MissionState.Paused ? Look.Warn : (m.Lane == MissionLane.Foreground ? Look.Accent : Look.Good),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 0, 0, 6),
                    };
                    var stack = new StackPanel();
                    var top = new DockPanel();
                    var actBtns = new StackPanel { Orientation = Orientation.Horizontal };
                    var idCopy = m.Id;
                    var pBtn = new Button
                    {
                        Content = m.State == MissionState.Paused ? L.T("Resume", "Продовжити") : L.T("Pause", "Пауза"),
                        Padding = new Thickness(8, 2, 8, 2),
                        FontSize = 10,
                        Margin = new Thickness(0, 0, 4, 0),
                    };
                    pBtn.Click += (_, _) => e.TogglePauseMission(idCopy);
                    var cBtn = new Button
                    {
                        Content = L.T("Cancel", "Скасувати"),
                        Padding = new Thickness(8, 2, 8, 2),
                        FontSize = 10,
                        BorderBrush = Look.Line,
                    };
                    cBtn.Click += (_, _) => e.CancelMission(idCopy);
                    actBtns.Children.Add(pBtn);
                    actBtns.Children.Add(cBtn);
                    DockPanel.SetDock(actBtns, Dock.Right);
                    top.Children.Add(actBtns);

                    var laneLabel = m.Lane == MissionLane.Foreground ? "FG" : "BG";
                    top.Children.Add(new TextBlock
                    {
                        Text = $"[{laneLabel}] {m.Title}",
                        Foreground = Look.Ink,
                        FontFamily = Look.Mono,
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    stack.Children.Add(top);
                    stack.Children.Add(new TextBlock
                    {
                        Text = m.StatusLine,
                        Foreground = m.State == MissionState.Paused ? Look.Warn : Look.Soft,
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 3, 0, 0),
                    });
                    if (m.Checklist.Count > 0)
                    {
                        foreach (var step in m.Checklist)
                        {
                            var mark = step.State switch
                            {
                                MissionStepState.Done => "✓",
                                MissionStepState.Active => "▶",
                                MissionStepState.Failed => "✕",
                                _ => "○",
                            };
                            stack.Children.Add(new TextBlock
                            {
                                Text = $"  {mark} {step.Index}. {step.Label}",
                                Foreground = step.State == MissionStepState.Done ? Look.Good : step.State == MissionStepState.Active ? Look.Accent : Look.Soft,
                                FontFamily = Look.Mono,
                                FontSize = 10,
                            });
                        }
                    }
                    cardBox.Child = stack;
                    missionsList.Children.Add(cardBox);
                }
            }
        }

        // Transactional Undo Journal panel
        if (lastUndoVer != UndoBridge.Journal.Version)
        {
            lastUndoVer = UndoBridge.Journal.Version;
            undoList.Children.Clear();
            var txs = UndoBridge.Journal.Snapshot(5);
            if (txs.Count == 0)
            {
                undoList.Children.Add(new TextBlock
                {
                    Text = L.T("(no reversible file changes yet)", "(ще немає зворотних змін файлів)"),
                    Foreground = Look.Soft,
                    FontFamily = Look.Mono,
                    FontSize = 11,
                });
            }
            else
            {
                foreach (var tx in txs)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                    var tag = new TextBlock
                    {
                        Text = tx.Reverted ? L.T("[REVERTED]", "[СКАСОВАНО]") : $"[{tx.Ops.Count} op]",
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        Foreground = tx.Reverted ? Look.Soft : Look.Good,
                        Margin = new Thickness(8, 0, 0, 0),
                    };
                    DockPanel.SetDock(tag, Dock.Right);
                    row.Children.Add(tag);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{tx.CreatedUtc.LocalDateTime:HH:mm} · {tx.Domain}: {tx.Description}",
                        Foreground = tx.Reverted ? Look.Soft : Look.Ink,
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                    undoList.Children.Add(row);
                }
            }
        }

        if (lastHistoryVer != e.HistoryVersion)
        {
            lastHistoryVer = e.HistoryVersion;
            var latestAns = e.LatestAnswer;
            lastAnswerText.Text = string.IsNullOrWhiteSpace(latestAns)
                ? L.T("(no replies yet)", "(відповідей ще немає)")
                : latestAns;
            historyList.Children.Clear();
            var items = e.HistoryEntries(25);
            if (items.Count == 0)
            {
                historyList.Children.Add(new TextBlock { Text = L.T("(history is empty)", "(історія порожня)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var entry in items)
                {
                    var row = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x0B, 0x15)),
                        BorderBrush = Look.Line,
                        BorderThickness = new Thickness(0.8),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 0, 0, 6),
                    };
                    var stack = new StackPanel();
                    var meta = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                    var reqBtns = new StackPanel { Orientation = Orientation.Horizontal };
                    var rerun = new Button { Content = L.T("Re-run", "Повторити"), Padding = new Thickness(7, 2, 7, 2), FontSize = 10, Margin = new Thickness(4, 0, 0, 0) };
                    var reqCopy = entry.Request;
                    rerun.Click += (_, _) => main.Engine.Handle(reqCopy);
                    reqBtns.Children.Add(rerun);
                    if (!string.IsNullOrWhiteSpace(entry.Answer))
                    {
                        var cp = new Button { Content = L.T("Copy", "Коп."), Padding = new Thickness(7, 2, 7, 2), FontSize = 10, Margin = new Thickness(4, 0, 0, 0) };
                        var ansCopy = entry.Answer!;
                        cp.Click += (_, _) => { try { Clipboard.SetText(ansCopy); historyNote.Text = L.T("Copied.", "Скопійовано."); } catch { } };
                        reqBtns.Children.Add(cp);
                    }
                    DockPanel.SetDock(reqBtns, Dock.Right);
                    meta.Children.Add(reqBtns);
                    var localTime = TimeZoneInfo.ConvertTime(entry.AtUtc, TimeZoneInfo.Local);
                    meta.Children.Add(new TextBlock
                    {
                        Text = $"#{entry.Id} · {localTime:HH:mm}" + (string.IsNullOrWhiteSpace(entry.App) ? "" : $" · {entry.App}"),
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        Foreground = Look.Accent,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    stack.Children.Add(meta);
                    stack.Children.Add(new TextBlock { Text = entry.Request, Foreground = Look.Ink, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                    if (!string.IsNullOrWhiteSpace(entry.Answer))
                        stack.Children.Add(new TextBlock { Text = entry.Answer, Foreground = Look.Soft, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                    row.Child = stack;
                    historyList.Children.Add(row);
                }
            }
        }

        if (lastTodoVer != e.TodoVersion)
        {
            lastTodoVer = e.TodoVersion;
            todoList.Children.Clear();
            var items = e.TodoItems();
            if (items.Count == 0)
            {
                todoList.Children.Add(new TextBlock { Text = L.T("(no tasks yet — add one above or say \"add ... to my to-do list\")", "(задач поки немає)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var it in items)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                    var del = new Button { Content = "×", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(6, 0, 0, 0) };
                    var id = it.Id;
                    del.Click += (_, _) => main.Engine.RemoveTodo(id);
                    DockPanel.SetDock(del, Dock.Right);
                    row.Children.Add(del);
                    var cb = new CheckBox
                    {
                        IsChecked = it.Done,
                        Content = new TextBlock
                        {
                            Text = it.Text,
                            Foreground = it.Done ? Look.Soft : Look.Ink,
                            TextDecorations = it.Done ? TextDecorations.Strikethrough : null,
                            TextWrapping = TextWrapping.Wrap,
                        },
                        VerticalContentAlignment = VerticalAlignment.Center,
                    };
                    cb.Checked += (_, _) => main.Engine.ToggleTodo(id, true);
                    cb.Unchecked += (_, _) => main.Engine.ToggleTodo(id, false);
                    row.Children.Add(cb);
                    todoList.Children.Add(row);
                }
            }
        }

        if (lastScheduleVer != e.ScheduleVersion)
        {
            lastScheduleVer = e.ScheduleVersion;
            scheduleList.Children.Clear();
            var items = e.ScheduledItems();
            if (items.Count == 0)
            {
                scheduleList.Children.Add(new TextBlock { Text = L.T("(no active timers or schedules)", "(немає активних таймерів чи розкладів)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var it in items)
                {
                    var row = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x0B, 0x15)),
                        BorderBrush = Look.Line,
                        BorderThickness = new Thickness(0.8),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 0, 0, 6),
                    };
                    var dock = new DockPanel();
                    var btns = new StackPanel { Orientation = Orientation.Horizontal };
                    var id = it.Id;
                    var nextEnabled = !it.Enabled;
                    var toggle = new Button { Content = it.Enabled ? L.T("Pause", "Пауза") : L.T("Resume", "Відн."), Padding = new Thickness(7, 2, 7, 2), FontSize = 10, Margin = new Thickness(4, 0, 0, 0) };
                    toggle.Click += (_, _) => main.Engine.ToggleSchedule(id, nextEnabled);
                    var del = new Button { Content = "×", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(4, 0, 0, 0) };
                    del.Click += (_, _) => main.Engine.RemoveSchedule(id);
                    btns.Children.Add(toggle);
                    btns.Children.Add(del);
                    DockPanel.SetDock(btns, Dock.Right);
                    dock.Children.Add(btns);
                    var localNext = TimeZoneInfo.ConvertTime(it.NextRunUtc, TimeZoneInfo.Local);
                    var info = new StackPanel();
                    info.Children.Add(new TextBlock
                    {
                        Text = $"[{it.Kind.ToString().ToUpperInvariant()} · {it.Recurrence}]  {localNext:yyyy-MM-dd HH:mm}",
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        Foreground = it.Enabled ? Look.Accent : Look.Soft,
                    });
                    info.Children.Add(new TextBlock { Text = it.Payload, Foreground = it.Enabled ? Look.Ink : Look.Soft, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                    dock.Children.Add(info);
                    row.Child = dock;
                    scheduleList.Children.Add(row);
                }
            }
        }
        widgetToggleBtn.Content = main.Settings.ShowHudWidget
            ? L.T("Hide HUD widget", "Сховати HUD-віджет")
            : L.T("Show HUD widget", "Показати HUD-віджет");

        if (lastConnVer != e.ConnectorsVersion)
        {
            lastConnVer = e.ConnectorsVersion;
            connectedConnectorsList.Children.Clear();
            availableConnectorsList.Children.Clear();
            var connected = e.Connectors.Where(c => c.Status == ConnectorStatus.Connected).ToList();
            var others = e.Connectors.Where(c => c.Status != ConnectorStatus.Connected).ToList();
            if (connected.Count == 0)
            {
                connectedConnectorsList.Children.Add(new TextBlock { Text = L.T("(none detected in ~/.gemini)", "(не знайдено в ~/.gemini)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var c in connected)
                {
                    var row = new Border { Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x16, 0x1A)), BorderBrush = Look.Line, BorderThickness = new Thickness(0.8), CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 0, 4) };
                    var dock = new DockPanel();
                    var rightSide = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var isOAuthPlugin = c.Source == "plugin" && c.Id is "gcalendar" or "gmail" or "gdrive" or "gdocs" or "gsheets" or "gslides" or "github";
                    if (isOAuthPlugin)
                    {
                        var authBtn = new Button
                        {
                            Content = L.T("Sign in (CLI)", "Вхід (CLI)"),
                            Padding = new Thickness(8, 2, 8, 2),
                            FontSize = 10,
                            Margin = new Thickness(0, 0, 8, 0),
                            ToolTip = L.T("Authenticate this plugin inside agy CLI so JARVIS MCP bridge can access it", "Авторизувати плагін у agy CLI для доступу з JARVIS"),
                        };
                        var targetConn = c;
                        authBtn.Click += (_, _) => main.AuthenticateConnector(targetConn);
                        rightSide.Children.Add(authBtn);
                    }
                    var badge = new TextBlock { Text = c.ToolCount > 0 ? $"{c.Source.ToUpperInvariant()} · {c.ToolCount} tools" : c.Source.ToUpperInvariant(), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Good, VerticalAlignment = VerticalAlignment.Center };
                    rightSide.Children.Add(badge);
                    DockPanel.SetDock(rightSide, Dock.Right);
                    dock.Children.Add(rightSide);
                    dock.Children.Add(new TextBlock { Text = $"{c.Name}  ({c.Category})", Foreground = Look.Ink, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                    row.Child = dock;
                    connectedConnectorsList.Children.Add(row);
                }
            }
            foreach (var c in others)
            {
                var row = new Border { Background = new SolidColorBrush(Color.FromArgb(0x40, 0x05, 0x0B, 0x15)), BorderBrush = Look.Line, BorderThickness = new Thickness(0.8), CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 0, 4) };
                var dock = new DockPanel();
                if (!string.IsNullOrWhiteSpace(c.InstallCommand))
                {
                    var btn = new Button { Content = c.Status == ConnectorStatus.Disabled ? L.T("Enable", "Увімк.") : L.T("Connect", "Підключити"), Padding = new Thickness(9, 2, 9, 2), FontSize = 10 };
                    var target = c;
                    btn.Click += (_, _) => main.InstallConnector(target);
                    DockPanel.SetDock(btn, Dock.Right);
                    dock.Children.Add(btn);
                }
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = $"{c.Name}  ({c.Category})", Foreground = Look.Soft, FontSize = 12 });
                info.Children.Add(new TextBlock { Text = c.Description, Foreground = Look.Soft, FontSize = 10, Opacity = 0.85, TextWrapping = TextWrapping.Wrap });
                dock.Children.Add(info);
                row.Child = dock;
                availableConnectorsList.Children.Add(row);
            }
        }

        if (lastNotifVer != e.NotificationsVersion)
        {
            lastNotifVer = e.NotificationsVersion;
            notifFeedList.Children.Clear();
            var feed = e.RecentNotifications(8);
            if (feed.Count == 0)
            {
                notifFeedList.Children.Add(new TextBlock { Text = L.T("(no recent notifications captured)", "(сповіщень поки немає)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var n in feed)
                {
                    var row = new Border { Background = new SolidColorBrush(Color.FromArgb(0x50, 0x05, 0x0B, 0x15)), BorderBrush = Look.Line, BorderThickness = new Thickness(0.8), CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 0, 0, 4) };
                    var stack = new StackPanel();
                    var local = TimeZoneInfo.ConvertTime(n.ArrivedAtUtc, TimeZoneInfo.Local);
                    stack.Children.Add(new TextBlock { Text = $"{n.AppName} · {local:HH:mm}" + (n.IsMessagingApp ? " · MSG" : ""), FontFamily = Look.Mono, FontSize = 10, Foreground = n.IsMessagingApp ? Look.Accent : Look.Soft });
                    stack.Children.Add(new TextBlock { Text = n.Title, Foreground = Look.Ink, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                    if (!string.IsNullOrWhiteSpace(n.Body))
                        stack.Children.Add(new TextBlock { Text = n.Body, Foreground = Look.Soft, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                    row.Child = stack;
                    notifFeedList.Children.Add(row);
                }
            }
        }

        speech.Refresh();
    }

    public void Bring()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        var me = new WindowInteropHelper(this).Handle;
        if (me != 0 && GetForegroundWindow() != me) Raise(me);
    }
}

/// <summary>Arc-Reactor notification tray icon for JARVIS.</summary>
internal sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private readonly Drawing.Icon idleIcon, listeningIcon;
    private readonly Forms.ToolStripMenuItem hint, listenItem, liveItem, muteOthersItem, stopItem, watchItem, typeItem, problem;
    private readonly Forms.ToolStripMenuItem update = new("") { Visible = false };
    private readonly Forms.ToolStripSeparator updateGap = new() { Visible = false };
    private Action? onUpdate;

    public Tray(Action type, Action toggleListen, Action toggleLive, Action toggleMuteOthers, Action stopResponse, Action stopWatch, Action toggleWidget, Action settings, Action logs, Action quit)
    {
        var menu = new Forms.ContextMenuStrip();
        hint = new Forms.ToolStripMenuItem("") { Enabled = false };
        problem = new Forms.ToolStripMenuItem("") { Enabled = false, Visible = false };
        update.Click += (_, _) => onUpdate?.Invoke();
        menu.Items.Add(update);
        menu.Items.Add(updateGap);
        menu.Items.Add(hint);
        menu.Items.Add(new Forms.ToolStripMenuItem(L.T("Any click or key stops active task", "Будь-який клік або клавіша зупиняє задачу")) { Enabled = false });
        menu.Items.Add(problem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        listenItem = new Forms.ToolStripMenuItem(L.T("Start listening", "Слухати"), null, (_, _) => toggleListen());
        menu.Items.Add(listenItem);
        liveItem = new Forms.ToolStripMenuItem(L.T("Start Live Stream (SkyDive)", "Запустити Live Stream (SkyDive)"), null, (_, _) => toggleLive());
        menu.Items.Add(liveItem);
        muteOthersItem = new Forms.ToolStripMenuItem(L.T("Mute other apps (keep JARVIS)", "Приглушити інші програми"), null, (_, _) => toggleMuteOthers());
        menu.Items.Add(muteOthersItem);
        stopItem = new Forms.ToolStripMenuItem(L.T("Stop / silence JARVIS", "Зупинити / замовкнути JARVIS"), null, (_, _) => stopResponse());
        menu.Items.Add(stopItem);
        watchItem = new Forms.ToolStripMenuItem(L.T("Stop watching", "Зупинити спостереження"), null, (_, _) => stopWatch()) { Visible = false };
        menu.Items.Add(watchItem);
        menu.Items.Add(new Forms.ToolStripMenuItem(L.T("Toggle HUD status widget", "Показати/сховати віджет"), null, (_, _) => toggleWidget()));
        typeItem = new Forms.ToolStripMenuItem(L.T("Open directive console", "Консоль команд"), null, (_, _) => type());
        menu.Items.Add(typeItem);
        menu.Items.Add(L.T("Control interface", "Панель керування"), null, (_, _) => settings());
        menu.Items.Add(L.T("Diagnostics log", "Журнал діагностики"), null, (_, _) => logs());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(L.T("Quit JARVIS", "Вийти з JARVIS"), null, (_, _) => quit());
        idleIcon = DrawReactor(Drawing.Color.FromArgb(0x00, 0xE5, 0xFF));
        listeningIcon = DrawReactor(Drawing.Color.FromArgb(0xFF, 0x4D, 0x6D));
        icon = new Forms.NotifyIcon { Text = "JARVIS", Icon = idleIcon, ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) settings(); };
    }

    public void SetText(string talkName, string? typeCombo, string? muteCombo, string? stopCombo, string? trouble, bool toggleMode = true, bool listening = false, bool standby = false, bool watching = false, bool manualMuteOthers = false, bool liveActive = false)
    {
        hint.Text = liveActive
            ? L.T("Gemini Live Stream active", "Gemini Live Stream активний")
            : toggleMode
                ? (listening ? L.T($"Listening — press {talkName} for standby", $"Слухаю — {talkName} для очікування") : standby ? L.T($"Standby — say \"Hey Jarvis\" or press {talkName}", $"Очікування — «Привіт Джарвіс» або {talkName}") : L.T($"Press {talkName} to start listening", $"Натисніть {talkName}, щоб говорити"))
                : L.T($"Hold {talkName} and speak", $"Утримуйте {talkName} і говоріть");
        listenItem.Text = listening ? L.T("Stop listening (standby)", "Пауза (очікування)") : standby ? L.T("Wake microphone", "Активувати мікрофон") : L.T("Start listening", "Слухати");
        listenItem.Visible = toggleMode && !liveActive;
        liveItem.Text = liveActive ? L.T("Stop Live Stream", "Зупинити Live Stream") : L.T("Start Live Stream (SkyDive)", "Запустити Live Stream (SkyDive)");
        var muteLabel = manualMuteOthers ? L.T("Unmute other apps", "Повернути звук іншим") : L.T("Mute other apps (keep JARVIS)", "Приглушити інші (JARVIS чутно)");
        muteOthersItem.Text = muteCombo is null ? muteLabel : $"{muteLabel} ({muteCombo})";
        var stopLabel = L.T("Stop / silence JARVIS", "Зупинити / замовкнути JARVIS");
        stopItem.Text = stopCombo is null ? stopLabel : $"{stopLabel} ({stopCombo})";
        watchItem.Text = L.T("Stop watching", "Зупинити спостереження");
        watchItem.Visible = watching;
        var typeLabel = L.T("Directive console", "Консоль команд");
        typeItem.Text = typeCombo is null ? typeLabel : $"{typeLabel} ({typeCombo})";
        problem.Text = trouble is null ? "" : Clip(trouble, 90);
        problem.Visible = trouble is not null;
        icon.Icon = listening ? listeningIcon : idleIcon;
        icon.Text = trouble is null
            ? (watching ? "JARVIS (watching)" : listening ? "JARVIS (listening)" : standby ? "JARVIS (standby)" : "JARVIS")
            : "JARVIS · attention";
    }

    public void ShowUpdate(string? text, Action click)
    {
        onUpdate = click;
        update.Text = text ?? "";
        update.Visible = updateGap.Visible = text is not null;
    }

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..(n - 3)] + "...";

    /// <summary>Draws a crisp glowing 8-coil Stark Arc-Reactor tray icon.</summary>
    private static Drawing.Icon DrawReactor(Drawing.Color coreColor)
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.HighQuality;
            g.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.Clear(Drawing.Color.Transparent);
            using var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x06, 0x0B, 0x14));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var bezel = new Drawing.Pen(Drawing.Color.FromArgb(0x1A, 0x3E, 0x5C), 1.2f);
            g.DrawEllipse(bezel, 1.5f, 1.5f, 29f, 29f);
            using var outer = new Drawing.Pen(coreColor, 2.2f);
            g.DrawEllipse(outer, 4.3f, 4.3f, 23.4f, 23.4f);
            using var segPen = new Drawing.Pen(Drawing.Color.FromArgb(225, coreColor), 1.6f);
            for (int i = 0; i < 8; i++)
            {
                var ang = i * Math.PI / 4.0;
                g.DrawLine(
                    segPen,
                    16f + (float)(Math.Cos(ang) * 7.2),
                    16f + (float)(Math.Sin(ang) * 7.2),
                    16f + (float)(Math.Cos(ang) * 11.4),
                    16f + (float)(Math.Sin(ang) * 11.4));
            }
            using var inner = new Drawing.Pen(Drawing.Color.FromArgb(230, 0xB8, 0xFA, 0xFF), 1.2f);
            g.DrawEllipse(inner, 9.1f, 9.1f, 13.8f, 13.8f);
            using var core = new Drawing.SolidBrush(Drawing.Color.FromArgb(245, 252, 255));
            g.FillEllipse(core, 12.5f, 12.5f, 7f, 7f);
        }
        var handle = bmp.GetHicon();
        try
        {
            using var borrowed = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    public void Dispose()
    {
        try
        {
            icon.Visible = false;
            icon.Dispose();
            idleIcon.Dispose();
            listeningIcon.Dispose();
        }
        catch (Exception e) { Log("tray", e); }
    }
}
