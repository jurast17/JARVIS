using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using JARVIS.Core;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Imaging = System.Drawing.Imaging;

namespace JARVIS.App;

/// <summary>
/// Tier 2 Stark Multi-Seat host: embeds a Windows RDP Child Session (<c>mstscax.dll</c>) inside
/// a borderless dark Arc-Reactor PiP window with zero external NuGet or COM TLB dependencies.
/// Provides JARVIS with a truly isolated virtual desktop, cursor, and keyboard on Windows
/// Pro/Enterprise/Education without moving the owner's physical mouse or stealing focus.
/// </summary>
internal sealed class ChildSessionSeatHost : IDisposable
{
    public const int SeatDesktopWidth = 1280;
    public const int SeatDesktopHeight = 720;

    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_KEYUP = 0x0101;
    private const uint WM_CHAR = 0x0102;
    private const uint MK_LBUTTON = 0x0001;
    private const uint MK_RBUTTON = 0x0002;
    private const uint VK_RETURN = 0x0D;
    private const int WHEEL_DELTA = 120;

    // Desktop NotSafeForScripting CLSIDs (Safe-for-Scripting MsRDP.MsRDP.9 throws E_NOTIMPL on ConnectToChildSession).
    private const string RdpClientV9NotSafeClsid = "8B918B82-7985-4C24-89DF-C33AD2BBFBCD";  // MsTscAx.MsTscAx.10 (live-verified CONNECT OK)
    private const string RdpClientV10NotSafeClsid = "A0C63C30-F08D-4AB4-907C-34905D770C7D"; // MsTscAx.MsTscAx.11
    private const string RdpClientV11NotSafeClsid = "1DF7C823-B2D4-4B54-975A-F2AC5D7CF8B8"; // MsTscAx.MsTscAx.12
    private const string RdpClientV8NotSafeClsid = "A3BC03A0-041D-42E3-AD22-882B7865C9C5";  // MsTscAx.MsTscAx.9

    [ComImport]
    [Guid("302D8188-0052-4807-806A-362B628F9AC5")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMsRdpExtendedSettings
    {
        void SetProperty(
            [MarshalAs(UnmanagedType.BStr)] string name,
            [In, MarshalAs(UnmanagedType.Struct)] ref object value);

        [return: MarshalAs(UnmanagedType.Struct)]
        object GetProperty([MarshalAs(UnmanagedType.BStr)] string name);
    }

    private sealed class RdpClientAxHost : Forms.AxHost
    {
        public RdpClientAxHost(string clsid) : base(clsid) { }
    }

    private delegate bool EnumChildProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnableChildSessions([MarshalAs(UnmanagedType.Bool)] bool bEnable);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSIsChildSessionsEnabled([MarshalAs(UnmanagedType.Bool)] out bool bIsChildSessionsEnabled);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSGetChildSessionId(out uint pSessionId);

    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint hWndParent, EnumChildProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hWnd, uint Msg, nint wParam, nint lParam);

    private readonly Dispatcher ui;
    private Forms.Form? pipForm;
    private RdpClientAxHost? rdpHost;
    private Forms.Label? statusLabel;
    private bool connected;
    private bool pipVisible;
    private string statusText = "Idle";
    private bool disposed;

    public event Action? StateChanged;

    public ChildSessionSeatHost(Dispatcher ui)
    {
        this.ui = ui;
        IsSupported = DetectSupport();
    }

    public bool IsSupported { get; }
    public bool IsConnected => connected && pipForm is { IsDisposed: false };
    public bool IsPipVisible => IsConnected && pipVisible;
    public string StatusText => statusText;

    public bool IsChildSessionsEnabled
    {
        get
        {
            if (!IsSupported) return false;
            try { return WTSIsChildSessionsEnabled(out var enabled) && enabled; }
            catch { return false; }
        }
    }

    public uint CurrentChildSessionId
    {
        get
        {
            if (!IsSupported) return 0;
            try { return WTSGetChildSessionId(out var id) && id != uint.MaxValue ? id : 0; }
            catch { return 0; }
        }
    }

    private static bool DetectSupport()
    {
        try
        {
            var dll = Path.Combine(Environment.SystemDirectory, "mstscax.dll");
            if (!File.Exists(dll)) return false;
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var edition = key?.GetValue("EditionID") as string;
            return MultiSeatProtocol.IsProOrEnterpriseEdition(edition);
        }
        catch (Exception ex)
        {
            Native.Log("seat detect", ex);
            return false;
        }
    }

