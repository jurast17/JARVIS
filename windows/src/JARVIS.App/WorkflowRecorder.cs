using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// "Watch Me Once" semantic workflow recorder. Captures high-level UIA clicks, hotkeys, layout-aware text
/// (including OEM punctuation and Ukrainian/Cyrillic via <c>ToUnicodeEx</c>), and app switches in strict FIFO
/// order through a single sequential <see cref="Channel{T}"/> consumer, compresses them via <see cref="WorkflowDistiller"/>,
/// and saves them into <see cref="WorkflowStore"/>.
/// </summary>
internal sealed class WorkflowRecorder : IDisposable
{
    private const uint ToUnicodeKeepState = 0x04;

    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(
        uint wVirtKey,
        uint wScanCode,
        byte[] lpKeyState,
        [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff,
        int cchBuff,
        uint wFlags,
        nint dwhkl);

    private readonly Hooks? hooks;
    private readonly Screen screen;
    private readonly WorkflowStore store;
    private readonly object gate = new();
    private readonly List<WorkflowAction> buffer = new();
    private readonly Channel<Action> eventQueue = Channel.CreateBounded<Action>(new BoundedChannelOptions(2048)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropOldest,
    });
    private readonly CancellationTokenSource consumerCts = new();
    private readonly Task consumerTask;

    private long lastEventMs;
    private string currentApp = "";
    private bool attached;
    private volatile bool recording;
    private volatile bool disposed;

    public bool IsRecording => recording;
    public string PendingName { get; private set; } = "";
    public int RecordedCount { get { lock (gate) return buffer.Count; } }
    public event Action? Changed;

    public WorkflowRecorder(Hooks? hooks, Screen screen, WorkflowStore store)
    {
        this.hooks = hooks;
        this.screen = screen;
        this.store = store;
        consumerTask = Task.Run(() => ConsumeLoopAsync(consumerCts.Token));
    }

    private async Task ConsumeLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var work in eventQueue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try { work(); }
                catch { }
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Start(string name = "")
    {
        if (hooks is null || disposed) return;
        lock (gate)
        {
            buffer.Clear();
            PendingName = (name ?? "").Trim();
            currentApp = Front.Current()?.Name ?? "";
            lastEventMs = Environment.TickCount64;
            if (!attached)
            {
                hooks.RawClick += OnRawClick;
                hooks.RawKey += OnRawKey;
                hooks.Front += OnFront;
                attached = true;
            }
            hooks.RecordingWorkflow = true;
            recording = true;
        }
        Changed?.Invoke();
    }

