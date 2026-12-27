using System.Buffers;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using JARVIS.Core;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// Pooled BGRA32 screen capture frame backed by <see cref="ArrayPool{T}.Shared"/>.
/// Allows Vision encoding and WinRT OCR to share 1 BGRA buffer without 30-100 MB LOH churn.
/// </summary>
internal sealed class PooledFrame : IDisposable
{
    private byte[]? buffer;
    private bool disposed;

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;
    public int ByteLength => Stride * Height;
    public RectD DesktopArea { get; }
    public bool UsedWgc { get; }

    public byte[] Buffer => buffer ?? throw new ObjectDisposedException(nameof(PooledFrame));

    public PooledFrame(byte[] pooledBuffer, int width, int height, RectD desktopArea, bool usedWgc)
    {
        buffer = pooledBuffer;
        Width = width;
        Height = height;
        DesktopArea = desktopArea;
        UsedWgc = usedWgc;
    }

    /// <summary>Creates a WinRT <see cref="SoftwareBitmap"/> copy from this pooled BGRA buffer for OCR.</summary>
    public SoftwareBitmap CreateSoftwareBitmap()
    {
        var buf = Buffer;
        using var writer = new DataWriter();
        if (buf.Length == ByteLength)
        {
            writer.WriteBytes(buf);
        }
        else
        {
            // ArrayPool returns arrays >= requested size; slice via Buffer.BlockCopy only if larger,
            // or write exact ByteLength using IBufferByteAccess when available.
            var ibuf = new Windows.Storage.Streams.Buffer((uint)ByteLength) { Length = (uint)ByteLength };
            if (ScreenLook.TryCopyBytesIntoIBuffer(buf, ByteLength, ibuf))
                return SoftwareBitmap.CreateCopyFromBuffer(ibuf, BitmapPixelFormat.Bgra8, Width, Height, BitmapAlphaMode.Premultiplied);

            var exact = new byte[ByteLength];
            System.Buffer.BlockCopy(buf, 0, exact, 0, ByteLength);
            writer.WriteBytes(exact);
        }
        var detached = writer.DetachBuffer();
        return SoftwareBitmap.CreateCopyFromBuffer(detached, BitmapPixelFormat.Bgra8, Width, Height, BitmapAlphaMode.Premultiplied);
    }

    /// <summary>Copies the pooled BGRA pixels into a GDI+ Bitmap (or downscales into outW x outH).</summary>
    public Bitmap ToScaledBitmap(int outW, int outH, bool fastScale = false, bool drawCursor = false)
    {
        var buf = Buffer;
        var pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try
        {
            using var view = new Bitmap(Width, Height, Stride, PixelFormat.Format32bppArgb, pin.AddrOfPinnedObject());
            var dst = new Bitmap(outW, outH, PixelFormat.Format24bppRgb);
            try
            {
                using var g = Graphics.FromImage(dst);
                if (outW == Width && outH == Height)
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(view, 0, 0);
                }
                else
                {
                    if (fastScale)
                    {
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.CompositingQuality = CompositingQuality.HighSpeed;
                    }
                    else
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                    }
                    using var attrs = new ImageAttributes();
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(view, new Rectangle(0, 0, outW, outH), 0, 0, Width, Height, GraphicsUnit.Pixel, attrs);
                }

                if (drawCursor)
                {
                    var scaleX = (double)outW / Math.Max(1, Width);
                    var scaleY = (double)outH / Math.Max(1, Height);
                    if (Math.Abs(scaleX - 1.0) < 0.01 && Math.Abs(scaleY - 1.0) < 0.01)
                        ScreenLook.DrawCursor(g, (int)Math.Round(DesktopArea.MinX), (int)Math.Round(DesktopArea.MinY), outW, outH);
                    else
                        ScreenLook.DrawCursorScaled(g, DesktopArea, outW, outH);
                }
                return dst;
            }
            catch
            {
                dst.Dispose();
                throw;
            }
        }
        finally
        {
            if (pin.IsAllocated) pin.Free();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var b = Interlocked.Exchange(ref buffer, null);
        if (b is not null)
            ArrayPool<byte>.Shared.Return(b);
    }
}

/// <summary>
/// Captures single JPEG screenshots in memory (never written to disk) for multimodal Gemini grounding.
/// Features:
/// - Saliency-Ranked 64-SoM with 4x3 spatial grid stratification &amp; active popup/dialog priority
/// - Win11 <c>Windows.Graphics.Capture</c> (<c>IsBorderRequired = false</c>) zero-copy single-frame capture
///   with clean fallback to pooled GDI BitBlt (sharing 1 BGRA buffer between Vision + OCR with zero LOH churn)
/// - Fast 2-4 ms pixel-diff frame settlement check (<see cref="HasFrameSettled"/>) for <c>Engine.Settled()</c>.
/// Excludes password managers and respects <c>WDA_EXCLUDEFROMCAPTURE</c>.
/// </summary>
internal static class ScreenLook
{
    public const double StandardLongest = 1280.0;
    public const double HighLongest = 1600.0;
    public const long StandardJpegQuality = 78L;
    public const long HighJpegQuality = 86L;

    public const int MaxMarks = 64;

