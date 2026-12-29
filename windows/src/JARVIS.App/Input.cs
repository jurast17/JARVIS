using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>The only place that creates mouse and keyboard events (the Windows twin of Input.swift). Points are physical pixels.</summary>
internal static class Input
{
    /// <summary>
    /// Marks JARVIS's own events. The hooks skip only these: keys that other tools inject (PowerToys or AutoHotkey
    /// remaps, dictation) count as the owner's.
    /// </summary>
    public static readonly nint Tag = (nint)0x05D1_7E00;

    public static PointD Pointer => GetCursorPos(out var p) ? new PointD(p.X, p.Y) : new PointD(0, 0);

    // ---- the owner's own keys ----------------------------------------------------------------------------------

    private static int touches;

    /// <summary>Called by the hook thread on every real key press or click of the owner, before the UI hears of it.</summary>
    public static void OwnerTouched() => Interlocked.Increment(ref touches);

    private static bool ModifiersDown() => Desktop.HeldModifiers.Any(vk => (GetAsyncKeyState(vk) & 0x8000) != 0);

    private const string LetGo = "Let go of Ctrl, Alt, Shift and the Windows key, then try again.";

    /// <summary>
    /// Injected Enter, Tab or a click would pick up a Ctrl, Alt, Shift or Windows key the owner still holds (the talk key
    /// is right Ctrl), so input waits until they are up. The UI keeps running meanwhile. A key press or click by the owner
    /// while it waits means they took over.
    /// </summary>
    private static void WaitForModifiers(CancellationToken token)
    {
        if (!ModifiersDown()) return;
        var since = Volatile.Read(ref touches);
        var clock = Stopwatch.StartNew();
        var ui = Dispatcher.FromThread(Thread.CurrentThread);
        while (ModifiersDown())
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
            if (clock.Elapsed > TimeSpan.FromSeconds(20)) throw new DiveError(LetGo);
            if (ui is null || !Pump(ui, 15)) Thread.Sleep(15);
        }
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
    }

    /// <summary>Lets the UI thread work for a few milliseconds. False when it cannot (the dispatcher is busy laying out).</summary>
    private static bool Pump(Dispatcher ui, int ms)
    {
        if (ui.HasShutdownStarted) return false;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Send, ui) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        try
        {
            timer.Start();
            Dispatcher.PushFrame(frame);
            return true;
        }
        catch (InvalidOperationException) { return false; }
        finally { timer.Stop(); }
    }

    /// <summary>The same wait without blocking: for async callers that hold the request's token.</summary>
    public static async Task Ready(CancellationToken token)
    {
        if (!ModifiersDown()) return;
        var since = Volatile.Read(ref touches);
        var clock = Stopwatch.StartNew();
        while (ModifiersDown())
        {
            if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
            if (clock.Elapsed > TimeSpan.FromSeconds(20)) throw new DiveError(LetGo);
            await Task.Delay(15, token);
        }
        if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
    }

    private static void Send(params INPUT[] inputs) => Send(CancellationToken.None, inputs);

    private static void Send(CancellationToken token, params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        WaitForModifiers(token);
        SendNow(inputs);
    }

    /// <summary>Sends at once, even while the owner holds a modifier. Only for blank keys and Alt taps that never reach an app as text.</summary>
    private static void SendNow(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        // UIPI blocks input to apps that run as administrator without an error, so that case is checked before any step.
        if (sent != inputs.Length) throw new DiveError("Windows refused the input event.");
    }

    private static INPUT Mouse(uint flags, int dx = 0, int dy = 0, int data = 0) => new()
    {
        type = INPUT_MOUSE,
        u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Tag } },
    };

    private static INPUT Key(ushort vk, bool up, ushort scan = 0, uint extra = 0) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = (up ? KEYEVENTF_KEYUP : 0) | extra, dwExtraInfo = Tag } },
    };

    /// <summary>Moves the mouse cursor directly to a physical desktop point (for focus return).</summary>
    public static void MoveCursor(PointD p) => SendNow(MoveTo(p));

    /// <summary>A move to a desktop point. Absolute input is 0 to 65535 across the whole virtual desktop.</summary>
    private static INPUT MoveTo(PointD p)
    {
        double vx = GetSystemMetrics(SM_XVIRTUALSCREEN), vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        double vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN) - 1), vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN) - 1);
        var x = (int)Math.Round((p.X - vx) * 65535 / vw);
        var y = (int)Math.Round((p.Y - vy) * 65535 / vh);
        return Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, x, y);
    }

    private static readonly object HeldGate = new();
    private static readonly HashSet<ushort> HeldKeys = new();
    private static readonly HashSet<string> HeldMouseButtons = new(StringComparer.OrdinalIgnoreCase);

    private static (uint Down, uint Up) MouseFlags(string button) => button.ToLowerInvariant() switch
    {
        "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
        "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
        _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
    };

    /// <summary>Releases any keys or mouse buttons still tracked as held by JARVIS (safe on stop/exit/crash).</summary>
    public static void ReleaseAllHeld()
    {
        ushort[] keys;
        string[] btns;
        lock (HeldGate)
        {
            if (HeldKeys.Count == 0 && HeldMouseButtons.Count == 0) return;
            keys = HeldKeys.ToArray();
            btns = HeldMouseButtons.ToArray();
            HeldKeys.Clear();
            HeldMouseButtons.Clear();
        }
        var list = new List<INPUT>();
        foreach (var b in btns) list.Add(Mouse(MouseFlags(b).Up));
        foreach (var vk in keys) list.Add(Press(vk, true));
        if (list.Count > 0)
        {
            try { SendNow(list.ToArray()); } catch { }
        }
    }

    public static void Click(PointD p, int count = 1, bool right = false, CancellationToken token = default) =>
        ClickButton(p, right ? "right" : "left", count, token);

    public static void ClickButton(PointD p, string button = "left", int count = 1, CancellationToken token = default)
    {
        var (down, up) = MouseFlags(button);
        var list = new List<INPUT> { MoveTo(p) };
        for (int n = 0; n < Math.Max(1, count); n++) { list.Add(Mouse(down)); list.Add(Mouse(up)); }
        Send(token, list.ToArray());
    }

    /// <summary>Clicks at the current cursor/crosshair position without warping coordinates (ideal for 3D games).</summary>
    public static void ClickCurrent(string button = "left", CancellationToken token = default)
    {
        var (down, up) = MouseFlags(button);
        Send(token, Mouse(down), Mouse(up));
    }

    /// <summary>
    /// Smoothly sends relative MOUSEEVENTF_MOVE deltas (no MOUSEEVENTF_ABSOLUTE) for 3D FPS/TPS camera look,
    /// preserving exact integer total delta and cancelling immediately on token or owner input.
    /// </summary>
    public static async Task MoveRelative(int dx, int dy, int durationMs, CancellationToken token)
    {
        if (dx == 0 && dy == 0) return;
        var ms = Math.Clamp(durationMs, 20, 5000);
        int steps = Math.Clamp(ms / 12, 2, 60);
        int stepDelay = Math.Max(5, ms / steps);
        var since = Volatile.Read(ref touches);
        await Task.Run(async () =>
        {
            int sentX = 0, sentY = 0;
            for (int i = 1; i <= steps; i++)
            {
                token.ThrowIfCancellationRequested();
                if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
                int targetX = (int)Math.Round(dx * (double)i / steps);
                int targetY = (int)Math.Round(dy * (double)i / steps);
                int rx = targetX - sentX;
                int ry = targetY - sentY;
                if (rx != 0 || ry != 0)
                {
                    SendNow(Mouse(MOUSEEVENTF_MOVE, rx, ry));
                    sentX = targetX;
                    sentY = targetY;
                }
                if (i < steps) await Task.Delay(stepDelay, token).ConfigureAwait(false);
            }
        }, token).ConfigureAwait(false);
    }

    // ---- keys --------------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, ushort> Named = new()
    {
        ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B,
        ["return"] = 0x0D, ["tab"] = 0x09, ["space"] = 0x20, ["delete"] = 0x08, ["escape"] = 0x1B, ["forwarddelete"] = 0x2E,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
    };

    /// <summary>US layout codes, used only when the owner's layout has no key for the character.</summary>
    private static readonly Dictionary<char, ushort> Oem = new()
    {
        ['='] = 0xBB, ['-'] = 0xBD, [']'] = 0xDD, ['['] = 0xDB, ['\''] = 0xDE, [';'] = 0xBA, [','] = 0xBC, ['/'] = 0xBF, ['.'] = 0xBE, ['\\'] = 0xDC, ['`'] = 0xC0,
    };

    // Arrows, Home, End, Page Up, Page Down, Insert, Delete, the Windows keys, right Ctrl and right Alt sit on the extended part of the keyboard.
    private static readonly HashSet<ushort> Extended = new() { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0xA3, 0xA5 };

    public static ushort Code(string name)
    {
        if (Named.TryGetValue(name, out var vk)) return vk;
        if (name.Length >= 2 && name[0] == 'f' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 12) return (ushort)(0x70 + f - 1);
        if (name.Length == 1)
        {
            var c = name[0];
            if (c is >= 'a' and <= 'z') return (ushort)char.ToUpperInvariant(c);
            if (c is >= '0' and <= '9') return c;
            var scan = VkKeyScanW(c);
            if (scan != -1) return (ushort)(scan & 0xFF);
            if (Oem.TryGetValue(c, out var oem)) return oem;
        }
        throw new DiveError("Unknown key.");
    }

    private static INPUT Press(ushort vk, bool up)
    {
        var scan = (ushort)MapVirtualKeyW(vk, 0);
        return Key(vk, up, scan, Extended.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
    }

    /// <summary>A key with its modifiers, from Core key names: modifiers first, the key last.</summary>
    public static void Keys(IReadOnlyList<string> keys, CancellationToken token = default)
    {
        if (keys.Count == 0) throw new DiveError("Unknown key.");
        var codes = keys.Select(Code).ToList();
        var list = new List<INPUT>();
        foreach (var c in codes) list.Add(Press(c, false));
        for (int i = codes.Count - 1; i >= 0; i--) list.Add(Press(codes[i], true));
        Send(token, list.ToArray());
    }

    /// <summary>
    /// Holds a key or modifier combo down with real hardware scan codes for <paramref name="durationMs"/> (50..15000ms),
    /// compatible with DirectInput/RawInput games and desktop apps. Always releases keys on cancellation, takeover, or exit.
    /// </summary>
    public static async Task HoldKeys(IReadOnlyList<string> keys, int durationMs, CancellationToken token)
    {
        if (keys.Count == 0) throw new DiveError("Unknown key.");
        var codes = keys.Select(Code).ToList();
        var ms = Math.Clamp(durationMs, 50, 15000);
        await Ready(token);
        var since = Volatile.Read(ref touches);
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
            var downs = codes.Select(c => Press(c, false)).ToArray();
            lock (HeldGate) foreach (var c in codes) HeldKeys.Add(c);
            SendNow(downs);
            try
            {
                await PreciseDelay(ms, token, since).ConfigureAwait(false);
            }
            finally
            {
                var ups = new List<INPUT>();
                for (int i = codes.Count - 1; i >= 0; i--) ups.Add(Press(codes[i], true));
                lock (HeldGate) foreach (var c in codes) HeldKeys.Remove(c);
                try { SendNow(ups.ToArray()); } catch { }
            }
        }, token);
    }

    /// <summary>Explicitly presses (down=true) or releases (down=false) a key or combo while tracking held state.</summary>
    public static void SetKeyState(IReadOnlyList<string> keys, bool down, CancellationToken token = default)
    {
        if (keys.Count == 0) throw new DiveError("Unknown key.");
        var codes = keys.Select(Code).ToList();
        if (down)
        {
            WaitForModifiers(token);
            lock (HeldGate) foreach (var c in codes) HeldKeys.Add(c);
            SendNow(codes.Select(c => Press(c, false)).ToArray());
        }
        else
        {
            var list = new List<INPUT>();
            for (int i = codes.Count - 1; i >= 0; i--) list.Add(Press(codes[i], true));
            lock (HeldGate) foreach (var c in codes) HeldKeys.Remove(c);
            SendNow(list.ToArray());
        }
    }

    /// <summary>
    /// Types text as Unicode characters, so the keyboard layout does not matter. Line breaks and tabs are real keys, and the caller checks focus after each one.
    /// Small groups with a short gap let a stop land between them. Browsers, terminals and Electron apps drop characters that come
    /// too fast, so they get smaller groups (<see cref="Desktop.TypingPace"/>).
    /// </summary>
    public static async Task Type(string text, Action stillOk, Func<Task> afterKey, CancellationToken token)
    {
        var (batch, gap) = Desktop.TypingPace(Front.Current()?.Exe);
        var group = new List<INPUT>();
        async Task Flush()
        {
            if (group.Count == 0) return;
            await Ready(token);
            stillOk();
            SendNow(group.ToArray());
            group.Clear();
        }
        var units = text.Replace("\r\n", "\n");
        foreach (var c in units)
        {
            if (group.Count >= batch * 2) { await Flush(); await Task.Delay(gap, token); }
            // Enter and Tab can move focus, so each one goes out alone and the focus is read again before more text follows.
            if (c is '\n' or '\r' or '\t')
            {
                await Flush();
                var vk = c == '\t' ? (ushort)0x09 : (ushort)0x0D;
                group.Add(Press(vk, false)); group.Add(Press(vk, true));
                await Flush();
                token.ThrowIfCancellationRequested();
                await afterKey();
                continue;
            }
            group.Add(Key(0, false, c, KEYEVENTF_UNICODE));
            group.Add(Key(0, true, c, KEYEVENTF_UNICODE));
        }
        token.ThrowIfCancellationRequested();
        await Flush();
    }

    /// <summary>A key no app uses (0xE8). Pressed while Alt or the Windows key is held, so its release opens no menu.</summary>
    public static void Blank()
    {
        try { SendNow(Key(0xE8, false), Key(0xE8, true)); } catch (DiveError) { }
    }

    /// <summary>
    /// The talk key was right Alt, and the hook kept its real release from apps. Sends the blank key, then the release,
    /// so the app sees right Alt go up with a key in between and opens no menu. Runs off the hook callback.
    /// </summary>
    public static void ReleaseRightAlt()
    {
        try { SendNow(Key(0xE8, false), Key(0xE8, true), Press(0xA5, true)); } catch (DiveError) { }
    }

    /// <summary>Holds Alt for <see cref="Native.Raise"/>. Always followed by <see cref="AltUpQuietly"/>.</summary>
    public static void AltDown()
    {
        try { SendNow(Press(0x12, false)); } catch (DiveError) { }
    }

    public static void AltUpQuietly()
    {
        try { SendNow(Key(0xE8, false), Key(0xE8, true), Press(0x12, true)); } catch (DiveError) { }
    }

    // ---- scrolling ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Moves the pointer into the window, so the wheel reaches it. Returns where the pointer was and where it went, or
    /// null when it was inside already and did not move.
    /// </summary>
    public static (PointD Home, PointD At)? Aim(RectD window)
    {
        if (window.Width <= 0 || window.Height <= 0 || window.Width > 1e5) return null;
        var home = Pointer;
        if (window.Contains(home)) return null;
        var at = new PointD(window.X + window.Width / 2, window.Y + window.Height / 2);
        Send(MoveTo(at));
        return (home, at);
    }

    /// <summary>
    /// Positive lines scroll down. Windows counts 120 per wheel notch and scrolls three lines per notch by default,
    /// so one line is 40. Most apps take part notches; old ones wait until 120 add up.
    /// The wheel goes to the window under the pointer, so the pointer visits the window and then goes back where the
    /// owner left it. Each move and wheel go out in order in one input stream, so the wheel lands before the move back.
    /// If the owner moved the mouse meanwhile, it stays where they put it.
    /// </summary>
    public static async Task Scroll(int lines, RectD window, CancellationToken token)
    {
        var aimed = Aim(window);
        try
        {
            var left = lines;
            while (left != 0)
            {
                token.ThrowIfCancellationRequested();
                var part = Math.Clamp(left, -6, 6);
                Send(Mouse(MOUSEEVENTF_WHEEL, data: -part * 40));
                left -= part;
                if (left != 0) await Task.Delay(8, token);
            }
        }
        finally
        {
            if (aimed is { } a)
            {
                var now = Pointer;
                if (Math.Abs(now.X - a.At.X) <= 2 && Math.Abs(now.Y - a.At.Y) <= 2)
                    try { Send(MoveTo(a.Home)); } catch (DiveError) { }
            }
        }
    }

    /// <summary>
    /// High-resolution pacing wait using <see cref="Stopwatch"/> so mouse steps run at crisp 2–3ms intervals
    /// instead of Windows' ~15.6ms default timer tick, while aborting immediately on cancellation or owner input.
    /// </summary>
    private static async Task PreciseDelay(double ms, CancellationToken token, long touchBaseline)
    {
        if (ms <= 0)
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != touchBaseline) throw new OperationCanceledException("The owner took over.");
            return;
        }
        var targetTicks = (long)(ms * Stopwatch.Frequency / 1000.0);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != touchBaseline) throw new OperationCanceledException("The owner took over.");
            var remainingMs = (targetTicks - (Stopwatch.GetTimestamp() - start)) * 1000.0 / Stopwatch.Frequency;
            if (remainingMs <= 0) return;
            // Only yield to the OS timer when >16ms remain so we never overshoot a 2–3ms step by a full 15.6ms tick.
            if (remainingMs > 16.0)
                await Task.Delay(1, token).ConfigureAwait(false);
            else if (remainingMs > 1.5)
                Thread.Yield();
            else
                Thread.SpinWait(64);
        }
    }

    /// <summary>Smoothly drags with the left mouse button held from <paramref name="from"/> to <paramref name="to"/> (Paint drawing, sliders, drag-and-drop).</summary>
    public static async Task Drag(PointD from, PointD to, CancellationToken token)
    {
        await Ready(token);
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        var steps = Math.Clamp((int)Math.Ceiling(dist / 4.0), 8, 120);
        var since = Volatile.Read(ref touches);
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
            SendNow(MoveTo(from), Mouse(MOUSEEVENTF_LEFTDOWN));
            try
            {
                await PreciseDelay(6.0, token, since).ConfigureAwait(false);
                for (int i = 1; i <= steps; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
                    var p = i == steps ? to : new PointD(from.X + dx * i / steps, from.Y + dy * i / steps);
                    SendNow(MoveTo(p));
                    await PreciseDelay(2.5, token, since).ConfigureAwait(false);
                }
            }
            finally
            {
                try { SendNow(Mouse(MOUSEEVENTF_LEFTUP)); } catch (DiveError) { }
            }
        }, token);
    }

    /// <summary>
    /// Smoothly traces a multi-point continuous path with a single left-button pen-down at <c>path[0]</c>,
    /// crisp ~2.5ms pacing across <c>path[1..]</c>, and guaranteed button release in <c>finally</c>.
    /// </summary>
    public static async Task Stroke(IReadOnlyList<PointD> path, CancellationToken token)
    {
        if (path is null || path.Count < 2) throw new DiveError("A stroke needs at least two points.");
        await Ready(token);
        var since = Volatile.Read(ref touches);
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
            SendNow(MoveTo(path[0]), Mouse(MOUSEEVENTF_LEFTDOWN));
            try
            {
                await PreciseDelay(8.0, token, since).ConfigureAwait(false);
                for (int i = 1; i < path.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
                    SendNow(MoveTo(path[i]));
                    if (i < path.Count - 1)
                        await PreciseDelay(2.5, token, since).ConfigureAwait(false);
                }
                await PreciseDelay(6.0, token, since).ConfigureAwait(false);
            }
            finally
            {
                try { SendNow(Mouse(MOUSEEVENTF_LEFTUP)); } catch (DiveError) { }
            }
        }, token);
    }

    /// <summary>Holds a mouse button ("left", "right", or "middle") down for <paramref name="durationMs"/>, optionally moving to <paramref name="at"/> first.</summary>
    public static async Task HoldMouse(string button, PointD? at, int durationMs, CancellationToken token)
    {
        var btn = button.ToLowerInvariant();
        var (down, up) = MouseFlags(btn);
        var ms = Math.Clamp(durationMs, 50, 15000);
        await Ready(token);
        var since = Volatile.Read(ref touches);
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
            lock (HeldGate) HeldMouseButtons.Add(btn);
            if (at is { } p) SendNow(MoveTo(p), Mouse(down));
            else SendNow(Mouse(down));
            try
            {
                await PreciseDelay(ms, token, since).ConfigureAwait(false);
            }
            finally
            {
                lock (HeldGate) HeldMouseButtons.Remove(btn);
                try { SendNow(Mouse(up)); } catch { }
            }
        }, token);
    }

    /// <summary>Explicitly presses or releases a mouse button ("left", "right", or "middle") while tracking held state.</summary>
    public static void SetMouseState(string button, bool down, PointD? at, CancellationToken token = default)
    {
        var btn = button.ToLowerInvariant();
        var (downFlag, upFlag) = MouseFlags(btn);
        if (down)
        {
            WaitForModifiers(token);
            lock (HeldGate) HeldMouseButtons.Add(btn);
            if (at is { } p) SendNow(MoveTo(p), Mouse(downFlag));
            else SendNow(Mouse(downFlag));
        }
        else
        {
            lock (HeldGate) HeldMouseButtons.Remove(btn);
            SendNow(Mouse(upFlag));
        }
    }

    /// <summary>Scrolls (optionally holding modifiers like ctrl for zooming) directly at <paramref name="at"/>.</summary>
    public static async Task WheelAt(PointD at, int lines, IReadOnlyList<string> modifiers, CancellationToken token)
    {
        if (lines == 0) return;
        await Ready(token);
        var modCodes = modifiers.Select(Code).ToList();
        var since = Volatile.Read(ref touches);
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
            if (modCodes.Count > 0)
            {
                lock (HeldGate) foreach (var c in modCodes) HeldKeys.Add(c);
                SendNow(modCodes.Select(c => Press(c, false)).ToArray());
            }
            try
            {
                SendNow(MoveTo(at));
                var left = lines;
                while (left != 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
                    var part = Math.Clamp(left, -6, 6);
                    SendNow(Mouse(MOUSEEVENTF_WHEEL, data: -part * 40));
                    left -= part;
                    if (left != 0) await PreciseDelay(10.0, token, since).ConfigureAwait(false);
                }
            }
            finally
            {
                if (modCodes.Count > 0)
                {
                    var ups = new List<INPUT>();
                    for (int i = modCodes.Count - 1; i >= 0; i--) ups.Add(Press(modCodes[i], true));
                    lock (HeldGate) foreach (var c in modCodes) HeldKeys.Remove(c);
                    try { SendNow(ups.ToArray()); } catch { }
                }
            }
        }, token);
    }

    /// <summary>Smoothly drags with optional modifier keys and any mouse button ("left", "right", or "middle").</summary>
    public static async Task ModDrag(PointD from, PointD to, string button, IReadOnlyList<string> modifiers, CancellationToken token)
    {
        var btn = button.ToLowerInvariant();
        var (down, up) = MouseFlags(btn);
        var modCodes = modifiers.Select(Code).ToList();
        await Ready(token);
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        var steps = Math.Clamp((int)Math.Ceiling(dist / 4.0), 8, 120);
        var since = Volatile.Read(ref touches);
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
            if (modCodes.Count > 0)
            {
                lock (HeldGate) foreach (var c in modCodes) HeldKeys.Add(c);
                SendNow(modCodes.Select(c => Press(c, false)).ToArray());
            }
            lock (HeldGate) HeldMouseButtons.Add(btn);
            SendNow(MoveTo(from), Mouse(down));
            try
            {
                await PreciseDelay(6.0, token, since).ConfigureAwait(false);
                for (int i = 1; i <= steps; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref touches) != since) throw new OperationCanceledException("The owner took over.");
                    var p = i == steps ? to : new PointD(from.X + dx * i / steps, from.Y + dy * i / steps);
                    SendNow(MoveTo(p));
                    await PreciseDelay(2.5, token, since).ConfigureAwait(false);
                }
            }
            finally
            {
                lock (HeldGate) HeldMouseButtons.Remove(btn);
                try { SendNow(Mouse(up)); } catch { }
                if (modCodes.Count > 0)
                {
                    var ups = new List<INPUT>();
                    for (int i = modCodes.Count - 1; i >= 0; i--) ups.Add(Press(modCodes[i], true));
                    lock (HeldGate) foreach (var c in modCodes) HeldKeys.Remove(c);
                    try { SendNow(ups.ToArray()); } catch { }
                }
            }
        }, token);
    }

    /// <summary>Sends a hardware media key (play/pause, next, previous).</summary>
    public static void MediaKey(ushort vk) => SendNow(Press(vk, false), Press(vk, true));
}

