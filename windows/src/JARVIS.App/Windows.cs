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

/// <summary>Floating J.A.R.V.I.S. liquid-glass HUD pill at the bottom center of the active monitor.</summary>
internal sealed class Overlay : Window
{
    private const double StripDip = 170;
    private readonly TextBlock badge = new()
    {
        Text = "J.A.R.V.I.S",
        Foreground = Look.Accent,
        FontFamily = Look.Mono,
        FontSize = 11,
        FontWeight = FontWeights.Bold,
        Margin = new Thickness(0, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock text = new()
    {
        Foreground = Look.Ink,
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 540,
        VerticalAlignment = VerticalAlignment.Center,
        FontFamily = Look.Font,
    };
    private readonly Ellipse ring = new()
    {
        Width = 14,
        Height = 14,
        Stroke = Look.Accent,
        StrokeThickness = 1.5,
        Opacity = 0.85,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly Ellipse dot = new()
    {
        Width = 7,
        Height = 7,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly Border pillBorder;
    private readonly StackPanel buttons = new()
    {
        Orientation = Orientation.Horizontal,
        Margin = new Thickness(14, 0, 0, 0),
        Visibility = Visibility.Collapsed,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Button yesBtn, noBtn;
    private nint hwnd;
    private bool clickable;
    private bool animationsEnabled = true;
    private bool ringAnimating;
    private int currentTransparency = 55;
    private (RECT Work, uint Dpi)? locked;
    private (RECT Work, uint Dpi)? last;

    public event Action<bool>? Answered;

    private void SyncRingAnimation(bool shouldRun)
    {
        if (shouldRun && animationsEnabled)
        {
            if (ringAnimating) return;
            ringAnimating = true;
            var anim = new DoubleAnimation(0.50, 0.95, TimeSpan.FromSeconds(2.4))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Timeline.SetDesiredFrameRate(anim, 15);
            ring.BeginAnimation(OpacityProperty, anim);
        }
        else if (ringAnimating || !animationsEnabled)
        {
            ringAnimating = false;
            ring.BeginAnimation(OpacityProperty, null);
            ring.Opacity = 0.85;
        }
    }

    public void ApplyAppearance(int transparency, bool animations)
    {
        currentTransparency = Math.Clamp(transparency, 0, 100);
        animationsEnabled = animations;
        pillBorder.Background = Look.FloatingPanelBrush(currentTransparency);
        SyncRingAnimation(IsVisible);
    }

    public Overlay()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.Manual;
        Width = 10; Height = 10; Left = -32000; Top = -32000;
        Title = "J.A.R.V.I.S HUD";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Look.Styles() is { } s) Resources.MergedDictionaries.Add(s);

        Button Make(string label, bool yes)
        {
            var b = new Button
            {
                Content = label,
                Padding = new Thickness(14, 4, 14, 4),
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

        var reactor = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        reactor.Children.Add(ring);
        reactor.Children.Add(dot);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(reactor);
        row.Children.Add(badge);
        row.Children.Add(text);
        row.Children.Add(buttons);

        pillBorder = new Border
        {
            Background = Look.Panel,
            BorderBrush = Look.SpecularBorder,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 10, 16, 10),
            Child = row,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 24),
            MaxWidth = 760,
            Effect = Look.CyanGlow(22, 0.50),
        };
        Content = new Grid { Background = Brushes.Transparent, Children = { pillBorder } };
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Restyle(false);
            Look.Protect(this);
            HwndSource.FromHwnd(hwnd)?.AddHook(OnMessage);
        };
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

    public void Show(Engine e)
    {
        if (!e.Visible && !e.Speaking)
        {
            SyncRingAnimation(false);
            Hide();
            if (!e.Running) locked = null;
            return;
        }
        SyncRingAnimation(true);
        var asking = e.Question is not null && !e.Listening;
        var stateBrush = e.Speaking ? Look.Good
            : asking ? Look.Warn
            : e.Listening ? Look.Alert
            : e.Phase == Phase.Idle ? Look.Soft
            : Look.Accent;
        dot.Fill = stateBrush;
        ring.Stroke = stateBrush;
        pillBorder.BorderBrush = e.Speaking ? Look.Good : asking ? Look.Warn : e.Listening ? Look.Alert : Look.CardBorderBrush(currentTransparency);
        badge.Text = e.Speaking ? L.T("SPEAKING", "ГОВОРЮ") : asking ? L.T("CONFIRM", "ПІДТВЕРДІТЬ") : e.Listening ? L.T("LISTENING", "СЛУХАЮ") : "J.A.R.V.I.S";
        badge.Foreground = stateBrush;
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
        if (!IsVisible) Show();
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
    private readonly Border rootBorder;
    private nint target;

    public event Action<string, nint>? Sent;

    public void RefreshLocale()
    {
        Title = L.T("J.A.R.V.I.S Directive", "J.A.R.V.I.S Команда");
        header.Text = L.T("J.A.R.V.I.S // DIRECTIVE", "J.A.R.V.I.S // КОМАНДА");
        hint.Text = L.T(
            "Enter to execute · Esc to dismiss · EN & UA · click, type, drag, highlight, vision & system controls",
            "Enter — виконати · Esc — закрити · EN та UA · кліки, клавіші, малювання, підсвітка та система");
    }

    public void ApplyAppearance(int transparency)
    {
        rootBorder.Background = Look.FloatingPanelBrush(transparency);
        rootBorder.BorderBrush = Look.CardBorderBrush(transparency);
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
            Margin = new Thickness(10, 4, 10, 2),
        };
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
        var divider = new Border { Height = 1, Background = Look.Line, Margin = new Thickness(8, 2, 8, 2) };
        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(box);
        stack.Children.Add(divider);
        stack.Children.Add(hint);

        rootBorder = new Border
        {
            Background = Look.Panel,
            BorderBrush = Look.SpecularBorder,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10),
            Margin = new Thickness(18),
            Effect = Look.CyanGlow(24, 0.55),
            Child = stack,
        };
        Content = rootBorder;
        Deactivated += (_, _) => Hide();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            else if (e.Key == Key.Enter && box.Text.Trim().Length > 0)
            {
                var t = box.Text.Trim();
                box.Clear();
                e.Handled = true;
                Sent?.Invoke(t, target);
            }
        };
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
    private readonly Ellipse headerReactorRing = new()
    {
        Width = 18,
        Height = 18,
        Stroke = Look.Accent,
        StrokeThickness = 1.4,
        Opacity = 0.85,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly List<Border> glassCards = new();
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
    private readonly Button checkBrain = new() { Content = L.T("Re-check core", "Перевірити ядро"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0) };
    private readonly Button signInBtn = new() { Content = L.T("Sign in (agy login)", "Увійти (agy login)"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0), BorderBrush = Look.Accent };
    private readonly Button getAgyBtn = new() { Content = L.T("Get Antigravity CLI", "Завантажити Antigravity CLI"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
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
    private readonly TextBlock piperStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button piperInstallBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), BorderBrush = Look.Accent };
    private readonly TextBlock wakePackStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button wakePackBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), BorderBrush = Look.Accent };
    private readonly TextBlock watchStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button stopWatchBtn = new() { Content = L.T("Stop watching", "Зупинити") };
    private readonly SpeechSetupPanel speech;
    private readonly List<UIElement> pages = new();
    public int ActiveTabIndex { get; private set; }

    public SettingsWindow(Main main, bool welcome, int initialTab = 0)
    {
        this.main = main; this.welcome = welcome;
        onUpdaterChanged = () => Dispatcher.BeginInvoke(Refresh);
        ActiveTabIndex = Math.Clamp(initialTab, 0, 5);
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
        var reactor = new Grid { Width = 22, Height = 22, Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center };
        reactor.Children.Add(headerReactorRing);
        reactor.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Look.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        headerLeft.Children.Add(reactor);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "J.A.R.V.I.S",
            FontFamily = Look.Mono,
            FontSize = 20,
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
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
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
            L.T("01  CORE & VISION", "01  ЯДРО ТА ЗІР"),
            L.T("02  VOICE & AUDIO", "02  ГОЛОС ТА ЗВУК"),
            L.T("03  INPUT & LANG", "03  КЛАВІШІ Й МОВА"),
            L.T("04  MEMORY", "04  ПАМ'ЯТЬ"),
            L.T("05  APPEARANCE", "05  ВИГЛЯД"),
            L.T("06  SYSTEM", "06  СИСТЕМА"),
        };
        var tabHost = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(20, 16, 20, 18),
        };

