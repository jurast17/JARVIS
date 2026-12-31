using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>
/// J.A.R.V.I.S. Spotlight-grade holographic directive console.
/// Opens on the active monitor (cursor/foreground), excludes itself from screen capture,
/// supports Up/Down prompt history (last 30 directives), Ctrl+V clipboard image paste chip,
/// drag-and-drop files, and a 0 ms fuzzy <c>/slash</c> command palette with saved workflows &amp; clipboard items.
/// </summary>
internal sealed class AskBox : Window
{
    private const int MaxPromptHistory = 30;

    private sealed record PaletteItem(
        string Command,
        string Title,
        string Subtitle,
        string Badge,
        bool InsertOnly = false,
        string? InsertText = null);

    private readonly TextBox box = new()
    {
        FontSize = 16,
        Padding = new Thickness(10, 8, 10, 8),
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = Look.Ink,
        CaretBrush = Look.Accent,
        FontFamily = Look.Font,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock placeholderOverlay = new()
    {
        Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0x9C, 0xC6, 0xE2)),
        FontSize = 15,
        FontFamily = Look.Font,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 0, 0),
        IsHitTestVisible = false,
    };
    private readonly Button slashChipBtn = new()
    {
        Content = "/",
        ToolTip = "Slash commands",
        FontFamily = Look.Mono,
        FontWeight = FontWeights.Bold,
        FontSize = 12,
        Padding = new Thickness(9, 3, 9, 3),
        Margin = new Thickness(6, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center,
        BorderBrush = Look.Line,
    };
    private readonly TextBlock header, hint;
    private readonly HudGlassCard rootBorder;
    private readonly HologramOrb miniOrb = new(selfAnimate: true)
    {
        Width = 24,
        Height = 24,
        Margin = new Thickness(0, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Border attachChip = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0x66, 0x09, 0x2A, 0x42)),
        BorderBrush = Look.Accent,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(8, 4, 6, 4),
        Margin = new Thickness(10, 2, 10, 6),
        HorizontalAlignment = HorizontalAlignment.Left,
        Visibility = Visibility.Collapsed,
    };
    private readonly Image attachThumb = new()
    {
        Width = 26,
        Height = 26,
        Stretch = Stretch.UniformToFill,
        Margin = new Thickness(0, 0, 8, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock attachLabel = new()
    {
        Foreground = Look.Ink,
        FontFamily = Look.Mono,
        FontSize = 11,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 8, 0),
    };
    private readonly Border palettePanel = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x06, 0x10, 0x1E)),
        BorderBrush = Look.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(6),
        Margin = new Thickness(6, 4, 6, 4),
        Visibility = Visibility.Collapsed,
    };
    private readonly StackPanel paletteList = new();
    private readonly List<PaletteItem> visiblePalette = new();
    private readonly List<Border> paletteRows = new();
    private int paletteSelectedIndex = -1;

    private readonly List<string> promptHistory = new();
    private int historyCursor = -1;
    private string historyDraft = "";
    private bool suppressPaletteRefresh;
    private string? attachedFile;
    private nint target;
    private readonly DispatcherTimer preemptTimer = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private long lastEditTick;
    private string lastPreemptedDraft = "";
    private string headerBaseText = "";

    public event Action<string, nint>? Sent;
    public event Action<string, string?, nint>? SentWithFile;
    /// <summary>Raised when a partial typed draft scores high enough for zero-LLM speculative pre-warming.</summary>
    public event Action<string, nint>? DraftPreempting;
    /// <summary>Raised in 0 ms when the user runs a <c>/slash</c> command from Spotlight mode (e.g. <c>/snip</c>, <c>/settings voice</c>, <c>/bg ...</c>).</summary>
    public event Action<string>? SlashCommandInvoked;

    /// <summary>Optional provider supplying saved workflows for fuzzy <c>/wf</c> completion in the slash palette.</summary>
    public Func<IReadOnlyList<SavedWorkflow>>? WorkflowsProvider { get; set; }
    /// <summary>Optional provider supplying recent clipboard preview snippets for fuzzy <c>/clip</c> lookup in the slash palette.</summary>
    public Func<IReadOnlyList<string>>? ClipboardPreviewProvider { get; set; }

    public void RefreshLocale()
    {
        Title = L.T("J.A.R.V.I.S Directive", "J.A.R.V.I.S Команда");
        headerBaseText = L.T("J.A.R.V.I.S // SPOTLIGHT DIRECTIVE", "J.A.R.V.I.S // КОМАНДА SPOTLIGHT");
        header.Text = lastPreemptedDraft.Length > 0 ? headerBaseText + " · ⚡" : headerBaseText;
        placeholderOverlay.Text = L.T("Ask JARVIS or type / for instant commands...", "Запитайте JARVIS або введіть / для швидких команд...");
        slashChipBtn.ToolTip = L.T("Slash commands (/snip, /translate, /undo, /wf...)", "Швидкі команди (/snip, /translate, /undo, /wf...)");
        hint.Text = L.T(
            "Enter run · / commands · ↑↓ history · Ctrl+V paste image · Esc dismiss",
            "Enter виконати · / команди · ↑↓ історія · Ctrl+V вставити фото · Esc закрити");
        if (palettePanel.Visibility == Visibility.Visible)
            UpdatePalette();
    }

    public void ApplyAppearance(int transparency, string hudTheme = "stark")
    {
        rootBorder.Background = Look.FloatingPanelBrush(transparency);
        rootBorder.BorderBrush = Look.CardBorderBrush(transparency);
        rootBorder.SetReticleStyle(HudChrome.AccentColorForTheme(hudTheme), 0.85, 13);
        miniOrb.SetState(HologramMode.Idle, hudTheme, true);
    }

    public AskBox()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 680;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = L.T("J.A.R.V.I.S Directive", "J.A.R.V.I.S Команда");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Look.AppIcon() is { } ico) Icon = ico;
        if (Look.Styles() is { } s) Resources.MergedDictionaries.Add(s);

        headerBaseText = L.T("J.A.R.V.I.S // SPOTLIGHT DIRECTIVE", "J.A.R.V.I.S // КОМАНДА SPOTLIGHT");
        header = new TextBlock
        {
            Text = headerBaseText,
            Foreground = Look.Accent,
            FontFamily = Look.Mono,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        placeholderOverlay.Text = L.T("Ask JARVIS or type / for instant commands...", "Запитайте JARVIS або введіть / для швидких команд...");

        var hdrRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 4, 10, 2) };
        hdrRow.Children.Add(miniOrb);
        hdrRow.Children.Add(header);

        slashChipBtn.Click += (_, _) =>
        {
            if (palettePanel.Visibility == Visibility.Visible && box.Text.Trim() == "/")
            {
                box.Clear();
                ClosePalette();
            }
            else
            {
                box.Text = "/";
                box.CaretIndex = 1;
                box.Focus();
                UpdatePalette();
            }
        };

        var inputGrid = new Grid();
        inputGrid.Children.Add(placeholderOverlay);
        inputGrid.Children.Add(box);

        var inputDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(slashChipBtn, Dock.Right);
        inputDock.Children.Add(slashChipBtn);
        inputDock.Children.Add(inputGrid);

        hint = new TextBlock
        {
            Text = L.T(
                "Enter run · / commands · ↑↓ history · Ctrl+V paste image · Esc dismiss",
                "Enter виконати · / команди · ↑↓ історія · Ctrl+V вставити фото · Esc закрити"),
            Foreground = Look.Soft,
            FontSize = 11,
            FontFamily = Look.Mono,
            Margin = new Thickness(10, 3, 10, 4),
        };

        AllowDrop = true;
        var clearAttach = new Button
        {
            Content = "×",
            Padding = new Thickness(6, 0, 6, 1),
            FontSize = 11,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
        };
        clearAttach.Click += (_, _) => SetAttachment(null);
        var attachRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        attachRow.Children.Add(attachThumb);
        attachRow.Children.Add(attachLabel);
        attachRow.Children.Add(clearAttach);
        attachChip.Child = attachRow;

        palettePanel.Child = paletteList;

        var divider = new Border { Height = 1, Background = Look.Line, Margin = new Thickness(8, 2, 8, 2) };
        var stack = new StackPanel();
        stack.Children.Add(hdrRow);
        stack.Children.Add(inputDock);
        stack.Children.Add(attachChip);
        stack.Children.Add(palettePanel);
        stack.Children.Add(divider);
        stack.Children.Add(hint);

        PreviewDragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                SetAttachment(files[0]);
                e.Handled = true;
            }
        };

        rootBorder = new HudGlassCard
        {
            Background = Look.Panel,
            BorderBrush = Look.SpecularBorder,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Margin = new Thickness(18),
            Effect = Look.CyanGlow(26, 0.55),
            Child = stack,
        };
        Content = rootBorder;

        SourceInitialized += (_, _) => Look.Protect(this);
        Deactivated += (_, _) => { ResetPreemptIndicator(); Hide(); };

        preemptTimer.Tick += (_, _) =>
        {
            preemptTimer.Stop();
            var raw = box.Text;
            var idleMs = Math.Max(0, Environment.TickCount64 - lastEditTick);
            var scored = PreemptivePredictor.ScoreDraft(raw, idleMs);
            var trimmed = raw.Trim();
            if (!scored.ShouldPrewarm || string.Equals(trimmed, lastPreemptedDraft, StringComparison.OrdinalIgnoreCase))
                return;
            lastPreemptedDraft = trimmed;
            header.Text = headerBaseText + " · ⚡";
            DraftPreempting?.Invoke(trimmed, target);
        };

        box.TextChanged += (_, _) =>
        {
            lastEditTick = Environment.TickCount64;
            placeholderOverlay.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (!suppressPaletteRefresh)
                UpdatePalette();

            var raw = box.Text;
            var trimmed = raw.Trim();
            if (trimmed.Length < PreemptivePredictor.MinChars || trimmed.StartsWith('/'))
            {
                ResetPreemptIndicator();
            }
            else
            {
                preemptTimer.Stop();
                preemptTimer.Start();
            }
        };

        box.PreviewKeyDown += OnBoxPreviewKeyDown;
    }

    private void OnBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+V clipboard image paste chip
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (TryPasteClipboardImage())
            {
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape)
        {
            if (palettePanel.Visibility == Visibility.Visible)
                ClosePalette();
            else
                Hide();
            e.Handled = true;
            return;
        }

        if (palettePanel.Visibility == Visibility.Visible && visiblePalette.Count > 0)
        {
            if (e.Key == Key.Down)
            {
                SelectPaletteIndex((paletteSelectedIndex + 1) % visiblePalette.Count);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Up)
            {
                SelectPaletteIndex((paletteSelectedIndex - 1 + visiblePalette.Count) % visiblePalette.Count);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab)
            {
                if (paletteSelectedIndex >= 0 && paletteSelectedIndex < visiblePalette.Count)
                {
                    var item = visiblePalette[paletteSelectedIndex];
                    suppressPaletteRefresh = true;
                    box.Text = item.InsertText ?? (item.Command + " ");
                    box.CaretIndex = box.Text.Length;
                    suppressPaletteRefresh = false;
                    UpdatePalette();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                if (paletteSelectedIndex >= 0 && paletteSelectedIndex < visiblePalette.Count)
                {
                    ExecutePaletteItem(visiblePalette[paletteSelectedIndex]);
                    e.Handled = true;
                    return;
                }
            }
        }
        else
        {
            // Prompt history browsing (Up / Down across last 30 directives)
            if (e.Key == Key.Up && promptHistory.Count > 0)
            {
                if (historyCursor == -1)
                    historyDraft = box.Text;
                historyCursor = Math.Min(promptHistory.Count - 1, historyCursor + 1);
                SetBoxTextFromHistory(promptHistory[promptHistory.Count - 1 - historyCursor]);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Down && historyCursor >= 0)
            {
                historyCursor--;
                var next = historyCursor < 0 ? historyDraft : promptHistory[promptHistory.Count - 1 - historyCursor];
                SetBoxTextFromHistory(next);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Enter && (box.Text.Trim().Length > 0 || attachedFile is not null))
        {
            SubmitCurrentInput();
            e.Handled = true;
        }
    }

    private void SetBoxTextFromHistory(string value)
    {
        suppressPaletteRefresh = true;
        box.Text = value;
        box.CaretIndex = box.Text.Length;
        suppressPaletteRefresh = false;
        ClosePalette();
    }

    private void RecordHistory(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        promptHistory.RemoveAll(h => string.Equals(h, text, StringComparison.Ordinal));
        promptHistory.Add(text);
        if (promptHistory.Count > MaxPromptHistory)
            promptHistory.RemoveAt(0);
        historyCursor = -1;
        historyDraft = "";
    }

    private void ResetPreemptIndicator()
    {
        preemptTimer.Stop();
        lastPreemptedDraft = "";
        header.Text = headerBaseText;
    }

    private void SubmitCurrentInput()
    {
        var t = box.Text.Trim();
        var f = attachedFile;
        RecordHistory(t);
        ResetPreemptIndicator();
        box.Clear();
        SetAttachment(null);
        ClosePalette();

        if (t.StartsWith('/') && f is null && SlashCommandInvoked is not null)
        {
            Hide();
            SlashCommandInvoked.Invoke(t);
            return;
        }

        if (SentWithFile is not null) SentWithFile.Invoke(t, f, target);
        else Sent?.Invoke(t, target);
    }

    private void ExecutePaletteItem(PaletteItem item)
    {
        if (item.InsertOnly)
        {
            suppressPaletteRefresh = true;
            box.Text = item.InsertText ?? (item.Command + " ");
            box.CaretIndex = box.Text.Length;
            suppressPaletteRefresh = false;
            if (!box.Text.StartsWith('/')) ClosePalette();
            else UpdatePalette();
            box.Focus();
            return;
        }

        var cmd = item.Command;
        RecordHistory(cmd);
        box.Clear();
        SetAttachment(null);
        ClosePalette();

        if (SlashCommandInvoked is not null)
        {
            Hide();
            SlashCommandInvoked.Invoke(cmd);
        }
        else if (SentWithFile is not null)
        {
            SentWithFile.Invoke(cmd, null, target);
        }
        else
        {
            Sent?.Invoke(cmd, target);
        }
    }

    private bool TryPasteClipboardImage()
    {
        try
        {
            if (!Clipboard.ContainsImage() || Clipboard.ContainsText()) return false;
            var bmp = Clipboard.GetImage();
            if (bmp is null) return false;

            var dir = Path.Combine(Settings.LocalFolder, "askbox");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"paste_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(path))
                encoder.Save(fs);

            SetAttachment(path, bmp);
            return true;
        }
        catch (Exception ex)
        {
            Log("askbox paste image", ex);
            return false;
        }
    }

    private void SetAttachment(string? path, BitmapSource? previewBmp = null)
    {
        attachedFile = path;
        if (string.IsNullOrWhiteSpace(path))
        {
            attachChip.Visibility = Visibility.Collapsed;
            attachThumb.Source = null;
            attachThumb.Visibility = Visibility.Collapsed;
            attachLabel.Text = "";
            return;
        }

        if (previewBmp is not null)
        {
            attachThumb.Source = previewBmp;
            attachThumb.Visibility = Visibility.Visible;
            attachLabel.Text = L.T(
                $"Clipboard image ({previewBmp.PixelWidth}×{previewBmp.PixelHeight})",
                $"Зображення з буфера ({previewBmp.PixelWidth}×{previewBmp.PixelHeight})");
        }
        else
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp")
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = 52;
                    bi.UriSource = new Uri(path);
                    bi.EndInit();
                    bi.Freeze();
                    attachThumb.Source = bi;
                    attachThumb.Visibility = Visibility.Visible;
                }
                catch { attachThumb.Visibility = Visibility.Collapsed; }
            }
            else
            {
                attachThumb.Visibility = Visibility.Collapsed;
            }
            attachLabel.Text = $"📎 {Path.GetFileName(path)}";
        }
        attachChip.Visibility = Visibility.Visible;
    }

    private List<PaletteItem> BuildAllPaletteItems()
    {
        var items = new List<PaletteItem>
        {
            new("/snip", "/snip", L.T("Snip & Ask visual region lasso", "Виділити область екрана і запитати"), "0ms"),
            new("/translate", "/translate", L.T("Translate active window on screen", "Перекласти активне вікно на екрані"), "0ms"),
            new("/undo", "/undo", L.T("Undo last reversible JARVIS file action", "Скасувати останню дію JARVIS з файлами"), "0ms"),
            new("/meeting", "/meeting", L.T("Start / stop Meeting Co-Pilot notes", "Почати / зупинити запис зустрічі"), "0ms"),
            new("/subtitles", "/subtitles", L.T("Toggle floating Live Subtitles", "Увімкнути / сховати живі субтитри"), "0ms"),
            new("/browser", "/browser", L.T("Show / hide Autonomous Browser", "Показати / сховати фоновий браузер"), "0ms"),
            new("/mute", "/mute", L.T("Mute / unmute other PC apps (keep JARVIS)", "Приглушити / повернути звук інших програм"), "0ms"),
            new("/bg", "/bg <task>", L.T("Run directive silently in background lane", "Виконати задачу тихо у фоні"), "BG", InsertOnly: true, InsertText: "/bg "),
            new("/wf", "/wf <name>", L.T("Run a saved Watch-Me-Once workflow", "Запустити збережений сценарій"), "WF", InsertOnly: true, InsertText: "/wf "),
            new("/settings console", "/settings console", L.T("Open Settings → 00 Console", "Відкрити Налаштування → 00 Консоль"), "UI"),
            new("/settings core", "/settings core", L.T("Open Settings → 01 Core & Vision", "Відкрити Налаштування → 01 Ядро та зір"), "UI"),
            new("/settings voice", "/settings voice", L.T("Open Settings → 02 Voice & Audio", "Відкрити Налаштування → 02 Голос та звук"), "UI"),
            new("/settings input", "/settings input", L.T("Open Settings → 03 Input & Hotkeys", "Відкрити Налаштування → 03 Клавіші й мова"), "UI"),
            new("/settings brain", "/settings brain", L.T("Open Settings → 04 Brain & Memory", "Відкрити Налаштування → 04 Мозок і пам'ять"), "UI"),
            new("/settings scheduler", "/settings scheduler", L.T("Open Settings → 05 Scheduler", "Відкрити Налаштування → 05 Планувальник"), "UI"),
            new("/settings connectors", "/settings connectors", L.T("Open Settings → 06 Connectors & Remote QR", "Відкрити Налаштування → 06 Конектори та QR"), "UI"),
            new("/settings appearance", "/settings appearance", L.T("Open Settings → 07 Appearance", "Відкрити Налаштування → 07 Вигляд"), "UI"),
            new("/settings system", "/settings system", L.T("Open Settings → 08 System & Diagnostics", "Відкрити Налаштування → 08 Система"), "UI"),
        };

        try
        {
            if (WorkflowsProvider?.Invoke() is { Count: > 0 } wfs)
            {
                foreach (var wf in wfs.Take(12))
                {
                    items.Add(new PaletteItem(
                        $"/wf {wf.Name}",
                        $"/wf {wf.Name}",
                        L.T($"Workflow · {wf.App} ({wf.Actions.Count} steps)", $"Сценарій · {wf.App} ({wf.Actions.Count} кроків)"),
                        "WF"));
                }
            }
        }
        catch { }

        try
        {
            if (ClipboardPreviewProvider?.Invoke() is { Count: > 0 } clips)
            {
                int idx = 1;
                foreach (var c in clips.Take(5))
                {
                    var clean = c.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (clean.Length == 0) continue;
                    items.Add(new PaletteItem(
                        $"/clip {idx}",
                        $"/clip #{idx}",
                        Native.Prefix(clean, 68),
                        "CLIP",
                        InsertOnly: true,
                        InsertText: clean));
                    idx++;
                }
            }
        }
        catch { }

        return items;
    }

    private static int FuzzyScore(string query, string target)
    {
        if (string.IsNullOrEmpty(query)) return 10;
        var q = query.ToLowerInvariant();
        var t = target.ToLowerInvariant();
        if (t.StartsWith(q, StringComparison.Ordinal)) return 100 - Math.Min(40, t.Length - q.Length);
        var idx = t.IndexOf(q, StringComparison.Ordinal);
        if (idx >= 0) return 70 - Math.Min(30, idx);

        // Subsequence fuzzy match
        int qi = 0, bonus = 0;
        for (int ti = 0; ti < t.Length && qi < q.Length; ti++)
        {
            if (t[ti] == q[qi])
            {
                if (ti == 0 || t[ti - 1] is ' ' or '/' or '-') bonus += 4;
                qi++;
            }
        }
        return qi == q.Length ? 30 + bonus : 0;
    }

    private void UpdatePalette()
    {
        var raw = box.Text.TrimStart();
        if (!raw.StartsWith('/'))
        {
            ClosePalette();
            return;
        }

        // If user already typed `/bg something`, hide palette so Enter runs `/bg something` directly.
        if (raw.StartsWith("/bg ", StringComparison.OrdinalIgnoreCase) && raw.Length > 4)
        {
            ClosePalette();
            return;
        }

        var all = BuildAllPaletteItems();
        var scored = new List<(PaletteItem Item, int Score)>();
        foreach (var it in all)
        {
            var s1 = FuzzyScore(raw, it.Command);
            var s2 = FuzzyScore(raw.TrimStart('/'), it.Title + " " + it.Subtitle);
            var best = Math.Max(s1, s2);
            if (raw == "/" || best > 0)
                scored.Add((it, raw == "/" ? (it.Badge == "0ms" ? 90 : it.Badge == "BG" || it.Badge == "WF" ? 80 : 60) : best));
        }

        visiblePalette.Clear();
        paletteList.Children.Clear();
        paletteRows.Clear();

        foreach (var entry in scored.OrderByDescending(x => x.Score).Take(8))
        {
            var item = entry.Item;
            int rowIdx = visiblePalette.Count;
            visiblePalette.Add(item);

            var badgeColor = item.Badge switch
            {
                "0ms" => Look.Good,
                "BG" => Look.Warn,
                "WF" => Look.Accent,
                "CLIP" => Look.Soft,
                _ => Look.Accent,
            };

            var rowDock = new DockPanel { LastChildFill = true };
            var badgeEl = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x2A, 0x00, 0xE5, 0xFF)),
                BorderBrush = Look.Line,
                BorderThickness = new Thickness(0.8),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = item.Badge,
                    FontFamily = Look.Mono,
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = badgeColor,
                },
            };
            DockPanel.SetDock(badgeEl, Dock.Right);
            rowDock.Children.Add(badgeEl);

            var textRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            textRow.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontFamily = Look.Mono,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Look.Ink,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            textRow.Children.Add(new TextBlock
            {
                Text = item.Subtitle,
                FontFamily = Look.Font,
                FontSize = 11.5,
                Foreground = Look.Soft,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 370,
                VerticalAlignment = VerticalAlignment.Center,
            });
            rowDock.Children.Add(textRow);

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(0, 1, 0, 1),
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = rowDock,
            };
            rowBorder.MouseEnter += (_, _) => SelectPaletteIndex(rowIdx);
            rowBorder.MouseLeftButtonDown += (_, me) =>
            {
                me.Handled = true;
                ExecutePaletteItem(item);
            };
            paletteRows.Add(rowBorder);
            paletteList.Children.Add(rowBorder);
        }

        if (visiblePalette.Count > 0)
        {
            palettePanel.Visibility = Visibility.Visible;
            SelectPaletteIndex(0);
        }
        else
        {
            ClosePalette();
        }
    }

    private void SelectPaletteIndex(int idx)
    {
        paletteSelectedIndex = idx;
        for (int i = 0; i < paletteRows.Count; i++)
        {
            bool sel = i == idx;
            paletteRows[i].Background = sel
                ? new SolidColorBrush(Color.FromArgb(0xB8, 0x0A, 0x35, 0x4E))
                : Brushes.Transparent;
            paletteRows[i].BorderBrush = sel ? Look.Accent : Brushes.Transparent;
        }
    }

    private void ClosePalette()
    {
        palettePanel.Visibility = Visibility.Collapsed;
        visiblePalette.Clear();
        paletteRows.Clear();
        paletteList.Children.Clear();
        paletteSelectedIndex = -1;
    }

    private void PositionOnActiveMonitor(nint app)
    {
        int ax, ay;
        if (app != 0 && IsWindow(app))
        {
            var r = FrameRect(app);
            if (r.Right > r.Left && r.Bottom > r.Top)
            {
                ax = (r.Left + r.Right) / 2;
                ay = (r.Top + r.Bottom) / 2;
            }
            else
            {
                GetCursorPos(out var pt);
                ax = pt.X;
                ay = pt.Y;
            }
        }
        else
        {
            GetCursorPos(out var pt);
            ax = pt.X;
            ay = pt.Y;
        }

        var work = DpiSpace.GetWorkAreaDipAtPoint(ax, ay);
        double desiredLeft = work.Left + (work.Width - Width) * 0.5;
        double desiredTop = work.Top + Math.Max(36, work.Height * 0.22);
        var clamped = DpiSpace.ClampWindowRectToMonitorWorkArea(desiredLeft, desiredTop, Width, 240, ax, ay, marginDip: 12);
        Left = clamped.Left;
        Top = clamped.Top;
    }

    public void Open(nint app)
    {
        target = app;
        historyCursor = -1;
        ResetPreemptIndicator();
        ClosePalette();
        PositionOnActiveMonitor(app);
        Show();
        Activate();
        var me = new WindowInteropHelper(this).Handle;
        if (!IsActive && me != 0) Raise(me);
        box.Focus();
        Keyboard.Focus(box);
        box.SelectAll();
    }
}
