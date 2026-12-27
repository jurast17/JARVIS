using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// "Watch Me Once" semantic workflow recorder. Captures high-level UIA clicks, hotkeys, and app switches
/// while recording (never touching password fields/apps), compresses them via <see cref="WorkflowDistiller"/>,
/// and saves them into <see cref="WorkflowStore"/>.
/// </summary>
internal sealed class WorkflowRecorder : IDisposable
{
    private readonly Hooks? hooks;
    private readonly Screen screen;
    private readonly WorkflowStore store;
    private readonly object gate = new();
    private readonly List<WorkflowAction> buffer = new();
    private long lastEventMs;
    private string currentApp = "";
    private bool attached;

    public bool IsRecording { get; private set; }
    public string PendingName { get; private set; } = "";
    public int RecordedCount { get { lock (gate) return buffer.Count; } }
    public event Action? Changed;

    public WorkflowRecorder(Hooks? hooks, Screen screen, WorkflowStore store)
    {
        this.hooks = hooks;
        this.screen = screen;
        this.store = store;
    }

    public void Start(string name = "")
    {
        if (hooks is null) return;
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
            IsRecording = true;
        }
        Changed?.Invoke();
    }

    public SavedWorkflow? StopAndSave(string? name = null, string? description = null)
    {
        List<WorkflowAction> snapshot;
        string finalName;
        string app;
        lock (gate)
        {
            if (!IsRecording) return null;
            IsRecording = false;
            if (hooks is not null) hooks.RecordingWorkflow = false;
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
        lock (gate)
        {
            IsRecording = false;
            if (hooks is not null) hooks.RecordingWorkflow = false;
            buffer.Clear();
        }
        Changed?.Invoke();
    }

    private void OnFront(nint hwnd)
    {
        if (!IsRecording) return;
        var front = Front.Of(hwnd);
        if (front is null || Safety.IsPasswordApp(front.Exe)) return;
        var delay = NextDelay();
        lock (gate)
        {
            if (!IsRecording) return;
            currentApp = front.Name;
            buffer.Add(new WorkflowAction("focus", front.Name, "", "", "", "", delay));
        }
    }

    private void OnRawClick(PointD pt)
    {
        if (!IsRecording) return;
        _ = Task.Run(() =>
        {
            try
            {
                var winPt = new Native.POINT { X = (int)pt.X, Y = (int)pt.Y };
                var hwnd = Native.GetAncestor(Native.WindowFromPoint(winPt), Native.GA_ROOT);
                var front = Front.Of(hwnd);
                if (front is null || Safety.IsPasswordApp(front.Exe)) return;
                var info = screen.ElementAtPoint(pt);
                if (info?.Role == "password") return;
                var delay = NextDelay();
                lock (gate)
                {
                    if (!IsRecording) return;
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
            catch { }
        });
    }

    private void OnRawKey(uint vk, bool ctrl, bool alt, bool shift)
    {
        if (!IsRecording) return;
        _ = Task.Run(() =>
        {
            try
            {
                var front = Front.Current();
                if (front is null || Safety.IsPasswordApp(front.Exe)) return;
                var focus = screen.Focus(front)?.Target;
                if (focus?.Role == "password") return;

                var keyName = VkToName(vk);
                if (keyName is null) return;

                var delay = NextDelay();
                lock (gate)
                {
                    if (!IsRecording) return;
                    currentApp = front.Name;
                    if (ctrl || alt || (keyName.Length > 1 && keyName != "space"))
                    {
                        var parts = new List<string>();
                        if (ctrl) parts.Add("ctrl");
                        if (alt) parts.Add("alt");
                        if (shift) parts.Add("shift");
                        parts.Add(keyName);
                        buffer.Add(new WorkflowAction("key", front.Name, focus?.Role ?? "", focus?.Label ?? "", string.Join("+", parts), "", delay));
                    }
                    else
                    {
                        var ch = keyName == "space" ? " " : (shift ? keyName.ToUpperInvariant() : keyName);
                        buffer.Add(new WorkflowAction("type", front.Name, focus?.Role ?? "", focus?.Label ?? "", "", ch, delay));
                    }
                }
            }
            catch { }
        });
    }

    private int NextDelay()
    {
        var now = Environment.TickCount64;
        var delta = (int)Math.Clamp(now - lastEventMs, 0, 5000);
        lastEventMs = now;
        return delta;
    }

    private static string? VkToName(uint vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)('a' + (vk - 0x41))).ToString(),
        >= 0x30 and <= 0x39 => ((char)('0' + (vk - 0x30))).ToString(),
        0x0D => "return",
        0x09 => "tab",
        0x20 => "space",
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

    public void Dispose()
    {
        if (hooks is not null && attached)
        {
            hooks.RecordingWorkflow = false;
            hooks.RawClick -= OnRawClick;
            hooks.RawKey -= OnRawKey;
            hooks.Front -= OnFront;
            attached = false;
        }
    }
}
