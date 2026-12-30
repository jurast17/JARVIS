using System.Text;

namespace JARVIS.Core;

public enum SeatBackendMode
{
    Off,
    BackgroundWindow,
    ChildSessionAuto,
}

public sealed record SeatWindowInfo(long Hwnd, string Title, string Exe, int Width, int Height);

public sealed record SeatStatusSnapshot(
    bool Enabled,
    SeatBackendMode Mode,
    bool ChildSessionsSupported,
    bool ChildSessionsEnabled,
    bool ChildSeatConnected,
    uint ChildSessionId,
    bool PipVisible,
    string StatusText,
    IReadOnlyList<string> ActiveBackgroundWindows);

/// <summary>
/// Pure protocol, edition detection, mode resolution, key mapping, and status formatting
/// for Stark Multi-Seat Hybrid (Tier 1 background window driver + Tier 2 Windows Child Session seat).
/// </summary>
public static class MultiSeatProtocol
{
    public const string ModeAuto = "auto";
    public const string ModeBackground = "background";
    public const string ModeChild = "child";

    private static readonly string[] SupportedEditionPrefixes =
    {
        "Professional",
        "Enterprise",
        "Education",
        "IoTEnterprise",
        "Server",
        "Workstation",
    };

    /// <summary>
    /// Returns true for Windows editions that support local RDP Child Sessions
    /// (Pro, Enterprise, Education, IoT Enterprise, Server, Workstation).
    /// Returns false for Home / Core / CoreSingleLanguage / unknown.
    /// </summary>
    public static bool IsProOrEnterpriseEdition(string? editionId)
    {
        if (string.IsNullOrWhiteSpace(editionId)) return false;
        var e = editionId.Trim();
        if (e.Equals("Core", StringComparison.OrdinalIgnoreCase)
            || e.StartsWith("Core", StringComparison.OrdinalIgnoreCase)
            || e.Equals("Home", StringComparison.OrdinalIgnoreCase)
            || e.StartsWith("Home", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (var prefix in SupportedEditionPrefixes)
        {
            if (e.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string NormalizeMode(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        return s switch
        {
            "background" or "bg" or "uia" or "window" or "tier1" => ModeBackground,
            "child" or "seat" or "rdp" or "tier2" => ModeChild,
            _ => ModeAuto,
        };
    }

    public static SeatBackendMode ResolveBackend(bool enabled, string? rawMode, bool childSupported)
    {
        if (!enabled) return SeatBackendMode.Off;
        var mode = NormalizeMode(rawMode);
        if (mode == ModeBackground || !childSupported)
            return SeatBackendMode.BackgroundWindow;
        return SeatBackendMode.ChildSessionAuto;
    }

    public static ushort ParseKeyNameToVirtualKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return 0;
        var k = key.Trim().ToLowerInvariant();
        switch (k)
        {
            case "enter":
            case "return":
                return 0x0D;
            case "tab":
                return 0x09;
            case "esc":
            case "escape":
                return 0x1B;
            case "backspace":
            case "back":
                return 0x08;
            case "space":
            case "spacebar":
                return 0x20;
            case "delete":
            case "del":
                return 0x2E;
            case "insert":
            case "ins":
                return 0x2D;
            case "home":
                return 0x24;
            case "end":
                return 0x23;
            case "pageup":
            case "pgup":
                return 0x21;
            case "pagedown":
            case "pgdn":
                return 0x22;
            case "left":
                return 0x25;
            case "up":
                return 0x26;
            case "right":
                return 0x27;
            case "down":
                return 0x28;
        }

        if (k.Length == 1)
        {
            var ch = k[0];
            if (ch >= 'a' && ch <= 'z') return (ushort)(ch - 'a' + 0x41);
            if (ch >= '0' && ch <= '9') return (ushort)(ch - '0' + 0x30);
        }

        if (k.StartsWith('f') && k.Length is 2 or 3 && int.TryParse(k[1..], out var fn) && fn >= 1 && fn <= 12)
            return (ushort)(0x6F + fn);

        return 0;
    }

    public static string BuildStatusSummary(SeatStatusSnapshot snap, bool uk)
    {
        if (!snap.Enabled)
        {
            return uk
                ? "Stark Multi-Seat вимкнено. Увімкніть його у Вкладці 01 «Ядро та зір» або командою: apptool jarvis set \"multi_seat=on\"."
                : "Stark Multi-Seat is off. Enable it in Tab 01 Core & Vision or run: apptool jarvis set \"multi_seat=on\".";
        }

        var sb = new StringBuilder();
        var modeLabel = snap.Mode switch
        {
            SeatBackendMode.ChildSessionAuto => uk ? "Гібрид (Seat 1 + фонові вікна)" : "Hybrid (Seat 1 + background windows)",
            SeatBackendMode.BackgroundWindow => uk ? "Тільки фонові вікна (Tier 1 UIA)" : "Background Windows only (Tier 1 UIA)",
            _ => uk ? "Вимкнено" : "Off",
        };
        sb.Append(uk ? $"Stark Multi-Seat: увімкнено · {modeLabel}" : $"Stark Multi-Seat: active · {modeLabel}");

        if (snap.ChildSessionsSupported)
        {
            if (snap.ChildSeatConnected)
            {
                var idPart = snap.ChildSessionId > 0 ? $" (ID {snap.ChildSessionId})" : "";
                var pipPart = snap.PipVisible
                    ? (uk ? "PiP видимий" : "PiP visible")
                    : (uk ? "PiP схований" : "PiP hidden");
                sb.Append(uk
                    ? $" · Seat 1 підключено{idPart}, {pipPart}."
                    : $" · Seat 1 connected{idPart}, {pipPart}.");
            }
            else if (snap.ChildSessionsEnabled)
            {
                sb.Append(uk
                    ? " · Child Sessions увімкнено (Seat 1 зупинено)."
                    : " · Child Sessions enabled (Seat 1 stopped).");
            }
            else
            {
                sb.Append(uk
                    ? " · Child Sessions ще не активовано (потрібна одноразова дія адміна в налаштуваннях)."
                    : " · Child Sessions not activated yet (one-time admin button in Settings).");
            }
        }
        else
        {
            sb.Append(uk
                ? " · Windows Home/Core: доступний лише Tier 1 (фонові вікна без курсора)."
                : " · Windows Home/Core: Tier 1 background windows available (no Child Session).");
        }

        if (!string.IsNullOrWhiteSpace(snap.StatusText))
            sb.Append($" [{snap.StatusText}]");

        if (snap.ActiveBackgroundWindows.Count > 0)
            sb.Append(uk
                ? $" Фонові вікна: {snap.ActiveBackgroundWindows.Count}."
                : $" Background windows: {snap.ActiveBackgroundWindows.Count}.");

        return sb.ToString();
    }
}
