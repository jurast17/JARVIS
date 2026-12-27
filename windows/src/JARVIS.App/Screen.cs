using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;
using FlaUI.UIA3;
using JARVIS.Core;

namespace JARVIS.App;

internal sealed record Item(Target Target, AutomationElement? Element);

internal sealed record BrowserScanInfo(string? Url, IReadOnlyList<string> Tabs, long CapturedTickMs);

internal sealed record TargetSnapResult(int X, int Y, Target Target, double Similarity);

internal sealed record Shot(Front Front, RectD Window, IReadOnlyList<Item> Items, bool Complete, double Ms)
{
    public int Pid => Front.Pid;
    public string App => Front.Name;
    public string Bundle => Front.Exe;
    public IReadOnlyList<Target> Targets { get; } = Items.Select(i => i.Target).ToList();
    /// <summary>
    /// False when only the title bar and window buttons answered. Browsers and Electron apps count only once a web page
    /// Document with children is there: before that, the page has not turned on UI Automation yet.
    /// </summary>
    public bool HasPage => Web ? WebReady : Items.Any(i => i.Target.Role != "menu" && i.Target.Role != "window button");
    /// <summary>Chrome or Gecko parts were seen: a browser, an Electron app or a web view.</summary>
    public bool Web { get; init; }
    /// <summary>A web page Document with at least one child was seen.</summary>
    public bool WebReady { get; init; }
    /// <summary>The app runs as administrator, so Windows hides and blocks it.</summary>
    public bool Blocked { get; init; }
    /// <summary>Browser address bar URL folded directly out of the UIA scan (zero extra FindAllDescendants walks).</summary>
    public string? BrowserUrl { get; init; }
    /// <summary>Formatted browser tab summaries folded directly out of the UIA scan.</summary>
    public IReadOnlyList<string>? BrowserTabs { get; init; }
}

/// <summary>
/// Reads the front window through UI Automation (the Windows twin of Screen.swift).
/// Includes folded browser URL/tab extraction, 5 ms local Target-Snap, and A4 Self-Healing UiAnchor capture &amp; T1-T4 resolution.
/// Every call is blocking and must run off the UI thread: UI Automation may call back into JARVIS's own windows.
/// </summary>
internal sealed class Screen : IDisposable
{
    // Mac: 300 ms, 3000 nodes, 260 controls. UI Automation costs one cross-process call per node with children,
    // so the time budget is longer here.
    public const int ScanBudgetMs = 800, MostNodes = 3000, MostItems = 260;

    /// <summary>
    /// UI Automation limits. A hung app must not hang JARVIS: one call waits at most this long, and a read stops after
    /// <see cref="MostTimeouts"/> calls ran out of time.
    /// </summary>
    public const int TransactionMs = 400, ConnectionMs = 500, MostTimeouts = 2;

    private const int AnchorRawPatchPx = 32; // Downsampled 2x -> 16x16 grayscale patch
    private const int AnchorSearchMarginPx = 48; // +/- 48 px search window around projected center

    private readonly UIA3Automation automation = new();
    private readonly CacheRequest cache, fastCache, scrollCache;
    private readonly ConditionBase controls, interactiveCondition;
    private readonly ITreeWalker walker;
    private readonly int self = Environment.ProcessId;
    private readonly PropertyId toggleState, isSelected, isToggleAvail, isSelectAvail;
    private readonly PropertyId isRangeAvail, rangeValue, rangeMin, rangeMax;
    private readonly PropertyId isScrollAvail, vertScrollable;
    private readonly PropertyId isValueAvail, valueProp;
    private const double ScrollNoScroll = -1.0;

    private static readonly ConcurrentDictionary<nint, BrowserScanInfo> BrowserCache = new();

