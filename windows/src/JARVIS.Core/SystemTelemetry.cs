using System.Text;

namespace JARVIS.Core;

public sealed record SystemSnapshot(
    double CpuPercent,
    double RamUsedGb,
    double RamTotalGb,
    double RamPercent,
    int? BatteryPercent,
    bool? OnAcPower,
    double DiskFreeGb,
    double DiskTotalGb,
    string SystemDrive,
    DateTimeOffset CapturedUtc);

public sealed record ProcessMetric(int Pid, string Name, double MemoryMb);

/// <summary>
/// Pure telemetry formatting, critical-process protection, and LAN/Tailscale IP selection rules.
/// </summary>
public static class SystemTelemetryRules
{
    private static readonly HashSet<string> CriticalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "memory compression", "secure system",
        "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
        "svchost", "dwm", "explorer", "fontdrvhost", "spoolsv", "sihost",
        "taskhostw", "ctfmon", "jarvis",
    };

    public static bool IsCriticalProcess(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var bare = Path.GetFileNameWithoutExtension(name.Trim());
        return bare.Length == 0 || CriticalProcesses.Contains(bare);
    }

    public static string FormatCompactHudBar(SystemSnapshot s)
    {
        var bat = s.BatteryPercent is { } bp
            ? $" · BAT {bp}%{(s.OnAcPower == true ? "⚡" : "")}"
            : "";
        return $"CPU {s.CpuPercent:0}% · RAM {s.RamPercent:0}% ({s.RamUsedGb:0.0}/{s.RamTotalGb:0.0} GB){bat}";
    }

    public static string FormatDetailedReport(SystemSnapshot s, IReadOnlyList<ProcessMetric> topProcs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("System Telemetry:");
        sb.AppendLine($"  CPU: {s.CpuPercent:0.0}%");
        sb.AppendLine($"  RAM: {s.RamUsedGb:0.0} / {s.RamTotalGb:0.0} GB ({s.RamPercent:0.0}%)");
        if (s.BatteryPercent is { } bp)
            sb.AppendLine($"  Battery: {bp}% ({(s.OnAcPower == true ? "charging / AC" : "on battery")})");
        else
            sb.AppendLine("  Power: Desktop / AC");
        sb.AppendLine($"  Disk ({s.SystemDrive}): {s.DiskFreeGb:0.0} GB free of {s.DiskTotalGb:0.0} GB");
        if (topProcs.Count > 0)
        {
            sb.AppendLine("  Top RAM processes:");
            foreach (var p in topProcs.Take(6))
                sb.AppendLine($"    - {p.Name} (PID {p.Pid}): {p.MemoryMb:0} MB");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Selects preferred remote IPv4 addresses: Tailscale (100.64.0.0/10) and RFC1918 LAN.
    /// Excludes loopback (127.*) and link-local APIPA (169.254.*).
    /// </summary>
    public static (string? TailscaleIp, string? LanIp) SelectPreferredRemoteAddresses(IEnumerable<string> ipv4Addresses)
    {
        string? tailscale = null;
        string? lan = null;
        foreach (var raw in ipv4Addresses)
        {
            var ip = (raw ?? "").Trim();
            var parts = ip.Split('.');
            if (parts.Length != 4) continue;
            if (!int.TryParse(parts[0], out var a) || !int.TryParse(parts[1], out var b)) continue;
            if (a == 127 || (a == 169 && b == 254) || a == 0) continue;

            if (a == 100 && b is >= 64 and <= 127)
                tailscale ??= ip;
            else if (a == 192 && b == 168)
                lan ??= ip;
            else if (a == 10)
                lan ??= ip;
            else if (a == 172 && b is >= 16 and <= 31)
                lan ??= ip;
        }
        return (tailscale, lan);
    }
}
