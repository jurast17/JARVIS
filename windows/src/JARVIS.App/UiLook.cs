using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using static JARVIS.App.Native;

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

          <!-- Rounded liquid-glass TextBox with genuine visible watermark placeholder overlay (Tag -> placeholder) -->
          <Style x:Key="GlassInput" TargetType="TextBox">
            <Setter Property="Foreground" Value="#FFFFFF"/>
            <Setter Property="Background" Value="#A8050C18"/>
            <Setter Property="BorderBrush" Value="#99265A82"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="CaretBrush" Value="#FF1AEBFF"/>
            <Setter Property="SelectionBrush" Value="#5500E5FF"/>
            <Setter Property="Padding" Value="9,6"/>
            <Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="TextBox">
                  <Border x:Name="b" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="7" Padding="{TemplateBinding Padding}">
                    <Grid>
                      <ScrollViewer x:Name="PART_ContentHost" Focusable="False" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="{TemplateBinding VerticalScrollBarVisibility}"/>
                      <TextBlock x:Name="PART_Watermark" Text="{TemplateBinding Tag}" Foreground="#82A8C4" FontFamily="{TemplateBinding FontFamily}" FontSize="{TemplateBinding FontSize}" IsHitTestVisible="False" VerticalAlignment="Center" Margin="2,0,0,0" TextTrimming="CharacterEllipsis" Visibility="Collapsed"/>
                    </Grid>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="Text" Value="">
                      <Setter TargetName="PART_Watermark" Property="Visibility" Value="Visible"/>
                    </Trigger>
                    <Trigger Property="AcceptsReturn" Value="True">
                      <Setter TargetName="PART_Watermark" Property="VerticalAlignment" Value="Top"/>
                      <Setter TargetName="PART_Watermark" Property="TextWrapping" Value="Wrap"/>
                      <Setter TargetName="PART_Watermark" Property="Margin" Value="2,1,0,0"/>
                    </Trigger>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="b" Property="BorderBrush" Value="#CC48B8E8"/>
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#CC071525"/>
                      <Setter TargetName="b" Property="BorderBrush" Value="#FF00E5FF"/>
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter Property="Opacity" Value="0.5"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <!-- Rounded liquid-glass PasswordBox -->
          <Style x:Key="GlassPassword" TargetType="PasswordBox">
            <Setter Property="Foreground" Value="#FFFFFF"/>
            <Setter Property="Background" Value="#A8050C18"/>
            <Setter Property="BorderBrush" Value="#99265A82"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="CaretBrush" Value="#FF1AEBFF"/>
            <Setter Property="SelectionBrush" Value="#5500E5FF"/>
            <Setter Property="Padding" Value="9,6"/>
            <Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="PasswordBox">
                  <Border x:Name="b" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="7" Padding="{TemplateBinding Padding}">
                    <ScrollViewer x:Name="PART_ContentHost" Focusable="False" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Hidden"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="b" Property="BorderBrush" Value="#CC48B8E8"/>
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="b" Property="Background" Value="#CC071525"/>
                      <Setter TargetName="b" Property="BorderBrush" Value="#FF00E5FF"/>
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter Property="Opacity" Value="0.5"/>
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
                  <Border x:Name="b" Background="#CC0B1D30" BorderBrush="#882E6491" BorderThickness="1" CornerRadius="7" Padding="11,5">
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

    /// <summary>
    /// Creates a rounded obsidian liquid-glass <see cref="TextBox"/> that renders a crisp visible watermark
    /// placeholder overlay when empty (via the <c>GlassInput</c> ControlTemplate, with a <see cref="VisualBrush"/> fallback).
    /// </summary>
    public static TextBox GlassTextBox(string placeholder, bool multiLine = false, double minHeight = 0, bool monospace = false)
    {
        var tb = new TextBox
        {
            Foreground = Ink,
            Background = Frozen(Color.FromArgb(0xA8, 0x05, 0x0C, 0x18)),
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            CaretBrush = Accent,
            FontFamily = monospace ? Mono : Font,
            FontSize = monospace ? 11 : 12,
            Padding = new Thickness(9, 6, 9, 6),
            Tag = placeholder ?? "",
            ToolTip = string.IsNullOrEmpty(placeholder) ? null : placeholder,
            AcceptsReturn = multiLine,
            TextWrapping = multiLine ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiLine ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            VerticalContentAlignment = multiLine ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        if (minHeight > 0) tb.MinHeight = minHeight;

        if (GlassInput is { } style)
        {
            tb.Style = style;
        }
        else if (!string.IsNullOrEmpty(placeholder))
        {
            // Fallback VisualBrush watermark if styles failed to parse.
            var normalBg = tb.Background;
            var wmBlock = new TextBlock
            {
                Text = placeholder,
                Foreground = Frozen(Color.FromRgb(0x82, 0xA8, 0xC4)),
                FontFamily = tb.FontFamily,
                FontSize = tb.FontSize,
                Margin = new Thickness(10, 6, 6, 6),
            };
            var wmBrush = new VisualBrush(wmBlock)
            {
                AlignmentX = AlignmentX.Left,
                AlignmentY = multiLine ? AlignmentY.Top : AlignmentY.Center,
                Stretch = Stretch.None,
            };
            void SyncWm() => tb.Background = string.IsNullOrEmpty(tb.Text) ? wmBrush : normalBg;
            tb.TextChanged += (_, _) => SyncWm();
            SyncWm();
        }
        return tb;
    }

    /// <summary>Creates a rounded obsidian liquid-glass <see cref="PasswordBox"/>.</summary>
    public static PasswordBox GlassPasswordBox(double width = 0)
    {
        var pb = new PasswordBox
        {
            Foreground = Ink,
            Background = Frozen(Color.FromArgb(0xA8, 0x05, 0x0C, 0x18)),
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            CaretBrush = Accent,
            Padding = new Thickness(9, 6, 9, 6),
        };
        if (width > 0) pb.Width = width;
        if (GlassPassword is { } style) pb.Style = style;
        return pb;
    }

    /// <summary>Creates a crisp rounded status pill badge (e.g. READY / WARN / RISK / BG: 2).</summary>
    public static Border StatusPill(string text, Brush foreground, Color bgTint, Color rimColor) => new()
    {
        Background = Frozen(bgTint),
        BorderBrush = Frozen(rimColor),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 2, 8, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontFamily = Mono,
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    public static Style? Chip => Styles()?["Chip"] as Style;
    public static Style? NavTab => Styles()?["NavTab"] as Style;
    public static Style? GlassSlider => Styles()?["GlassSlider"] as Style;
    public static Style? GlassInput => Styles()?["GlassInput"] as Style;
    public static Style? GlassPassword => Styles()?["GlassPassword"] as Style;
    public static Style? WinBtn => Styles()?["WinBtn"] as Style;
    public static Style? WinCloseBtn => Styles()?["WinCloseBtn"] as Style;
}