    private static readonly HashSet<string> BrowserExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "brave.exe", "vivaldi.exe", "opera.exe", "arc.exe", "comet.exe", "firefox.exe",
    };

    /// <summary>Time-outs in the read that runs on this thread. Every read runs on one worker thread from start to end.</summary>
    [ThreadStatic] private static int timeouts;

    private static readonly HashSet<string> WindowButtons = new(StringComparer.OrdinalIgnoreCase)
    {
        "Minimize", "Maximize", "Restore", "Close", "MinimizeButton", "MaximizeButton", "RestoreButton", "CloseButton",
    };

    // Children of these are never controls of their own, so reading them only costs time.
    private static readonly HashSet<ControlType> Leaves = new()
    {
        ControlType.Text, ControlType.Edit, ControlType.Hyperlink, ControlType.CheckBox, ControlType.RadioButton, ControlType.Button,
        ControlType.Image, ControlType.ScrollBar, ControlType.Thumb, ControlType.ProgressBar, ControlType.Slider, ControlType.Separator,
    };

    public Screen()
    {
        // Made on a worker (MTA) thread by Engine; every call after that also runs on worker threads.
        automation.ConnectionTimeout = TimeSpan.FromMilliseconds(ConnectionMs);
        automation.TransactionTimeout = TimeSpan.FromMilliseconds(TransactionMs);
        var lib = automation.PropertyLibrary;
        var e = lib.Element;
        controls = new PropertyCondition(e.IsControlElement, true);
        interactiveCondition = new AndCondition(
            controls,
            new PropertyCondition(e.IsOffscreen, false),
            new PropertyCondition(e.IsEnabled, true),
            new OrCondition(
                new PropertyCondition(e.ControlType, ControlType.Button),
                new PropertyCondition(e.ControlType, ControlType.SplitButton),
                new PropertyCondition(e.ControlType, ControlType.CheckBox),
                new PropertyCondition(e.ControlType, ControlType.RadioButton),
                new PropertyCondition(e.ControlType, ControlType.Hyperlink),
                new PropertyCondition(e.ControlType, ControlType.ComboBox),
                new PropertyCondition(e.ControlType, ControlType.MenuItem),
                new PropertyCondition(e.ControlType, ControlType.Edit),
                new PropertyCondition(e.ControlType, ControlType.Document),
                new PropertyCondition(e.ControlType, ControlType.TabItem),
                new PropertyCondition(e.ControlType, ControlType.ListItem),
                new PropertyCondition(e.ControlType, ControlType.DataItem),
                new PropertyCondition(e.ControlType, ControlType.TreeItem),
                new PropertyCondition(e.ControlType, ControlType.Slider),
                new PropertyCondition(e.ControlType, ControlType.Custom)));
        toggleState = lib.Toggle.ToggleState;
        isSelected = lib.SelectionItem.IsSelected;
        isToggleAvail = lib.PatternAvailability.IsTogglePatternAvailable;
        isSelectAvail = lib.PatternAvailability.IsSelectionItemPatternAvailable;
        isRangeAvail = lib.PatternAvailability.IsRangeValuePatternAvailable;
        rangeValue = lib.RangeValue.Value;
        rangeMin = lib.RangeValue.Minimum;
        rangeMax = lib.RangeValue.Maximum;
        isScrollAvail = lib.PatternAvailability.IsScrollPatternAvailable;
        vertScrollable = lib.Scroll.VerticallyScrollable;
        isValueAvail = lib.PatternAvailability.IsValuePatternAvailable;
        valueProp = lib.Value.Value;

        // Element and Children: one cross-process call brings an element and its children's properties, so the walk
        // reads every second level from the cache.
        cache = new CacheRequest { TreeScope = TreeScope.Element | TreeScope.Children, AutomationElementMode = AutomationElementMode.Full, TreeFilter = controls };
        foreach (var p in new[]
        {
            e.ControlType, e.Name, e.BoundingRectangle, e.IsEnabled, e.IsOffscreen, e.HelpText, e.IsPassword, e.FrameworkId, e.AriaRole, e.AutomationId, e.ProcessId,
            toggleState, isSelected, isToggleAvail, isSelectAvail,
            isRangeAvail, rangeValue, rangeMin, rangeMax,
            isValueAvail, valueProp,
            lib.PatternAvailability.IsInvokePatternAvailable,
        })
            cache.Add(p);

        fastCache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full, TreeFilter = controls };
        foreach (var p in new[]
        {
            e.ControlType, e.Name, e.BoundingRectangle, e.IsEnabled, e.IsOffscreen, e.HelpText, e.IsPassword, e.FrameworkId, e.AriaRole, e.AutomationId, e.ProcessId,
            toggleState, isSelected, isToggleAvail, isSelectAvail,
            isRangeAvail, rangeValue, rangeMin, rangeMax,
            isValueAvail, valueProp,
            lib.PatternAvailability.IsInvokePatternAvailable,
        })
            fastCache.Add(p);

        scrollCache = new CacheRequest { TreeScope = TreeScope.Element | TreeScope.Children, AutomationElementMode = AutomationElementMode.Full, TreeFilter = controls };
        foreach (var p in new[] { e.FrameworkId, e.BoundingRectangle, e.IsOffscreen, e.ProcessId, isScrollAvail, vertScrollable })
            scrollCache.Add(p);
        walker = automation.TreeWalkerFactory.GetControlViewWalker();
    }

    public void Dispose() => automation.Dispose();

    // ---- Folded browser URL/tab cache (eliminates duplicate FindAllDescendants walks in NativeBridge) ----------

    internal static bool IsBrowserExe(string? exe) =>
        !string.IsNullOrEmpty(exe) && BrowserExes.Contains(Path.GetFileName(exe));

    internal static void CacheBrowserInfo(nint hwnd, string? url, IReadOnlyList<string>? tabs)
    {
        if (hwnd == 0) return;
        if (string.IsNullOrEmpty(url) && (tabs is null || tabs.Count == 0)) return;
        if (BrowserCache.Count > 64) BrowserCache.Clear();
        BrowserCache[hwnd] = new BrowserScanInfo(url, tabs?.ToList() ?? new List<string>(), Environment.TickCount64);
    }

    internal static bool TryGetCachedBrowserInfo(nint hwnd, out BrowserScanInfo info, int maxAgeMs = 15_000)
    {
        if (hwnd != 0 && BrowserCache.TryGetValue(hwnd, out var cached)
            && Environment.TickCount64 - cached.CapturedTickMs <= maxAgeMs)
        {
            info = cached;
            return true;
        }
        info = new BrowserScanInfo(null, Array.Empty<string>(), 0);
        return false;
    }

    private void CollectBrowserMetadata(AutomationElement el, Info info, ref string? browserUrl, List<string> browserTabs)
    {
        if (info.Type == ControlType.Edit && !info.Password && browserUrl is null)
        {
            var looksAddress = info.Id == "view_1012"
                || info.Name.Contains("address", StringComparison.OrdinalIgnoreCase)
                || info.Name.Contains("адрес", StringComparison.OrdinalIgnoreCase)
                || info.Name.Contains("url", StringComparison.OrdinalIgnoreCase);
            var val = CachedValueText(el);
            if (!string.IsNullOrEmpty(val) && (looksAddress || val.Contains("://", StringComparison.Ordinal) || val.Contains('.', StringComparison.Ordinal)))
                browserUrl = val.Length > 140 ? val[..140] : val;
        }
        else if (info.Type == ControlType.TabItem && browserTabs.Count < 12)
        {
            var name = info.Name.Trim();
            if (name.Length > 0)
            {
                int idx = browserTabs.Count + 1;
                var shortName = name.Length > 34 ? name[..34] + "..." : name;
                bool active = IsCachedSelected(el);
                browserTabs.Add(active ? $"[{idx}] {shortName} (active)" : $"[{idx}] {shortName}");
            }
        }
    }

    private string? CachedValueText(AutomationElement el)
    {
        try
        {
            var f = el.FrameworkAutomationElement;
            if (f.TryGetPropertyValue<bool>(isValueAvail, out var hasVal) && hasVal
                && f.TryGetPropertyValue<string>(valueProp, out var val) && !string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        catch { }
        return null;
    }

    private bool IsCachedSelected(AutomationElement el)
    {
        try
        {
            var f = el.FrameworkAutomationElement;
            return f.TryGetPropertyValue<bool>(isSelectAvail, out var hasSel) && hasSel
                && f.TryGetPropertyValue<bool>(isSelected, out var on) && on;
        }
        catch { return false; }
    }

    // ---- 5 ms Local Target-Snap (S3) ---------------------------------------------------------------------------

    /// <summary>
    /// Queries UIA/OCR target boxes within <paramref name="radiusPx"/> physical pixels of (<paramref name="physX"/>, <paramref name="physY"/>).
    /// If a nearby control matches <paramref name="targetName"/> with &gt;= 0.70 EN/UA token similarity, snaps to its exact bounding-box center.
    /// Returns null if no confident match lies within the radius (caller keeps original coordinates; Engine bypasses on canvas/game apps).
    /// </summary>
    public static TargetSnapResult? TrySnapToLocalTarget(
        int physX,
        int physY,
        string targetName,
        IReadOnlyList<Target> targets,
        int radiusPx = 24)
    {
        if (string.IsNullOrWhiteSpace(targetName) || targets is null || targets.Count == 0 || radiusPx <= 0)
            return null;

        const double MinSimilarity = 0.70;
        Target? best = null;
        double bestSim = 0.0;
        double bestDist = double.MaxValue;
        double bestArea = double.MaxValue;

        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (string.IsNullOrWhiteSpace(t.Label)) continue;
            var r = t.Rect;
            if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Width) || !double.IsFinite(r.Height))
                continue;
            if (r.Width <= 2 || r.Height <= 2) continue;
            // Skip oversized container regions so clicks don't snap to the center of an entire panel.
            if (r.Width > 600 && r.Height > 400) continue;

            double dx = physX < r.MinX ? r.MinX - physX : (physX > r.MaxX ? physX - r.MaxX : 0.0);
            double dy = physY < r.MinY ? r.MinY - physY : (physY > r.MaxY ? physY - r.MaxY : 0.0);
            double dist = double.Hypot(dx, dy);
            if (dist > radiusPx) continue;

            double sim = SemanticEngine.TokenSimilarity(targetName, t.Label);
            if (sim < MinSimilarity) continue;

            double area = r.Width * r.Height;
            bool better = best is null
                || sim > bestSim + 0.03
                || (Math.Abs(sim - bestSim) <= 0.03 && (dist < bestDist - 1.0 || (Math.Abs(dist - bestDist) <= 1.0 && area < bestArea)));
            if (better)
            {
                best = t;
                bestSim = sim;
                bestDist = dist;
                bestArea = area;
            }
        }

        if (best is null) return null;
        int cx = (int)Math.Round((best.Rect.MinX + best.Rect.MaxX) * 0.5);
        int cy = (int)Math.Round((best.Rect.MinY + best.Rect.MaxY) * 0.5);
        return new TargetSnapResult(cx, cy, best, bestSim);
    }

    // ---- A4 Self-Healing UiAnchor Capture & T1-T4 Resolution ---------------------------------------------------

    /// <summary>
    /// Captures a multi-tier self-healing <see cref="UiAnchor"/> (AutomationId, ControlType, Name, ParentLandmark,
    /// normalized RelRect, and 16x16 grayscale visual patch) at physical screen coordinates (<paramref name="px"/>, <paramref name="py"/>).
    /// Returns null for password fields or JARVIS's own windows.
    /// </summary>
    public UiAnchor? CaptureAnchor(int px, int py, nint hwnd, Bitmap? frame = null)
    {
        if (hwnd == 0 || !Native.IsWindow(hwnd)) return null;
        var fr = Native.FrameRect(hwnd);
        var winRect = new RectD(fr.Left, fr.Top, Math.Max(0, fr.Right - fr.Left), Math.Max(0, fr.Bottom - fr.Top));
        if (winRect.Width <= 4 || winRect.Height <= 4) return null;

        string aid = "", role = "", name = "", parentLandmark = "";
        RectD elemBox = new(px - 16, py - 16, 32, 32);

        try
        {
            var el = automation.FromPoint(new Point(px, py));
            if (el is not null)
            {
                if (el.Properties.ProcessId.ValueOrDefault == self) return null;
                if (el.Properties.IsPassword.ValueOrDefault) return null;
                aid = (el.Properties.AutomationId.ValueOrDefault ?? "").Trim();
                role = RoleOf(el.Properties.ControlType.ValueOrDefault);
                name = Native.Prefix((el.Properties.Name.ValueOrDefault ?? "").Trim(), 80);
                var br = el.Properties.BoundingRectangle.ValueOrDefault;
                if (br.Width > 2 && br.Height > 2 && double.IsFinite(br.X) && double.IsFinite(br.Y))
                    elemBox = new RectD(br.X, br.Y, br.Width, br.Height);
                parentLandmark = FindParentLandmark(el);
            }
        }
        catch (Exception e) { Native.Log("capture anchor uia", e); }

        var (relX, relY, relW, relH) = UiAnchor.NormalizeRect(elemBox, winRect);
        int patchCx = elemBox.Width > 2 ? (int)Math.Round((elemBox.MinX + elemBox.MaxX) * 0.5) : px;
        int patchCy = elemBox.Height > 2 ? (int)Math.Round((elemBox.MinY + elemBox.MaxY) * 0.5) : py;
        string? patchB64 = null;
        try
        {
            var gray32 = ExtractGrayRegion(patchCx - AnchorRawPatchPx / 2, patchCy - AnchorRawPatchPx / 2, AnchorRawPatchPx, AnchorRawPatchPx, winRect, frame);
            if (gray32 is not null)
            {
                var patch16 = UiAnchorMatcher.DownsampleGrayTo16x16(gray32, AnchorRawPatchPx, AnchorRawPatchPx);
                patchB64 = UiAnchor.EncodePatch(patch16);
            }
        }
        catch (Exception e) { Native.Log("capture anchor patch", e); }

        return new UiAnchor(aid, role, name, parentLandmark, relX, relY, relW, relH, patchB64);
    }

    /// <summary>
    /// Resolves a saved <see cref="UiAnchor"/> inside <paramref name="hwnd"/> using tiered self-healing fallback:
    /// T1 AutomationId -&gt; T2 ParentLandmark+Role -&gt; T3 RelRect -&gt; T4 16x16 grayscale NCC template match within +/-48px.
    /// </summary>
    public UiAnchorMatch? ResolveAnchor(UiAnchor anchor, nint hwnd, Bitmap? frame = null)
    {
        if (anchor is null || hwnd == 0 || !Native.IsWindow(hwnd)) return null;
        var fr = Native.FrameRect(hwnd);
        var winRect = new RectD(fr.Left, fr.Top, Math.Max(0, fr.Right - fr.Left), Math.Max(0, fr.Bottom - fr.Top));
        if (winRect.Width <= 4 || winRect.Height <= 4) return null;

        // Tiers 1-3: UIA candidate scan with lazy ParentLandmark lookup only on role-matching elements.
        var candidates = new List<UiAnchorCandidate>();
        timeouts = 0;
        try
        {
            using (fastCache.Activate())
            {
                if (Root(hwnd) is { } root)
                {
                    var found = root.FindAllDescendants(interactiveCondition);
                    int landmarkBudget = 12;
                    for (int i = 0; i < found.Length && candidates.Count < MostItems && !TimedOut; i++)
                    {
                        var el = found[i];
                        if (Read(el) is not { } info || info.Password || !info.Enabled || info.Offscreen) continue;
                        var box = info.Box;
                        if (box.Width <= 2 || box.Height <= 2 || !Intersects(box, winRect)) continue;
                        var role = Role(info, ControlType.Unknown) ?? RoleOf(info.Type);
                        var (rx, ry, rw, rh) = UiAnchor.NormalizeRect(box, winRect);

                        string parentLm = "";
                        if (landmarkBudget > 0
                            && !string.IsNullOrWhiteSpace(anchor.ParentLandmark)
                            && (string.Equals(role, anchor.ControlType, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(RoleOf(info.Type), anchor.ControlType, StringComparison.OrdinalIgnoreCase)))
                        {
                            landmarkBudget--;
                            parentLm = FindParentLandmark(el);
                        }

                        candidates.Add(new UiAnchorCandidate(
                            candidates.Count,
                            info.Id,
                            role,
                            Native.Prefix(info.Name.Trim(), 80),
                            parentLm,
                            box,
                            rx, ry, rw, rh));
                    }
                }
            }
        }
        catch (Exception e) { Failed("resolve anchor uia", e); }

        if (candidates.Count > 0)
        {
            var uiaMatch = UiAnchorMatcher.MatchBest(anchor, candidates, winRect);
            if (uiaMatch is not null && uiaMatch.Tier != UiAnchorTier.None)
                return uiaMatch;
        }

        // Tier 4: 16x16 grayscale NCC template match within +/-48 px physical search window around projected rect center.
        if (anchor.HasPatch && anchor.DecodePatch() is { Length: UiAnchorMatcher.PatchLength } template && anchor.HasRelativeRect)
        {
            try
            {
                var projected = anchor.ProjectToWindow(winRect);
                int projCx = (int)Math.Round((projected.MinX + projected.MaxX) * 0.5);
                int projCy = (int)Math.Round((projected.MinY + projected.MaxY) * 0.5);

                const int searchRawSize = AnchorRawPatchPx + AnchorSearchMarginPx * 2; // 128 x 128 physical px (+/- 48px around 32x32 patch)
                const int searchHalfSize = searchRawSize / 2; // 64 x 64 at 2x downsample (matches 16x16 patch scale)
                int searchLeft = projCx - searchRawSize / 2;
                int searchTop = projCy - searchRawSize / 2;

                var rawGray = ExtractGrayRegion(searchLeft, searchTop, searchRawSize, searchRawSize, winRect, frame);
                if (rawGray is not null)
                {
                    var halfGray = DownsampleGray2x(rawGray, searchRawSize, searchRawSize);
                    var hit = UiAnchorMatcher.FindBestPatchOffset(
                        template,
                        halfGray,
                        searchHalfSize,
                        searchHalfSize,
                        stride: 2,
                        nccThreshold: UiAnchorMatcher.DefaultNccThreshold);
                    if (hit is { } best)
                    {
                        double centerX = searchLeft + best.BestX * 2.0 + AnchorRawPatchPx * 0.5;
                        double centerY = searchTop + best.BestY * 2.0 + AnchorRawPatchPx * 0.5;
                        double w = Math.Max(16.0, projected.Width);
                        double h = Math.Max(16.0, projected.Height);
                        var resolvedRect = new RectD(centerX - w * 0.5, centerY - h * 0.5, w, h);
                        return new UiAnchorMatch(-1, UiAnchorTier.T4VisualPatch, best.Score, resolvedRect, $"T4 VisualPatch NCC={best.Score:F2}");
                    }
                }
            }
            catch (Exception e) { Native.Log("resolve anchor t4", e); }
        }

        return null;
    }

    private string FindParentLandmark(AutomationElement el)
    {
        try
        {
            var cur = walker.GetParent(el);
            for (int depth = 0; depth < 6 && cur is not null; depth++)
            {
                var ct = cur.Properties.ControlType.ValueOrDefault;
                var nm = (cur.Properties.Name.ValueOrDefault ?? "").Trim();
                var id = (cur.Properties.AutomationId.ValueOrDefault ?? "").Trim();
                bool isContainer = ct is ControlType.ToolBar or ControlType.Pane or ControlType.Group or ControlType.Tab
                    or ControlType.MenuBar or ControlType.List or ControlType.Tree or ControlType.Header or ControlType.AppBar or ControlType.Document or ControlType.Window;
                if (isContainer)
                {
                    if (nm.Length >= 2 && nm.Length <= 60) return Native.Prefix(nm, 60);
                    if (id.Length >= 2 && id.Length <= 60) return Native.Prefix(id, 60);
                }
                cur = walker.GetParent(cur);
            }
        }
        catch { }
        return "";
    }

    private static byte[]? ExtractGrayRegion(int physLeft, int physTop, int width, int height, RectD winRect, Bitmap? frame)
    {
        if (width <= 0 || height <= 0) return null;

        if (frame is not null && frame.Width > 0 && frame.Height > 0 && winRect.Width > 0 && winRect.Height > 0)
        {
            double sx = frame.Width / winRect.Width;
            double sy = frame.Height / winRect.Height;
            int fx = (int)Math.Round((physLeft - winRect.MinX) * sx);
            int fy = (int)Math.Round((physTop - winRect.MinY) * sy);
            int fw = Math.Max(1, (int)Math.Round(width * sx));
            int fh = Math.Max(1, (int)Math.Round(height * sy));
            if (fx >= 0 && fy >= 0 && fx + fw <= frame.Width && fy + fh <= frame.Height)
            {
                using var crop = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(crop))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    g.DrawImage(frame, new Rectangle(0, 0, width, height), new Rectangle(fx, fy, fw, fh), GraphicsUnit.Pixel);
                }
                return BitmapToGrayBytes(crop);
            }
        }

        using var pooled = ScreenLook.CaptureRegionBitBltPooled(physLeft, physTop, width, height);
        if (pooled is null) return null;
        var buf = pooled.Buffer;
        var gray = new byte[width * height];
        for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
            gray[i] = (byte)((buf[p + 2] * 77 + buf[p + 1] * 150 + buf[p] * 29) >> 8);
        return gray;
    }

    private static byte[] BitmapToGrayBytes(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int rowBytes = w * 4;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var raw = ArrayPool<byte>.Shared.Rent(rowBytes * h);
        try
        {
            if (data.Stride == rowBytes)
                Marshal.Copy(data.Scan0, raw, 0, rowBytes * h);
            else
                for (int y = 0; y < h; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, raw, y * rowBytes, rowBytes);

            var gray = new byte[w * h];
            for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
                gray[i] = (byte)((raw[p + 2] * 77 + raw[p + 1] * 150 + raw[p] * 29) >> 8);
            return gray;
        }
        finally
        {
            bmp.UnlockBits(data);
            ArrayPool<byte>.Shared.Return(raw);
        }
    }

    private static byte[] DownsampleGray2x(byte[] gray, int width, int height)
    {
        int outW = width / 2, outH = height / 2;
        var dst = new byte[outW * outH];
        for (int y = 0; y < outH; y++)
        {
            int r0 = (y * 2) * width;
            int r1 = r0 + width;
            int outRow = y * outW;
            for (int x = 0; x < outW; x++)
            {
                int sx = x * 2;
                int sum = gray[r0 + sx] + gray[r0 + sx + 1] + gray[r1 + sx] + gray[r1 + sx + 1];
                dst[outRow + x] = (byte)(sum >> 2);
            }
        }
        return dst;
    }

    // ---- the screen reader flag ---------------------------------------------------------------------------------

    private const uint SPI_GETSCREENREADER = 0x0046, SPI_SETSCREENREADER = 0x0047, SPIF_SENDCHANGE = 0x0002;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoGet(uint action, uint param, out int value, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoSet(uint action, uint param, nint value, uint winIni);

    /// <summary>1 while the flag is on because JARVIS turned it on.</summary>
    private static int screenReaderOn;

    static Screen()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreAppAccessibility();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => RestoreAppAccessibility();
    }

    /// <summary>
    /// Turns on the Windows "screen reader present" flag while JARVIS runs. Chrome, Edge, Electron apps and some others
    /// build their full UI Automation tree only when it is on. Does nothing when it was on already (a real screen reader),
    /// and then <see cref="RestoreAppAccessibility"/> leaves it on too. Program calls this once at start; any thread.
    /// </summary>
    public static void EnableAppAccessibility()
    {
        try
        {
            if (!SystemParametersInfoGet(SPI_GETSCREENREADER, 0, out var on, 0) || on != 0) return;
            if (Interlocked.CompareExchange(ref screenReaderOn, 1, 0) != 0) return;
            if (!SystemParametersInfoSet(SPI_SETSCREENREADER, 1, 0, SPIF_SENDCHANGE))
            {
                Interlocked.Exchange(ref screenReaderOn, 0);
                Native.Log("screen reader flag", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }
        }
        catch (Exception e) { Native.Log("screen reader flag", e); }
    }

    /// <summary>Puts the flag back if JARVIS turned it on. Program calls this on exit; exit and crash handlers call it too. Safe to call twice.</summary>
    public static void RestoreAppAccessibility()
    {
        if (Interlocked.Exchange(ref screenReaderOn, 0) != 1) return;
        try { SystemParametersInfoSet(SPI_SETSCREENREADER, 0, 0, SPIF_SENDCHANGE); }
        catch (Exception e) { Native.Log("screen reader flag", e); }
    }

    private readonly record struct Info(ControlType Type, string Name, RectD Box, bool Enabled, bool Offscreen, string Help, bool Password, string Framework, string Aria, string Id);

    /// <summary>One element's properties: from the cache inside a cache scope, else live.</summary>
    private static Info? Read(AutomationElement el)
    {
        try
        {
            var p = el.Properties;
            var r = p.BoundingRectangle.ValueOrDefault;
            return new Info(p.ControlType.ValueOrDefault, p.Name.ValueOrDefault ?? "", new RectD(r.X, r.Y, r.Width, r.Height),
                p.IsEnabled.ValueOrDefault, p.IsOffscreen.ValueOrDefault, p.HelpText.ValueOrDefault ?? "", p.IsPassword.ValueOrDefault,
                p.FrameworkId.ValueOrDefault ?? "", p.AriaRole.ValueOrDefault ?? "", p.AutomationId.ValueOrDefault ?? "");
        }
        catch (Exception e) { Failed("read", e); return null; }
    }

    /// <summary>UIA_E_TIMEOUT and TimeoutException share the HRESULT 0x80131505.</summary>
    private static void Failed(string what, Exception e)
    {
        if (unchecked((uint)e.HResult) == 0x80131505 || e is TimeoutException) timeouts++;
        Native.Log(what, e);
    }

    private static bool TimedOut => timeouts >= MostTimeouts;

    private volatile bool cachedKidsWork = true;

    private void CheckCachedKids(AutomationElement root)
    {
        if (!cachedKidsWork) return;
        try
        {
            if (root.CachedChildren is { Length: > 0 }) return;
            if (root.FindAllChildren(controls).Length > 0)
            {
                cachedKidsWork = false;
                Native.Log("cached children", new NotSupportedException("UI Automation did not cache children; reading live"));
            }
        }
        catch (Exception e) { Native.Log("cached children check", e); }
    }

    private (AutomationElement[] Kids, bool Cached) Kids(AutomationElement el, bool cached)
    {
        if (cached && cachedKidsWork)
        {
            try { if (el.CachedChildren is { } c) return (c, false); }
            catch (Exception e) { Native.Log("cached children", e); }
        }
        if (TimedOut) return (Array.Empty<AutomationElement>(), false);
        try { return (el.FindAllChildren(controls), CacheRequest.IsCachingActive); }
        catch (Exception e) { Failed("children", e); return (Array.Empty<AutomationElement>(), false); }
    }

    private static bool Intersects(RectD a, RectD b) => a.MinX < b.MaxX && b.MinX < a.MaxX && a.MinY < b.MaxY && b.MinY < a.MaxY;
    private static bool Empty(RectD r) => r.Width <= 0 || r.Height <= 0;

    /// <summary>Web pages are a Document that holds the page's controls, not a text area.</summary>
    private static bool IsPage(Info i) => i.Framework is "Chrome" or "Gecko" || i.Aria is "document" or "application";

    private static string? Role(Info i, ControlType parent)
    {
        var aria = i.Aria.Trim().ToLowerInvariant();
        if (aria == "searchbox") return "search";
        if (aria == "textbox") return i.Password ? "password" : "textarea";
        return i.Type switch
        {
            ControlType.Button or ControlType.SplitButton => parent == ControlType.TitleBar || WindowButtons.Contains(i.Id) ? "window button" : "button",
            ControlType.CheckBox => "checkbox",
            ControlType.RadioButton => "radio",
            ControlType.Hyperlink => "link",
            ControlType.ComboBox => "popup",
            ControlType.MenuItem => parent == ControlType.MenuBar ? "menu" : "menuitem",
            ControlType.Edit => i.Password ? "password" : "field",
            ControlType.Document => IsPage(i) ? null : i.Password ? "password" : "textarea",
            ControlType.TabItem => "tab",
            ControlType.ListItem => "listitem",
            ControlType.DataItem => "row",
            ControlType.TreeItem => "treeitem",
            ControlType.Slider => "slider",
            ControlType.Custom => aria switch
            {
                "switch" => "checkbox",
                "button" => "button",
                "tab" => "tab",
                "combobox" => "popup",
                "slider" => "slider",
                _ => null,
            },
            _ => null,
        };
    }

    private static bool IsFieldRole(string role) => role is "field" or "textarea" or "search" or "password";

    private string Label(AutomationElement el, Info i, string role, bool kidsCached = false, bool deep = true)
    {
        var label = new[] { i.Name, i.Help }.Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0) ?? "";
        if (label.Length == 0 && deep && !IsFieldRole(role))
        {
            var left = 8;
            label = TextInside(Kids(el, kidsCached), ref left);
        }
        if (role == "slider" && SliderRangeText(el) is { Length: > 0 } range)
        {
            var baseLabel = Native.Prefix(label, 90);
            label = baseLabel.Length > 0 ? $"{baseLabel} ({range})" : range;
        }
        return Native.Prefix(label, 120);
    }

    private string SliderRangeText(AutomationElement el)
    {
        try
        {
            var f = el.FrameworkAutomationElement;
            if (f.TryGetPropertyValue<bool>(isRangeAvail, out var hasRange) && hasRange
                && f.TryGetPropertyValue<double>(rangeValue, out var val)
                && f.TryGetPropertyValue<double>(rangeMin, out var min)
                && f.TryGetPropertyValue<double>(rangeMax, out var max)
                && double.IsFinite(val) && double.IsFinite(min) && double.IsFinite(max) && max >= min)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:0.##}, {1:0.##}-{2:0.##}", val, min, max);
            }
            if (!CacheRequest.IsCachingActive && el.Patterns.RangeValue.TryGetPattern(out var rv))
            {
                var v = rv.Value.ValueOrDefault;
                var lo = rv.Minimum.ValueOrDefault;
                var hi = rv.Maximum.ValueOrDefault;
                if (double.IsFinite(v) && double.IsFinite(lo) && double.IsFinite(hi) && hi >= lo)
                    return string.Format(CultureInfo.InvariantCulture, "{0:0.##}, {1:0.##}-{2:0.##}", v, lo, hi);
            }
        }
        catch (Exception e) { Failed("slider range", e); }
        return "";
    }

    private string TextInside((AutomationElement[] Kids, bool Cached) nodes, ref int left)
    {
        foreach (var node in nodes.Kids)
        {
            if (left-- <= 0 || TimedOut) break;
            if (Read(node) is not { } i || i.Type == ControlType.Edit || i.Password) continue;
            if (i.Name.Trim() is { Length: > 0 } s) return s;
            var deeper = TextInside(Kids(node, nodes.Cached), ref left);
            if (deeper.Length > 0) return deeper;
        }
        return "";
    }

    private bool? Checked(AutomationElement el, string role)
    {
        try
        {
            var f = el.FrameworkAutomationElement;
            if (role == "checkbox" && f.TryGetPropertyValue<bool>(isToggleAvail, out var hasToggle) && hasToggle && f.TryGetPropertyValue<ToggleState>(toggleState, out var t))
                return t switch { ToggleState.On => true, ToggleState.Off => false, _ => null };
            if (role == "radio" && f.TryGetPropertyValue<bool>(isSelectAvail, out var hasSel) && hasSel && f.TryGetPropertyValue<bool>(isSelected, out var on))
                return on;
        }
        catch (Exception e) { Failed("checked", e); }
        return null;
    }

    private AutomationElement? Root(nint hwnd)
    {
        try { return automation.FromHandle(hwnd); }
        catch (Exception e) { Failed("root", e); return null; }
    }

    public Shot? Scan(Front front, int budgetMs = ScanBudgetMs)
    {
        var clock = Stopwatch.StartNew();
        timeouts = 0;

        var menuPopups = front.MenuPopups();
        if (menuPopups.Count > 0)
            return ScanMenuPopups(front, menuPopups, clock, Math.Min(budgetMs, 260));

        if (Launch.AvoidFastUiaScan(front.Exe))
            budgetMs = Math.Min(budgetMs, 350);
        else if (TryFastScan(front, clock, budgetMs) is { } fastShot)
            return fastShot;

        timeouts = 0;
        var found = new List<(AutomationElement El, Info Info, string Role, bool KidsCached)>();
        RectD frame;
        int index = 0, total;
        bool web = false, webReady = false;
        bool isBrowser = IsBrowserExe(front.Exe);
        string? browserUrl = null;
        var browserTabs = new List<string>(12);
        var items = new List<Item>();
        var walkMs = budgetMs * 85 / 100;
        using (cache.Activate())
        {
            if (Root(front.Hwnd) is not { } root || Read(root) is not { } top) return null;
            frame = Empty(top.Box) ? new RectD(-1e6, -1e6, 2e6, 2e6) : top.Box;
            CheckCachedKids(root);
            var queue = new List<(AutomationElement El, bool InWindow, ControlType Parent, bool IsRoot, bool KidsCached)>();
            foreach (var popup in front.Popups())
                if (Root(popup) is { } p) queue.Add((p, false, ControlType.Window, false, true));
            queue.Add((root, true, ControlType.Unknown, true, true));
            while (index < queue.Count && index < MostNodes && found.Count < MostItems && clock.ElapsedMilliseconds < walkMs && !TimedOut)
            {
                var (node, inWindow, parent, isRoot, kidsCached) = queue[index++];
                if ((isRoot ? top : Read(node)) is not { } info) continue;
                var box = info.Box;
                if (inWindow && !isRoot && !Empty(box) && !Intersects(box, frame) && info.Type != ControlType.Menu) continue;
                if (info.Framework is "Chrome" or "Gecko") web = true;
                if (isBrowser)
                    CollectBrowserMetadata(node, info, ref browserUrl, browserTabs);
                if (Role(info, parent) is { } role && box.Width > 2 && box.Height > 2 && info.Enabled && !info.Offscreen)
                    found.Add((node, info, role, kidsCached));
                if (Leaves.Contains(info.Type) || (info.Type == ControlType.Document && !IsPage(info))) continue;
                var kids = Kids(node, kidsCached);
                if (info.Type == ControlType.Document && IsPage(info))
                {
                    web = true;
                    if (kids.Kids.Length > 0) webReady = true;
                }
                foreach (var k in kids.Kids.Take(400)) queue.Add((k, inWindow && info.Type != ControlType.Menu, info.Type, false, kids.Cached));
            }
            total = queue.Count;
            foreach (var (el, info, role, kidsCached) in found)
            {
                var deep = clock.ElapsedMilliseconds < budgetMs && !TimedOut;
                var label = Label(el, info, role, kidsCached, deep);
                items.Add(new Item(new Target(role, label, role is "checkbox" or "radio" ? Checked(el, role) : null, info.Box), el));
            }
        }
        if (isBrowser)
            CacheBrowserInfo(front.Hwnd, browserUrl, browserTabs);
        return new Shot(front, frame, items, index == total && !TimedOut, clock.Elapsed.TotalMilliseconds)
        {
            Web = web,
            WebReady = webReady,
            BrowserUrl = browserUrl,
            BrowserTabs = browserTabs.Count > 0 ? browserTabs : null,
        };
    }

    private Shot ScanMenuPopups(Front front, IReadOnlyList<nint> menuPopups, Stopwatch clock, int budgetMs)
    {
        var fr = Native.FrameRect(front.Hwnd);
        var frame = new RectD(fr.Left, fr.Top, Math.Max(0, fr.Right - fr.Left), Math.Max(0, fr.Bottom - fr.Top));
        var items = new List<Item>();
        timeouts = 0;
        try
        {
            using (cache.Activate())
            {
                var queue = new List<(AutomationElement El, ControlType Parent, bool KidsCached)>();
                foreach (var h in menuPopups)
                {
                    if (clock.ElapsedMilliseconds >= budgetMs || TimedOut) break;
                    if (Root(h) is { } p) queue.Add((p, ControlType.Menu, true));
                }
                int index = 0;
                while (index < queue.Count && index < 200 && items.Count < MostItems && clock.ElapsedMilliseconds < budgetMs && !TimedOut)
                {
                    var (node, parent, kidsCached) = queue[index++];
                    if (Read(node) is not { } info) continue;
                    var box = info.Box;
                    if (Role(info, parent) is { } role && box.Width > 2 && box.Height > 2 && info.Enabled && !info.Offscreen)
                    {
                        var label = Label(node, info, role, kidsCached, deep: false);
                        items.Add(new Item(new Target(role, label, role is "checkbox" or "radio" ? Checked(node, role) : null, box), node));
                    }
                    if (Leaves.Contains(info.Type)) continue;
                    var kids = Kids(node, kidsCached);
                    foreach (var k in kids.Kids.Take(120)) queue.Add((k, info.Type, kids.Cached));
                }
            }
        }
        catch (Exception e) { Failed("menu popup scan", e); }
        return new Shot(front, frame, items, items.Count > 0 && !TimedOut, clock.Elapsed.TotalMilliseconds);
    }

    private Shot? TryFastScan(Front front, Stopwatch clock, int budgetMs)
    {
        try
        {
            using (fastCache.Activate())
            {
                if (Root(front.Hwnd) is not { } root || Read(root) is not { } top) return null;
                var frame = Empty(top.Box) ? new RectD(-1e6, -1e6, 2e6, 2e6) : top.Box;
                bool web = top.Framework is "Chrome" or "Gecko";
                bool webReady = false;
                bool isBrowser = IsBrowserExe(front.Exe);
                string? browserUrl = null;
                var browserTabs = new List<string>(12);
                var items = new List<Item>(Math.Min(MostItems, 64));

                void Collect(AutomationElement scopeRoot, bool isPopup)
                {
                    if (items.Count >= MostItems || clock.ElapsedMilliseconds >= budgetMs || TimedOut) return;
                    AutomationElement[] found;
                    try { found = scopeRoot.FindAllDescendants(interactiveCondition); }
                    catch (Exception e) { Failed("fast scan", e); return; }

                    foreach (var el in found)
                    {
                        if (clock.ElapsedMilliseconds >= budgetMs || TimedOut) break;
                        if (Read(el) is not { } info) continue;
                        if (info.Framework is "Chrome" or "Gecko") web = true;
                        if (isBrowser && !isPopup)
                            CollectBrowserMetadata(el, info, ref browserUrl, browserTabs);
                        if (info.Type == ControlType.Document && IsPage(info))
                        {
                            web = true;
                            webReady = true;
                            continue;
                        }
                        if (items.Count >= MostItems) continue;
                        if (!info.Enabled || info.Offscreen) continue;
                        var box = info.Box;
                        if (box.Width <= 2 || box.Height <= 2) continue;
                        if (!isPopup && !Empty(box) && !Intersects(box, frame)) continue;
                        if (Role(info, ControlType.Unknown) is not { } role) continue;
                        if (role == "custom") continue;
                        var label = Label(el, info, role, kidsCached: false, deep: false);
                        items.Add(new Item(new Target(role, label, role is "checkbox" or "radio" ? Checked(el, role) : null, box), el));
                    }
                }

                foreach (var popup in front.Popups())
                    if (Root(popup) is { } p) Collect(p, isPopup: true);
                Collect(root, isPopup: false);

                if (TimedOut || items.Count == 0) return null;
                if (web && items.Count > 0) webReady = true;
                if (isBrowser)
                    CacheBrowserInfo(front.Hwnd, browserUrl, browserTabs);
                return new Shot(front, frame, items, items.Count < MostItems && !TimedOut, clock.Elapsed.TotalMilliseconds)
                {
                    Web = web,
                    WebReady = webReady,
                    BrowserUrl = browserUrl,
                    BrowserTabs = browserTabs.Count > 0 ? browserTabs : null,
                };
            }
        }
        catch (Exception e)
        {
            Failed("fast scan outer", e);
            return null;
        }
    }

    public (Target Target, AutomationElement Element)? Focus(Front front)
    {
        timeouts = 0;
        try
        {
            var el = automation.FocusedElement();
            if (el is null || Read(el) is not { } info) return null;
            var pid = el.Properties.ProcessId.ValueOrDefault;
            if (pid != front.Pid && pid != front.AppPid) return null;
            var role = Role(info, ControlType.Unknown);
            if (role is null)
            {
                if (Safety.IsTerminalApp(front.Exe) && info.Type is ControlType.Document or ControlType.Pane or ControlType.Text or ControlType.Custom or ControlType.Window)
                    role = "terminal";
                else if (info.Password)
                    role = "password";
                else if (el.Patterns.Value.TryGetPattern(out var vp) && !vp.IsReadOnly.ValueOrDefault)
                    role = "textarea";
                else if (info.Type is ControlType.Document or ControlType.Group or ControlType.Custom or ControlType.Pane && info.Enabled && el.Patterns.Text.IsSupported)
                    role = "textarea";
                else
                    role = info.Type.ToString().ToLowerInvariant();
            }
            return (new Target(role, Label(el, info, role), Checked(el, role), info.Box), el);
        }
        catch (Exception e) { Native.Log("focus", e); return null; }
    }

    public Target? Current(AutomationElement el)
    {
        timeouts = 0;
        if (Read(el) is not { } info) return null;
        var role = Role(info, ControlType.Unknown) ?? info.Type.ToString().ToLowerInvariant();
        return new Target(role, Label(el, info, role), Checked(el, role), info.Box);
    }

    public enum Hit { Clear, Covered, OtherApp }

    public Hit HitTest(AutomationElement el, PointD at, Front front)
    {
        try
        {
            var found = automation.FromPoint(new Point((int)Math.Round(at.X), (int)Math.Round(at.Y)));
            if (found is null) return Hit.Covered;
            var pid = found.Properties.ProcessId.ValueOrDefault;
            if (pid == self) return Hit.Covered;
            if (pid != front.Pid && pid != front.AppPid) return Hit.OtherApp;
            AutomationElement? walk = found;
            for (int n = 0; n < 12 && walk is not null; n++)
            {
                if (walk.Equals(el)) return Hit.Clear;
                walk = walker.GetParent(walk);
            }
            return Hit.Covered;
        }
        catch (Exception e) { Native.Log("hit", e); return Hit.Covered; }
    }

    public bool Press(Item it)
    {
        var el = it.Element;
        if (el is null) return false;
        try
        {
            if (it.Target.Role == "checkbox" && el.Patterns.Toggle.TryGetPattern(out var toggle)) { toggle.Toggle(); return true; }
            if (el.Patterns.Invoke.TryGetPattern(out var invoke))
            {
                var run = Task.Run(invoke.Invoke);
                try { run.Wait(450); } catch (AggregateException) { return false; }
                return true;
            }
            if (el.Patterns.SelectionItem.TryGetPattern(out var select))
            {
                var run = Task.Run(select.Select);
                try { return run.Wait(450); } catch (AggregateException) { return false; }
            }
            if (el.Patterns.ExpandCollapse.TryGetPattern(out var expand))
            {
                var expanded = expand.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.Expanded;
                var run = Task.Run(() => { if (expanded) expand.Collapse(); else expand.Expand(); });
                try { return run.Wait(450); } catch (AggregateException) { return false; }
            }
            if (el.Patterns.Toggle.TryGetPattern(out var other)) { other.Toggle(); return true; }
        }
        catch (Exception e) { Native.Log("press", e); }
        return false;
    }

    public bool SetSliderValue(Item it, double value, out string detail)
    {
        detail = "";
        var el = it.Element;
        if (el is null || !double.IsFinite(value)) return false;
        try
        {
            if (!el.Patterns.RangeValue.TryGetPattern(out var rv)) return false;
            if (rv.IsReadOnly.ValueOrDefault) return false;
            var min = rv.Minimum.ValueOrDefault;
            var max = rv.Maximum.ValueOrDefault;
            if (!double.IsFinite(min) || !double.IsFinite(max) || max < min) return false;
            var target = Math.Clamp(value, min, max);
            rv.SetValue(target);
            detail = string.Format(CultureInfo.InvariantCulture, "{0:0.##} ({1:0.##}-{2:0.##})", target, min, max);
            return true;
        }
        catch (Exception e)
        {
            Native.Log("set slider", e);
            return false;
        }
    }

    private static string FrameworkOf(AutomationElement el)
    {
        try { return el.Properties.FrameworkId.ValueOrDefault ?? ""; }
        catch { return ""; }
    }

    private bool IsVerticallyScrollable(AutomationElement el)
    {
        try
        {
            var f = el.FrameworkAutomationElement;
            return f.TryGetPropertyValue<bool>(isScrollAvail, out var hasScroll) && hasScroll
                && f.TryGetPropertyValue<bool>(vertScrollable, out var vert) && vert;
        }
        catch (Exception e) { Failed("scrollable", e); return false; }
    }

    public bool TryScroll(Front front, int lines)
    {
        if (lines == 0) return true;
        var clock = Stopwatch.StartNew();
        timeouts = 0;
        AutomationElement? target = null;

        try
        {
            var focused = automation.FocusedElement();
            if (focused is not null)
            {
                AutomationElement? cur = focused;
                for (int depth = 0; depth < 10 && cur is not null && clock.ElapsedMilliseconds < 40 && !TimedOut; depth++)
                {
                    var pid = cur.Properties.ProcessId.ValueOrDefault;
                    if (pid != front.Pid && pid != front.AppPid) break;
                    if (FrameworkOf(cur) is "Chrome" or "Gecko") return false;
                    if (IsVerticallyScrollable(cur)) { target = cur; break; }
                    cur = walker.GetParent(cur);
                }
            }
        }
        catch (Exception e) { Failed("scroll focus", e); }

        if (target is null && clock.ElapsedMilliseconds < 80 && !TimedOut)
        {
            AutomationElement? best = null;
            double bestArea = 0;
            using (scrollCache.Activate())
            {
                if (Root(front.Hwnd) is { } root)
                {
                    if (FrameworkOf(root) is "Chrome" or "Gecko") return false;
                    var queue = new List<(AutomationElement El, bool Cached)> { (root, true) };
                    int i = 0;
                    while (i < queue.Count && i < 80 && clock.ElapsedMilliseconds < 80 && !TimedOut)
                    {
                        var (node, cached) = queue[i++];
                        if (FrameworkOf(node) is "Chrome" or "Gecko") return false;
                        try
                        {
                            if (!node.Properties.IsOffscreen.ValueOrDefault && IsVerticallyScrollable(node))
                            {
                                var r = node.Properties.BoundingRectangle.ValueOrDefault;
                                var area = r.Width > 0 && r.Height > 0 ? r.Width * r.Height : 0;
                                if (r.Width >= 80 && r.Height >= 80 && area > bestArea)
                                {
                                    best = node;
                                    bestArea = area;
                                    if (r.Width >= 240 && r.Height >= 240) break;
                                }
                            }
                        }
                        catch (Exception e) { Failed("scroll scan", e); continue; }
                        var kids = Kids(node, cached);
                        foreach (var k in kids.Kids.Take(40)) queue.Add((k, kids.Cached));
                    }
                }
            }
            target = best;
        }

        if (target is null) return false;

        try
        {
            if (!target.Patterns.Scroll.TryGetPattern(out var sp)) return false;
            if (!sp.VerticallyScrollable.ValueOrDefault) return false;
            var before = sp.VerticalScrollPercent.ValueOrDefault;
            if (!double.IsFinite(before) || before < 0) return false;

            var down = lines > 0;
            var abs = Math.Abs(lines);
            var large = abs >= 12 ? Math.Clamp(abs / 12, 1, 5) : 0;
            var small = abs >= 12 ? Math.Clamp((abs % 12) / 3, 0, 3) : Math.Clamp((abs + 1) / 2, 1, 6);

            try
            {
                for (int n = 0; n < large && clock.ElapsedMilliseconds < 180; n++)
                    sp.Scroll(ScrollAmount.NoAmount, down ? ScrollAmount.LargeIncrement : ScrollAmount.LargeDecrement);
                for (int n = 0; n < small && clock.ElapsedMilliseconds < 180; n++)
                    sp.Scroll(ScrollAmount.NoAmount, down ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement);
            }
            catch (Exception e) { Native.Log("scroll step", e); }

            var after = sp.VerticalScrollPercent.ValueOrDefault;
            if (double.IsFinite(after) && Math.Abs(after - before) >= 0.01) return true;

            var view = sp.VerticalViewSize.ValueOrDefault;
            var stepPct = Math.Clamp(abs * Math.Max(1.5, (double.IsFinite(view) && view > 0 ? view : 20.0) * 0.04), 2.0, 45.0);
            var next = Math.Clamp(before + (down ? stepPct : -stepPct), 0.0, 100.0);
            if (Math.Abs(next - before) >= 0.1)
            {
                sp.SetScrollPercent(ScrollNoScroll, next);
                after = sp.VerticalScrollPercent.ValueOrDefault;
                if (double.IsFinite(after) && Math.Abs(after - before) >= 0.01) return true;
            }
        }
        catch (Exception e) { Native.Log("scroll", e); }
        return false;
    }

    public bool SetEmpty(AutomationElement el, string text)
    {
        try
        {
            if (Read(el) is not { } info || info.Type != ControlType.Edit || info.Password || IsPage(info) || info.Framework is "Chrome" or "Gecko" or "") return false;
            if (!el.Patterns.Value.TryGetPattern(out var value) || value.IsReadOnly.ValueOrDefault || (value.Value.ValueOrDefault ?? "").Length > 0) return false;
            value.SetValue(text);
            if (value.Value.ValueOrDefault == text) return true;
            value.SetValue("");
            return false;
        }
        catch (Exception e) { Native.Log("set value", e); return false; }
    }

    public bool OldSearch(Front front)
    {
        if (Focus(front) is not { } f || f.Target.Role != "search") return false;
        try { return f.Element.Patterns.Value.TryGetPattern(out var v) && (v.Value.ValueOrDefault ?? "").Length > 0; }
        catch (Exception e) { Native.Log("old search", e); return false; }
    }

    public int? Layout(Front front)
    {
        var clock = Stopwatch.StartNew();
        using (cache.Activate())
        {
            if (Root(front.Hwnd) is not { } root) return null;
            timeouts = 0;
            var queue = new List<(AutomationElement El, bool Cached)> { (root, true) };
            var hash = new HashCode();
            int i = 0;
            while (i < queue.Count && i < 500 && clock.ElapsedMilliseconds < 120 && !TimedOut)
            {
                var (node, cached) = queue[i++];
                if (Read(node) is { } info) { hash.Add((int)info.Box.X); hash.Add((int)info.Box.Y); }
                var kids = Kids(node, cached);
                queue.AddRange(kids.Kids.Take(60).Select(k => (k, kids.Cached)));
            }
            return i > 3 ? hash.ToHashCode() : null;
        }
    }

    public List<string> Words(Front front)
    {
        var clock = Stopwatch.StartNew();
        var output = new List<string>();
        var seen = new HashSet<string>();
        var documents = new List<AutomationElement>();
        void Add(string s) { s = s.Trim(); if (s.Length > 1 && output.Count < 90 && seen.Add(s)) output.Add(s); }
        using (cache.Activate())
        {
            if (Root(front.Hwnd) is not { } root || Read(root) is not { } top) return output;
            var frame = Empty(top.Box) ? new RectD(-1e6, -1e6, 2e6, 2e6) : top.Box;
            timeouts = 0;
            var stack = new Stack<(AutomationElement El, bool Cached)>();
            stack.Push((root, true));
            int count = 0;
            while (stack.Count > 0 && count < 2500 && output.Count < 90 && clock.ElapsedMilliseconds < ScanBudgetMs && !TimedOut)
            {
                var (node, cached) = stack.Pop();
                count++;
                if (Read(node) is not { } info || info.Password || info.Type is ControlType.Edit or ControlType.ComboBox or ControlType.Menu) continue;
                if (count > 1 && !Empty(info.Box) && !Intersects(info.Box, frame)) continue;
                Add(info.Name); Add(info.Help);
                var kids = Kids(node, cached);
                if (kids.Kids.Length == 0 && info.Type == ControlType.Document && documents.Count < 2) documents.Add(node);
                foreach (var k in kids.Kids.Take(300).Reverse()) stack.Push((k, kids.Cached));
            }
        }
        foreach (var doc in documents)
        {
            try
            {
                if (!doc.Patterns.Text.TryGetPattern(out var text)) continue;
                foreach (var range in text.GetVisibleRanges())
                    foreach (var line in (range.GetText(4000) ?? "").Split('\n')) Add(line);
            }
            catch (Exception e) { Native.Log("text", e); }
        }
        return output;
    }

    public (string Role, string Label)? ElementAtPoint(PointD pt)
    {
        try
        {
            var el = automation.FromPoint(new Point((int)pt.X, (int)pt.Y));
            if (el is null) return null;
            if (el.Properties.ProcessId.ValueOrDefault == self) return null;
            if (el.Properties.IsPassword.ValueOrDefault) return ("password", "");
            var role = RoleOf(el.Properties.ControlType.ValueOrDefault);
            var label = Native.Prefix((el.Properties.Name.ValueOrDefault ?? "").Trim(), 80);
            return (role, label);
        }
        catch { return null; }
    }

    private static string RoleOf(ControlType ct) => ct switch
    {
        ControlType.Button or ControlType.SplitButton => "button",
        ControlType.CheckBox => "checkbox",
        ControlType.RadioButton => "radio",
        ControlType.Hyperlink => "link",
        ControlType.ComboBox => "dropdown",
        ControlType.MenuItem => "menuitem",
        ControlType.Edit => "field",
        ControlType.TabItem => "tab",
        ControlType.ListItem or ControlType.DataItem or ControlType.TreeItem => "item",
        ControlType.Slider => "slider",
        _ => ct.ToString().ToLowerInvariant(),
    };
}
