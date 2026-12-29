using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Native Track 7 Games &amp; Real-Time Control Bridge:
/// Relative 3D camera mouse look, frame-paced validated combo/macro sequencer with automatic key release,
/// repeat key taps, zero-latency local Win32 pixel sampler/waiter, and persistent per-game macro library.
/// </summary>
internal static class GameBridge
{
    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hwnd, nint hdc);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(nint hdc, int x, int y);

    public static Task<string> RunAsync(string action, string args, Front front, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();
        return act switch
        {
            "presets" => Task.FromResult("Game Actions: presets, game_info, look, mhold, combo, repeat_key, sample_pixel, wait_pixel, save_macro, run_macro, list_macros, delete_macro\nHold mouse (3D crosshair-safe, no warp): mhold \"button=left ms=3500\"\nCombo syntax: tap:e;hold:w:500;down:shift;wait:100;up:shift;mclick:left;mhold:left:3500;look:240,-10,180"),
            "game_info" => Task.FromResult(RunGameInfo(front)),
            "look" => RunLookAsync(args, ct),
            "mhold" => RunHoldMouseAsync(args, front, ct),
            "combo" => RunComboAsync(args, ct),
            "repeat_key" => RunRepeatKeyAsync(args, ct),
            "sample_pixel" => Task.FromResult(RunSamplePixel(args, front)),
            "wait_pixel" => RunWaitPixelAsync(args, front, ct),
            "save_macro" => Task.FromResult(RunSaveMacro(args, front)),
            "run_macro" => RunSavedMacroAsync(args, ct),
            "list_macros" => Task.FromResult(RunListMacros()),
            "delete_macro" => Task.FromResult(RunDeleteMacro(args)),
            _ => throw new Miss($"Unknown game action '{act}'."),
        };
    }

    private static string RunGameInfo(Front front)
    {
        var rect = Native.Rect(front.Hwnd);
        var macros = GameMacroStore.List();
        return $"Game window: \"{front.Title}\" ({System.IO.Path.GetFileName(front.Exe)}) | Rect: {rect.Right - rect.Left}x{rect.Bottom - rect.Top} at ({rect.Left},{rect.Top}) | Saved macros: {macros.Count}";
    }

    private static async Task<string> RunLookAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        int dx = Math.Clamp(GetInt(map, "dx", 0), -6000, 6000);
        int dy = Math.Clamp(GetInt(map, "dy", 0), -6000, 6000);
        int ms = Math.Clamp(GetInt(map, "ms", 180), 20, 5000);
        await Input.MoveRelative(dx, dy, ms, ct);
        return $"Moved camera delta ({dx}, {dy}) over {ms}ms.";
    }

    private static async Task<string> RunHoldMouseAsync(string args, Front front, CancellationToken ct)
    {
        var map = ParseMap(args);
        var btn = (map.TryGetValue("button", out var b) ? b : map.TryGetValue("btn", out var b2) ? b2 : "left").Trim().ToLowerInvariant();
        if (btn is not ("left" or "right" or "middle"))
            throw new Miss($"Unknown mouse button '{btn}'. Use left, right, or middle.");
        int ms = Math.Clamp(GetInt(map, "ms", GetInt(map, "duration", 3000)), 50, 15000);
        if (front.Hwnd != 0 && Native.GetForegroundWindow() != front.Hwnd)
            throw new Miss($"Game window '{front.Title}' lost focus before holding mouse.");
        await Input.HoldMouse(btn, at: null, ms, ct);
        return $"Held {btn} mouse button (crosshair-locked, no warp) for {ms}ms.";
    }

    private static async Task<string> RunComboAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var seq = map.TryGetValue("seq", out var s) ? s : map.GetValueOrDefault("value", "");
        return await ExecuteSequenceAsync(seq, ct);
    }

    private static async Task<string> ExecuteSequenceAsync(string seq, CancellationToken ct)
    {
        var actions = GameMacroEngine.Parse(seq, out var err);
        if (err is not null) throw new Miss(err);

        var endsWithExplicitDown = actions.Count > 0 && actions[^1].Kind is "down" or "mdown";
        var failedOrCanceled = false;
        var sw = Stopwatch.StartNew();
        try
        {
            foreach (var a in actions)
            {
                ct.ThrowIfCancellationRequested();
                switch (a.Kind)
                {
                    case "tap":
                        Input.Keys(a.Target.Split('+'), ct);
                        await Task.Delay(30, ct);
                        break;
                    case "hold":
                        await Input.HoldKeys(a.Target.Split('+'), a.DurationMs, ct);
                        break;
                    case "down":
                        Input.SetKeyState(a.Target.Split('+'), down: true, ct);
                        break;
                    case "up":
                        Input.SetKeyState(a.Target.Split('+'), down: false, ct);
                        break;
                    case "wait":
                        await Task.Delay(a.DurationMs, ct);
                        break;
                    case "mclick":
                        Input.ClickCurrent(a.Target, ct);
                        await Task.Delay(25, ct);
                        break;
                    case "mdown":
                        Input.SetMouseState(a.Target, down: true, null, ct);
                        break;
                    case "mup":
                        Input.SetMouseState(a.Target, down: false, null, ct);
                        break;
                    case "mhold":
                        await Input.HoldMouse(a.Target, null, a.DurationMs, ct);
                        break;
                    case "look":
                        await Input.MoveRelative(a.Dx, a.Dy, a.DurationMs, ct);
                        break;
                }
            }
            sw.Stop();
            return $"Executed combo ({actions.Count} action(s)) in {sw.ElapsedMilliseconds}ms.";
        }
        catch
        {
            failedOrCanceled = true;
            throw;
        }
        finally
        {
            if (failedOrCanceled || !endsWithExplicitDown)
                Input.ReleaseAllHeld();
        }
    }

    private static async Task<string> RunRepeatKeyAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var keyRaw = map.TryGetValue("key", out var k) ? k : "";
        var keys = Keys.Parse(keyRaw) ?? throw new Miss($"Invalid key '{keyRaw}'.");
        int count = Math.Clamp(GetInt(map, "count", 5), 1, 60);
        int interval = Math.Clamp(GetInt(map, "interval", 120), 40, 5000);
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            Input.Keys(keys, ct);
            if (i < count - 1) await Task.Delay(interval, ct);
        }
        return $"Repeated '{keyRaw}' {count}x (every {interval}ms).";
    }

    private static string RunSamplePixel(string args, Front front)
    {
        var (x, y) = ResolvePoint(ParseMap(args), front);
        var (r, g, b) = SampleScreenRgb(x, y);
        return $"Pixel ({x},{y}) = {ColorPaletteEngine.ToHex(r, g, b)} (RGB {r},{g},{b})";
    }

    private static async Task<string> RunWaitPixelAsync(string args, Front front, CancellationToken ct)
    {
        var map = ParseMap(args);
        var (x, y) = ResolvePoint(map, front);
        var mode = (map.TryGetValue("mode", out var m) ? m : "change").Trim().ToLowerInvariant();
        int tol = Math.Clamp(GetInt(map, "tol", 25), 1, 200);
        int timeoutMs = Math.Clamp(GetInt(map, "timeout", 10000), 500, 30000);
        var thenSeq = map.GetValueOrDefault("then", "");

        var baseline = SampleScreenRgb(x, y);
        (byte R, byte G, byte B) target = baseline;
        if (mode == "match")
        {
            if (!map.TryGetValue("color", out var colHex) || !ColorPaletteEngine.TryParseHex(colHex, out var tr, out var tg, out var tb))
                throw new Miss("wait_pixel mode=match requires color=#RRGGBB.");
            target = (tr, tg, tb);
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            var cur = SampleScreenRgb(x, y);
            int diff = Math.Abs(cur.R - target.R) + Math.Abs(cur.G - target.G) + Math.Abs(cur.B - target.B);
            bool hit = mode == "match" ? diff <= tol * 3 : diff >= tol * 2;
            if (hit)
            {
                var msg = $"Pixel ({x},{y}) {mode} triggered after {sw.ElapsedMilliseconds}ms ({ColorPaletteEngine.ToHex(cur.R, cur.G, cur.B)}).";
                if (!string.IsNullOrWhiteSpace(thenSeq))
                {
                    var thenRes = await ExecuteSequenceAsync(thenSeq, ct);
                    msg += " Then: " + thenRes;
                }
                return msg;
            }
            await Task.Delay(50, ct);
        }
        return $"wait_pixel timed out after {timeoutMs}ms at ({x},{y}).";
    }

    private static string RunSaveMacro(string args, Front front)
    {
        var map = ParseMap(args);
        if (!map.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name))
            throw new Miss("save_macro requires name=<macro> seq=\"...\".");
        if (!map.TryGetValue("seq", out var seq) || string.IsNullOrWhiteSpace(seq))
            throw new Miss("save_macro requires seq=\"...\".");
        var _ = GameMacroEngine.Parse(seq, out var err);
        if (err is not null) throw new Miss(err);
        var game = map.TryGetValue("game", out var g) && !string.IsNullOrWhiteSpace(g) ? g : System.IO.Path.GetFileNameWithoutExtension(front.Exe ?? "global");
        GameMacroStore.Save(new GameMacroEntry(name.Trim(), game, seq.Trim()));
        return $"Saved game macro '{name.Trim()}' for '{game}'.";
    }

    private static async Task<string> RunSavedMacroAsync(string args, CancellationToken ct)
    {
        var map = ParseMap(args);
        var name = map.TryGetValue("name", out var n) ? n : map.GetValueOrDefault("value", "");
        var entry = GameMacroStore.Get(name) ?? throw new Miss($"Game macro '{name}' not found.");
        return $"Macro '{entry.Name}': " + await ExecuteSequenceAsync(entry.Sequence, ct);
    }

    private static string RunListMacros()
    {
        var items = GameMacroStore.List();
        if (items.Count == 0) return "No saved game macros.";
        return "Saved Game Macros:\n" + string.Join("\n", items.Select(m => $"- {m.Name} [{m.Game}]: {m.Sequence}"));
    }

    private static string RunDeleteMacro(string args)
    {
        var map = ParseMap(args);
        var name = map.TryGetValue("name", out var n) ? n : map.GetValueOrDefault("value", "");
        return GameMacroStore.Delete(name) ? $"Deleted macro '{name}'." : $"Macro '{name}' not found.";
    }

    private static (int X, int Y) ResolvePoint(Dictionary<string, string> map, Front front)
    {
        if (map.TryGetValue("rx", out var rxStr) && map.TryGetValue("ry", out var ryStr)
            && double.TryParse(rxStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var rx)
            && double.TryParse(ryStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var ry))
        {
            var r = Native.Rect(front.Hwnd);
            return (r.Left + (int)Math.Round(Math.Clamp(rx, 0, 1) * Math.Max(1, r.Right - r.Left - 1)),
                    r.Top + (int)Math.Round(Math.Clamp(ry, 0, 1) * Math.Max(1, r.Bottom - r.Top - 1)));
        }
        return (GetInt(map, "x", 0), GetInt(map, "y", 0));
    }

    private static (byte R, byte G, byte B) SampleScreenRgb(int x, int y)
    {
        var hdc = GetDC(0);
        if (hdc == 0) return (0, 0, 0);
        try
        {
            uint pixel = GetPixel(hdc, x, y);
            return ((byte)(pixel & 0xFF), (byte)((pixel >> 8) & 0xFF), (byte)((pixel >> 16) & 0xFF));
        }
        finally { ReleaseDC(0, hdc); }
    }

    private static Dictionary<string, string> ParseMap(string args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in PhotoGradeSpec.Tokenize(args ?? ""))
        {
            var eq = tok.IndexOf('=');
            if (eq <= 0) { map.TryAdd("value", tok.Trim('"', '\'')); continue; }
            map[tok[..eq].Trim().ToLowerInvariant()] = tok[(eq + 1)..].Trim().Trim('"', '\'');
        }
        return map;
    }

    private static int GetInt(Dictionary<string, string> map, string key, int fallback) =>
        map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
}
