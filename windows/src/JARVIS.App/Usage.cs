using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Anonymous usage data for the Windows app: what it sends and when (the twin of Usage.swift). The rules and the allowlist
/// live in JARVIS.Core/Analytics.cs. Every call returns at once and never throws. Nothing here reads what the owner said,
/// typed or saw.
/// </summary>
internal static class Usage
{
    public static string Folder => Path.Combine(Settings.LocalFolder, "analytics");
    private static string Running => Path.Combine(Folder, "running");
    private static AnalyticsRecorder? recorder;
    private static Snapshot? last;
    private static bool micReported;

    /// <summary>JARVIS_NO_ANALYTICS or DO_NOT_TRACK is set, so the switch has no effect.</summary>
    public static bool BlockedByEnvironment => !Analytics.Allowed(true);

    public static string Version => typeof(Usage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(Usage).Assembly.GetName().Version?.ToString(3) ?? "dev";

    /// <summary>A build can set its own key with the MSBuild property JarvisPostHogKey. Otherwise the one constant in Core.</summary>
    private static string Key => typeof(Usage).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "JarvisPostHogKey" && !string.IsNullOrWhiteSpace(a.Value))?.Value ?? Analytics.ProjectKey;

    private sealed record Snapshot(bool Asks, string Hotkey, string TypeHotkey, string Speech, string Engine, bool Mic, string Model);
    private static Snapshot Take(Settings s) => new(s.Asks, s.Hotkey, s.TypeHotkey, s.Speech, s.Engine, s.MicDevice is not null, Provider(s));
    private static string Provider(Settings s) => s.Model.Kind.ToString().ToLowerInvariant();