    private static readonly Regex SecretApp = new(
        @"(?i)(1password|agilebits|bitwarden|keepass|dashlane|lastpass|enpass|nordpass|proton\.?pass|roboform|keeper|strongbox)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex VisualWorkspaceApp = new(
        @"(?i)(mspaint|krita|photoshop|figma|blender|gimp|capcut|obs64|premiere|resolve|inkscape|aseprite)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);

    // ---- GDI32 / D3D11 / WinRT WGC interop ---------------------------------------------------------------------

    private const int SRCCOPY = 0x00CC0020;
    private const int HALFTONE = 4;
    private const uint DIB_RGB_COLORS = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint hdc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint hObj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint hdcDest, int xDest, int yDest, int w, int h, nint hdcSrc, int xSrc, int ySrc, int rop);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint hdcDest, int xDest, int yDest, int wDest, int hDest, nint hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint hdc, int mode);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    // D3D11 + WinRT WGC single-frame zero-copy interop
    private static readonly Guid IidDxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidGraphicsCaptureSession3 = new("F2CDD966-22AE-5EA1-9596-3A289344C3BE");
    private static readonly Guid IidBufferByteAccess = new("905A0FEF-BC53-11DF-8C49-001E4FC686DA");

    private const int D3dDriverTypeHardware = 1;
    private const int D3dDriverTypeWarp = 5;
    private const uint D3d11CreateDeviceBgraSupport = 0x20;
    private const uint D3d11SdkVersion = 7;

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        nint adapter,
        int driverType,
        nint software,
        uint flags,
        nint featureLevels,
        uint featureLevelsCount,
        uint sdkVersion,
        out nint device,
        out uint featureLevel,
        out nint immediateContext);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out nint hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateForWindowFn(nint factory, nint hwnd, ref Guid iid, out nint itemPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PutIsBorderRequiredFn(nint session3, [MarshalAs(UnmanagedType.U1)] bool value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBufferPtrFn(nint bufferByteAccess, out nint ptr);

    private static readonly object WgcGate = new();
    private static IDirect3DDevice? cachedWinRtDevice;
    private static bool wgcPermanentlyDisabled;

    public static bool Secret(string? exe) => !string.IsNullOrEmpty(exe) && SecretApp.IsMatch(exe);

    /// <summary>
    /// True when the front app is a visual/creative/media workspace or exposes very sparse UIA targets (&lt; 8),
    /// signalling that high-resolution screenshots and a coordinate grid will aid visual grounding.
    /// </summary>
    public static bool IsVisualWorkspace(string? exe, int targetCount) =>
        targetCount < 8 || (!string.IsNullOrEmpty(exe) && VisualWorkspaceApp.IsMatch(exe));

    /// <summary>The root window PID currently visible at a physical desktop coordinate (walks past WacOS titlebar/shell chrome).</summary>
    public static int OwnerAt(PointD point)
    {
        var px = (int)Math.Round(point.X);
        var py = (int)Math.Round(point.Y);
        var hit = WindowFromPoint(new POINT { X = px, Y = py });
        if (hit == 0) return 0;
        var root = GetAncestor(hit, GA_ROOT);
        if (root == 0) root = hit;
        for (int hops = 0; root != 0 && hops < 12; hops++)
        {
            var pid = Pid(root);
            var exe = Path.GetFileName(Front.ExePathOf(pid) ?? "");
            var isChrome = string.Equals(exe, "WacOSTitleBars.exe", StringComparison.OrdinalIgnoreCase) || Front.IsShell(root);
            if (!isChrome) return pid;
            var next = GetWindow(root, GW_HWNDNEXT);
            root = 0;
            while (next != 0)
            {
                if (IsWindowVisible(next) && !Cloaked(next))
                {
                    var r = FrameRect(next);
                    if (px >= r.Left && px < r.Right && py >= r.Top && py < r.Bottom) { root = next; break; }
                }
                next = GetWindow(next, GW_HWNDNEXT);
            }
        }
        return 0;
    }

    // ---- Pooled WGC / BitBlt capture (shared between Vision + OCR) ---------------------------------------------

    /// <summary>
    /// Captures a window or desktop rectangle into a single <see cref="PooledFrame"/> BGRA buffer.
    /// Prefers Win11 borderless <c>Windows.Graphics.Capture</c> (<c>IsBorderRequired = false</c>) for single-window
    /// captures with no floating popups, and falls back seamlessly to pooled GDI BitBlt on Win10 or multi-popup/whole captures.
    /// </summary>
    public static PooledFrame? CaptureWindowPooled(nint hwnd, RECT desktopRect, bool allowWgc = true, bool includeCursor = true)
    {
        int w = desktopRect.Right - desktopRect.Left;
        int h = desktopRect.Bottom - desktopRect.Top;
        if (w <= 8 || h <= 8) return null;
        var area = new RectD(desktopRect.Left, desktopRect.Top, w, h);

        if (allowWgc && hwnd != 0 && Environment.OSVersion.Version.Build >= 22000 && !wgcPermanentlyDisabled)
        {
            var wgcFrame = TryCaptureWindowWgc(hwnd, area, includeCursor);
            if (wgcFrame is not null)
                return wgcFrame;
        }

        return CaptureRegionBitBltPooled(desktopRect.Left, desktopRect.Top, w, h);
    }

    /// <summary>Captures an arbitrary desktop region into an ArrayPool-backed BGRA32 buffer via GDI BitBlt (zero LOH churn).</summary>
    public static PooledFrame? CaptureRegionBitBltPooled(int left, int top, int w, int h)
    {
        if (w <= 2 || h <= 2) return null;
        var screenDc = GetDC(0);
        if (screenDc == 0) return null;
        nint memDc = 0, dib = 0, oldObj = 0;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == 0) return null;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down BGRA32
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0,
                },
            };

            dib = CreateDIBSection(memDc, ref bmi, DIB_RGB_COLORS, out var bitsPtr, 0, 0);
            if (dib == 0 || bitsPtr == 0) return null;

            oldObj = SelectObject(memDc, dib);
            if (!BitBlt(memDc, 0, 0, w, h, screenDc, left, top, SRCCOPY))
                return null;

            int byteLen = w * h * 4;
            var pooled = ArrayPool<byte>.Shared.Rent(byteLen);
            try
            {
                Marshal.Copy(bitsPtr, pooled, 0, byteLen);
                return new PooledFrame(pooled, w, h, new RectD(left, top, w, h), usedWgc: false);
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(pooled);
                throw;
            }
        }
        finally
        {
            if (oldObj != 0 && memDc != 0) SelectObject(memDc, oldObj);
            if (dib != 0) DeleteObject(dib);
            if (memDc != 0) DeleteDC(memDc);
            _ = ReleaseDC(0, screenDc);
        }
    }

    private static PooledFrame? TryCaptureWindowWgc(nint hwnd, RectD desktopArea, bool includeCursor)
    {
        try
        {
            if (!GraphicsCaptureSession.IsSupported())
            {
                wgcPermanentlyDisabled = true;
                return null;
            }
            var device = EnsureWinRtD3dDevice();
            if (device is null) return null;

            var item = CreateCaptureItemForWindow(hwnd);
            if (item is null) return null;
            var size = item.Size;
            if (size.Width <= 8 || size.Height <= 8) return null;

            using var framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                1,
                size);
            using var session = framePool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = includeCursor;

            // Strictly enforce IsBorderRequired = false on Win11 so JARVIS never flashes a yellow capture border.
            if (!TryDisableCaptureBorder(session))
                return null;

            using var arrived = new ManualResetEventSlim(false);
            framePool.FrameArrived += (_, _) => arrived.Set();
            session.StartCapture();

            if (!arrived.Wait(110))
                return null;

            using var frame = framePool.TryGetNextFrame();
            if (frame?.Surface is null)
                return null;

            var copyTask = SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask();
            if (!copyTask.Wait(140))
                return null;
            using var swBmp = copyTask.Result;
            if (swBmp is null || swBmp.PixelWidth <= 8 || swBmp.PixelHeight <= 8)
                return null;

            int fw = swBmp.PixelWidth;
            int fh = swBmp.PixelHeight;
            int byteLen = fw * fh * 4;
            var ibuf = new Windows.Storage.Streams.Buffer((uint)byteLen) { Length = (uint)byteLen };
            swBmp.CopyToBuffer(ibuf);

            var pooled = ArrayPool<byte>.Shared.Rent(byteLen);
            try
            {
                if (!TryCopyIBufferToBytes(ibuf, pooled, byteLen))
                {
                    using var reader = DataReader.FromBuffer(ibuf);
                    var exact = new byte[byteLen];
                    reader.ReadBytes(exact);
                    System.Buffer.BlockCopy(exact, 0, pooled, 0, byteLen);
                }
                return new PooledFrame(pooled, fw, fh, desktopArea, usedWgc: true);
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(pooled);
                throw;
            }
        }
        catch (Exception e)
        {
            Log("wgc capture", e);
            return null;
        }
    }

    private static IDirect3DDevice? EnsureWinRtD3dDevice()
    {
        lock (WgcGate)
        {
            if (cachedWinRtDevice is not null) return cachedWinRtDevice;
            if (wgcPermanentlyDisabled) return null;

            nint dev = 0, ctx = 0, dxgi = 0, inspectable = 0;
            try
            {
                int hr = D3D11CreateDevice(0, D3dDriverTypeHardware, 0, D3d11CreateDeviceBgraSupport, 0, 0, D3d11SdkVersion, out dev, out _, out ctx);
                if (hr < 0 || dev == 0)
                    hr = D3D11CreateDevice(0, D3dDriverTypeWarp, 0, D3d11CreateDeviceBgraSupport, 0, 0, D3d11SdkVersion, out dev, out _, out ctx);
                if (hr < 0 || dev == 0)
                {
                    wgcPermanentlyDisabled = true;
                    return null;
                }

                var iid = IidDxgiDevice;
                hr = Marshal.QueryInterface(dev, in iid, out dxgi);
                if (hr < 0 || dxgi == 0)
                {
                    wgcPermanentlyDisabled = true;
                    return null;
                }

                hr = CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable);
                if (hr < 0 || inspectable == 0)
                {
                    wgcPermanentlyDisabled = true;
                    return null;
                }

                cachedWinRtDevice = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                return cachedWinRtDevice;
            }
            catch
            {
                wgcPermanentlyDisabled = true;
                return null;
            }
            finally
            {
                if (inspectable != 0) Marshal.Release(inspectable);
                if (dxgi != 0) Marshal.Release(dxgi);
                if (ctx != 0) Marshal.Release(ctx);
                if (dev != 0) Marshal.Release(dev);
            }
        }
    }

    private static GraphicsCaptureItem? CreateCaptureItemForWindow(nint hwnd)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        nint hstr = 0, factory = 0, itemPtr = 0;
        try
        {
            if (WindowsCreateString(className, className.Length, out hstr) < 0 || hstr == 0)
                return null;
            var interopIid = IidGraphicsCaptureItemInterop;
            if (RoGetActivationFactory(hstr, ref interopIid, out factory) < 0 || factory == 0)
                return null;

            var vtable = Marshal.ReadIntPtr(factory);
            var createForWindow = Marshal.GetDelegateForFunctionPointer<CreateForWindowFn>(Marshal.ReadIntPtr(vtable, 3 * nint.Size));
            var itemIid = IidGraphicsCaptureItem;
            if (createForWindow(factory, hwnd, ref itemIid, out itemPtr) < 0 || itemPtr == 0)
                return null;

            return WinRT.MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (itemPtr != 0) Marshal.Release(itemPtr);
            if (factory != 0) Marshal.Release(factory);
            if (hstr != 0) _ = WindowsDeleteString(hstr);
        }
    }

    private static bool TryDisableCaptureBorder(GraphicsCaptureSession session)
    {
        nint session3 = 0;
        try
        {
            var abiPtr = ((WinRT.IWinRTObject)session).NativeObject.ThisPtr;
            if (abiPtr == 0) return false;
            var iid = IidGraphicsCaptureSession3;
            if (Marshal.QueryInterface(abiPtr, in iid, out session3) < 0 || session3 == 0)
                return false;

            // IGraphicsCaptureSession3 vtable: 0..2 IUnknown, 3..5 IInspectable, 6 get_IsBorderRequired, 7 put_IsBorderRequired.
            var vtable = Marshal.ReadIntPtr(session3);
            var putBorder = Marshal.GetDelegateForFunctionPointer<PutIsBorderRequiredFn>(Marshal.ReadIntPtr(vtable, 7 * nint.Size));
            return putBorder(session3, false) >= 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (session3 != 0) Marshal.Release(session3);
        }
    }

    internal static bool TryCopyIBufferToBytes(IBuffer ibuf, byte[] dest, int byteLen)
    {
        nint bba = 0;
        try
        {
            var abiPtr = ((WinRT.IWinRTObject)ibuf).NativeObject.ThisPtr;
            if (abiPtr == 0) return false;
            var iid = IidBufferByteAccess;
            if (Marshal.QueryInterface(abiPtr, in iid, out bba) < 0 || bba == 0)
                return false;
            var vtable = Marshal.ReadIntPtr(bba);
            var getPtr = Marshal.GetDelegateForFunctionPointer<GetBufferPtrFn>(Marshal.ReadIntPtr(vtable, 3 * nint.Size));
            if (getPtr(bba, out var rawPtr) < 0 || rawPtr == 0)
                return false;
            Marshal.Copy(rawPtr, dest, 0, byteLen);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (bba != 0) Marshal.Release(bba);
        }
    }

    internal static bool TryCopyBytesIntoIBuffer(byte[] src, int byteLen, IBuffer ibuf)
    {
        nint bba = 0;
        try
        {
            var abiPtr = ((WinRT.IWinRTObject)ibuf).NativeObject.ThisPtr;
            if (abiPtr == 0) return false;
            var iid = IidBufferByteAccess;
            if (Marshal.QueryInterface(abiPtr, in iid, out bba) < 0 || bba == 0)
                return false;
            var vtable = Marshal.ReadIntPtr(bba);
            var getPtr = Marshal.GetDelegateForFunctionPointer<GetBufferPtrFn>(Marshal.ReadIntPtr(vtable, 3 * nint.Size));
            if (getPtr(bba, out var rawPtr) < 0 || rawPtr == 0)
                return false;
            Marshal.Copy(src, 0, rawPtr, byteLen);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (bba != 0) Marshal.Release(bba);
        }
    }

    // ---- Fast 2-4 ms Pixel-Diff Stability Check (replaces blind 2x full-UIA walks in Engine.Settled) -----------

    /// <summary>
    /// Captures a tiny 64x36 grayscale thumbnail directly via GDI <c>StretchBlt</c> into a 9 KB DIBSection (~1.5-3 ms, zero LOH alloc).
    /// </summary>
    internal static byte[]? CaptureGrayThumbFast(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd) || !IsWindowVisible(hwnd)) return null;
        var r = FrameRect(hwnd);
        int w = r.Right - r.Left;
        int h = r.Bottom - r.Top;
        if (w < 16 || h < 16) return null;

        const int tw = WatchMath.ThumbWidth;
        const int th = WatchMath.ThumbHeight;
        var screenDc = GetDC(0);
        if (screenDc == 0) return null;
        nint memDc = 0, dib = 0, oldObj = 0;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == 0) return null;
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = tw,
                    biHeight = -th,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0,
                },
            };
            dib = CreateDIBSection(memDc, ref bmi, DIB_RGB_COLORS, out var bitsPtr, 0, 0);
            if (dib == 0 || bitsPtr == 0) return null;
            oldObj = SelectObject(memDc, dib);
            SetStretchBltMode(memDc, HALFTONE);
            if (!StretchBlt(memDc, 0, 0, tw, th, screenDc, r.Left, r.Top, w, h, SRCCOPY))
                return null;

            const int bgraBytes = tw * th * 4;
            var tmp = ArrayPool<byte>.Shared.Rent(bgraBytes);
            try
            {
                Marshal.Copy(bitsPtr, tmp, 0, bgraBytes);
                var gray = new byte[tw * th];
                for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
                    gray[i] = (byte)((tmp[p + 2] * 77 + tmp[p + 1] * 150 + tmp[p] * 29) >> 8);
                return gray;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(tmp);
            }
        }
        finally
        {
            if (oldObj != 0 && memDc != 0) SelectObject(memDc, oldObj);
            if (dib != 0) DeleteObject(dib);
            if (memDc != 0) DeleteDC(memDc);
            _ = ReleaseDC(0, screenDc);
        }
    }

    /// <summary>
    /// Fast 2-4 ms per-sample pixel-diff stability check for <c>Engine.Settled()</c>.
    /// Polls tiny 64x36 grayscale window thumbnails every <paramref name="pollMs"/> up to <paramref name="maxWaitMs"/>
    /// and returns true as soon as two consecutive frames visually settle.
    /// </summary>
    public static bool HasFrameSettled(nint hwnd, int pollMs = 90, int maxWaitMs = 450)
    {
        pollMs = Math.Clamp(pollMs, 20, 300);
        maxWaitMs = Math.Clamp(maxWaitMs, pollMs, 2000);
        var clock = Stopwatch.StartNew();
        var prev = CaptureGrayThumbFast(hwnd);
        if (prev is null) return true;

        while (clock.ElapsedMilliseconds < maxWaitMs)
        {
            var remaining = maxWaitMs - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0) break;
            Thread.Sleep(Math.Min(pollMs, remaining));
            var curr = CaptureGrayThumbFast(hwnd);
            if (curr is null) return true;
            var diff = WatchMath.Compare(prev, curr);
            if (diff.MeanDelta < 0.008 && diff.ChangedFraction < 0.015)
                return true;
            prev = curr;
        }
        return false;
    }

    /// <summary>Async non-blocking version of <see cref="HasFrameSettled"/>.</summary>
    public static async Task<bool> HasFrameSettledAsync(nint hwnd, int pollMs = 90, int maxWaitMs = 450, CancellationToken ct = default)
    {
        pollMs = Math.Clamp(pollMs, 20, 300);
        maxWaitMs = Math.Clamp(maxWaitMs, pollMs, 2000);
        var clock = Stopwatch.StartNew();
        var prev = CaptureGrayThumbFast(hwnd);
        if (prev is null) return true;

        while (clock.ElapsedMilliseconds < maxWaitMs && !ct.IsCancellationRequested)
        {
            var remaining = maxWaitMs - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0) break;
            try { await Task.Delay(Math.Min(pollMs, remaining), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }

            var curr = CaptureGrayThumbFast(hwnd);
            if (curr is null) return true;
            var diff = WatchMath.Compare(prev, curr);
            if (diff.MeanDelta < 0.008 && diff.ChangedFraction < 0.015)
                return true;
            prev = curr;
        }
        return false;
    }

    // ---- Screenshot Capture (Vision + Shared OCR) --------------------------------------------------------------

    /// <summary>
    /// Takes a JPEG screenshot of the front window (plus popups) or the whole monitor containing it.
    /// Renders optional coordinate grid and Saliency-Ranked 64-SoM badges onto the in-memory bitmap.
    /// </summary>
    public static Glimpse Take(
        Front front,
        bool whole,
        bool grid = false,
        IReadOnlyList<Target>? marks = null,
        bool highRes = false)
    {
        var (glimpse, _) = TakeCore(front, whole, grid, marks, highRes, runOcr: false);
        return glimpse;
    }

    /// <summary>
    /// Captures a single pooled BGRA frame and produces BOTH a Vision <see cref="Glimpse"/> AND WinRT OCR lines
    /// from the same buffer (zero duplicate capture, zero LOH churn).
    /// </summary>
    public static (Glimpse Glimpse, List<(string Text, RectD Rect)> OcrLines) TakeWithOcr(
        Front front,
        bool whole = false,
        bool grid = false,
        IReadOnlyList<Target>? marks = null,
        bool highRes = false) =>
        TakeCore(front, whole, grid, marks, highRes, runOcr: true);

    private static (Glimpse Glimpse, List<(string Text, RectD Rect)> OcrLines) TakeCore(
        Front front,
        bool whole,
        bool grid,
        IReadOnlyList<Target>? marks,
        bool highRes,
        bool runOcr)
    {
        if (!whole && Secret(front.Exe))
            throw new Miss("I never take pictures of password apps.");

        var screenRect = MonitorBounds(front.Hwnd);
        var popupRects = new List<RectD>();

        RECT target = screenRect;
        bool hasPopups = false;
        if (!whole)
        {
            var r = FrameRect(front.Hwnd);
            foreach (var pop in front.Popups())
            {
                var pr = FrameRect(pop);
                if (pr.Right > pr.Left && pr.Bottom > pr.Top)
                {
                    hasPopups = true;
                    popupRects.Add(new RectD(pr.Left, pr.Top, pr.Right - pr.Left, pr.Bottom - pr.Top));
                    r.Left = Math.Min(r.Left, pr.Left);
                    r.Top = Math.Min(r.Top, pr.Top);
                    r.Right = Math.Max(r.Right, pr.Right);
                    r.Bottom = Math.Max(r.Bottom, pr.Bottom);
                }
            }
            target = new RECT
            {
                Left = Math.Max(r.Left, screenRect.Left),
                Top = Math.Max(r.Top, screenRect.Top),
                Right = Math.Min(r.Right, screenRect.Right),
                Bottom = Math.Min(r.Bottom, screenRect.Bottom),
            };
        }

        var w = target.Right - target.Left;
        var h = target.Bottom - target.Top;
        if (w <= 8 || h <= 8) throw new Miss("That window is not visible on a screen.");

        var area = new RectD(target.Left, target.Top, w, h);
        var maxLongest = highRes ? HighLongest : StandardLongest;
        var quality = highRes ? HighJpegQuality : StandardJpegQuality;
        var (outW, outH) = FitTakeSize(w, h, maxLongest);

        using var pooled = CaptureWindowPooled(front.Hwnd, target, allowWgc: !whole && !hasPopups, includeCursor: true);
        if (pooled is null)
            throw new Miss("Could not capture that window right now.");

        var ocrLines = runOcr ? OcrFallback.RecognizePooledFrame(pooled) : new List<(string, RectD)>();

        using var bmp = pooled.ToScaledBitmap(outW, outH, fastScale: !highRes, drawCursor: !pooled.UsedWgc);
        if (grid) DrawGrid(bmp, step: 100);
        if (marks is { Count: > 0 }) DrawMarks(bmp, area, marks, popupRects);

        return (new Glimpse(EncodeJpeg(bmp, quality), outW, outH, area, whole), ocrLines);
    }

    /// <summary>
    /// Captures a desktop sub-rectangle at 1:1 native pixels (downscaling only above 1600px, and gently upscaling 2x
    /// only when the region is tiny &lt; 260px) so Gemini can inspect fine details and click exact desktop coordinates.
    /// </summary>
    public static Glimpse Crop(Front front, RectD desktopRect, bool grid = true)
    {
        if (Secret(front.Exe))
            throw new Miss("I never take pictures of password apps.");

        if (!double.IsFinite(desktopRect.X) || !double.IsFinite(desktopRect.Y) ||
            !double.IsFinite(desktopRect.Width) || !double.IsFinite(desktopRect.Height))
            throw new Miss("That zoom area is not valid.");

        var screenRect = MonitorBounds(front.Hwnd);
        var left = Math.Max(screenRect.Left, (int)Math.Floor(desktopRect.MinX));
        var top = Math.Max(screenRect.Top, (int)Math.Floor(desktopRect.MinY));
        var right = Math.Min(screenRect.Right, (int)Math.Ceiling(desktopRect.MaxX));
        var bottom = Math.Min(screenRect.Bottom, (int)Math.Ceiling(desktopRect.MaxY));

        var w = right - left;
        var h = bottom - top;
        if (w < 16 || h < 16)
            throw new Miss("That zoom area is too small or outside the screen.");

        var clampedDesktopArea = new RectD(left, top, w, h);
        var (outW, outH) = FitCropSize(w, h);

        using var pooled = CaptureRegionBitBltPooled(left, top, w, h);
        if (pooled is null)
            throw new Miss("Could not capture that zoom area.");

        using var bmp = pooled.ToScaledBitmap(outW, outH, fastScale: false, drawCursor: true);
        if (grid)
        {
            var step = Math.Max(outW, outH) <= 600 ? 50 : 100;
            DrawGrid(bmp, step);
        }

        return new Glimpse(EncodeJpeg(bmp, HighJpegQuality), outW, outH, clampedDesktopArea, whole: false);
    }

    private static RECT MonitorBounds(nint hwnd)
    {
        var mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfoW(mon, ref info)
            ? info.rcMonitor
            : new RECT { Left = 0, Top = 0, Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) };
    }

    private static int RoundPx(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    private static (int Width, int Height) FitTakeSize(int w, int h, double maxLongest)
    {
        var longest = Math.Max(w, h);
        if (longest <= 0) return (1, 1);
        if (longest > maxLongest)
        {
            var scale = maxLongest / longest;
            return (Math.Max(1, RoundPx(w * scale)), Math.Max(1, RoundPx(h * scale)));
        }
        if (w <= 640 && h <= 640)
        {
            var scale = Math.Min(2.0, maxLongest / longest);
            return (Math.Max(1, RoundPx(w * scale)), Math.Max(1, RoundPx(h * scale)));
        }
        return (w, h);
    }

    private static (int Width, int Height) FitCropSize(int w, int h)
    {
        var longest = Math.Max(w, h);
        if (longest <= 0) return (1, 1);
        if (longest > HighLongest)
        {
            var scale = HighLongest / longest;
            return (Math.Max(1, RoundPx(w * scale)), Math.Max(1, RoundPx(h * scale)));
        }
        if (longest < 260)
        {
            return (w * 2, h * 2);
        }
        return (w, h);
    }

    /// <summary>
    /// Draws the real Windows mouse cursor (plus a subtle high-contrast cyan hotspot halo) directly onto
    /// the in-memory capture bitmap so Gemini always sees exactly where the cursor is pointing.
    /// </summary>
    internal static void DrawCursor(Graphics g, int captureLeft, int captureTop, int captureW, int captureH)
    {
        try
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == 0)
                return;

            int hx = ci.ptScreenPos.X - captureLeft;
            int hy = ci.ptScreenPos.Y - captureTop;
            DrawCursorAt(g, ci.hCursor, hx, hy, captureW, captureH);
        }
        catch { }
    }

    internal static void DrawCursorScaled(Graphics g, RectD desktopArea, int outW, int outH)
    {
        try
        {
            if (desktopArea.Width <= 0 || desktopArea.Height <= 0) return;
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == 0)
                return;

            int hx = (int)Math.Round((ci.ptScreenPos.X - desktopArea.MinX) * outW / desktopArea.Width);
            int hy = (int)Math.Round((ci.ptScreenPos.Y - desktopArea.MinY) * outH / desktopArea.Height);
            DrawCursorAt(g, ci.hCursor, hx, hy, outW, outH);
        }
        catch { }
    }

    private static void DrawCursorAt(Graphics g, nint hCursor, int hx, int hy, int captureW, int captureH)
    {
        if (hx < -32 || hy < -32 || hx > captureW + 32 || hy > captureH + 32)
            return;

        if (hx >= 0 && hy >= 0 && hx <= captureW && hy <= captureH)
        {
            var prevSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var shadowPen = new Pen(Color.FromArgb(170, 0, 0, 0), 3.0f);
            using var ringPen = new Pen(Color.FromArgb(225, 0, 212, 255), 1.8f);
            g.DrawEllipse(shadowPen, hx - 9f, hy - 9f, 18f, 18f);
            g.DrawEllipse(ringPen, hx - 9f, hy - 9f, 18f, 18f);
            g.SmoothingMode = prevSmooth;
        }

        if (GetIconInfo(hCursor, out var ii))
        {
            try
            {
                var hdc = g.GetHdc();
                try
                {
                    DrawIconEx(hdc, hx - ii.xHotspot, hy - ii.yHotspot, hCursor, 0, 0, 0, 0, DI_NORMAL);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            finally
            {
                if (ii.hbmMask != 0) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != 0) DeleteObject(ii.hbmColor);
            }
        }
    }

    /// <summary>
    /// Draws a subtle semi-transparent cyan/slate coordinate grid with 4px edge ticks and compact high-contrast
    /// border labels in output picture coordinates strictly onto the in-memory screenshot bitmap.
    /// </summary>
    private static void DrawGrid(Bitmap bmp, int step)
    {
        var w = bmp.Width;
        var h = bmp.Height;
        if (w < 32 || h < 32 || step < 16) return;

        using var g = Graphics.FromImage(bmp);

        g.SmoothingMode = SmoothingMode.None;
        using (var gridPen = new Pen(Color.FromArgb(36, 40, 185, 225), 1f))
        using (var tickPen = new Pen(Color.FromArgb(200, 56, 205, 245), 1f))
        {
            var topTick = Math.Min(4, h - 1);
            var leftTick = Math.Min(4, w - 1);
            for (int x = step; x < w; x += step)
            {
                g.DrawLine(gridPen, x, 0, x, h - 1);
                g.DrawLine(tickPen, x, 0, x, topTick);
            }
            for (int y = step; y < h; y += step)
            {
                g.DrawLine(gridPen, 0, y, w - 1, y);
                g.DrawLine(tickPen, 0, y, leftTick, y);
            }
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fmt = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        using var pillFill = new SolidBrush(Color.FromArgb(196, 15, 23, 42));
        using var pillBorder = new Pen(Color.FromArgb(145, 56, 189, 248), 1f);
        using var textBrush = new SolidBrush(Color.FromArgb(245, 236, 250, 255));

        float lastTopRight = 24f;
        for (int x = step; x < w - 14; x += step)
        {
            var label = x.ToString(CultureInfo.InvariantCulture);
            var sz = g.MeasureString(label, font, PointF.Empty, fmt);
            var pillW = Math.Max(18f, (float)Math.Ceiling(sz.Width) + 6f);
            var pillH = Math.Max(12f, (float)Math.Ceiling(sz.Height) + 2f);
            var rx = Math.Clamp(x - pillW * 0.5f, 24f, Math.Max(24f, w - pillW - 2f));
            const float ry = 4f;
            if (rx <= lastTopRight + 2f || rx + pillW > w - 1f || ry + pillH > h - 1f) continue;

            var rect = new RectangleF(rx, ry, pillW, pillH);
            using var path = CreateRoundedRectPath(rect, 3f);
            g.FillPath(pillFill, path);
            g.DrawPath(pillBorder, path);
            g.DrawString(label, font, textBrush, rect, fmt);
            lastTopRight = rect.Right;
        }

        float lastLeftBottom = 20f;
        for (int y = step; y < h - 10; y += step)
        {
            var label = y.ToString(CultureInfo.InvariantCulture);
            var sz = g.MeasureString(label, font, PointF.Empty, fmt);
            var pillW = Math.Max(18f, (float)Math.Ceiling(sz.Width) + 6f);
            var pillH = Math.Max(12f, (float)Math.Ceiling(sz.Height) + 2f);
            const float rx = 4f;
            var ry = Math.Clamp(y - pillH * 0.5f, 20f, Math.Max(20f, h - pillH - 2f));
            if (ry <= lastLeftBottom + 2f || rx + pillW > w - 1f || ry + pillH > h - 1f) continue;

            var rect = new RectangleF(rx, ry, pillW, pillH);
            using var path = CreateRoundedRectPath(rect, 3f);
            g.FillPath(pillFill, path);
            g.DrawPath(pillBorder, path);
            g.DrawString(label, font, textBrush, rect, fmt);
            lastLeftBottom = rect.Bottom;
        }
    }

    private readonly record struct MarkCandidate(
        int Index,
        double VisLeft,
        double VisTop,
        double VisRight,
        double VisBottom,
        double Score,
        int CellCol,
        int CellRow);

    /// <summary>
    /// Saliency-Ranked 64-SoM badge placement with 4x3 spatial grid stratification:
    /// prioritizes active popups/dialogs and central viewport elements (below top 12% titlebar/tab strip)
    /// while stratifying across 12 spatial cells so dense navbars never starve the main body/canvas.
    /// Badge numbers always preserve exact 1-based <paramref name="marks"/> indices for <c>click N</c>.
    /// </summary>
    private static void DrawMarks(Bitmap bmp, RectD area, IReadOnlyList<Target> marks, IReadOnlyList<RectD>? popupRects = null)
    {
        var outW = bmp.Width;
        var outH = bmp.Height;
        if (area.Width <= 0 || area.Height <= 0 || outW < 16 || outH < 16 || marks.Count == 0) return;

        var scaleX = outW / area.Width;
        var scaleY = outH / area.Height;
        var maxBoxArea = (double)outW * outH * 0.45;

        // Build and score all eligible candidates across a 4x3 spatial grid.
        const int GridCols = 4, GridRows = 3;
        var cells = new List<MarkCandidate>[GridCols * GridRows];
        for (int c = 0; c < cells.Length; c++) cells[c] = new List<MarkCandidate>();

        for (int i = 0; i < marks.Count; i++)
        {
            var t = marks[i];
            var r = t.Rect;
            if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Width) || !double.IsFinite(r.Height))
                continue;
            if (r.Width <= 0 || r.Height <= 0)
                continue;

            var pxLeft = (r.MinX - area.MinX) * scaleX;
            var pxTop = (r.MinY - area.MinY) * scaleY;
            var pxRight = (r.MaxX - area.MinX) * scaleX;
            var pxBottom = (r.MaxY - area.MinY) * scaleY;

            var rawW = pxRight - pxLeft;
            var rawH = pxBottom - pxTop;
            if (rawW < 6.0 || rawH < 6.0) continue;
            if (rawW * rawH > maxBoxArea) continue;

            var visLeft = Math.Clamp(pxLeft, 0.0, outW);
            var visTop = Math.Clamp(pxTop, 0.0, outH);
            var visRight = Math.Clamp(pxRight, 0.0, outW);
            var visBottom = Math.Clamp(pxBottom, 0.0, outH);
            if (visRight - visLeft < 6.0 || visBottom - visTop < 6.0) continue;

            double cx = (visLeft + visRight) * 0.5;
            double cy = (visTop + visBottom) * 0.5;
            double nx = Math.Clamp(cx / outW, 0.0, 0.999);
            double ny = Math.Clamp(cy / outH, 0.0, 0.999);

            double score = ScoreTargetSaliency(t, r, nx, ny, popupRects);
            int col = Math.Clamp((int)(nx * GridCols), 0, GridCols - 1);
            int row = Math.Clamp((int)(ny * GridRows), 0, GridRows - 1);
            cells[row * GridCols + col].Add(new MarkCandidate(i, visLeft, visTop, visRight, visBottom, score, col, row));
        }

        // Sort each cell descending by saliency.
        for (int c = 0; c < cells.Length; c++)
            cells[c].Sort((a, b) => b.Score.CompareTo(a.Score));

        // Pass 1: 4x3 spatial stratification (rows 1..2 body/canvas first, then row 0 header/toolbar) — up to 4 per cell.
        var ordered = new List<MarkCandidate>(marks.Count);
        var chosen = new HashSet<int>();
        int[] rowOrder = { 1, 2, 0 };
        const int PerCellQuota = 4;
        for (int round = 0; round < PerCellQuota; round++)
        {
            foreach (int row in rowOrder)
            {
                for (int col = 0; col < GridCols; col++)
                {
                    var cell = cells[row * GridCols + col];
                    if (round < cell.Count && chosen.Add(cell[round].Index))
                        ordered.Add(cell[round]);
                }
            }
        }

        // Pass 2: remaining candidates globally by saliency score so dense content areas still fill up to 64 badges.
        var leftovers = new List<MarkCandidate>();
        foreach (var cell in cells)
            foreach (var cand in cell)
                if (chosen.Add(cand.Index))
                    leftovers.Add(cand);
        leftovers.Sort((a, b) => b.Score.CompareTo(a.Score));
        ordered.AddRange(leftovers);

        var placed = new List<RectangleF>(MaxMarks);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fmt = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        using var pillFill = new SolidBrush(Color.FromArgb(224, 15, 23, 42));
        using var pillBorder = new Pen(Color.FromArgb(215, 56, 189, 248), 1f);
        using var textBrush = new SolidBrush(Color.White);

        foreach (var cand in ordered)
        {
            if (placed.Count >= MaxMarks) break;
            var label = (cand.Index + 1).ToString(CultureInfo.InvariantCulture);
            var sz = g.MeasureString(label, font, PointF.Empty, fmt);
            var badgeW = Math.Max(14f, (float)Math.Ceiling(sz.Width) + 6f);
            var badgeH = Math.Max(13f, (float)Math.Ceiling(sz.Height) + 2f);

            // Try top-left corner first, then top-right corner of the element if top-left collides.
            RectangleF? chosenRect = TryPlaceBadge(cand.VisLeft, cand.VisTop, badgeW, badgeH, outW, outH, placed)
                ?? TryPlaceBadge(cand.VisRight - badgeW, cand.VisTop, badgeW, badgeH, outW, outH, placed);

            if (chosenRect is not { } rect) continue;

            placed.Add(RectangleF.Inflate(rect, 1f, 1f));
            using var path = CreateRoundedRectPath(rect, 3f);
            g.FillPath(pillFill, path);
            g.DrawPath(pillBorder, path);
            g.DrawString(label, font, textBrush, rect, fmt);
        }
    }

    private static double ScoreTargetSaliency(Target t, RectD desktopRect, double nx, double ny, IReadOnlyList<RectD>? popupRects)
    {
        double score = t.Role switch
        {
            "menuitem" => 6.0,
            "button" or "link" or "field" or "textarea" or "search" or "popup" or "checkbox" or "radio" or "slider" => 3.4,
            "tab" or "listitem" or "row" or "treeitem" or "ocr" => 2.2,
            "menu" => 1.0,
            "window button" => 0.2,
            _ => 1.6,
        };

        if (!string.IsNullOrWhiteSpace(t.Label))
            score += 1.2;

        // Active popup / dialog boost
        if (popupRects is { Count: > 0 })
        {
            var center = new PointD((desktopRect.MinX + desktopRect.MaxX) * 0.5, (desktopRect.MinY + desktopRect.MaxY) * 0.5);
            for (int p = 0; p < popupRects.Count; p++)
            {
                if (popupRects[p].Contains(center))
                {
                    score += 6.5;
                    break;
                }
            }
        }

        // Central viewport boost (elements below top 12% titlebar/tab chrome take priority over window chrome)
        if (ny >= 0.12)
        {
            score += 2.8;
            double distFromCenter = double.Hypot(nx - 0.5, ny - 0.54);
            score += 1.8 * Math.Max(0.0, 1.0 - distFromCenter * 1.45);
        }
        else
        {
            score -= 1.6;
        }

        return score;
    }

    private static RectangleF? TryPlaceBadge(double x, double y, float badgeW, float badgeH, int outW, int outH, List<RectangleF> placed)
    {
        var bx = Math.Clamp((float)x, 1f, Math.Max(1f, outW - badgeW - 1f));
        var by = Math.Clamp((float)y, 1f, Math.Max(1f, outH - badgeH - 1f));
        var rect = new RectangleF(bx, by, badgeW, badgeH);
        var padded = RectangleF.Inflate(rect, 1f, 1f);
        for (int p = 0; p < placed.Count; p++)
        {
            if (placed[p].IntersectsWith(padded))
                return null;
        }
        return rect;
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static byte[] EncodeJpeg(Bitmap bmp, long quality)
    {
        using var ms = new MemoryStream();
        if (JpegCodec is not null)
        {
            using var enc = new EncoderParameters(1);
            using var param = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Math.Clamp(quality, 1L, 100L));
            enc.Param[0] = param;
            bmp.Save(ms, JpegCodec, enc);
        }
        else
        {
            bmp.Save(ms, ImageFormat.Jpeg);
        }
        return ms.ToArray();
    }
}
