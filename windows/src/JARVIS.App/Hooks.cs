using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Low-level keyboard and mouse hooks on their own high-priority thread with its own message loop, so a busy UI thread
/// never delays the owner's typing (Windows drops hooks that answer slowly). OnKey and OnMouse stay 100% lock-free and
/// perform ZERO cross-process Win32 IPC (using cached foreground PID and window rectangles refreshed off-callback).
/// </summary>
internal sealed class Hooks : IDisposable
{
    private readonly Dispatcher ui;
    private readonly Thread thread;
    private volatile uint threadId;
    private nint keyboard, mouse, foreground;
    private nuint timer;
    // Kept in fields: the garbage collector must not free a callback Windows still calls.
    private HookProc? keyProc, mouseProc;
    private WinEventProc? frontProc;
    private volatile Desktop.TalkKey talk = Desktop.Talk(null);

    // Lock-free snapshots read inside OnKey / OnMouse (updated exclusively off-callback in Tick / OnFront).
    private volatile int cachedFgPid;
    private volatile RectD[] selfRects = Array.Empty<RectD>();
    private volatile RectD[] shellRects = Array.Empty<RectD>();
    private volatile bool modCtrl, modAlt, modShift;

    // Hook-thread state. Only the hook thread reads or writes these.
    private bool holding, alone;
    private long downAt, lastDown;
    private uint lastSeen = (uint)Environment.TickCount;
    private uint lastInputTick;
    private int missedTicks;
    private long lastReinstall, lastWatch, lastRectRefresh, lastShellRefresh;
    private readonly ConcurrentDictionary<nint, (bool IsShell, long AtMs)> shellCache = new();

    private bool IsShellCached(nint hwnd)
    {
        if (hwnd == 0) return true;
        var now = Environment.TickCount64;
        if (shellCache.TryGetValue(hwnd, out var entry) && now - entry.AtMs < 10_000) return entry.IsShell;
        if (shellCache.Count > 256) shellCache.Clear();
        var isShell = App.Front.IsShell(hwnd);
        shellCache[hwnd] = (isShell, now);
        return isShell;
    }

    private static bool PointInAny(POINT pt, RectD[] rects)
    {
        for (int i = 0; i < rects.Length; i++)
        {
            var r = rects[i];
            if (pt.X >= r.X && pt.X < r.X + r.Width && pt.Y >= r.Y && pt.Y < r.Y + r.Height)
                return true;
        }
        return false;
    }

    /// <summary>When true, raw click positions and non-modifier key presses outside JARVIS are posted for workflow recording.</summary>
    public volatile bool RecordingWorkflow;
    /// <summary>The talk key went down (true) or up (false). False with alone=false means another key joined it.</summary>
    public event Action<bool, bool>? Talk;
    /// <summary>Another key went down while the talk key was held: a shortcut such as right Ctrl+C, not talk.</summary>
    public event Action? TalkJoined;
    /// <summary>A key or click by the owner. True for Escape.</summary>
    public event Action<bool>? Touched;
    /// <summary>A window of another app came to the front. Shell surfaces such as the taskbar never count.</summary>
    public event Action<nint>? Front;
    /// <summary>The hooks failed to start, or came back. Null means they work.</summary>
    public event Action<string?>? Health;
    /// <summary>Raw left-click point posted only while <see cref="RecordingWorkflow"/> is true.</summary>
    public event Action<PointD>? RawClick;
    /// <summary>Raw non-modifier key press (vk, ctrl, alt, shift) posted only while <see cref="RecordingWorkflow"/> is true.</summary>
    public event Action<uint, bool, bool, bool>? RawKey;

    /// <summary>Null when both hooks work, else what to tell the owner.</summary>
    public string? Problem { get; private set; }

    public const uint RightAlt = 0xA5;

    /// <summary>Input sent from inside a hook callback re-enters the hooks, so it goes out a moment later from a worker thread.</summary>
    private static void Later(Action send) => ThreadPool.UnsafeQueueUserWorkItem(_ =>
    {
        try { send(); } catch (Exception e) { Native.Log("hook input", e); }
    }, null);

    public Hooks(Dispatcher ui, string hotkey)
    {
        this.ui = ui;
        SetKey(hotkey);
        thread = new Thread(Loop) { IsBackground = true, Name = "JARVIS hooks", Priority = ThreadPriority.Highest };
        thread.Start();
    }

    /// <summary>A new talk key. A talk in progress is dropped, so the old key's release cannot be missed forever.</summary>
    public void SetKey(string hotkey)
    {
        talk = Desktop.Talk(hotkey);
        var id = threadId;
        if (id != 0) PostThreadMessageW(id, WM_RESET, 0, 0);
    }

