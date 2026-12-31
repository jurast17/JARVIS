using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Checks GitHub for a newer JARVIS at start and once a day while the setting is on. Update downloads the zip for this
/// processor, unpacks it under %LOCALAPPDATA%\JARVIS\update, starts Update.cmd and quits; the helper swaps the files
/// and starts JARVIS again. When anything fails, the releases page opens instead.
/// </summary>
internal sealed class Updater : IDisposable
{
    private readonly Settings settings;
    private readonly Dispatcher ui;
    private readonly Tray? tray;
    private readonly Action quit;
    private DispatcherTimer? timer;
    private DateTime lastCheck = DateTime.MinValue;

    public static string Current { get; } =
        typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(Updater).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public static string Folder => Path.Combine(Settings.LocalFolder, "update");

    public Release? Available { get; private set; }
    public bool Working { get; private set; }
    public bool Checking { get; private set; }
    public string? LastCheckNote { get; private set; }
    public event Action? Changed;

    public Updater(Settings settings, Dispatcher ui, Tray? tray, Action quit)
    {
        this.settings = settings; this.ui = ui; this.tray = tray; this.quit = quit;
    }

    public void Start()
    {
        _ = Check();
        // Hourly ticks, so a PC that slept through the 24 hours still checks soon after it wakes.
        timer = new DispatcherTimer(TimeSpan.FromHours(1), DispatcherPriority.Background, (_, _) =>
        {
            if (DateTime.UtcNow - lastCheck >= Updates.Interval) _ = Check();
        }, ui);
        timer.Start();
        // What an earlier update left behind. Update.cmd stays: it is small and written again each time.
        _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ =>
        {
            try { if (Directory.Exists(Path.Combine(Folder, "staging"))) Directory.Delete(Path.Combine(Folder, "staging"), true); }
            catch (Exception e) { AppLog.Info("update", "could not clear the old staging folder: " + e.Message); }
        }, TaskScheduler.Default);
    }

    public bool Enabled
    {
        get => settings.CheckUpdates;
        set
        {
            settings.CheckUpdates = value;
            settings.Save();
            if (value) _ = Check(); else Show(null);
        }
    }

    public async Task Check()
    {
        if (!settings.CheckUpdates) return;
        lastCheck = DateTime.UtcNow;
        var release = await Updates.FetchAsync();
        if (release is null || !settings.CheckUpdates) return;
        Show(Updates.Newer(release, Current));
    }

    public async Task CheckNowAsync()
    {
        if (Checking || Working) return;
        Checking = true;
        LastCheckNote = null;
        Changed?.Invoke();
        try
        {
            lastCheck = DateTime.UtcNow;
            var release = await Updates.FetchAsync();
            if (release is null)
            {
                LastCheckNote = L.T("Could not reach GitHub. Check your internet connection.", "Не вдалося підключитися до GitHub.");
                return;
            }
            var newer = Updates.Newer(release, Current);
            if (newer is null)
            {
                LastCheckNote = L.T($"You are on the latest version (v{Current}).", $"У вас остання версія (v{Current}).");
            }
            Show(newer);
        }
        finally
        {
            Checking = false;
            Changed?.Invoke();
        }
    }

    private void Show(Release? r)
    {
        Available = r;
        tray?.ShowUpdate(r is null ? null : L.T($"Update available: {r.Tag}", $"Доступне оновлення: {r.Tag}"), () => ui.BeginInvoke(() => _ = Update()));
        Changed?.Invoke();
    }

    public async Task Update()
    {
        if (Working || Available is not { } release) return;
        Working = true; Changed?.Invoke();
        try
        {
            var asset = Updates.AssetFor(release, RuntimeInformation.ProcessArchitecture) ?? throw new InvalidOperationException("No download for this processor.");
            var target = AppContext.BaseDirectory.TrimEnd('\\', '/');
            if (!UpdateStage.SafePath(target) || !UpdateStage.SafePath(Folder)) throw new InvalidOperationException("This folder cannot be updated in place.");
            Probe(target);
            var staging = await UpdateStage.StageAsync(asset, Folder);
            var source = UpdateStage.ResolveHelperSource(staging, target);
            if (!File.Exists(source)) throw new FileNotFoundException("Update.cmd is missing in both staging and app folder.");
            // The helper runs from the update folder, because it overwrites the app folder.
            var helper = Path.Combine(Folder, UpdateStage.Helper);
            File.Copy(source, helper, true);
            TerminateOtherSessionInstances(target);
            var args = UpdateStage.HelperArguments(helper, Environment.ProcessId, staging, target);
            AppLog.Info("update", $"{Current} to {release.Tag}: starting the swap");
            Process.Start(new ProcessStartInfo("cmd.exe", args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Folder });
            quit();
        }
        catch (Exception e)
        {
            Log("update", e);
            Working = false; Changed?.Invoke();
            Apps.Shell(release.Page.StartsWith("https://github.com/" + Updates.Repository + "/", StringComparison.Ordinal) ? release.Page : Updates.ReleasesPage);
        }
    }

    /// <summary>Terminates stray JARVIS instances in other Windows sessions (e.g. Child Session Seat 1) so files are not locked during the swap.</summary>
    private static void TerminateOtherSessionInstances(string targetDir)
    {
        int currentSessionId;
        using (var self = Process.GetCurrentProcess()) currentSessionId = self.SessionId;
        var expectedExe = Path.GetFullPath(Path.Combine(targetDir, UpdateStage.Exe));

        foreach (var p in Process.GetProcessesByName("JARVIS"))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                string? exePath = null;
                try { exePath = p.MainModule?.FileName; } catch (Exception) { }
                var sameInstall = exePath is not null
                    && string.Equals(Path.GetFullPath(exePath), expectedExe, StringComparison.OrdinalIgnoreCase);
                var otherSessionUnknownPath = exePath is null && p.SessionId != currentSessionId;
                if (!sameInstall && !otherSessionUnknownPath) continue;

                AppLog.Info("update", $"terminating stray JARVIS pid={p.Id} session={p.SessionId} before swap");
                p.Kill(entireProcessTree: false);
                p.WaitForExit(3000);
            }
            catch (Exception e)
            {
                AppLog.Info("update", $"could not terminate stray JARVIS pid={p.Id}: {e.Message}");
            }
            finally
            {
                p.Dispose();
            }
        }
    }

    /// <summary>Throws when the app folder is read-only for this user, such as under Program Files.</summary>
    private static void Probe(string folder)
    {
        var probe = Path.Combine(folder, $".jarvis-write-{Environment.ProcessId}");
        File.WriteAllText(probe, "");
        File.Delete(probe);
    }

    public void Dispose() => timer?.Stop();
}