    public static void Start(Settings settings)
    {
        Try(() =>
        {
            recorder = new AnalyticsRecorder(Folder, "windows", Version, settings.Analytics, Key);
            last = Take(settings);
            if (!recorder.IsEnabled) return;
            // A crash the handlers could not see (a native one) leaves this file behind.
            if (File.Exists(Running)) recorder.Track("jarvis_error", P(("error_type", "unclean_exit"), ("source", "unclean_exit"), ("fatal", true)));
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Running, "");
            var arch = RuntimeInformation.OSArchitecture switch { Architecture.Arm64 => "arm64", Architecture.X86 => "x86", _ => "x64" };
            var os = Environment.OSVersion.Version;
            recorder.Track("jarvis_app_started", P(("os", "windows"), ("os_version", $"{os.Major}.{os.Minor}.{os.Build}"), ("arch", arch),
                ("engine", settings.Engine), ("ai_provider", Provider(settings)), ("language", System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)));
            recorder.DailyActive();
            recorder.Start();
        });
    }

    public static void Finish()
    {
        Try(() =>
        {
            if (File.Exists(Running)) File.Delete(Running);
            recorder?.Finish();
        });
    }

    /// <summary>The settings switch. Off drops the queue and sends nothing more.</summary>
    public static void SetOptedIn(Settings settings, bool on)
    {
        settings.Analytics = on;
        Try(() => recorder?.SetOptedIn(on));
        settings.Save();
        if (on) Track("jarvis_settings_changed", P(("setting", "analytics"), ("value", "on")));
    }

    /// <summary>Called from Settings.Save: names what changed, with the new value for choices. Never a device id.</summary>
    public static void Saved(Settings s)
    {
        if (last is null) return;
        var now = Take(s);
        void Changed(bool differs, string setting, string value) { if (differs) Track("jarvis_settings_changed", P(("setting", setting), ("value", value))); }
        Changed(now.Asks != last.Asks, "asks", now.Asks ? "ask" : "never");
        Changed(now.Hotkey != last.Hotkey, "talk_key", now.Hotkey);
        Changed(now.TypeHotkey != last.TypeHotkey, "type_hotkey", now.TypeHotkey);
        Changed(now.Speech != last.Speech, "whisper_model", now.Speech);
        Changed(now.Engine != last.Engine, "engine", now.Engine);
        Changed(now.Mic != last.Mic, "microphone", now.Mic ? "chosen" : "default");
        Changed(now.Model != last.Model, "ai_provider", now.Model);
        last = now;
    }

    public static void Task(bool failed, bool stopped, int steps, double totalMs, double? firstMs, string errorKind, string lane)
    {
        var p = P(("outcome", failed ? "failed" : stopped ? "cancelled" : "finished"), ("steps", steps), ("total_ms", (int)totalMs), ("lane", Analytics.Lane(lane)));
        if (firstMs is { } f) p["first_response_ms"] = (int)f;
        if (failed && errorKind.Length > 0) p["error_kind"] = errorKind;
        Track("jarvis_task", p);
    }

    public static void Setup(string step, string status, string? kind = null, double? seconds = null)
    {
        var p = P(("step", step), ("status", status));
        if (kind is not null) p["error_kind"] = kind;
        if (seconds is { } s) p["seconds"] = (int)Math.Round(s);
        Track("jarvis_setup_step", p);
    }

    /// <summary>The microphone opened or not, once per run.</summary>
    public static void Mic(bool ok)
    {
        if (micReported) return;
        micReported = true;
        Setup("mic", ok ? "done" : "failed", ok ? null : "unavailable");
    }

    public static void Speech(SpeechEngine engine, double? installSeconds = null, double? loadMs = null)
    {
        var p = P(("engine", engine == SpeechEngine.Parakeet ? "parakeet" : "whisper"));
        if (installSeconds is { } i) p["install_seconds"] = (int)Math.Round(i);
        if (loadMs is { } l) p["load_ms"] = (int)l;
        Track("jarvis_speech_engine", p);
    }

    /// <summary>The exception's type and its top frames (type and method names only). Never its message. Fatal ones are written to disk at once.</summary>
    public static void Error(Exception e, string source, bool fatal)
    {
        Try(() =>
        {
            var frames = new StackTrace(e, false).GetFrames()
                .Select(f => f.GetMethod() is { } m ? $"{m.DeclaringType?.FullName}.{m.Name}" : "")
                .Where(s => s.Length > 1);
            var p = P(("error_type", e.GetType().FullName ?? e.GetType().Name), ("frames", Analytics.Frames(frames)), ("source", source), ("fatal", fatal));
            if (fatal) recorder?.RecordNow("jarvis_error", p); else recorder?.Track("jarvis_error", p);
        });
    }

    private static void Track(string ev, Dictionary<string, object?> p) => Try(() => recorder?.Track(ev, p));

    private static Dictionary<string, object?> P(params (string Key, object? Value)[] items) => items.ToDictionary(i => i.Key, i => i.Value);

    private static void Try(Action a)
    {
        try { a(); } catch (Exception e) { Native.Log("usage", e); }
    }

    // ---- the window ----------------------------------------------------------------------------------------------

    /// <summary>The first-launch line in the welcome window. No dialog.</summary>
    public static UIElement Notice(bool welcome) =>
        welcome && (recorder?.IsEnabled ?? false) ? SettingsWindow.Note(Analytics.Notice) : new FrameworkElement { Visibility = Visibility.Collapsed };

    /// <summary>The settings card: on or off, one plain line, and a link to the README.</summary>
    public static UIElement Card(Main main)
    {
        var inner = new StackPanel();
        inner.Children.Add(new TextBlock { Text = Analytics.ToggleTitle, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 8) });
        var blocked = BlockedByEnvironment;
        var chips = SettingsWindow.Chips("analytics", new[] { "On", "Off" }, main.Settings.Analytics && !blocked ? 0 : 1, i => SetOptedIn(main.Settings, i == 0));
        chips.IsEnabled = !blocked;
        inner.Children.Add(chips);
        inner.Children.Add(SettingsWindow.Note(blocked ? "Off: JARVIS_NO_ANALYTICS or DO_NOT_TRACK is set." : Analytics.ToggleNote));
        var link = new TextBlock { Margin = new Thickness(0, 6, 0, 0) };
        var h = new Hyperlink(new Run("What is sent")) { Foreground = Look.Accent };
        h.Click += (_, _) => Apps.Shell(Analytics.PrivacyLink);
        link.Inlines.Add(h);
        inner.Children.Add(link);
        return new Border { Background = Look.Card, BorderBrush = Look.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 14), Margin = new Thickness(0, 12, 0, 0), Child = inner };
    }
}
