using Microsoft.Win32;

namespace JARVIS.App;

/// <summary>
/// Manages per-user Windows auto-start (HKCU Run key, no administrator privileges required).
/// Launches JARVIS quietly in the system tray with <c>--autostart</c>.
/// </summary>
internal static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "JARVIS";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            var val = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(val)) return false;
            var exe = Environment.ProcessPath;
            return string.IsNullOrEmpty(exe) || val.Contains(exe, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e)
        {
            Native.Log("startup read", e);
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return false;
                key.SetValue(ValueName, $"\"{exe}\" --autostart", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception e)
        {
            Native.Log("startup write", e);
            return false;
        }
    }
}
