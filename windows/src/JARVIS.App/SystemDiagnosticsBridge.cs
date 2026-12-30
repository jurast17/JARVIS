using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Fast native Win32 system telemetry &amp; safe diagnostics bridge (zero WMI hangs).
/// Reports real CPU, RAM, battery, disk, network IPs, top processes, and protects critical processes.
/// </summary>
internal static class SystemDiagnosticsBridge
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps);

    private static readonly object CpuGate = new();
    private static ulong prevIdle, prevKernel, prevUser;
    private static double lastCpuPct;

    public static SystemSnapshot TakeSnapshot()
    {
        var cpu = SampleCpuPercent();

        double ramTotal = 0, ramUsed = 0, ramPct = 0;
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            const double gb = 1024.0 * 1024.0 * 1024.0;
            ramTotal = mem.ullTotalPhys / gb;
            ramUsed = (mem.ullTotalPhys - mem.ullAvailPhys) / gb;
            ramPct = mem.dwMemoryLoad;
        }

        int? batPct = null;
        bool? ac = null;
        if (GetSystemPowerStatus(out var sps))
        {
            if (sps.ACLineStatus is 0 or 1) ac = sps.ACLineStatus == 1;
            if (sps.BatteryFlag != 128 && sps.BatteryLifePercent <= 100) batPct = sps.BatteryLifePercent;
        }

        string driveName = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        double diskFree = 0, diskTotal = 0;
        try
        {
            var di = new DriveInfo(driveName);
            if (di.IsReady)
            {
                const double gb = 1024.0 * 1024.0 * 1024.0;
                diskFree = di.AvailableFreeSpace / gb;
                diskTotal = di.TotalSize / gb;
            }
        }
        catch { }

        return new SystemSnapshot(cpu, ramUsed, ramTotal, ramPct, batPct, ac, diskFree, diskTotal, driveName.TrimEnd('\\'), DateTimeOffset.UtcNow);
    }

    private static double SampleCpuPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt)) return lastCpuPct;
        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();
        lock (CpuGate)
        {
            if (prevKernel == 0 && prevUser == 0)
            {
                prevIdle = idle; prevKernel = kernel; prevUser = user;
                return lastCpuPct;
            }
            var dIdle = idle - prevIdle;
            var dTotal = (kernel - prevKernel) + (user - prevUser);
            prevIdle = idle; prevKernel = kernel; prevUser = user;
            if (dTotal > 0)
            {
                var busy = Math.Clamp((double)(dTotal - Math.Min(dIdle, dTotal)) * 100.0 / dTotal, 0, 100);
                lastCpuPct = busy;
            }
            return lastCpuPct;
        }
    }

    public static IReadOnlyList<ProcessMetric> TopProcesses(int max = 8)
    {
        var list = new List<ProcessMetric>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                list.Add(new ProcessMetric(p.Id, p.ProcessName, p.WorkingSet64 / (1024.0 * 1024.0)));
            }
            catch { }
            finally { p.Dispose(); }
        }
        return list.OrderByDescending(x => x.MemoryMb).Take(Math.Clamp(max, 1, 20)).ToList();
    }

    public static (string? TailscaleIp, string? LanIp, IReadOnlyList<string> All) DetectNetworkAddresses()
    {
        var all = new List<string>();
        var adapters = new List<(string Name, string Description, string Ip)>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        var ip = ua.Address.ToString();
                        all.Add(ip);
                        adapters.Add((ni.Name ?? "", ni.Description ?? "", ip));
                    }
                }
            }
        }
        catch { }
        var (ts, lan) = SystemTelemetryRules.SelectPreferredRemoteAddresses(adapters);
        return (ts, lan, all);
    }

    public static Task<string> RunToolAsync(string action, string args, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        var map = JarvisControlBridge.ParseArgs(args);

        switch (act)
        {
            case "status":
            {
                var snap = TakeSnapshot();
                return Task.FromResult(SystemTelemetryRules.FormatDetailedReport(snap, TopProcesses(6)));
            }
            case "processes":
            {
                var top = TopProcesses(12);
                return Task.FromResult("Top processes by RAM:\n" + string.Join("\n", top.Select(p => $"  - {p.Name} (PID {p.Pid}): {p.MemoryMb:0} MB")));
            }
            case "disks":
            {
                var sb = new StringBuilder("Drives:");
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;
                        const double gb = 1024.0 * 1024.0 * 1024.0;
                        sb.Append($"\n  - {d.Name} ({d.DriveType}): {d.AvailableFreeSpace / gb:0.0} GB free / {d.TotalSize / gb:0.0} GB");
                    }
                    catch { }
                }
                return Task.FromResult(sb.ToString());
            }
            case "network":
            {
                var (ts, lan, all) = DetectNetworkAddresses();
                return Task.FromResult($"Network IPv4: LAN={lan ?? "none"} | Tailscale={ts ?? "none"} | All=[{string.Join(", ", all)}]");
            }
            case "battery":
            {
                var s = TakeSnapshot();
                return Task.FromResult(s.BatteryPercent is { } bp
                    ? $"Battery: {bp}% ({(s.OnAcPower == true ? "charging / AC" : "discharging")})"
                    : "No battery detected (desktop / AC power).");
            }
            case "kill_process":
            {
                if (map.TryGetValue("pid", out var pidStr) && int.TryParse(pidStr, out var pid))
                {
                    if (pid == Environment.ProcessId) throw new Miss("Cannot terminate JARVIS itself.");
                    using var p = Process.GetProcessById(pid);
                    if (SystemTelemetryRules.IsCriticalProcess(p.ProcessName))
                        throw new Miss($"Refusing to terminate critical process '{p.ProcessName}'.");
                    var nm = p.ProcessName;
                    p.Kill();
                    return Task.FromResult($"Terminated process '{nm}' (PID {pid}).");
                }
                var name = map.TryGetValue("name", out var n) ? n.Trim() : args.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(name)) throw new Miss("Provide name=... or pid=...");
                if (SystemTelemetryRules.IsCriticalProcess(name))
                    throw new Miss($"Refusing to terminate critical process '{name}'.");
                var bare = Path.GetFileNameWithoutExtension(name);
                var matches = Process.GetProcessesByName(bare);
                if (matches.Length == 0) return Task.FromResult($"No running process named '{bare}'.");
                int killed = 0;
                foreach (var p in matches)
                {
                    try { p.Kill(); killed++; } catch { }
                    finally { p.Dispose(); }
                }
                return Task.FromResult($"Terminated {killed} instance(s) of '{bare}'.");
            }
            default:
                throw new Miss($"Unknown system action '{act}'. Use status, processes, disks, network, battery, or kill_process.");
        }
    }
}