/// <summary>Zero-LLM local Windows system controls triggered by the instant router.</summary>
internal static class SystemControls
{
    private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static string Run(string command, string language = "auto", nint lastAppHwnd = 0)
    {
        if (SystemActions.TryRun(command, language, lastAppHwnd) is { } handled)
            return handled;
        var uk = language == "uk";
        switch (command)
        {
            case "time":
            {
                var now = DateTime.Now;
                return uk ? $"Зараз {now:HH:mm}." : $"It's {now:h:mm tt}.";
            }
            case "date":
            {
                var now = DateTime.Now;
                if (uk)
                {
                    var cult = new System.Globalization.CultureInfo("uk-UA");
                    return $"Сьогодні {now.ToString("dddd, d MMMM yyyy", cult)}.";
                }
                return $"Today is {now:dddd, MMMM d, yyyy}.";
            }
            case "mute": return SetMute(true, uk);
            case "unmute": return SetMute(false, uk);
            case "volume up": return AdjustVolume(+0.10f, uk);
            case "volume down": return AdjustVolume(-0.10f, uk);
            case "media play": Input.MediaKey(0xB3); return uk ? "Медіа перемкнено." : "Toggled media playback.";
            case "media next": Input.MediaKey(0xB0); return uk ? "Наступний трек." : "Skipped to next track.";
            case "media previous": Input.MediaKey(0xB1); return uk ? "Попередній трек." : "Returned to previous track.";
            case "dark mode on": return SetDarkMode(true, uk);
            case "dark mode off": return SetDarkMode(false, uk);
            case "toggle dark mode": return SetDarkMode(null, uk);
            case "clear annotations": return uk ? "Позначки прибрано." : "Screen highlights cleared.";
            case "watch stop": return uk ? "Спостереження зупинено." : "Watch mode stopped.";
            case "lang uk": return "Мову перемкнено на українську.";
            case "lang en": return "Language switched to English.";
            case "lang auto": return "Language set to auto (English and Ukrainian).";
            default:
                if (command.StartsWith("volume ", StringComparison.Ordinal) && int.TryParse(command[7..], out var pct))
                    return SetVolume(Math.Clamp(pct, 0, 100) / 100f, uk);
                throw new Miss($"Unknown system control: {command}");
        }
    }