    private const uint WM_RESET = 0x8000 + 3;

    private void Loop()
    {
        PeekMessageW(out _, 0, 0, 0, PM_NOREMOVE);
        threadId = GetCurrentThreadId();
        keyProc = OnKey; mouseProc = OnMouse; frontProc = OnFront;
        RefreshCachedState(refreshShell: true);
        Install();
        foreground = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, frontProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        timer = SetTimer(0, 0, 100, 0);
        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.hwnd == 0)
            {
                switch (msg.message)
                {
                    case WM_TIMER when (nuint)msg.wParam == timer: Tick(); continue;
                    case WM_RESET:
                        if (holding) { holding = false; Post(() => Talk?.Invoke(false, false)); }
                        continue;
                }
            }
            TranslateMessage(ref msg); DispatchMessageW(ref msg);
        }
        if (timer != 0) KillTimer(0, timer);
        Uninstall();
        if (foreground != 0) UnhookWinEvent(foreground);
    }

    private void RefreshCachedState(bool refreshShell)
    {
        var fg = GetForegroundWindow();
        if (fg != 0) cachedFgPid = Pid(fg);

        var selfPid = Environment.ProcessId;
        var mine = new List<RectD>(4);
        var shells = refreshShell ? new List<RectD>(4) : null;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || Cloaked(h)) return true;
            var pid = Pid(h);
            if (pid == selfPid)
            {
                var r = Rect(h);
                if (r.Right > r.Left && r.Bottom > r.Top)
                    mine.Add(new RectD(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            }
            else if (shells is not null)
            {
                var cls = ClassName(h);
                if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                {
                    var r = Rect(h);
                    if (r.Right > r.Left && r.Bottom > r.Top)
                        shells.Add(new RectD(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
                }
            }
            return true;
        }, 0);
        selfRects = mine.ToArray();
        if (shells is not null) shellRects = shells.ToArray();
    }

    private void Install()
    {
        var module = GetModuleHandleW(null);
        keyboard = SetWindowsHookExW(WH_KEYBOARD_LL, keyProc!, module, 0);
        var keyError = keyboard == 0 ? Marshal.GetLastWin32Error() : 0;
        mouse = SetWindowsHookExW(WH_MOUSE_LL, mouseProc!, module, 0);
        var mouseError = mouse == 0 ? Marshal.GetLastWin32Error() : 0;
        string? problem = null;
        if (keyboard == 0) problem = $"The talk key does not work: Windows refused the keyboard hook (error {keyError}). Quit JARVIS and open it again.";
        else if (mouse == 0) problem = $"Clicks do not stop requests: Windows refused the mouse hook (error {mouseError}). Quit JARVIS and open it again.";
        if (problem is not null) AppLog.Info("hooks", problem);
        lastSeen = (uint)Environment.TickCount;
        if (problem != Problem)
        {
            Problem = problem;
            Post(() => Health?.Invoke(problem));
        }
    }

    private void Uninstall()
    {
        if (keyboard != 0) { UnhookWindowsHookEx(keyboard); keyboard = 0; }
        if (mouse != 0) { UnhookWindowsHookEx(mouse); mouse = 0; }
    }

    private void Post(Action a) => ui.BeginInvoke(a, DispatcherPriority.Input);

    private static bool IsModifier(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C or 0x14;

    private static bool Down(uint vk) => (GetAsyncKeyState((int)vk) & 0x8000) != 0;

    /// <summary>Every 100 ms on the hook thread.</summary>
    private void Tick()
    {
        var now = Environment.TickCount64;
        if (now - lastRectRefresh >= 200)
        {
            lastRectRefresh = now;
            var doShell = now - lastShellRefresh >= 1000;
            if (doShell) lastShellRefresh = now;
            RefreshCachedState(doShell);
        }
        var key = talk;
        if (holding && !key.Swallow && now - downAt > 150 && !Down(key.Vk))
        {
            holding = false;
            var only = alone;
            AppLog.Info("hooks", "the talk key was up without a key-up event");
            Post(() => Talk?.Invoke(false, only));
        }
        if (now - lastWatch < 1000) return;
        lastWatch = now;
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return;
        if (info.dwTime == lastInputTick) { missedTicks = 0; return; }
        lastInputTick = info.dwTime;
        var missed = unchecked((int)(info.dwTime - lastSeen));
        if (keyboard != 0 && mouse != 0 && missed <= 5000) { missedTicks = 0; return; }
        if (now - lastReinstall > 30_000)
        {
            var fg = GetForegroundWindow();
            if (fg != 0 && Native.Blocked(Pid(fg)) && keyboard != 0 && mouse != 0)
            {
                lastSeen = info.dwTime;
                missedTicks = 0;
                return;
            }
            if (keyboard != 0 && mouse != 0 && ++missedTicks < 2) return;
            missedTicks = 0;
            lastReinstall = now;
            AppLog.Info("hooks", $"reinstalling the hooks (input {missed} ms after the last hook call)");
            Uninstall();
            Install();
        }
    }

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        lastSeen = (uint)Environment.TickCount;
        missedTicks = 0;
        if (code < 0) return CallNextHookEx(keyboard, code, wParam, lParam);
        var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
        var msg = (int)wParam;
        var down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        var up = msg is WM_KEYUP or WM_SYSKEYUP;
        if (k.dwExtraInfo == Input.Tag) return CallNextHookEx(keyboard, code, wParam, lParam);

        // Lock-free modifier state tracking for workflow recording.
        if (k.vkCode is 0x11 or 0xA2 or 0xA3) modCtrl = down || (!up && modCtrl);
        else if (k.vkCode is 0x12 or 0xA4 or 0xA5) modAlt = down || (!up && modAlt);
        else if (k.vkCode is 0x10 or 0xA0 or 0xA1) modShift = down || (!up && modShift);

        var key = talk;
        if (k.vkCode == key.Vk)
        {
            if (down)
            {
                var now = Environment.TickCount64;
                if (!holding || Desktop.FreshPress(holding, lastDown, now))
                {
                    if (holding) Post(() => Talk?.Invoke(false, false));
                    holding = true; alone = true; downAt = now;
                    if (key.Id == "copilot") Later(Input.Blank);
                    Post(() => Talk?.Invoke(true, true));
                }
                lastDown = now;
            }
            else if (up && holding)
            {
                holding = false;
                var only = alone;
                Post(() => Talk?.Invoke(false, only));
                if (key.Vk == RightAlt) { Later(Input.ReleaseRightAlt); return 1; }
            }
            if (key.Swallow) return 1;
            return CallNextHookEx(keyboard, code, wParam, lParam);
        }
        if (down)
        {
            if (holding)
            {
                if (alone) { alone = false; Post(() => TalkJoined?.Invoke()); }
                Input.OwnerTouched();
            }
            else if (!IsModifier(k.vkCode) && cachedFgPid != Environment.ProcessId)
            {
                if (RecordingWorkflow)
                {
                    var vk = k.vkCode;
                    bool c = modCtrl, a = modAlt, s = modShift;
                    Post(() => RawKey?.Invoke(vk, c, a, s));
                }
                Input.OwnerTouched();
                var escape = k.vkCode == 0x1B;
                Post(() => Touched?.Invoke(escape));
            }
        }
        return CallNextHookEx(keyboard, code, wParam, lParam);
    }

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        lastSeen = (uint)Environment.TickCount;
        missedTicks = 0;
        if (code >= 0 && (int)wParam is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (m.dwExtraInfo != Input.Tag)
            {
                // Pure in-memory rectangle check: zero WindowFromPoint / Pid / IsShell calls inside the hook callback.
                if (!PointInAny(m.pt, selfRects) && !PointInAny(m.pt, shellRects))
                {
                    var pt = m.pt;
                    if (RecordingWorkflow && (int)wParam == WM_LBUTTONDOWN)
                        Post(() => RawClick?.Invoke(new PointD(pt.X, pt.Y)));

                    Input.OwnerTouched();
                    Post(() =>
                    {
                        var hit = GetAncestor(WindowFromPoint(pt), GA_ROOT);
                        if (hit != 0 && Pid(hit) != Environment.ProcessId && !IsShellCached(hit))
                            Touched?.Invoke(false);
                    });
                }
            }
        }
        return CallNextHookEx(mouse, code, wParam, lParam);
    }

    private void OnFront(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == 0) return;
        var pid = Pid(hwnd);
        cachedFgPid = pid;
        if (pid == Environment.ProcessId) return;
        var isShell = App.Front.IsShell(hwnd);
        shellCache[hwnd] = (isShell, Environment.TickCount64);
        if (isShell) return;
        Post(() => Front?.Invoke(hwnd));
    }

    public void Dispose()
    {
        var id = threadId;
        if (id != 0) PostThreadMessageW(id, WM_QUIT, 0, 0);
    }
}