        void ShowPage(int idx)
        {
            ActiveTabIndex = idx;
            for (int i = 0; i < pages.Count; i++)
                pages[i].Visibility = i == idx ? Visibility.Visible : Visibility.Collapsed;
            tabHost.ScrollToTop();
        }

        for (int i = 0; i < navTitles.Length; i++)
        {
            var idx = i;
            var rb = new RadioButton
            {
                Content = new TextBlock { Text = navTitles[i], FontFamily = Look.Mono, FontSize = 11, FontWeight = FontWeights.SemiBold },
                GroupName = "jarvis-nav",
                IsChecked = i == ActiveTabIndex,
                Style = Look.NavTab,
            };
            rb.Checked += (_, _) => ShowPage(idx);
            navStack.Children.Add(rb);
        }
        sidebarBorder.Child = navStack;
        Grid.SetColumn(sidebarBorder, 0);
        body.Children.Add(sidebarBorder);

        // ---- Page 0: Core & Vision ----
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
            qVoice.Click += (_, _) => ShowPage(2);
            quickRow.Children.Add(qSignIn);
            quickRow.Children.Add(qVoice);
            setupBanner.Children.Add(quickRow);
            pageCore.Children.Add(setupBanner.Parent as UIElement);
        }
        var brainCard = Card(L.T("NEURAL CORE // ANTIGRAVITY ACP", "НЕЙРОЯДРО // ANTIGRAVITY ACP"));
        brainCard.Children.Add(brainStatus);
        brainCard.Children.Add(new TextBlock { Text = L.T("Fast planner model", "Швидка модель планування"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        var fastIdx = Math.Max(0, caps.FastModels.ToList().FindIndex(m => m.Id == settings.Model.Model));
        brainCard.Children.Add(Chips("fast-model", caps.FastModels.Select(m => m.Label).ToArray(), fastIdx, i =>
        {
            var chosen = caps.FastModels[i].Id;
            if (settings.Model.Model == chosen) return;
            settings.Model.Model = chosen;
            main.ReloadModel();
        }));
        brainCard.Children.Add(new TextBlock { Text = L.T("Heavy reasoning model (escalation)", "Складна модель (ескалація)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var strongIdx = Math.Max(0, caps.StrongModels.ToList().FindIndex(m => m.Id == settings.Model.Strong));
        brainCard.Children.Add(Chips("strong-model", caps.StrongModels.Select(m => m.Label).ToArray(), strongIdx, i =>
        {
            var chosen = caps.StrongModels[i].Id;
            if (settings.Model.Strong == chosen) return;
            settings.Model.Strong = chosen;
            main.ReloadModel();
        }));
        checkBrain.Click += (_, _) => _ = main.Engine.CheckBrain();
        signInBtn.Click += (_, _) => main.LaunchAgyLogin();
        getAgyBtn.Click += (_, _) => main.OpenAntigravityInstallPage();
        var brainBtns = new WrapPanel();
        brainBtns.Children.Add(checkBrain);
        brainBtns.Children.Add(signInBtn);
        brainBtns.Children.Add(getAgyBtn);
        brainCard.Children.Add(brainBtns);
        brainCard.Children.Add(Note(L.T(
            "Autonomous long-task mode keeps the ACP session alive across multi-stage tasks with automatic quota failover between Gemini and Claude pools.",
            "Автономний режим утримує сесію ACP для складних задач та автоматично перемикається між пулами Gemini і Claude при ліміті квоти.")));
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
        guardCard.Children.Add(mediaPill);
        guardCard.Children.Add(mic);
        guardCard.Children.Add(micPick);
        micPick.SelectionChanged += (_, _) =>
        {
            if (fillingMics || micPick.SelectedItem is not ComboBoxItem { Tag: var tag }) return;
            main.SetMic(tag as string);
        };
        var privacy = new Button { Content = L.T("Windows microphone privacy", "Дозволи мікрофона Windows"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        privacy.Click += (_, _) => Apps.Shell("ms-settings:privacy-microphone");
        guardCard.Children.Add(privacy);
        guardCard.Children.Add(Note(L.T(
            "JARVIS tracks its own spoken output to filter echoes, ducks playback when you speak, and stops mid-sentence on barge-in.",
            "JARVIS фільтрує власну луну з динаміків і миттєво замовкає, коли ви перебиваєте або натискаєте Ctrl+Alt+S.")));
        pageVoice.Children.Add(guardCard.Parent as UIElement);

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
        pageInput.Children.Add(talkCard.Parent as UIElement);

        // ---- Page 3: Memory & Playbooks ----
        var pageMem = new StackPanel();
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

        // ---- Page 4: Appearance (Liquid Glass & Circuit Animations) ----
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

        pages.Add(pageCore);
        pages.Add(pageVoice);
        pages.Add(pageInput);
        pages.Add(pageMem);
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
        ApplyAppearance(settings.UiTransparency, settings.UiAnimations);
        SourceInitialized += (_, _) =>
        {
            lastTranslucent = settings.UiTransparency > 0;
        };
        Activated += (_, _) => RefreshMic();
        if (main.Updater is not null) main.Updater.Changed += onUpdaterChanged;
        Closed += (_, _) =>
        {
            if (main.Updater is not null) main.Updater.Changed -= onUpdaterChanged;
            speech.Detach();
            circuitCanvas.SetAnimationsEnabled(false);
            if (transparencyDirty) { transparencyDirty = false; main.Save(); }
        };
        RefreshMic();
        Refresh();
    }

    private void UpdateTransparencyReadout(int pct)
    {
        transparencyReadout.Text = $"{pct}%  ·  {L.TransparencyLabel(pct)}";
    }

    public void ApplyAppearance(int transparency, bool animations)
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

        var cardBg = Look.CardBrush(clamped);
        var cardRim = Look.CardBorderBrush(clamped);
        for (int i = 0; i < glassCards.Count; i++)
        {
            glassCards[i].Background = cardBg;
            glassCards[i].BorderBrush = cardRim;
        }
        pillBadge.BorderBrush = cardRim;
        var pvAlpha = (byte)Math.Round(0xDC + (clamped / 100.0) * (0x90 - 0xDC));
        previewBox.Background = new SolidColorBrush(Color.FromArgb(pvAlpha, 0x05, 0x0B, 0x15));

        circuitCanvas.SetTransparency(clamped);
        circuitCanvas.SetAnimationsEnabled(animations);

        if (animations)
        {
            var anim = new DoubleAnimation(0.45, 0.95, TimeSpan.FromSeconds(2.6))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            headerReactorRing.BeginAnimation(OpacityProperty, anim);
        }
        else
        {
            headerReactorRing.BeginAnimation(OpacityProperty, null);
            headerReactorRing.Opacity = 0.85;
        }
    }

    private void RefreshMic()
    {
        List<MicDevice> devices = new();
        try { devices = main.MicDevices(); } catch (Exception ex) { Log("mic list", ex); }
        var count = devices.Count;
        fillingMics = true;
        try
        {
            micPick.Items.Clear();
            micPick.Items.Add(new ComboBoxItem { Content = L.T("Windows default", "Системний за замовчуванням"), Tag = null });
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
        inner.Children.Add(new TextBlock
        {
            Text = head,
            FontFamily = Look.Mono,
            FontWeight = FontWeights.Bold,
            FontSize = 11,
            Foreground = Look.Accent,
            Margin = new Thickness(0, 0, 0, 8),
        });
        var border = new Border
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
        var hasAgy = AntigravitySession.Executable() is not null;
        signInBtn.Visibility = hasAgy && !e.BrainReady ? Visibility.Visible : Visibility.Collapsed;
        getAgyBtn.Visibility = !hasAgy ? Visibility.Visible : Visibility.Collapsed;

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
        mediaPill.Text = main.MediaDetected
            ? L.T("Speaker monitor: Active media/audio detected", "Монітор звуку: виявлено медіа/аудіо")
            : L.T("Speaker monitor: Quiet (normal conversation mode)", "Монітор звуку: тиша");
        mediaPill.Foreground = main.MediaDetected ? Look.Warn : Look.Soft;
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
    private readonly Forms.ToolStripMenuItem hint, listenItem, muteOthersItem, stopItem, watchItem, typeItem, problem;
    private readonly Forms.ToolStripMenuItem update = new("") { Visible = false };
    private readonly Forms.ToolStripSeparator updateGap = new() { Visible = false };
    private Action? onUpdate;

    public Tray(Action type, Action toggleListen, Action toggleMuteOthers, Action stopResponse, Action stopWatch, Action settings, Action logs, Action quit)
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
        muteOthersItem = new Forms.ToolStripMenuItem(L.T("Mute other apps (keep JARVIS)", "Приглушити інші програми"), null, (_, _) => toggleMuteOthers());
        menu.Items.Add(muteOthersItem);
        stopItem = new Forms.ToolStripMenuItem(L.T("Stop / silence JARVIS", "Зупинити / замовкнути JARVIS"), null, (_, _) => stopResponse());
        menu.Items.Add(stopItem);
        watchItem = new Forms.ToolStripMenuItem(L.T("Stop watching", "Зупинити спостереження"), null, (_, _) => stopWatch()) { Visible = false };
        menu.Items.Add(watchItem);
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

    public void SetText(string talkName, string? typeCombo, string? muteCombo, string? stopCombo, string? trouble, bool toggleMode = true, bool listening = false, bool standby = false, bool watching = false, bool manualMuteOthers = false)
    {
        hint.Text = toggleMode
            ? (listening ? L.T($"Listening — press {talkName} for standby", $"Слухаю — {talkName} для очікування") : standby ? L.T($"Standby — say \"Hey Jarvis\" or press {talkName}", $"Очікування — «Привіт Джарвіс» або {talkName}") : L.T($"Press {talkName} to start listening", $"Натисніть {talkName}, щоб говорити"))
            : L.T($"Hold {talkName} and speak", $"Утримуйте {talkName} і говоріть");
        listenItem.Text = listening ? L.T("Stop listening (standby)", "Пауза (очікування)") : standby ? L.T("Wake microphone", "Активувати мікрофон") : L.T("Start listening", "Слухати");
        listenItem.Visible = toggleMode;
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