    private static string SetMute(bool muted, bool uk)
    {
        using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
        device.AudioEndpointVolume.Mute = muted;
        return uk
            ? (muted ? "Звук вимкнено." : "Звук увімкнено.")
            : (muted ? "Audio muted." : "Audio unmuted.");
    }

    private static string AdjustVolume(float delta, bool uk)
    {
        using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
        var next = Math.Clamp(device.AudioEndpointVolume.MasterVolumeLevelScalar + delta, 0f, 1f);
        device.AudioEndpointVolume.MasterVolumeLevelScalar = next;
        device.AudioEndpointVolume.Mute = false;
        var p = (int)Math.Round(next * 100);
        return uk ? $"Гучність {p} відсотків." : $"Volume set to {p} percent.";
    }

    private static string SetVolume(float level, bool uk)
    {
        using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
        device.AudioEndpointVolume.MasterVolumeLevelScalar = level;
        if (level > 0) device.AudioEndpointVolume.Mute = false;
        var p = (int)Math.Round(level * 100);
        return uk ? $"Гучність {p} відсотків." : $"Volume set to {p} percent.";
    }

    /// <summary>Smoothly steps master Windows volume by <paramref name="deltaPercent"/> (-25..+25) and returns the new 0..100% level.</summary>
    public static int AdjustVolumeStep(int deltaPercent)
    {
        try
        {
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            var delta = Math.Clamp(deltaPercent, -25, 25) / 100f;
            var next = Math.Clamp(device.AudioEndpointVolume.MasterVolumeLevelScalar + delta, 0f, 1f);
            device.AudioEndpointVolume.MasterVolumeLevelScalar = next;
            if (delta > 0 && device.AudioEndpointVolume.Mute)
                device.AudioEndpointVolume.Mute = false;
            return (int)Math.Round(next * 100);
        }
        catch { return -1; }
    }