    public SavedWorkflow? StopAndSave(string? name = null, string? description = null)
    {
        if (!recording) return null;

        // Stop accepting new hook events immediately, then flush queued events in FIFO order.
        if (hooks is not null) hooks.RecordingWorkflow = false;
        FlushQueueBriefly();

        List<WorkflowAction> snapshot;
        string finalName;
        string app;
        lock (gate)
        {
            if (!recording) return null;
            recording = false;
            finalName = !string.IsNullOrWhiteSpace(name) ? name.Trim() : PendingName;
            snapshot = buffer.ToList();
            app = snapshot.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.App))?.App ?? currentApp;
            buffer.Clear();
        }
        Changed?.Invoke();
        if (snapshot.Count == 0) return null;
        return store.AddOrUpdate(finalName, description ?? "", app, snapshot);
    }

    public void Cancel()
    {
        if (hooks is not null) hooks.RecordingWorkflow = false;
        lock (gate)
        {
            recording = false;
            buffer.Clear();
        }
        Changed?.Invoke();
    }

    private void FlushQueueBriefly()
    {
        try
        {
            var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (eventQueue.Writer.TryWrite(() => barrier.TrySetResult()))
                barrier.Task.Wait(250);
        }
        catch { }
    }

    private void OnFront(nint hwnd)
    {
        if (!recording) return;
        var eventMs = Environment.TickCount64;
        eventQueue.Writer.TryWrite(() => ProcessFront(hwnd, eventMs));
    }

    private void OnRawClick(PointD pt)
    {
        if (!recording) return;
        var eventMs = Environment.TickCount64;
        eventQueue.Writer.TryWrite(() => ProcessClick(pt, eventMs));
    }

    private void OnRawKey(uint vk, bool ctrl, bool alt, bool shift)
    {
        if (!recording) return;
        var eventMs = Environment.TickCount64;
        var capsOn = (GetKeyState(0x14) & 0x0001) != 0;
        eventQueue.Writer.TryWrite(() => ProcessKey(vk, ctrl, alt, shift, capsOn, eventMs));
    }

    private void ProcessFront(nint hwnd, long eventMs)
    {
        if (!recording) return;
        var front = Front.Of(hwnd);
        if (front is null || Safety.IsPasswordApp(front.Exe)) return;
        lock (gate)
        {
            if (!recording) return;
            var delay = NextDelayLocked(eventMs);
            currentApp = front.Name;
            buffer.Add(new WorkflowAction("focus", front.Name, "", "", "", "", delay));
        }
    }

    private void ProcessClick(PointD pt, long eventMs)
    {
        if (!recording) return;
        var winPt = new Native.POINT { X = (int)pt.X, Y = (int)pt.Y };
        var hwnd = Native.GetAncestor(Native.WindowFromPoint(winPt), Native.GA_ROOT);
        var front = Front.Of(hwnd);
        if (front is null || Safety.IsPasswordApp(front.Exe)) return;
        var info = screen.ElementAtPoint(pt);
        if (info?.Role == "password") return;
        lock (gate)
        {
            if (!recording) return;
            var delay = NextDelayLocked(eventMs);
            currentApp = front.Name;
            buffer.Add(new WorkflowAction(
                "click",
                front.Name,
                info?.Role ?? "control",
                info?.Label ?? "",
                "",
                "",
                delay));
        }
        Changed?.Invoke();
    }

    private void ProcessKey(uint vk, bool ctrl, bool alt, bool shift, bool capsOn, long eventMs)
    {
        if (!recording) return;
        var front = Front.Current();
        if (front is null || Safety.IsPasswordApp(front.Exe)) return;
        var focus = screen.Focus(front)?.Target;
        if (focus?.Role == "password") return;

        var specialKey = VkToSpecialKeyName(vk);
        bool isShortcut = (ctrl && !alt) || (!ctrl && alt);

        if (specialKey is not null || isShortcut)
        {
            var keyName = specialKey ?? VkToShortcutKeyName(vk);
            if (keyName is null) return;
            lock (gate)
            {
                if (!recording) return;
                var delay = NextDelayLocked(eventMs);
                currentApp = front.Name;
                var parts = new List<string>(4);
                if (ctrl) parts.Add("ctrl");
                if (alt) parts.Add("alt");
                if (shift) parts.Add("shift");
                parts.Add(keyName);
                buffer.Add(new WorkflowAction("key", front.Name, focus?.Role ?? "", focus?.Label ?? "", string.Join("+", parts), "", delay));
            }
            return;
        }

        // Translate printable character using active window's keyboard layout (supports OEM punctuation & Ukrainian/Cyrillic).
        var text = TranslatePrintable(vk, front.Hwnd, ctrl, alt, shift, capsOn);
        if (string.IsNullOrEmpty(text)) return;

        lock (gate)
        {
            if (!recording) return;
            var delay = NextDelayLocked(eventMs);
            currentApp = front.Name;
            buffer.Add(new WorkflowAction("type", front.Name, focus?.Role ?? "", focus?.Label ?? "", "", text, delay));
        }
    }

    private static string? TranslatePrintable(uint vk, nint hwnd, bool ctrl, bool alt, bool shift, bool capsOn)
    {
        if (vk == 0x20) return " ";

        var keyState = new byte[256];
        if (shift) { keyState[0x10] = 0x80; keyState[0xA0] = 0x80; }
        if (capsOn) keyState[0x14] = 0x01;
        // Support AltGr (Ctrl+Alt) layouts that produce printable characters.
        if (ctrl && alt) { keyState[0x11] = 0x80; keyState[0x12] = 0x80; }

        var fgThread = Native.GetWindowThreadProcessId(hwnd, out _);
        var hkl = GetKeyboardLayout(fgThread);
        var scanCode = Native.MapVirtualKeyW(vk, 0);
        var sb = new StringBuilder(8);
        var len = ToUnicodeEx(vk, scanCode, keyState, sb, sb.Capacity, ToUnicodeKeepState, hkl);
        if (len <= 0) return null;

        var raw = sb.ToString(0, Math.Min(len, sb.Length));
        if (raw.Length == 0 || char.IsControl(raw[0])) return null;
        return raw;
    }

    private int NextDelayLocked(long eventMs)
    {
        var delta = (int)Math.Clamp(eventMs - lastEventMs, 0, 5000);
        if (eventMs > lastEventMs) lastEventMs = eventMs;
        return delta;
    }

    private static string? VkToSpecialKeyName(uint vk) => vk switch
    {
        0x0D => "return",
        0x09 => "tab",
        0x08 => "delete",
        0x1B => "escape",
        0x2E => "forwarddelete",
        0x25 => "left",
        0x26 => "up",
        0x27 => "right",
        0x28 => "down",
        0x24 => "home",
        0x23 => "end",
        0x21 => "pageup",
        0x22 => "pagedown",
        >= 0x70 and <= 0x7B => $"f{vk - 0x6F}",
        _ => null,
    };

    private static string? VkToShortcutKeyName(uint vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)('a' + (vk - 0x41))).ToString(),
        >= 0x30 and <= 0x39 => ((char)('0' + (vk - 0x30))).ToString(),
        0x20 => "space",
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => null,
    };

    public void Dispose()
    {
        disposed = true;
        recording = false;
        if (hooks is not null && attached)
        {
            hooks.RecordingWorkflow = false;
            hooks.RawClick -= OnRawClick;
            hooks.RawKey -= OnRawKey;
            hooks.Front -= OnFront;
            attached = false;
        }
        eventQueue.Writer.TryComplete();
        try { consumerCts.Cancel(); } catch { }
        try { consumerTask.Wait(200); } catch { }
        consumerCts.Dispose();
    }
}