    /// <summary>
    /// Ensures Windows keeps rendering the RDP ActiveX surface even when the PiP window is hidden off-screen.
    /// Writes to HKCU (user-writable, no admin required).
    /// </summary>
    public static void EnsureSuppressWhenMinimizedRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Terminal Server Client");
            key?.SetValue("RemoteDesktop_SuppressWhenMinimized", 2, RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            Native.Log("seat registry", ex);
        }
    }

    /// <summary>
    /// Runs in an elevated self-invoked copy of <c>JARVIS.exe --enable-child-sessions &lt;resultFile&gt;</c>.
    /// Configures TermService to demand-start, starts it, invokes native <c>WTSEnableChildSessions(true)</c>,
    /// and writes a concise diagnostic line to <paramref name="resultPath"/>.
    /// </summary>
    public static int RunElevatedEnableSelf(string? resultPath)
    {
        static void WriteResult(string? path, string text)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try { File.WriteAllText(path, text); } catch { }
        }

        try
        {
            RunSc("config TermService start= demand");
            var startCode = RunSc("start TermService");
            // 0 = started, 1056 = already running
            if (startCode is not (0 or 1056))
            {
                WriteResult(resultPath, $"sc start TermService exited with code {startCode}.");
            }

            if (!WTSEnableChildSessions(true))
            {
                var err = Marshal.GetLastWin32Error();
                var errMsg = new System.ComponentModel.Win32Exception(err).Message;
                WriteResult(resultPath, $"WTSEnableChildSessions(true) failed (Win32 {err}: {errMsg}).");
                return err != 0 ? err : 1;
            }

            var enabled = false;
            var checkOk = WTSIsChildSessionsEnabled(out enabled);
            if (!checkOk || !enabled)
            {
                var err = Marshal.GetLastWin32Error();
                WriteResult(resultPath, $"WTSIsChildSessionsEnabled returned ok={checkOk}, enabled={enabled} (Win32 {err}).");
                return 2;
            }

            WriteResult(resultPath, "OK");
            return 0;
        }
        catch (Exception ex)
        {
            WriteResult(resultPath, ex.Message);
            return 1;
        }
    }

    private static int RunSc(string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "sc.exe"),
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return -1;
            p.WaitForExit(10000);
            return p.HasExited ? p.ExitCode : -2;
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>
    /// Triggers a one-time elevated UAC self-invocation (<c>JARVIS.exe --enable-child-sessions</c>)
    /// to start TermService (if stopped) and enable Windows Child Sessions via native P/Invoke.
    /// Zero PowerShell quoting issues. Only call on explicit user button click.
    /// </summary>
    public async Task<(bool Ok, string Message)> EnableChildSessionsElevatedAsync()
    {
        if (!IsSupported)
            return (false, L.T(
                "Windows Child Sessions require Windows Pro, Enterprise, or Education. Tier 1 background windows still work here.",
                "Windows Child Sessions потребує Windows Pro, Enterprise або Education. Tier 1 фонові вікна вже працюють."));

        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, L.T("Could not locate JARVIS executable path.", "Не вдалося визначити шлях до JARVIS.exe."));

        var resultFile = Path.Combine(Path.GetTempPath(), $"jarvis-cs-{Guid.NewGuid():N}.txt");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--enable-child-sessions \"{resultFile}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, L.T("Could not launch elevated setup.", "Не вдалося запустити налаштування з правами адміністратора."));
            await proc.WaitForExitAsync().ConfigureAwait(false);

            string detail = "";
            if (File.Exists(resultFile))
            {
                try { detail = File.ReadAllText(resultFile).Trim(); } catch { }
            }

            var enabled = IsChildSessionsEnabled;
            SetStatus(enabled ? "Child Sessions enabled" : $"Setup exited ({proc.ExitCode})");
            if (enabled)
                return (true, L.T("Windows Child Sessions enabled! You can now start Seat 1.", "Windows Child Sessions увімкнено! Тепер можна запустити Seat 1."));

            var suffix = string.IsNullOrWhiteSpace(detail) ? $"exit code {proc.ExitCode}" : detail;
            AppLog.Info("seat enable admin", $"Failed ({proc.ExitCode}): {suffix}");
            return (false, L.T($"Could not enable Child Sessions: {suffix}", $"Не вдалося увімкнути Child Sessions: {suffix}"));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, L.T("Admin prompt cancelled.", "Запит адміністратора скасовано."));
        }
        catch (Exception ex)
        {
            Native.Log("seat enable admin", ex);
            return (false, ex.Message);
        }
        finally
        {
            try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }
        }
    }

    public async Task<string> StartSeatAsync(bool showPip)
    {
        if (disposed) throw new Miss("Multi-Seat host has been disposed.");
        if (!IsSupported)
            throw new Miss("Windows Child Sessions require Windows Pro/Enterprise/Education. Use window=<name> for Tier 1 background control.");
        if (!IsChildSessionsEnabled)
            throw new Miss("Windows Child Sessions are not enabled yet. Click 'Enable Child Sessions (1-Time Admin)' in Settings → 01 Core & Vision.");

        EnsureSuppressWhenMinimizedRegistry();

        return await ui.InvokeAsync(() =>
        {
            if (IsConnected)
            {
                SetPipVisibleCore(showPip);
                return $"Seat 1 is already connected (Session ID {CurrentChildSessionId}, PiP {(pipVisible ? "visible" : "hidden")}).";
            }

            StopSeatCore();

            try
            {
                var form = BuildPipForm();
                RdpClientAxHost? host = null;
                Exception? lastAxErr = null;
                foreach (var clsid in new[] { RdpClientV9NotSafeClsid, RdpClientV10NotSafeClsid, RdpClientV11NotSafeClsid, RdpClientV8NotSafeClsid })
                {
                    try
                    {
                        var candidate = new RdpClientAxHost(clsid) { Dock = Forms.DockStyle.Fill };
                        ((System.ComponentModel.ISupportInitialize)candidate).BeginInit();
                        form.Controls.Add(candidate);
                        form.Controls.SetChildIndex(candidate, 0);
                        form.CreateControl();
                        ((System.ComponentModel.ISupportInitialize)candidate).EndInit();
                        candidate.CreateControl();
                        if (candidate.GetOcx() is not null)
                        {
                            host = candidate;
                            break;
                        }
                        form.Controls.Remove(candidate);
                        candidate.Dispose();
                    }
                    catch (Exception ex)
                    {
                        lastAxErr = ex;
                    }
                }

                if (host is null)
                {
                    form.Dispose();
                    throw new Miss($"Could not initialize mstscax.dll RDP control: {lastAxErr?.Message ?? "no ActiveX OCX"}.");
                }

                var ocx = host.GetOcx() ?? throw new Miss("RDP ActiveX returned null OCX.");
                if (ocx is IMsRdpExtendedSettings ext)
                {
                    object enableChild = true;
                    ext.SetProperty("ConnectToChildSession", ref enableChild);
                }
                else
                {
                    form.Dispose();
                    throw new Miss("RDP ActiveX does not expose IMsRdpExtendedSettings (ConnectToChildSession).");
                }

                SetComProperty(ocx, "Server", "localhost");
                SetComProperty(ocx, "DesktopWidth", SeatDesktopWidth);
                SetComProperty(ocx, "DesktopHeight", SeatDesktopHeight);
                SetComProperty(ocx, "ColorDepth", 32);
                TrySetAdvancedProperty(ocx, "SmartSizing", true);
                TrySetAdvancedProperty(ocx, "DisplayConnectionBar", false);
                TrySetAdvancedProperty(ocx, "AuthenticationLevel", 0);
                // Required for local Child Session loopback (without CredSSP, Connect() throws E_INVALIDARG).
                try
                {
                    var adv9 = ocx.GetType().InvokeMember("AdvancedSettings9", BindingFlags.GetProperty, null, ocx, Array.Empty<object>());
                    adv9?.GetType().InvokeMember("EnableCredSspSupport", BindingFlags.SetProperty, null, adv9, new object[] { true });
                }
                catch
                {
                    TrySetAdvancedProperty(ocx, "EnableCredSspSupport", true);
                }

                pipForm = form;
                rdpHost = host;

                // Show briefly off-screen before Connect so mstscax creates its inner IHWindowClass surface.
                form.ShowInTaskbar = showPip;
                form.Opacity = showPip ? 1.0 : 0.0;
                if (showPip)
                    PositionPipCorner(form);
                else
                    form.Location = new Drawing.Point(-32000, -32000);
                form.Show();

                InvokeComMethod(ocx, "Connect");

                connected = true;
                pipVisible = showPip;
                var initialId = CurrentChildSessionId;
                statusText = initialId > 0 ? $"Connected (Session {initialId})" : "Connecting...";
                if (statusLabel is not null) statusLabel.Text = initialId > 0 ? "● SEAT 1 LIVE" : "● CONNECTING";
                StateChanged?.Invoke();

                _ = Task.Delay(1500).ContinueWith(_ =>
                {
                    if (disposed || !connected) return;
                    var cid = CurrentChildSessionId;
                    if (cid > 0)
                    {
                        ui.BeginInvoke(() =>
                        {
                            if (disposed || !connected) return;
                            statusText = $"Connected (Session {cid})";
                            if (statusLabel is not null) statusLabel.Text = "● SEAT 1 LIVE";
                            StateChanged?.Invoke();
                        });
                    }
                }, TaskScheduler.Default);

                return $"Seat 1 started via Windows Child Session (1280×720, PiP {(showPip ? "visible" : "hidden")}).";
            }
            catch (Miss)
            {
                StopSeatCore();
                throw;
            }
            catch (Exception ex)
            {
                Native.Log("seat start", ex);
                StopSeatCore();
                var real = ex is TargetInvocationException tie && tie.InnerException is not null ? tie.InnerException : ex;
                var code = real is COMException or NotImplementedException ? $" (0x{real.HResult:X8})" : "";
                throw new Miss($"Failed to start Seat 1: {real.Message}{code}");
            }
        });
    }

    public void SetPipVisible(bool visible)
    {
        if (disposed) return;
        if (ui.CheckAccess()) SetPipVisibleCore(visible);
        else ui.BeginInvoke(() => SetPipVisibleCore(visible));
    }

    public void StopSeat()
    {
        if (ui.CheckAccess()) StopSeatCore();
        else ui.Invoke(StopSeatCore);
    }

    public Glimpse CaptureSeatGlimpse(int maxWidth = 1280)
    {
        if (!IsConnected)
            throw new Miss("Seat 1 is not connected. Run apptool seat start first.");

        return ui.Invoke(() =>
        {
            var hwnd = rdpHost?.Handle ?? 0;
            if (hwnd == 0) throw new Miss("Seat 1 window handle unavailable.");
            int w = Math.Max(320, rdpHost!.Width);
            int h = Math.Max(180, rdpHost.Height);
            using var bmp = new Drawing.Bitmap(w, h, Imaging.PixelFormat.Format32bppArgb);
            bool ok;
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(Drawing.Color.Black);
                var hdc = g.GetHdc();
                try
                {
                    ok = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT);
                    if (!ok) ok = PrintWindow(hwnd, hdc, 0);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            if (!ok)
                throw new Miss("Could not capture Seat 1 frame via PrintWindow.");

            var (jpeg, outW, outH) = BackgroundWindowDriver.EncodeScaledJpeg(bmp, maxWidth, 82L);
            return new Glimpse(jpeg, outW, outH, new RectD(0, 0, SeatDesktopWidth, SeatDesktopHeight), whole: false);
        });
    }

    public string ClickSeat(int x, int y, bool rightClick = false, bool doubleClick = false)
    {
        EnsureConnected();
        return ui.Invoke(() =>
        {
            var (surface, sx, sy) = MapToInputSurface(x, y);
            var lParam = MakeLParam(sx, sy);
            PostMessageW(surface, WM_MOUSEMOVE, 0, lParam);
            if (rightClick)
            {
                PostMessageW(surface, WM_RBUTTONDOWN, (nint)MK_RBUTTON, lParam);
                PostMessageW(surface, WM_RBUTTONUP, 0, lParam);
                return $"Right-clicked Seat 1 at ({x},{y}).";
            }
            if (doubleClick)
            {
                PostMessageW(surface, WM_LBUTTONDOWN, (nint)MK_LBUTTON, lParam);
                PostMessageW(surface, WM_LBUTTONUP, 0, lParam);
                PostMessageW(surface, WM_LBUTTONDBLCLK, (nint)MK_LBUTTON, lParam);
                PostMessageW(surface, WM_LBUTTONUP, 0, lParam);
                return $"Double-clicked Seat 1 at ({x},{y}).";
            }
            PostMessageW(surface, WM_LBUTTONDOWN, (nint)MK_LBUTTON, lParam);
            PostMessageW(surface, WM_LBUTTONUP, 0, lParam);
            return $"Clicked Seat 1 at ({x},{y}).";
        });
    }

    public string TypeSeat(string text, bool submit = false)
    {
        EnsureConnected();
        return ui.Invoke(() =>
        {
            var surface = FindInputSurfaceHwnd();
            foreach (var ch in text ?? "")
                PostMessageW(surface, WM_CHAR, ch, 1);
            if (submit) SendVirtualKey(surface, VK_RETURN);
            return $"Typed {(text ?? "").Length} char(s) into Seat 1{(submit ? " + Enter" : "")}.";
        });
    }

    public string KeySeat(string keyName)
    {
        EnsureConnected();
        var vk = MultiSeatProtocol.ParseKeyNameToVirtualKey(keyName);
        if (vk == 0)
            throw new Miss($"Unsupported key '{keyName}'. Try enter, tab, escape, backspace, space, arrows, a-z, 0-9, f1-f12.");
        return ui.Invoke(() =>
        {
            var surface = FindInputSurfaceHwnd();
            SendVirtualKey(surface, vk);
            return $"Sent '{keyName}' to Seat 1.";
        });
    }

    public string ScrollSeat(int lines, int? x = null, int? y = null)
    {
        EnsureConnected();
        return ui.Invoke(() =>
        {
            var (surface, sx, sy) = MapToInputSurface(x ?? SeatDesktopWidth / 2, y ?? SeatDesktopHeight / 2);
            PostMessageW(surface, WM_MOUSEWHEEL, (nint)((lines * WHEEL_DELTA) << 16), MakeLParam(sx, sy));
            return $"Scrolled Seat 1 by {lines} line(s).";
        });
    }

    private void SetPipVisibleCore(bool visible)
    {
        if (pipForm is null || pipForm.IsDisposed) return;
        pipVisible = visible;
        if (visible)
        {
            PositionPipCorner(pipForm);
            pipForm.ShowInTaskbar = true;
            pipForm.Opacity = 1.0;
            pipForm.TopMost = true;
            if (!pipForm.Visible) pipForm.Show();
        }
        else
        {
            pipForm.Opacity = 0.0;
            pipForm.ShowInTaskbar = false;
            pipForm.Location = new Drawing.Point(-32000, -32000);
        }
        StateChanged?.Invoke();
    }

    private void StopSeatCore()
    {
        var wasConnected = connected;
        connected = false;
        pipVisible = false;
        if (rdpHost is not null)
        {
            try
            {
                if (rdpHost.GetOcx() is { } ocx)
                    InvokeComMethod(ocx, "Disconnect");
            }
            catch { }
            try { rdpHost.Dispose(); } catch { }
            rdpHost = null;
        }
        if (pipForm is not null)
        {
            try { pipForm.Close(); pipForm.Dispose(); } catch { }
            pipForm = null;
            statusLabel = null;
        }
        statusText = "Idle";
        if (wasConnected) StateChanged?.Invoke();
    }

    private sealed class ResizablePipForm : Forms.Form
    {
        private const int WmNcHitTest = 0x0084;
        private const int HtLeft = 10;
        private const int HtRight = 11;
        private const int HtTop = 12;
        private const int HtTopLeft = 13;
        private const int HtTopRight = 14;
        private const int HtBottom = 15;
        private const int HtBottomLeft = 16;
        private const int HtBottomRight = 17;
        private const int EdgeGrip = 6;
        private const int CornerGrip = 14;

        public ResizablePipForm()
        {
            DoubleBuffered = true;
            SetStyle(Forms.ControlStyles.ResizeRedraw, true);
        }

        protected override void WndProc(ref Forms.Message m)
        {
            if (m.Msg == WmNcHitTest)
            {
                var lp = m.LParam.ToInt64();
                var sx = (short)(lp & 0xFFFF);
                var sy = (short)((lp >> 16) & 0xFFFF);
                var pt = PointToClient(new Drawing.Point(sx, sy));

                bool left = pt.X <= EdgeGrip;
                bool right = pt.X >= ClientSize.Width - EdgeGrip;
                bool top = pt.Y <= EdgeGrip;
                bool bottom = pt.Y >= ClientSize.Height - EdgeGrip;
                bool cornerRight = pt.X >= ClientSize.Width - CornerGrip;
                bool cornerBottom = pt.Y >= ClientSize.Height - CornerGrip;
                bool cornerLeft = pt.X <= CornerGrip;
                bool cornerTop = pt.Y <= CornerGrip;

                if (cornerBottom && cornerRight) { m.Result = (nint)HtBottomRight; return; }
                if (cornerBottom && cornerLeft) { m.Result = (nint)HtBottomLeft; return; }
                if (cornerTop && cornerRight) { m.Result = (nint)HtTopRight; return; }
                if (cornerTop && cornerLeft) { m.Result = (nint)HtTopLeft; return; }
                if (left) { m.Result = (nint)HtLeft; return; }
                if (right) { m.Result = (nint)HtRight; return; }
                if (top) { m.Result = (nint)HtTop; return; }
                if (bottom) { m.Result = (nint)HtBottom; return; }
            }
            base.WndProc(ref m);
        }
    }

    private Forms.Form BuildPipForm()
    {
        var accent = Drawing.Color.FromArgb(0x00, 0xE5, 0xFF);
        var bg = Drawing.Color.FromArgb(0x07, 0x0E, 0x1A);
        var headerBg = Drawing.Color.FromArgb(0x0A, 0x16, 0x26);

        var form = new ResizablePipForm
        {
            Text = "J.A.R.V.I.S // SEAT 1",
            FormBorderStyle = Forms.FormBorderStyle.None,
            StartPosition = Forms.FormStartPosition.Manual,
            Width = 460,
            Height = 290,
            MinimumSize = new Drawing.Size(320, 200),
            BackColor = bg,
            TopMost = true,
            Padding = new Forms.Padding(4),
        };

        form.Paint += (_, e) =>
        {
            using var pen = new Drawing.Pen(accent, 1.2f);
            e.Graphics.DrawRectangle(pen, 0, 0, form.Width - 1, form.Height - 1);
            // Subtle bottom-right diagonal corner resize grip indicator.
            using var gripPen = new Drawing.Pen(Drawing.Color.FromArgb(0xB0, 0x00, 0xE5, 0xFF), 1.4f);
            int w = form.Width, h = form.Height;
            e.Graphics.DrawLine(gripPen, w - 12, h - 2, w - 2, h - 12);
            e.Graphics.DrawLine(gripPen, w - 8, h - 2, w - 2, h - 8);
            e.Graphics.DrawLine(gripPen, w - 4, h - 2, w - 2, h - 4);
        };

        var header = new Forms.Panel
        {
            Dock = Forms.DockStyle.Top,
            Height = 30,
            BackColor = headerBg,
        };
        header.MouseDown += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Left) return;
            ReleaseCapture();
            SendMessageW(form.Handle, 0xA1 /* WM_NCLBUTTONDOWN */, 0x2 /* HTCAPTION */, 0);
        };

        var title = new Forms.Label
        {
            Text = "J.A.R.V.I.S // SEAT 1",
            ForeColor = accent,
            Font = new Drawing.Font("Consolas", 8.5f, Drawing.FontStyle.Bold),
            AutoSize = true,
            Location = new Drawing.Point(10, 8),
        };
        title.MouseDown += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Left) return;
            ReleaseCapture();
            SendMessageW(form.Handle, 0xA1, 0x2, 0);
        };

        statusLabel = new Forms.Label
        {
            Text = "● CONNECTING",
            ForeColor = Drawing.Color.FromArgb(0x4E, 0xE6, 0xA8),
            Font = new Drawing.Font("Consolas", 7.5f, Drawing.FontStyle.Bold),
            AutoSize = true,
            Location = new Drawing.Point(175, 9),
        };

        var stopBtn = MakeHeaderButton("STOP", Drawing.Color.FromArgb(0xFF, 0x6B, 0x7A));
        stopBtn.Dock = Forms.DockStyle.Right;
        stopBtn.Width = 52;
        stopBtn.Click += (_, _) => StopSeatCore();

        var hideBtn = MakeHeaderButton("HIDE", accent);
        hideBtn.Dock = Forms.DockStyle.Right;
        hideBtn.Width = 52;
        hideBtn.Click += (_, _) => SetPipVisibleCore(false);

        header.Controls.Add(title);
        header.Controls.Add(statusLabel);
        header.Controls.Add(hideBtn);
        header.Controls.Add(stopBtn);
        form.Controls.Add(header);
        return form;
    }

    private static Forms.Button MakeHeaderButton(string text, Drawing.Color fg)
    {
        var btn = new Forms.Button
        {
            Text = text,
            FlatStyle = Forms.FlatStyle.Flat,
            ForeColor = fg,
            BackColor = Drawing.Color.Transparent,
            Font = new Drawing.Font("Consolas", 7.5f, Drawing.FontStyle.Bold),
            Cursor = Forms.Cursors.Hand,
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = Drawing.Color.FromArgb(0x16, 0x2E, 0x47);
        return btn;
    }

    private static void PositionPipCorner(Forms.Form form)
    {
        var wa = Forms.Screen.PrimaryScreen?.WorkingArea ?? new Drawing.Rectangle(0, 0, 1280, 720);
        int x = Math.Max(wa.Left + 12, wa.Right - form.Width - 18);
        int y = Math.Max(wa.Top + 12, wa.Bottom - form.Height - 84);
        form.Location = new Drawing.Point(x, y);
    }

    private (nint Surface, int X, int Y) MapToInputSurface(int virtualX, int virtualY)
    {
        var surface = FindInputSurfaceHwnd();
        if (GetClientRect(surface, out var rc) && rc.Right > 1 && rc.Bottom > 1)
        {
            int sx = (int)Math.Round(Math.Clamp(virtualX, 0, SeatDesktopWidth) * (rc.Right / (double)SeatDesktopWidth));
            int sy = (int)Math.Round(Math.Clamp(virtualY, 0, SeatDesktopHeight) * (rc.Bottom / (double)SeatDesktopHeight));
            return (surface, sx, sy);
        }
        return (surface, Math.Clamp(virtualX, 0, SeatDesktopWidth), Math.Clamp(virtualY, 0, SeatDesktopHeight));
    }

    private nint FindInputSurfaceHwnd()
    {
        if (rdpHost is null || rdpHost.Handle == 0) return 0;
        nint foundIh = 0;
        nint foundFallback = 0;
        var sb = new StringBuilder(128);
        EnumChildWindows(rdpHost.Handle, (child, _) =>
        {
            sb.Clear();
            GetClassNameW(child, sb, sb.Capacity);
            var cls = sb.ToString();
            if (cls.Equals("IHWindowClass", StringComparison.Ordinal))
            {
                foundIh = child;
                return false;
            }
            if (foundFallback == 0 && (cls.Equals("OPContainerClass", StringComparison.Ordinal) || cls.Equals("UIMainClass", StringComparison.Ordinal)))
                foundFallback = child;
            return true;
        }, 0);
        return foundIh != 0 ? foundIh : (foundFallback != 0 ? foundFallback : rdpHost.Handle);
    }

    private static void SendVirtualKey(nint hwnd, uint vk)
    {
        var scan = MapVirtualKeyW(vk, 0);
        nint downL = (nint)(1 | (scan << 16));
        nint upL = (nint)(1 | (scan << 16) | (1u << 30) | (1u << 31));
        PostMessageW(hwnd, WM_KEYDOWN, (nint)vk, downL);
        PostMessageW(hwnd, WM_KEYUP, (nint)vk, upL);
    }

    private void EnsureConnected()
    {
        if (!IsConnected)
            throw new Miss("Seat 1 is not connected. Run apptool seat start first.");
    }

    private void SetStatus(string text)
    {
        statusText = text;
        StateChanged?.Invoke();
    }

    private static nint MakeLParam(int x, int y) => (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    private static void SetComProperty(object ocx, string name, object value) =>
        ocx.GetType().InvokeMember(name, BindingFlags.SetProperty, null, ocx, new[] { value });

    private static void InvokeComMethod(object ocx, string name) =>
        ocx.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, ocx, Array.Empty<object>());

    private static void TrySetAdvancedProperty(object ocx, string name, object value)
    {
        foreach (var ifaceProp in new[] { "AdvancedSettings9", "AdvancedSettings7", "AdvancedSettings2" })
        {
            try
            {
                var adv = ocx.GetType().InvokeMember(ifaceProp, BindingFlags.GetProperty, null, ocx, Array.Empty<object>());
                if (adv is null) continue;
                adv.GetType().InvokeMember(name, BindingFlags.SetProperty, null, adv, new[] { value });
                return;
            }
            catch { }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { StopSeat(); } catch { }
    }
}