    /// <summary>Toggles master Windows audio mute. Returns -1 when muted, or the current 0..100% level when unmuted.</summary>
    public static int ToggleMuteSystem()
    {
        try
        {
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            var nextMuted = !device.AudioEndpointVolume.Mute;
            device.AudioEndpointVolume.Mute = nextMuted;
            return nextMuted ? -1 : (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
        }
        catch { return -1; }
    }

    private static string SetDarkMode(bool? dark, bool uk)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ThemeKey, writable: true)
            ?? throw new Miss("Could not open Windows theme settings.");
        var currentApps = key.GetValue("AppsUseLightTheme") is int v ? v == 0 : true;
        var targetDark = dark ?? !currentApps;
        var val = targetDark ? 0 : 1;
        key.SetValue("AppsUseLightTheme", val, Microsoft.Win32.RegistryValueKind.DWord);
        key.SetValue("SystemUsesLightTheme", val, Microsoft.Win32.RegistryValueKind.DWord);
        _ = SendMessageTimeoutW(HWND_BROADCAST, WM_SETTINGCHANGE, 0, "ImmersiveColorSet", SMTO_ABORTIFHUNG, 500, out _);
        return uk
            ? (targetDark ? "Темну тему увімкнено." : "Світлу тему увімкнено.")
            : (targetDark ? "Dark mode enabled." : "Light mode enabled.");
    }
}