/// <summary>The Updates card in settings: the version, the update when there is one, and the daily check switch.</summary>
internal static class UpdateCard
{
    public static UIElement Build(Updater? updater)
    {
        var inner = new StackPanel();
        inner.Children.Add(new TextBlock { Text = "Updates", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 8) });
        var state = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var update = new Button { Content = "Update", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Accent };
        var check = new CheckBox { Content = "Check for updates once a day", Foreground = Look.Ink, Margin = new Thickness(0, 10, 0, 0), IsChecked = updater?.Enabled ?? false, IsEnabled = updater is not null };
        inner.Children.Add(state); inner.Children.Add(update); inner.Children.Add(check);
        inner.Children.Add(SettingsWindow.Note("JARVIS asks GitHub for the newest version. Nothing about you or this PC is sent."));
        void Refresh()
        {
            var r = updater?.Available;
            state.Text = r is null ? $"JARVIS {Updater.Current}." : updater!.Working ? $"Downloading {r.Tag}. JARVIS restarts when it is ready." : $"Update available: {r.Tag}. You have {Updater.Current}.";
            state.Foreground = r is null ? Look.Soft : Look.Good;
            update.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
            update.IsEnabled = updater?.Working != true;
        }
        update.Click += (_, _) => { if (updater is not null) _ = updater.Update(); };
        check.Checked += (_, _) => { if (updater is not null) updater.Enabled = true; };
        check.Unchecked += (_, _) => { if (updater is not null) updater.Enabled = false; };
        var card = new Border { Background = Look.Card, BorderBrush = Look.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 14), Margin = new Thickness(0, 12, 0, 0), Child = inner };
        Action changed = () => card.Dispatcher.BeginInvoke(Refresh);
        card.Loaded += (_, _) => { if (updater is not null) updater.Changed += changed; Refresh(); };
        card.Unloaded += (_, _) => { if (updater is not null) updater.Changed -= changed; };
        Refresh();
        return card;
    }
}
