using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using JARVIS.Core;

namespace JARVIS.App;

internal sealed partial class SettingsWindow
{
    // ---- Tab 04 Memory & Semantic Brain Fields ----
    private Border? previewBox;
    private readonly TextBlock instrStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel todoList = new();
    private readonly TextBlock tutorialStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock tutorialFilesText = new() { Foreground = Look.Accent, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly List<string> tutorialFiles = new();

    // Local Bilingual EN↔UA Semantic Brain (multilingual-e5-small INT8)
    private readonly Border semanticPill = new() { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 2), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 4) };
    private readonly TextBlock semanticPillText = new() { FontFamily = Look.Mono, FontSize = 9.5, FontWeight = FontWeights.Bold };
    private readonly TextBlock semanticDiagText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
    private readonly ProgressBar semanticBar = new() { Height = 6, Minimum = 0, Maximum = 100, Foreground = Look.Accent, Background = Look.Line, BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly Button semanticDownloadBtn = new() { Margin = new Thickness(0, 0, 8, 4), BorderBrush = Look.Accent };
    private readonly Button semanticVerifyBtn = new() { Margin = new Thickness(0, 0, 0, 4) };
    private bool semanticDownloading;
    private string? lastSemanticDiag;
    private bool? lastSemanticOk;

    private readonly TextBlock memoryInfo = new() { Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock memoryPreview = new() { Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock playbookInfo = new() { Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock playbookPreview = new() { Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock knowledgeInfo = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock knowledgeFoldersPreview = new() { Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock workflowInfo = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock workflowPreview = new() { Foreground = Look.Ink, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button recordWorkflowBtn = new() { Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
    private readonly TextBlock clipboardRingInfo = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock timelineStatusText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    // ---- Tab 05 Scheduler Fields ----
    private readonly StackPanel scheduleList = new();
    private readonly TextBlock schedFeedback = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel automationsList = new();

    // ---- Tab 06 Connectors, QR Code & Stark Intercom Fields ----
    private readonly StackPanel connectedConnectorsList = new();
    private readonly StackPanel availableConnectorsList = new();
    private readonly StackPanel notifFeedList = new();
    private readonly Button widgetToggleBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, BorderBrush = Look.Accent };
    private readonly TextBlock remoteWebStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) };
    private readonly TextBlock remotePinText = new() { Foreground = Look.Accent, FontFamily = Look.Mono, FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 2) };
    private readonly TextBlock remotePinTtlText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10.5, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Border qrSectionBorder = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0D, 0x1A)),
        BorderBrush = Look.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(12, 10, 12, 10),
        Margin = new Thickness(0, 6, 0, 8),
        Visibility = Visibility.Collapsed,
    };
    private readonly Image qrImage = new() { Width = 148, Height = 148, Stretch = Stretch.Uniform };
    private readonly TextBlock qrUrlLabel = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
    private string? lastQrEncodedUrl;
    private readonly TextBlock intercomStatusText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    private readonly Button installTailscaleBtn = new() { Content = L.T("Get Tailscale", "Встановити Tailscale"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 6), Visibility = Visibility.Collapsed };
    private string? liveTailscaleHttpsUrl;
    private bool intercomBusy;
    private TextBox remotePortBox = null!;
    private readonly TextBlock remotePortFeedback = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock telegramStatusText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };

    // ---- Tab 07 Appearance Fields ----
    private readonly TextBlock transparencyReadout = new() { FontFamily = Look.Mono, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Look.Accent, VerticalAlignment = VerticalAlignment.Center };
    private Slider transparencySlider = null!;
    private bool syncSlider;
    private bool transparencyDirty;

    // ---- Tab 08 System Fields ----
    private readonly TextBlock updateStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button checkUpdateBtn = new() { Content = L.T("Check now", "Перевірити"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0) };
    private readonly Button installUpdateBtn = new() { Content = L.T("Install update & restart", "Оновити й перезапустити"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Good };

    private int lastTodoVer = -1, lastScheduleVer = -1, lastAutoVer = -1, lastConnVer = -1, lastNotifVer = -1;

    // =========================================================================
    // TAB 04: BRAIN, SEMANTIC EMBEDDER, MEMORY, PLAYBOOKS, RAG, WORKFLOWS
    // =========================================================================
    private StackPanel BuildMemoryPage()
    {
        var settings = main.Settings;
        var pageMem = new StackPanel();

        // 04.1 Custom Instructions
        var instrCard = Card(
            L.T("CUSTOM INSTRUCTIONS // PC RULES", "ВЛАСНІ ІНСТРУКЦІЇ // ПРАВИЛА ПК"),
            4,
            "instructions rules prompt preferences custom інструкції правила стиль");
        var instrBox = GlassTextBox(L.T("e.g. Prefer Chrome, reply concisely, save exports to D:\\Exports...", "напр. Відкривай у Chrome, відповідай стисло..."), multiLine: true, minHeight: 74);
        instrBox.Text = main.Engine.CustomInstructions;
        instrCard.Children.Add(instrBox);
        var saveInstrBtn = new Button { Content = L.T("Save instructions", "Зберегти інструкції"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Accent };
        saveInstrBtn.Click += (_, _) =>
        {
            main.Engine.SaveCustomInstructions(instrBox.Text);
            instrStatus.Text = L.T("Saved. Active for all new requests.", "Збережено. Діє для нових запитів.");
            instrStatus.Foreground = Look.Good;
        };
        instrCard.Children.Add(saveInstrBtn);
        instrCard.Children.Add(instrStatus);
        instrCard.Children.Add(Note(L.T(
            "Tell JARVIS how you like things done (preferred browser, folders, language tone, app rules). Max 2000 chars.",
            "Опишіть власні правила роботи JARVIS (браузер, папки, стиль відповідей). До 2000 символів.")));
        pageMem.Children.Add(instrCard.Parent as UIElement);

        // 04.2 Local Bilingual EN↔UA Semantic Brain (multilingual-e5-small INT8)
        var semCard = Card(
            L.T("LOCAL BILINGUAL SEMANTIC BRAIN // E5-SMALL INT8", "ЛОКАЛЬНИЙ СЕМАНТИЧНИЙ МОЗОК // E5-SMALL INT8"),
            4,
            "semantic brain embedder multilingual e5 small onnx vector rag search bilingual en ua семантичний пошук мозок вектори");
        semCard.Children.Add(Chips("semantic-search", new[]
        {
            L.T("Semantic Search On (EN↔UA)", "Семантичний пошук увімк. (EN↔UA)"),
            L.T("Off (keyword FTS5 only)", "Вимк. (лише ключові слова)"),
        }, settings.SemanticSearchEnabled ? 0 : 1, i =>
        {
            settings.SemanticSearchEnabled = i == 0;
            main.Save();
            if (settings.SemanticSearchEnabled && OnnxEmbedder.IsModelInstalled() && main.Embedder?.IsReady != true)
                _ = Task.Run(() => { main.Embedder?.TryInitialize(); _ = Dispatcher.BeginInvoke(Refresh); });
        }));

        semanticPill.Child = semanticPillText;
        semCard.Children.Add(semanticPill);
        semCard.Children.Add(semanticDiagText);
        semCard.Children.Add(semanticBar);

        var semBtns = new WrapPanel();
        semanticDownloadBtn.Content = L.T("Download E5-small INT8 (~120 MB)", "Завантажити E5-small (~120 МБ)");
        semanticDownloadBtn.Click += async (_, _) =>
        {
            if (semanticDownloading) return;
            semanticDownloading = true;
            semanticDownloadBtn.IsEnabled = false;
            semanticVerifyBtn.IsEnabled = false;
            semanticBar.Visibility = Visibility.Visible;
            semanticBar.Value = 2;
            semanticDiagText.Text = L.T("Downloading Xenova/multilingual-e5-small INT8...", "Завантаження Xenova/multilingual-e5-small INT8...");
            semanticDiagText.Foreground = Look.Accent;
            try
            {
                var prog = new Progress<double>(p => Dispatcher.BeginInvoke(() =>
                {
                    semanticBar.Value = Math.Clamp(p * 100.0, 0, 100);
                    semanticDiagText.Text = L.T($"Downloading multilingual-e5-small: {(int)(p * 100)}%", $"Завантаження multilingual-e5-small: {(int)(p * 100)}%");
                }));
                var ok = await OnnxEmbedder.DownloadModelAsync(progress: prog);
                if (ok)
                {
                    var (vOk, diag) = await Task.Run(() =>
                    {
                        main.Embedder?.TryInitialize();
                        return main.Embedder is { } emb
                            ? emb.VerifySelf()
                            : (true, "Model downloaded cleanly.");
                    });
                    lastSemanticOk = vOk;
                    lastSemanticDiag = diag;
                }
                else
                {
                    lastSemanticOk = false;
                    lastSemanticDiag = L.T("Download failed — check internet connection and try again.", "Помилка завантаження — перевірте інтернет.");
                }
            }
            catch (Exception ex)
            {
                lastSemanticOk = false;
                lastSemanticDiag = ex.Message;
            }
            finally
            {
                semanticDownloading = false;
                semanticBar.Visibility = Visibility.Collapsed;
                Refresh();
            }
        };

        semanticVerifyBtn.Content = L.T("Run Self-Test (VerifySelf)", "Перевірити (VerifySelf)");
        semanticVerifyBtn.Click += async (_, _) =>
        {
            semanticVerifyBtn.IsEnabled = false;
            semanticDiagText.Text = L.T("Running EN↔UA embedding self-test...", "Виконую тест EN↔UA векторів...");
            semanticDiagText.Foreground = Look.Accent;
            try
            {
                var (ok, diag) = await Task.Run(() => main.Embedder is { } emb
                    ? emb.VerifySelf()
                    : (false, "OnnxEmbedder not initialized."));
                lastSemanticOk = ok;
                lastSemanticDiag = diag;
            }
            catch (Exception ex)
            {
                lastSemanticOk = false;
                lastSemanticDiag = ex.Message;
            }
            finally
            {
                semanticVerifyBtn.IsEnabled = true;
                Refresh();
            }
        };

        semBtns.Children.Add(semanticDownloadBtn);
        semBtns.Children.Add(semanticVerifyBtn);
        semCard.Children.Add(semBtns);
        semCard.Children.Add(Note(L.T(
            "Runs 100% locally via Sherpa's bundled onnxruntime.dll (zero extra DLLs). Enables cross-lingual search across Memory, Knowledge RAG, and Timeline (ask in Ukrainian, match English docs & vice versa).",
            "Працює 100% локально на onnxruntime.dll. Дозволяє шукати по сенсу українською в англійських документах, пам'яті та хронології.")));
        pageMem.Children.Add(semCard.Parent as UIElement);

        // 04.3 To-Do List
        var todoCard = Card(
            L.T("TO-DO LIST // TASKS", "СПИСОК СПРАВ // ЗАДАЧІ"),
            4,
            "todo tasks checklist справи задачі список");
        var todoInput = GlassTextBox(L.T("Add a task (Enter)...", "Додати задачу (Enter)..."), multiLine: false);
        var todoAddBtn = new Button { Content = L.T("Add", "Додати"), Margin = new Thickness(8, 0, 0, 0), BorderBrush = Look.Accent };
        void SubmitTodo()
        {
            var t = todoInput.Text.Trim();
            if (t.Length == 0) return;
            todoInput.Clear();
            main.Engine.AddTodo(t);
        }
        todoAddBtn.Click += (_, _) => SubmitTodo();
        todoInput.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { SubmitTodo(); ke.Handled = true; } };
        var todoRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(todoAddBtn, Dock.Right);
        todoRow.Children.Add(todoAddBtn);
        todoRow.Children.Add(todoInput);
        todoCard.Children.Add(todoRow);
        todoCard.Children.Add(todoList);
        var clearTodosBtn = new Button { Content = L.T("Clear completed", "Прибрати виконані"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Line };
        clearTodosBtn.Click += (_, _) => main.Engine.ClearCompletedTodos();
        todoCard.Children.Add(clearTodosBtn);
        pageMem.Children.Add(todoCard.Parent as UIElement);

        // 04.4 Tutorial Importer
        var tutCard = Card(
            L.T("TUTORIAL IMPORTER // PHOTO & VIDEO → PLAYBOOK", "ІМПОРТ ТУТОРІАЛІВ // ФОТО Й ВІДЕО → ПЛЕЙБУК"),
            4,
            "tutorial importer video screenshot playbook learn туторіал відео плейбук");
        var tutAppBox = GlassTextBox(L.T("e.g. CapCut, KiCad...", "напр. CapCut, KiCad..."), multiLine: false);
        var tutGoalBox = GlassTextBox(L.T("e.g. Export 9:16 vertical reel", "напр. Експорт вертикального відео"), multiLine: false);
        var tutForm = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        tutForm.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        tutForm.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        tutForm.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var appWrap = new StackPanel();
        appWrap.Children.Add(new TextBlock { Text = L.T("App name", "Назва програми"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        appWrap.Children.Add(tutAppBox);
        var goalWrap = new StackPanel();
        goalWrap.Children.Add(new TextBlock { Text = L.T("Optional goal / workflow", "Ціль / опис (опційно)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        goalWrap.Children.Add(tutGoalBox);
        Grid.SetColumn(appWrap, 0);
        Grid.SetColumn(goalWrap, 2);
        tutForm.Children.Add(appWrap);
        tutForm.Children.Add(goalWrap);
        tutCard.Children.Add(tutForm);

        tutorialFilesText.Text = L.T("Drop screenshots (PNG/JPG/WEBP) or a screen recording (MP4/MOV/MKV) here", "Перетягніть скріншоти (PNG/JPG/WEBP) або запис екрана (MP4/MOV/MKV)");
        var dropZone = new Border
        {
            AllowDrop = true,
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 16, 14, 16),
            Child = tutorialFilesText,
        };
        void SetTutorialFiles(IEnumerable<string> paths)
        {
            tutorialFiles.Clear();
            foreach (var p in paths.Where(f => TutorialImporter.IsImage(f) || TutorialImporter.IsVideo(f)).Take(6))
                tutorialFiles.Add(p);
            tutorialFilesText.Text = tutorialFiles.Count == 0
                ? L.T("No supported media selected (PNG/JPG/WEBP/MP4/MOV/MKV).", "Немає підтримуваних файлів.")
                : string.Join(" · ", tutorialFiles.Select(System.IO.Path.GetFileName));
        }
        dropZone.PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        dropZone.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                SetTutorialFiles(files);
        };
        tutCard.Children.Add(dropZone);
        var tutBtns = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var browseBtn = new Button { Content = L.T("Browse files", "Вибрати файли"), Margin = new Thickness(0, 0, 8, 0) };
        browseBtn.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Filter = "Screenshots & Videos|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.mp4;*.mov;*.mkv;*.webm;*.avi;*.wmv|All files|*.*",
            };
            if (dlg.ShowDialog(this) == true) SetTutorialFiles(dlg.FileNames);
        };
        var extractBtn = new Button { Content = L.T("Extract Playbook", "Створити плейбук"), BorderBrush = Look.Accent };
        extractBtn.Click += async (_, _) =>
        {
            extractBtn.IsEnabled = false;
            tutorialStatus.Foreground = Look.Soft;
            try
            {
                var prog = new Progress<string>(msg => Dispatcher.BeginInvoke(() => tutorialStatus.Text = msg));
                var rules = await main.Engine.ImportTutorialAsync(tutorialFiles.ToArray(), tutAppBox.Text, tutGoalBox.Text, prog, CancellationToken.None);
                tutorialStatus.Foreground = rules.Count > 0 ? Look.Good : Look.Warn;
            }
            catch (Exception ex)
            {
                tutorialStatus.Text = ex.Message;
                tutorialStatus.Foreground = Look.Warn;
            }
            finally { extractBtn.IsEnabled = true; Refresh(); }
        };
        tutBtns.Children.Add(browseBtn);
        tutBtns.Children.Add(extractBtn);
        tutCard.Children.Add(tutBtns);
        tutCard.Children.Add(tutorialStatus);
        tutCard.Children.Add(Note(L.T(
            "Gemini analyzes 6 keyframes from your recording (or screenshots) and saves adaptive shortcuts & workflow steps into the app's Playbook.",
            "Gemini аналізує 6 кадрів із відео (або скріншоти) і зберігає адаптивні кроки у плейбук програми.")));
        pageMem.Children.Add(tutCard.Parent as UIElement);

        // 04.5 Memory
        var memCard = Card(
            L.T("MEMORY // PERSISTENT CONTEXT & RECALL", "ПАМ'ЯТЬ // КОНТЕКСТ І СПОГАДИ"),
            4,
            "memory facts remember forget context recall пам'ять факти спогади");
        memCard.Children.Add(Chips("memory", new[] { L.T("Enabled (session + saved facts)", "Увімк. (сесія + факти)"), L.T("Off (stateless)", "Вимкнено") }, settings.MemoryEnabled ? 0 : 1, i =>
        {
            settings.MemoryEnabled = i == 0;
            main.Save();
        }));
        memCard.Children.Add(memoryInfo);
        previewBox = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = memoryPreview,
        };
        memCard.Children.Add(previewBox);
        var memBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var openMem = new Button { Content = L.T("Open memory file", "Відкрити файл пам'яті"), Margin = new Thickness(0, 0, 8, 0) };
        openMem.Click += (_, _) => main.OpenMemory();
        var clearMem = new Button { Content = L.T("Clear memory", "Очистити пам'ять"), BorderBrush = Look.Line };
        clearMem.Click += (_, _) => main.ClearMemory();
        memBtns.Children.Add(openMem);
        memBtns.Children.Add(clearMem);
        memCard.Children.Add(memBtns);
        memCard.Children.Add(Note(L.T(
            "Say \"remember that ...\" to save facts across restarts, or \"forget ...\" to remove them.",
            "Скажіть «запам'ятай, що...», щоб зберегти факт, або «забудь...» для видалення.")));
        pageMem.Children.Add(memCard.Parent as UIElement);

        // 04.6 App Playbooks
        var playbookCard = Card(
            L.T("APP PLAYBOOKS // PROCEDURAL WORKFLOWS", "ПЛЕЙБУКИ ПРОГРАМ // НАВИЧКИ ТА ШОРТКАТИ"),
            4,
            "playbooks shortcuts procedural app rules плейбуки навички шорткати");
        playbookCard.Children.Add(playbookInfo);
        playbookCard.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = playbookPreview,
        });
        var pbBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var openPb = new Button { Content = L.T("Open playbooks folder", "Відкрити папку плейбуків"), Margin = new Thickness(0, 0, 8, 0) };
        openPb.Click += (_, _) => main.OpenPlaybooks();
        var clearPb = new Button { Content = L.T("Clear playbooks", "Очистити плейбуки"), BorderBrush = Look.Line };
        clearPb.Click += (_, _) => main.ClearPlaybooks();
        pbBtns.Children.Add(openPb);
        pbBtns.Children.Add(clearPb);
        playbookCard.Children.Add(pbBtns);
        playbookCard.Children.Add(Note(L.T(
            "Per-app JSON files injected ONLY when that app is in front (e.g. \"learn that in CapCut Ctrl+B splits a clip\").",
            "Окремі файли для кожної програми: підставляються лише коли ця програма активна.")));
        pageMem.Children.Add(playbookCard.Parent as UIElement);

        // 04.7 Local Knowledge Index (Private PC RAG)
        var knowledgeCard = Card(
            L.T("LOCAL KNOWLEDGE INDEX // PRIVATE PC RAG", "ЛОКАЛЬНА БАЗА ЗНАНЬ // ПРИВАТНИЙ RAG"),
            4,
            "knowledge rag documents fts5 sqlite index folders база знань документи індекс");
        knowledgeCard.Children.Add(knowledgeInfo);
        knowledgeCard.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = knowledgeFoldersPreview,
        });
        var kbBtns = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var addDocsBtn = new Button { Content = L.T("+ Documents", "+ Документи"), Margin = new Thickness(0, 0, 8, 6) };
        addDocsBtn.Click += (_, _) => main.AddKnowledgeFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        var addDeskBtn = new Button { Content = L.T("+ Desktop", "+ Робочий стіл"), Margin = new Thickness(0, 0, 8, 6) };
        addDeskBtn.Click += (_, _) => main.AddKnowledgeFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        var addBrowseBtn = new Button { Content = L.T("+ Browse...", "+ Обрати..."), Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
        addBrowseBtn.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Choose folder to index locally", "Оберіть папку для індексації") };
            if (dlg.ShowDialog(this) == true) main.AddKnowledgeFolder(dlg.FolderName);
        };
        var reindexBtn = new Button { Content = L.T("Re-index now", "Оновити індекс"), Margin = new Thickness(0, 0, 8, 6) };
        reindexBtn.Click += (_, _) => main.ReindexKnowledge();
        var clearKbBtn = new Button { Content = L.T("Clear index", "Очистити індекс"), Margin = new Thickness(0, 0, 0, 6), BorderBrush = Look.Line };
        clearKbBtn.Click += (_, _) => main.ClearKnowledgeIndex();
        kbBtns.Children.Add(addDocsBtn);
        kbBtns.Children.Add(addDeskBtn);
        kbBtns.Children.Add(addBrowseBtn);
        kbBtns.Children.Add(reindexBtn);
        kbBtns.Children.Add(clearKbBtn);
        knowledgeCard.Children.Add(kbBtns);
        knowledgeCard.Children.Add(Note(L.T(
            "100% local SQLite FTS5 search over .txt, .md, code, .docx, .xlsx, .pptx, .pdf & KiCad files. Nothing leaves your PC.",
            "100% локальний пошук SQLite FTS5 по файлах .txt, .md, коду, Office, .pdf та KiCad. Дані не залишають ваш ПК.")));
        pageMem.Children.Add(knowledgeCard.Parent as UIElement);

        // 04.8 Saved Workflows
        var wfCard = Card(
            L.T("WATCH ME ONCE // SAVED WORKFLOWS", "ЗАПИС РУТИН // ЗБЕРЕЖЕНІ СЦЕНАРІЇ"),
            4,
            "workflows routines record watch me once replay сценарії рутини запис");
        wfCard.Children.Add(workflowInfo);
        var wfNameBox = GlassTextBox(L.T("Routine name (e.g. Export Reel)", "Назва сценарію (напр. Експорт)"), multiLine: false);
        wfNameBox.Margin = new Thickness(0, 8, 0, 8);
        wfCard.Children.Add(wfNameBox);
        var wfBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        recordWorkflowBtn.Content = L.T("Record routine", "Записати сценарій");
        recordWorkflowBtn.Click += (_, _) =>
        {
            var rec = main.Engine.Recorder;
            if (rec is null) return;
            if (rec.IsRecording)
            {
                var saved = rec.StopAndSave(wfNameBox.Text.Trim());
                if (saved is not null) wfNameBox.Text = "";
                main.Engine.Finish(saved is null
                    ? L.T("Recording stopped (no steps captured).", "Запис зупинено (дій не зафіксовано).")
                    : L.T($"Saved workflow '{saved.Name}' ({saved.Actions.Count} steps).", $"Збережено сценарій «{saved.Name}»."));
            }
            else
            {
                rec.Start(wfNameBox.Text.Trim());
            }
            Refresh();
        };
        var clearWfBtn = new Button { Content = L.T("Clear workflows", "Очистити сценарії"), BorderBrush = Look.Line };
        clearWfBtn.Click += (_, _) => { main.Engine.Workflows.Clear(); Refresh(); };
        wfBtns.Children.Add(recordWorkflowBtn);
        wfBtns.Children.Add(clearWfBtn);
        wfCard.Children.Add(wfBtns);
        wfCard.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x05, 0x0B, 0x15)),
            BorderBrush = Look.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 8, 10, 8),
            Child = workflowPreview,
        });
        wfCard.Children.Add(Note(L.T(
            "Demonstrate clicks & shortcuts once (password fields are always ignored), then ask JARVIS to replay them by name.",
            "Покажіть кліки та клавіші один раз (поля паролів завжди ігноруються), і JARVIS повторюватиме їх за назвою.")));
        pageMem.Children.Add(wfCard.Parent as UIElement);

        // 04.9 Clipboard History Ring
        var clipCard = Card(
            L.T("CLIPBOARD HISTORY RING", "ІСТОРІЯ БУФЕРА ОБМІНУ"),
            4,
            "clipboard history ring paste copy буфер обміну історія");
        clipCard.Children.Add(Chips("clip-ring", new[]
        {
            L.T("Enabled (last 30, skips password apps)", "Увімк. (30 елементів, без паролів)"),
            L.T("Off", "Вимкнено"),
        }, settings.ClipboardHistoryEnabled ? 0 : 1, i =>
        {
            settings.ClipboardHistoryEnabled = i == 0;
            main.Save();
        }));
        clipCard.Children.Add(clipboardRingInfo);
        var clearClipBtn = new Button { Content = L.T("Clear clipboard history", "Очистити історію буфера"), Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Line, HorizontalAlignment = HorizontalAlignment.Left };
        clearClipBtn.Click += (_, _) => main.ClearClipboardHistory();
        clipCard.Children.Add(clearClipBtn);
        pageMem.Children.Add(clipCard.Parent as UIElement);

        // 04.10 Local Visual Timeline
        var tlCard = Card(
            L.T("LOCAL VISUAL TIMELINE // PRIVATE RECALL (OPT-IN)", "ЛОКАЛЬНА ХРОНОЛОГІЯ // ПРИВАТНА ПАМ'ЯТЬ"),
            4,
            "timeline recall history snapshots retention privacy хронологія знімки приватність");
        tlCard.Children.Add(Chips("timeline-on", new[]
        {
            L.T("Off (recommended default)", "Вимкнено (за замовчуванням)"),
            L.T("On (local SQLite FTS5)", "Увімк. (локальний SQLite FTS5)"),
        }, settings.TimelineEnabled ? 1 : 0, i =>
        {
            settings.TimelineEnabled = i == 1;
            main.Save();
        }));
        var retModes = new[] { "24h", "72h", "7d" };
        tlCard.Children.Add(new TextBlock { Text = L.T("Auto-prune retention", "Автоочищення"), Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 4) });
        tlCard.Children.Add(Chips("timeline-ret", new[] { "24h", "72h", "7d" }, Math.Max(0, Array.IndexOf(retModes, settings.TimelineRetention)), i =>
        {
            settings.TimelineRetention = retModes[i];
            main.Save();
        }));
        tlCard.Children.Add(timelineStatusText);
        var clearTlBtn = new Button { Content = L.T("Clear timeline", "Очистити хронологію"), Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Line, HorizontalAlignment = HorizontalAlignment.Left };
        clearTlBtn.Click += (_, _) => { main.Timeline?.Clear(); Refresh(); };
        tlCard.Children.Add(clearTlBtn);
        tlCard.Children.Add(Note(L.T(
            "Strictly skips password managers and incognito/private browser windows. Stored 100% locally in timeline.db.",
            "Завжди пропускає менеджери паролів та приватні вікна браузерів. Зберігається 100% локально.")));
        pageMem.Children.Add(tlCard.Parent as UIElement);

        return pageMem;
    }

    // =========================================================================
    // TAB 05: SCHEDULER & AUTOMATIONS
    // =========================================================================
    private StackPanel BuildSchedulerPage()
    {
        var pageSched = new StackPanel();
        var newSchedCard = Card(
            L.T("NEW TIMER, REMINDER OR SCHEDULED TASK", "НОВИЙ ТАЙМЕР, НАГАДУВАННЯ АБО ЗАДАЧА"),
            5,
            "timer reminder alarm schedule cron directive таймер нагадування будильник розклад");
        bool schedIsDirective = false;
        var schedRec = ScheduleRecurrence.Once;
        newSchedCard.Children.Add(new TextBlock { Text = L.T("Type", "Тип"), Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 5) });
        newSchedCard.Children.Add(Chips("sched-kind", new[] { L.T("Reminder / Alarm", "Нагадування / будильник"), L.T("Auto-Directive (runs JARVIS)", "Авто-команда JARVIS") }, 0, i => schedIsDirective = i == 1));
        newSchedCard.Children.Add(new TextBlock { Text = L.T("Recurrence", "Повторення"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 5) });
        var recOrder = new[] { ScheduleRecurrence.Once, ScheduleRecurrence.Daily, ScheduleRecurrence.Weekdays, ScheduleRecurrence.IntervalMinutes, ScheduleRecurrence.Cron };
        newSchedCard.Children.Add(Chips("sched-rec", new[] { L.T("Once", "Одноразово"), L.T("Daily", "Щодня"), L.T("Weekdays", "Будні"), L.T("Every N min", "Кожні N хв"), "Cron" }, 0, i => schedRec = recOrder[i]));

        var schedWhenBox = GlassTextBox("10m / 09:00 / 0 9 * * 1-5", multiLine: false);
        var schedMsgBox = GlassTextBox(L.T("Reminder text or JARVIS directive...", "Текст нагадування або команда JARVIS..."), multiLine: false);
        var schedGrid = new Grid { Margin = new Thickness(0, 10, 0, 8) };
        schedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        schedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        schedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var whenWrap = new StackPanel();
        whenWrap.Children.Add(new TextBlock { Text = L.T("When (10m / 09:00 / cron)", "Коли (10m / 09:00 / cron)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        whenWrap.Children.Add(schedWhenBox);
        var msgWrap = new StackPanel();
        msgWrap.Children.Add(new TextBlock { Text = L.T("Message or directive", "Текст або команда"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        msgWrap.Children.Add(schedMsgBox);
        Grid.SetColumn(whenWrap, 0);
        Grid.SetColumn(msgWrap, 2);
        schedGrid.Children.Add(whenWrap);
        schedGrid.Children.Add(msgWrap);
        newSchedCard.Children.Add(schedGrid);

        var schedBtns = new WrapPanel();
        var addSchedBtn = new Button { Content = L.T("Add schedule", "Додати в розклад"), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
        addSchedBtn.Click += (_, _) =>
        {
            var payload = schedMsgBox.Text.Trim();
            var whenRaw = schedWhenBox.Text.Trim();
            if (payload.Length == 0 || whenRaw.Length == 0)
            {
                schedFeedback.Text = L.T("Enter both time/schedule and message.", "Вкажіть час і текст.");
                schedFeedback.Foreground = Look.Warn;
                return;
            }
            var nowLocal = DateTimeOffset.Now;
            var kind = schedIsDirective ? ScheduleKind.Directive : ScheduleKind.Reminder;
            ScheduledItem? built = null;
            if (schedRec == ScheduleRecurrence.Cron)
            {
                if (CronParser.NextOccurrence(whenRaw, nowLocal) is { } next)
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), kind, schedRec, next.ToUniversalTime(), 0, null, whenRaw, payload, true, DateTimeOffset.UtcNow);
            }
            else if (schedRec == ScheduleRecurrence.IntervalMinutes)
            {
                if ((int.TryParse(whenRaw, out var m) && m >= 1) || (ScheduleParser.TryParseDuration(whenRaw, out var iv, out _) && (m = Math.Max(1, (int)Math.Ceiling(iv.TotalMinutes))) >= 1))
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), kind, schedRec, DateTimeOffset.UtcNow.AddMinutes(m), m, null, null, payload, true, DateTimeOffset.UtcNow);
            }
            else if (schedRec is ScheduleRecurrence.Daily or ScheduleRecurrence.Weekdays)
            {
                if (ScheduleParser.TryParseTimeOfDay(whenRaw, out var tod))
                {
                    var next = ScheduleParser.NextTimeOfDay(nowLocal, tod, weekdaysOnly: schedRec == ScheduleRecurrence.Weekdays);
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), kind, schedRec, next.ToUniversalTime(), 0, $"{tod.Hours:00}:{tod.Minutes:00}", null, payload, true, DateTimeOffset.UtcNow);
                }
            }
            else
            {
                if (ScheduleParser.TryParseDuration(whenRaw, out var span, out _))
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), schedIsDirective ? ScheduleKind.Directive : ScheduleKind.Timer, ScheduleRecurrence.Once, (nowLocal + span).ToUniversalTime(), 0, null, null, payload, true, DateTimeOffset.UtcNow);
                else if (ScheduleParser.TryParseTimeOfDay(whenRaw, out var tod))
                {
                    var next = ScheduleParser.NextTimeOfDay(nowLocal, tod);
                    built = new ScheduledItem(Guid.NewGuid().ToString("N")[..10], Native.Prefix(payload, 80), schedIsDirective ? ScheduleKind.Directive : ScheduleKind.Alarm, ScheduleRecurrence.Once, next.ToUniversalTime(), 0, $"{tod.Hours:00}:{tod.Minutes:00}", null, payload, true, DateTimeOffset.UtcNow);
                }
            }
            if (built is null)
            {
                schedFeedback.Text = L.T("Invalid time. Examples: 10m, 09:00, 30, or 0 9 * * 1-5.", "Невірний формат. Приклади: 10m, 09:00, 30, або 0 9 * * 1-5.");
                schedFeedback.Foreground = Look.Warn;
                return;
            }
            main.Engine.AddSchedule(built);
            schedWhenBox.Clear();
            schedMsgBox.Clear();
            schedFeedback.Text = L.T($"Scheduled for {TimeZoneInfo.ConvertTime(built.NextRunUtc, TimeZoneInfo.Local):yyyy-MM-dd HH:mm}.", $"Заплановано на {TimeZoneInfo.ConvertTime(built.NextRunUtc, TimeZoneInfo.Local):yyyy-MM-dd HH:mm}.");
            schedFeedback.Foreground = Look.Good;
        };
        var testChimeBtn = new Button { Content = L.T("Test chime", "Тест сигналу") };
        testChimeBtn.Click += (_, _) => Chime.Play(subtle: false);
        schedBtns.Children.Add(addSchedBtn);
        schedBtns.Children.Add(testChimeBtn);
        newSchedCard.Children.Add(schedBtns);
        newSchedCard.Children.Add(schedFeedback);
        pageSched.Children.Add(newSchedCard.Parent as UIElement);

        var activeSchedCard = Card(
            L.T("ACTIVE TIMERS & SCHEDULES", "АКТИВНІ ТАЙМЕРИ ТА РОЗКЛАД"),
            5,
            "active timers schedules countdown активні таймери розклад");
        activeSchedCard.Children.Add(scheduleList);
        activeSchedCard.Children.Add(Note(L.T(
            "Also works by voice with zero delay: \"set a timer for 10 minutes\", \"remind me at 18:30 to call mom\", \"таймер на 5 хвилин\".",
            "Працює миттєво голосом: «таймер на 10 хвилин», «нагадай о 18:30 подзвонити мамі», «будильник на 7:30».")));
        pageSched.Children.Add(activeSchedCard.Parent as UIElement);

        var autoCard = Card(
            L.T("EVENT-DRIVEN AUTOMATIONS // PC TRIGGERS", "ПОДІЄВІ АВТОМАТИЗАЦІЇ // ТРИГЕРИ ПК"),
            5,
            "automations triggers battery ram folder watcher rules автоматизації тригери батарея");
        var presetRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var pDocs = new Button { Content = L.T("+ Reindex Documents", "+ Індекс Документів"), Margin = new Thickness(0, 0, 8, 6) };
        pDocs.Click += (_, _) =>
        {
            var preset = AutomationStore.BuiltInPresets(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))[0];
            main.Automations?.Store.Add(preset with { Id = "" });
            main.Automations?.RebuildWatchers();
            Refresh();
        };
        var pBat = new Button { Content = L.T("+ Low Battery (<20%)", "+ Батарея <20%"), Margin = new Thickness(0, 0, 8, 6) };
        pBat.Click += (_, _) =>
        {
            var preset = AutomationStore.BuiltInPresets("")[1];
            main.Automations?.Store.Add(preset with { Id = "" });
            Refresh();
        };
        var pRam = new Button { Content = L.T("+ High RAM (>90%)", "+ ОЗП >90%"), Margin = new Thickness(0, 0, 0, 6) };
        pRam.Click += (_, _) =>
        {
            var preset = AutomationStore.BuiltInPresets("")[2];
            main.Automations?.Store.Add(preset with { Id = "" });
            Refresh();
        };
        presetRow.Children.Add(pDocs);
        presetRow.Children.Add(pBat);
        presetRow.Children.Add(pRam);
        autoCard.Children.Add(presetRow);
        autoCard.Children.Add(automationsList);
        autoCard.Children.Add(Note(L.T(
            "Add custom rules anytime by voice: \"when I open CapCut mute Discord\" or via apptool automation add.",
            "Додавайте власні правила голосом або через apptool automation add.")));
        pageSched.Children.Add(autoCard.Parent as UIElement);

        return pageSched;
    }

    // =========================================================================
    // TAB 06: CONNECTORS, LIVE ALERTS, WIDGET (WidgetShowTelemetry), QR + INTERCOM + PORT
    // =========================================================================
    private StackPanel BuildConnectorsPage()
    {
        var settings = main.Settings;
        var pageConn = new StackPanel();

        // 06.1 AGY Connectors & MCP Bridge
        var mcpCard = Card(
            L.T("AGY CONNECTORS & MCP BRIDGE", "КОНЕКТОРИ AGY ТА MCP-МІСТ"),
            6,
            "mcp connectors plugins gmail gcalendar github drive notion конектори плагіни");
        mcpCard.Children.Add(Chips("mcp-enabled", new[] { L.T("Enabled (reuse AGY MCPs)", "Увімк. (MCP з AGY)"), L.T("Off (GUI only)", "Вимк. (лише GUI)") }, settings.McpEnabled ? 0 : 1, i =>
        {
            settings.McpEnabled = i == 0;
            main.Save();
        }));
        var refreshConnBtn = new Button { Content = L.T("Refresh connectors", "Оновити конектори"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 8) };
        refreshConnBtn.Click += (_, _) => main.Engine.RefreshConnectors();
        mcpCard.Children.Add(refreshConnBtn);
        mcpCard.Children.Add(new TextBlock { Text = L.T("CONNECTED", "ПІДКЛЮЧЕНІ"), FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Good, Margin = new Thickness(0, 2, 0, 4) });
        mcpCard.Children.Add(connectedConnectorsList);
        mcpCard.Children.Add(new TextBlock { Text = L.T("RECOMMENDED / AVAILABLE", "РЕКОМЕНДОВАНІ / ДОСТУПНІ"), FontFamily = Look.Mono, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 4) });
        mcpCard.Children.Add(availableConnectorsList);
        mcpCard.Children.Add(Note(L.T(
            "Reuses your already-authenticated Antigravity plugins & MCP servers (no extra API keys). Read calls run silently; mutating actions ask confirmation in Confirm mode.",
            "Використовує вже підключені плагіни та MCP у вашому Antigravity без додаткових API-ключів.")));
        pageConn.Children.Add(mcpCard.Parent as UIElement);

        // 06.2 Live App Tracking & Notifications
        var liveCard = Card(
            L.T("LIVE APP TRACKING // NOTIFICATIONS", "LIVE-МОНІТОРИНГ // СПОВІЩЕННЯ"),
            6,
            "notifications toast alerts telegram discord gmail сповіщення оголошення");
        liveCard.Children.Add(Chips("live-notif", new[] { L.T("On (Windows toast watcher)", "Увімк. (сповіщення Windows)"), L.T("Off", "Вимк.") }, settings.LiveNotifEnabled ? 0 : 1, i =>
        {
            settings.LiveNotifEnabled = i == 0;
            main.Save();
            main.Engine.SetLiveNotificationsEnabled(settings.LiveNotifEnabled);
        }));
        liveCard.Children.Add(new TextBlock { Text = L.T("Spoken announcements", "Голосові оголошення"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 5) });
        var alertModes = new[] { "off", "messages", "all" };
        liveCard.Children.Add(Chips("live-alerts-mode", new[] { L.T("Off (silent feed)", "Вимк. (тихо)"), L.T("Messages (TG/Gmail/Discord)", "Повідомлення (TG/Gmail/Discord)"), L.T("All apps", "Усі програми") }, Math.Max(0, Array.IndexOf(alertModes, settings.LiveAlertsMode)), i =>
        {
            settings.LiveAlertsMode = alertModes[i];
            main.Save();
        }));
        var notifBtns = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        var readNotifBtn = new Button { Content = L.T("Read latest aloud", "Озвучити останні"), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Look.Accent };
        readNotifBtn.Click += (_, _) => main.Engine.ReadLatestNotifications();
        var clearNotifBtn = new Button { Content = L.T("Clear feed", "Очистити") };
        clearNotifBtn.Click += (_, _) => main.Engine.ClearNotifications();
        notifBtns.Children.Add(readNotifBtn);
        notifBtns.Children.Add(clearNotifBtn);
        liveCard.Children.Add(notifBtns);
        liveCard.Children.Add(notifFeedList);
        pageConn.Children.Add(liveCard.Parent as UIElement);

        // 06.3 Desktop HUD Status Widget (exposing WidgetShowTelemetry!)
        var hudCard = Card(
            L.T("DESKTOP HUD STATUS WIDGET", "НАСТІЛЬНИЙ HUD-ВІДЖЕТ СТАТУСУ"),
            6,
            "widget hud desktop telemetry cpu ram battery pin віджет телеметрія статус");
        widgetToggleBtn.Click += (_, _) => main.ToggleHudWidget();
        hudCard.Children.Add(widgetToggleBtn);

        hudCard.Children.Add(new TextBlock { Text = L.T("System telemetry bar (CPU / RAM / Battery)", "Панель телеметрії (ЦП / ОЗП / Батарея)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 5) });
        hudCard.Children.Add(Chips("widget-telemetry", new[]
        {
            L.T("Show CPU / RAM / Battery", "Показувати ЦП / ОЗП / Батарею"),
            L.T("Hide telemetry", "Сховати телеметрію"),
        }, settings.WidgetShowTelemetry ? 0 : 1, i =>
        {
            settings.WidgetShowTelemetry = i == 0;
            main.Save();
            if (settings.ShowHudWidget) main.SetHudWidgetVisible(true);
        }));

        var pinKeyBox = GlassTextBox(L.T("e.g. Sprint", "напр. Спринт"), multiLine: false);
        var pinValBox = GlassTextBox(L.T("e.g. v4.0 Launch", "напр. Реліз v4.0"), multiLine: false);
        var pinGrid = new Grid { Margin = new Thickness(0, 10, 0, 6) };
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        pinGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pkWrap = new StackPanel();
        pkWrap.Children.Add(new TextBlock { Text = L.T("Label", "Назва"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        pkWrap.Children.Add(pinKeyBox);
        var pvWrap = new StackPanel();
        pvWrap.Children.Add(new TextBlock { Text = L.T("Value", "Значення"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 3) });
        pvWrap.Children.Add(pinValBox);
        var pinBtn = new Button { Content = L.T("Pin to HUD", "Закріпити"), VerticalAlignment = VerticalAlignment.Bottom };
        pinBtn.Click += (_, _) =>
        {
            var k = pinKeyBox.Text.Trim();
            var v = pinValBox.Text.Trim();
            if (k.Length == 0) return;
            main.Engine.PinWidget(k, v);
            main.SetHudWidgetVisible(true);
            pinKeyBox.Clear();
            pinValBox.Clear();
        };
        Grid.SetColumn(pkWrap, 0); Grid.SetColumn(pvWrap, 2); Grid.SetColumn(pinBtn, 4);
        pinGrid.Children.Add(pkWrap); pinGrid.Children.Add(pvWrap); pinGrid.Children.Add(pinBtn);
        hudCard.Children.Add(pinGrid);
        hudCard.Children.Add(Note(L.T(
            "Draggable, always-on-top Liquid-Glass widget (excluded from screenshots via WDA_EXCLUDEFROMCAPTURE). Say \"show widget\" or \"hide widget\" anytime.",
            "Перетягуваний прозорий віджет (невидимий на скріншотах). Скажіть «покажи віджет» або «сховай віджет».")));
        pageConn.Children.Add(hudCard.Parent as UIElement);

        // 06.4 Remote Phone Companion: QR Code, RemoteWebPort, Stark Intercom (Tailscale HTTPS) & Telegram
        var remoteCard = Card(
            L.T("REMOTE PHONE COMPANION // QR PAIRING, STARK INTERCOM & TELEGRAM", "ДИСТАНЦІЙНЕ КЕРУВАННЯ // QR-КОД, STARK INTERCOM ТА TELEGRAM"),
            6,
            "remote phone companion mobile pwa qr code pin pair tailscale https stark intercom port telegram телефон qr код порт інтерком");
        remoteCard.Children.Add(Chips("remote-web", new[]
        {
            L.T("Mobile PWA Off", "Мобільний PWA вимк."),
            L.T("Mobile PWA On (LAN / Tailscale)", "Мобільний PWA увімк."),
        }, settings.RemoteWebEnabled ? 1 : 0, i =>
        {
            settings.RemoteWebEnabled = i == 1;
            main.Save();
            if (settings.RemoteWebEnabled && settings.TailscaleHttpsEnabled)
                _ = QueryExistingTailscaleUrlAsync();
        }));

        // Exposed setting: RemoteWebPort (1024..65535)
        var portRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4), VerticalAlignment = VerticalAlignment.Center };
        portRow.Children.Add(new TextBlock
        {
            Text = L.T("Server port:", "Порт сервера:"),
            Foreground = Look.Soft,
            FontFamily = Look.Mono,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        remotePortBox = Look.GlassTextBox("8787", monospace: true);
        remotePortBox.Width = 86;
        remotePortBox.Text = settings.RemoteWebPort.ToString();
        var applyPortBtn = new Button { Content = L.T("Apply Port", "Застосувати"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) };
        void ApplyRemotePort()
        {
            if (!int.TryParse(remotePortBox.Text.Trim(), out var parsed) || parsed < 1024 || parsed > 65535)
            {
                remotePortFeedback.Text = L.T("Port must be 1024–65535.", "Порт має бути 1024–65535.");
                remotePortFeedback.Foreground = Look.Warn;
                return;
            }
            settings.RemoteWebPort = parsed;
            main.Save();
            remotePortFeedback.Text = L.T($"Saved port {parsed}.", $"Збережено порт {parsed}.");
            remotePortFeedback.Foreground = Look.Good;
            if (settings.TailscaleHttpsEnabled)
                _ = ToggleStarkIntercomAsync(true);
        }
        applyPortBtn.Click += (_, _) => ApplyRemotePort();
        remotePortBox.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { ApplyRemotePort(); ke.Handled = true; } };
        portRow.Children.Add(remotePortBox);
        portRow.Children.Add(applyPortBtn);
        portRow.Children.Add(remotePortFeedback);
        remoteCard.Children.Add(portRow);

        // 1-Click Tailscale HTTPS ("Stark Intercom") Toggle
        remoteCard.Children.Add(new TextBlock
        {
            Text = L.T("Stark Intercom (Tailscale HTTPS for 2-way phone voice call)", "Stark Intercom (Tailscale HTTPS для голосового зв'язку з телефону)"),
            Foreground = Look.Soft,
            Margin = new Thickness(0, 8, 0, 5),
        });
        remoteCard.Children.Add(Chips("tailscale-https", new[]
        {
            L.T("Off (LAN HTTP)", "Вимк. (LAN HTTP)"),
            L.T("Tailscale HTTPS (Stark Intercom)", "Tailscale HTTPS (Stark Intercom)"),
        }, settings.TailscaleHttpsEnabled ? 1 : 0, i =>
        {
            _ = ToggleStarkIntercomAsync(i == 1);
        }));
        remoteCard.Children.Add(intercomStatusText);
        installTailscaleBtn.Click += (_, _) => Apps.Shell("https://tailscale.com/download/windows");
        remoteCard.Children.Add(installTailscaleBtn);

        remoteCard.Children.Add(remoteWebStatus);

        // Scannable Pure-C# QR Code Pairing Deck
        RenderOptions.SetBitmapScalingMode(qrImage, BitmapScalingMode.NearestNeighbor);
        var qrWhiteFrame = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = qrImage,
        };
        var qrInfoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        qrInfoStack.Children.Add(new TextBlock
        {
            Text = L.T("SCAN WITH PHONE CAMERA // 1-TAP PAIR", "СКАНУЙТЕ КАМЕРОЮ ТЕЛЕФОНУ // 1-КЛІК"),
            FontFamily = Look.Mono,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = Look.Accent,
            Margin = new Thickness(0, 0, 0, 4),
        });
        qrInfoStack.Children.Add(remotePinText);
        qrInfoStack.Children.Add(remotePinTtlText);
        qrInfoStack.Children.Add(qrUrlLabel);

        var rwBtns = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        var regenPinBtn = new Button { Content = L.T("New PIN", "Новий PIN"), Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
        regenPinBtn.Click += (_, _) => { main.RemoteWeb?.RegeneratePairingPin(); RefreshQrCountdownAndCode(); Refresh(); };
        var copyUrlBtn = new Button { Content = L.T("Copy Pair URL", "Копіювати URL"), Margin = new Thickness(0, 0, 8, 6) };
        copyUrlBtn.Click += (_, _) =>
        {
            var url = GetActiveQrPairUrl() ?? main.RemoteWeb?.TailscaleUrl ?? main.RemoteWeb?.LanUrl ?? $"http://localhost:{settings.RemoteWebPort}";
            try { Clipboard.SetText(url); } catch { }
            main.Engine.Finish(L.T($"Copied {url}", $"Скопійовано {url}"));
        };
        var regenTokBtn = new Button { Content = L.T("Revoke Phones", "Скинути токени"), Margin = new Thickness(0, 0, 0, 6), BorderBrush = Look.Line };
        regenTokBtn.Click += (_, _) => { main.RemoteWeb?.RegenerateToken(); RefreshQrCountdownAndCode(); Refresh(); };
        rwBtns.Children.Add(regenPinBtn);
        rwBtns.Children.Add(copyUrlBtn);
        rwBtns.Children.Add(regenTokBtn);
        qrInfoStack.Children.Add(rwBtns);

        var qrDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(qrWhiteFrame, Dock.Left);
        qrDock.Children.Add(qrWhiteFrame);
        qrDock.Children.Add(qrInfoStack);
        qrSectionBorder.Child = qrDock;
        remoteCard.Children.Add(qrSectionBorder);

        if (settings.TailscaleHttpsEnabled)
            _ = QueryExistingTailscaleUrlAsync();

        // Telegram Remote Bot
        remoteCard.Children.Add(new TextBlock { Text = L.T("Optional Telegram Remote Bot (DPAPI token)", "Опційний Telegram-бот (токен у DPAPI)"), Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 5) });
        var tgBox = Look.GlassPasswordBox();
        tgBox.Margin = new Thickness(0, 0, 0, 6);
        remoteCard.Children.Add(tgBox);
        var tgBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var tgSave = new Button { Content = L.T("Save Bot Token", "Зберегти токен"), Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
        tgSave.Click += (_, _) =>
        {
            var tok = tgBox.Password.Trim();
            if (tok.Length == 0) return;
            main.Secrets.Set(TelegramRemoteBridge.TokenSecretKey, tok);
            tgBox.Clear();
            main.SyncRemoteServices();
            Refresh();
        };
        var tgUnpair = new Button { Content = L.T("Unpair Chat", "Відв'язати чат"), Margin = new Thickness(0, 0, 8, 6) };
        tgUnpair.Click += (_, _) =>
        {
            settings.TelegramChatId = 0;
            main.Save();
            Refresh();
        };
        var tgClear = new Button { Content = L.T("Clear Token", "Видалити токен"), Margin = new Thickness(0, 0, 0, 6), BorderBrush = Look.Line };
        tgClear.Click += (_, _) =>
        {
            main.Secrets.Delete(TelegramRemoteBridge.TokenSecretKey);
            settings.TelegramRemoteEnabled = false;
            main.Save();
            Refresh();
        };
        tgBtns.Children.Add(tgSave);
        tgBtns.Children.Add(tgUnpair);
        tgBtns.Children.Add(tgClear);
        remoteCard.Children.Add(tgBtns);
        remoteCard.Children.Add(Chips("tg-remote", new[]
        {
            L.T("Telegram Off", "Telegram вимк."),
            L.T("Telegram On", "Telegram увімк."),
        }, settings.TelegramRemoteEnabled ? 1 : 0, i =>
        {
            settings.TelegramRemoteEnabled = i == 1;
            main.Save();
        }));
        remoteCard.Children.Add(telegramStatusText);
        remoteCard.Children.Add(Note(L.T(
            "Scan the QR code to pair in 1 tap (PIN auto-rotates every 5 min). Enable Tailscale HTTPS for encrypted 2-way Stark Intercom phone voice calls from anywhere.",
            "Скануйте QR-код для підключення в 1 дотик (PIN оновлюється кожні 5 хв). Увімкніть Tailscale HTTPS для голосового зв'язку Stark Intercom звідусіль.")));
        pageConn.Children.Add(remoteCard.Parent as UIElement);

        return pageConn;
    }

    private async Task QueryExistingTailscaleUrlAsync()
    {
        try
        {
            if (!StarkIntercom.IsTailscaleInstalled()) return;
            var url = await StarkIntercom.GetTailscaleHttpsUrlAsync(main.Settings.RemoteWebPort);
            _ = Dispatcher.BeginInvoke(() =>
            {
                liveTailscaleHttpsUrl = url;
                lastQrEncodedUrl = null;
                RefreshQrCountdownAndCode();
                Refresh();
            });
        }
        catch { }
    }

    private async Task ToggleStarkIntercomAsync(bool enable)
    {
        if (intercomBusy) return;
        intercomBusy = true;
        var settings = main.Settings;
        intercomStatusText.Text = enable
            ? L.T("Configuring Tailscale Serve HTTPS...", "Налаштовую Tailscale Serve HTTPS...")
            : L.T("Disabling Tailscale Serve HTTPS...", "Вимикаю Tailscale Serve HTTPS...");
        intercomStatusText.Foreground = Look.Accent;

        try
        {
            if (enable)
            {
                if (!StarkIntercom.IsTailscaleInstalled())
                {
                    settings.TailscaleHttpsEnabled = false;
                    liveTailscaleHttpsUrl = null;
                    intercomStatusText.Text = L.T("Tailscale CLI not found. Install Tailscale and sign in to enable HTTPS Stark Intercom.", "Tailscale CLI не знайдено. Встановіть Tailscale для HTTPS Stark Intercom.");
                    intercomStatusText.Foreground = Look.Warn;
                    installTailscaleBtn.Visibility = Visibility.Visible;
                    main.Save();
                    return;
                }

                installTailscaleBtn.Visibility = Visibility.Collapsed;
                if (!settings.RemoteWebEnabled)
                    settings.RemoteWebEnabled = true;

                var (ok, httpsUrl, msg) = await StarkIntercom.EnableTailscaleServeAsync(settings.RemoteWebPort);
                settings.TailscaleHttpsEnabled = ok;
                liveTailscaleHttpsUrl = ok ? httpsUrl : null;
                intercomStatusText.Text = ok && !string.IsNullOrWhiteSpace(httpsUrl)
                    ? L.T($"Stark Intercom HTTPS active: {httpsUrl}", $"Stark Intercom HTTPS активний: {httpsUrl}")
                    : msg;
                intercomStatusText.Foreground = ok ? Look.Good : Look.Warn;
                main.Save();
            }
            else
            {
                var (ok, msg) = await StarkIntercom.DisableTailscaleServeAsync();
                settings.TailscaleHttpsEnabled = false;
                liveTailscaleHttpsUrl = null;
                intercomStatusText.Text = ok
                    ? L.T("Tailscale Serve disabled (using local LAN HTTP).", "Tailscale Serve вимкнено (локальний LAN HTTP).")
                    : msg;
                intercomStatusText.Foreground = Look.Soft;
                main.Save();
            }
        }
        catch (Exception ex)
        {
            intercomStatusText.Text = ex.Message;
            intercomStatusText.Foreground = Look.Warn;
        }
        finally
        {
            intercomBusy = false;
            lastQrEncodedUrl = null;
            RefreshQrCountdownAndCode();
            Refresh();
        }
    }

    private string? GetActiveQrPairUrl()
    {
        var rw = main.RemoteWeb;
        if (rw is null || !rw.Running) return null;
        if (main.Settings.TailscaleHttpsEnabled && !string.IsNullOrWhiteSpace(liveTailscaleHttpsUrl))
            return $"{liveTailscaleHttpsUrl.TrimEnd('/')}/?pair={Uri.EscapeDataString(rw.PairingPin)}";
        return rw.CurrentPairUrl;
    }

    private void RefreshQrCountdownAndCode()
    {
        var rw = main.RemoteWeb;
        if (rw is null || !rw.Running)
        {
            qrSectionBorder.Visibility = Visibility.Collapsed;
            lastQrEncodedUrl = null;
            return;
        }

        qrSectionBorder.Visibility = Visibility.Visible;
        var pin = rw.PairingPin;
        var rem = rw.PairingPinExpiresUtc - DateTimeOffset.UtcNow;
        if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
        remotePinText.Text = L.T($"Pairing PIN: {pin}", $"PIN-код підключення: {pin}");
        remotePinTtlText.Text = L.T(
            $"Expires in {(int)rem.TotalMinutes:00}:{rem.Seconds:00} (auto-rotates)",
            $"Діє ще {(int)rem.TotalMinutes:00}:{rem.Seconds:00} (автооновлення)");
        remotePinTtlText.Foreground = rem.TotalSeconds <= 30 ? Look.Warn : Look.Soft;

        var url = GetActiveQrPairUrl();
        qrUrlLabel.Text = url ?? "";
        if (!string.IsNullOrWhiteSpace(url) && !string.Equals(url, lastQrEncodedUrl, StringComparison.Ordinal))
        {
            lastQrEncodedUrl = url;
            qrImage.Source = RenderQrBitmap(url);
        }
    }

    /// <summary>Renders a crisp pixel-exact <see cref="WriteableBitmap"/> from pure-C# <see cref="QrCodeEncoder"/>.</summary>
    private static BitmapSource? RenderQrBitmap(string url)
    {
        try
        {
            var matrix = QrCodeEncoder.Encode(url, QrEccLevel.M);
            const int quiet = 4;
            int totalModules = matrix.Size + quiet * 2;
            int scale = Math.Max(3, 180 / Math.Max(1, totalModules));
            int px = totalModules * scale;

            var wb = new WriteableBitmap(px, px, 96, 96, PixelFormats.Bgra32, null);
            var pixels = new byte[px * px * 4];

            // Fill crisp white quiet-zone background
            Array.Fill(pixels, (byte)255);

            // Deep obsidian-navy foreground modules for sharp camera contrast
            const byte fgB = 0x1A, fgG = 0x0E, fgR = 0x06, fgA = 0xFF;

            for (int r = 0; r < matrix.Size; r++)
            {
                for (int c = 0; c < matrix.Size; c++)
                {
                    if (!matrix.Get(r, c)) continue;
                    int y0 = (r + quiet) * scale;
                    int x0 = (c + quiet) * scale;
                    for (int dy = 0; dy < scale; dy++)
                    {
                        int rowOff = (y0 + dy) * px * 4;
                        for (int dx = 0; dx < scale; dx++)
                        {
                            int off = rowOff + (x0 + dx) * 4;
                            pixels[off] = fgB;
                            pixels[off + 1] = fgG;
                            pixels[off + 2] = fgR;
                            pixels[off + 3] = fgA;
                        }
                    }
                }
            }

            wb.WritePixels(new Int32Rect(0, 0, px, px), pixels, px * 4, 0);
            wb.Freeze();
            return wb;
        }
        catch (Exception ex)
        {
            Native.Log("qr render", ex);
            return null;
        }
    }

    // =========================================================================
    // TAB 07: APPEARANCE (LIQUID GLASS, ANIMATIONS, HUD THEME)
    // =========================================================================
    private StackPanel BuildAppearancePage()
    {
        var settings = main.Settings;
        var pageLook = new StackPanel();

        var glassCard = Card(
            L.T("LIQUID GLASS // TRANSPARENCY", "РІДКЕ СКЛО // ПРОЗОРІСТЬ"),
            7,
            "appearance transparency liquid glass acrylic opacity opaque прозорість скло вигляд");
        var readoutRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(transparencyReadout, Dock.Right);
        readoutRow.Children.Add(transparencyReadout);
        readoutRow.Children.Add(new TextBlock { Text = L.T("Backdrop see-through level", "Рівень прозорості фону"), Foreground = Look.Soft, VerticalAlignment = VerticalAlignment.Center });
        glassCard.Children.Add(readoutRow);

        transparencySlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = settings.UiTransparency,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
            Margin = new Thickness(0, 2, 0, 4),
        };
        if (Look.GlassSlider is { } gs) transparencySlider.Style = gs;
        transparencySlider.ValueChanged += (_, e) =>
        {
            if (syncSlider) return;
            settings.UiTransparency = (int)Math.Round(e.NewValue);
            transparencyDirty = true;
            UpdateTransparencyReadout(settings.UiTransparency);
            main.ApplyAppearance();
        };
        void CommitTransparency()
        {
            if (!transparencyDirty) return;
            transparencyDirty = false;
            main.Save();
        }
        transparencySlider.PreviewMouseUp += (_, _) => CommitTransparency();
        transparencySlider.LostMouseCapture += (_, _) => CommitTransparency();
        glassCard.Children.Add(transparencySlider);

        var scaleGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        scaleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scaleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scaleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l0 = new TextBlock { Text = L.T("Opaque (0%)", "Непрозорий (0%)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft };
        var l1 = new TextBlock { Text = L.T("Liquid Glass", "Рідке скло"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, HorizontalAlignment = HorizontalAlignment.Center };
        var l2 = new TextBlock { Text = L.T("Transparent (100%)", "Прозорий (100%)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(l0, 0); Grid.SetColumn(l1, 1); Grid.SetColumn(l2, 2);
        scaleGrid.Children.Add(l0); scaleGrid.Children.Add(l1); scaleGrid.Children.Add(l2);
        glassCard.Children.Add(scaleGrid);

        var presets = new WrapPanel();
        foreach (var (label, pct) in new[]
        {
            (L.T("Solid 0%", "Щільний 0%"), 0),
            (L.T("Frosted 40%", "Матовий 40%"), 40),
            (L.T("Liquid Glass 65%", "Рідке скло 65%"), 65),
            (L.T("Crystal 90%", "Кришталь 90%"), 90),
        })
        {
            var target = pct;
            var pb = new Button { Content = label, Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 7, 6) };
            pb.Click += (_, _) =>
            {
                syncSlider = true;
                transparencySlider.Value = target;
                syncSlider = false;
                settings.UiTransparency = target;
                transparencyDirty = false;
                UpdateTransparencyReadout(target);
                main.ApplyAppearance();
                main.Save();
            };
            presets.Children.Add(pb);
        }
        glassCard.Children.Add(presets);
        glassCard.Children.Add(Note(L.T(
            "Live preview adjusts edge-to-edge Windows 11 Acrylic translucency, specular rims, and HUD overlays. Slide to 0% for completely solid obsidian mode.",
            "Живий попередній перегляд налаштовує прозорість Windows 11 Acrylic. Перетягніть до 0% для повністю непрозорого режиму.")));
        pageLook.Children.Add(glassCard.Parent as UIElement);

        var animCard = Card(
            L.T("HOLOGRAPHIC MOTION // ANIMATIONS", "ГОЛОГРАФІЧНИЙ РУХ // АНІМАЦІЇ"),
            7,
            "animations motion circuit pulse fps анімації імпульси рух");
        animCard.Children.Add(Chips("ui-animations", new[] { L.T("On (circuit jolts & pulse)", "Увімк. (імпульси та пульсація)"), L.T("Off (static)", "Вимк. (статично)") }, settings.UiAnimations ? 0 : 1, i =>
        {
            settings.UiAnimations = i == 0;
            main.ApplyAppearance();
            main.Save();
        }));
        animCard.Children.Add(Note(L.T(
            "Subtle electric jolts travel calmly along etched PCB traces with a gentle Arc-Reactor pulse. Automatically pauses when hidden or turned off (0% idle CPU).",
            "Легкі електричні імпульси пробігають по доріжках плати. Автоматично зупиняються, коли вікно приховане.")));
        pageLook.Children.Add(animCard.Parent as UIElement);

        var themeCard = Card(
            L.T("HOLOGRAM CORE // COLOR PROFILE", "ГОЛОГРАФІЧНЕ ЯДРО // КОЛІРНИЙ ПРОФІЛЬ"),
            7,
            "theme color stark gold cyan emerald hologram тема колір старк золото бірюза");
        var themeIds = new[] { "stark", "gold", "cyan", "emerald" };
        var themeLabels = new[]
        {
            L.T("Stark Cyan + Gold", "Старк (Бірюза + Золото)"),
            L.T("MCU Classic Gold", "Класичне золото"),
            L.T("Arc Reactor Cyan", "Реактор (Бірюза)"),
            L.T("Stealth Emerald", "Смарагд"),
        };
        themeCard.Children.Add(Chips("hud-theme", themeLabels, Math.Max(0, Array.IndexOf(themeIds, settings.HudTheme)), i =>
        {
            settings.HudTheme = themeIds[i];
            main.ApplyAppearance();
            main.Save();
        }));
        var previewHudBtn = new Button
        {
            Content = L.T("Preview Holographic Speech HUD", "Переглянути голосовий HUD"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0),
            BorderBrush = Look.Accent,
        };
        previewHudBtn.Click += (_, _) => main.PreviewSpeechHud();
        themeCard.Children.Add(previewHudBtn);
        themeCard.Children.Add(Note(L.T(
            "Changes the holographic AI orb, reactive speech waveform, and Stark corner reticles across the floating speech popup, Command Deck, Directive Console, and HUD widget.",
            "Змінює колір голографічного ядра, хвилі мовлення та кутових міток у всіх вікнах J.A.R.V.I.S.")));
        pageLook.Children.Add(themeCard.Parent as UIElement);

        return pageLook;
    }

    private void UpdateTransparencyReadout(int pct)
    {
        transparencyReadout.Text = $"{pct}%  ·  {L.TransparencyLabel(pct)}";
    }

    // =========================================================================
    // TAB 08: SYSTEM, PRE-FLIGHT DIAGNOSTICS, SAFETY & UPDATES
    // =========================================================================
    private StackPanel BuildSystemPage()
    {
        var settings = main.Settings;
        var pageSys = new StackPanel();

        // 08.1 6-Check Live Pre-Flight Health Deck (Diagnostics)
        var diagCard = Card(
            L.T("SYSTEM DIAGNOSTICS // 6-CHECK PRE-FLIGHT HEALTH", "ДІАГНОСТИКА СИСТЕМИ // 6 LIVE-ПЕРЕВІРОК"),
            8,
            "diagnostics preflight health check webview2 mic vu hotkeys auth wake діагностика перевірка");
        var sysDeck = new PreFlightHealthDeck(main, idx => SelectTab(idx));
        healthDecks.Add(sysDeck);
        diagCard.Children.Add(sysDeck);
        pageSys.Children.Add(diagCard.Parent as UIElement);

        // 08.2 Startup & System
        var bootCard = Card(
            L.T("STARTUP & SYSTEM", "ЗАПУСК ТА СИСТЕМА"),
            8,
            "startup boot windows tray automic logs diagnostics автозапуск система журнал");
        var bootNow = StartupManager.IsEnabled() || settings.BootWithPc;
        bootCard.Children.Add(Chips("boot", new[] { L.T("Boot with Windows (tray)", "Автозапуск з Windows"), L.T("Manual launch only", "Лише вручну") }, bootNow ? 0 : 1, i =>
        {
            main.SetBootWithPc(i == 0);
        }));
        bootCard.Children.Add(new TextBlock { Text = L.T("Microphone on Windows boot", "Мікрофон при старті Windows"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        bootCard.Children.Add(Chips("automic", new[] { L.T("Auto-start Active Mic at boot", "Авто-увімкнення мікрофона"), L.T("Standby only at boot", "Лише режим очікування") }, settings.AutoMicOnBoot ? 0 : 1, i =>
        {
            settings.AutoMicOnBoot = i == 0;
            main.Save();
        }));
        bootCard.Children.Add(Note(L.T(
            "Starts JARVIS silently in the system tray at Windows login (HKCU Run, no admin required), turns the microphone on automatically, and retries warming Antigravity CLI if the network is still coming up.",
            "Запускає JARVIS у треї при вході в Windows без прав адміністратора та автоматично готує Antigravity CLI.")));
        var logs = new Button { Content = L.T("Open diagnostics log", "Відкрити журнал діагностики"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        logs.Click += (_, _) => main.OpenLogs();
        bootCard.Children.Add(logs);
        pageSys.Children.Add(bootCard.Parent as UIElement);

        // 08.3 Safety Protocol
        var modeCard = Card(
            L.T("SAFETY PROTOCOL", "ПРОТОКОЛ БЕЗПЕКИ"),
            8,
            "safety confirm autonomous risky password security безпека підтвердження автономний");
        modeCard.Children.Add(Chips("mode", new[] { L.T("Confirm risky actions", "Підтверджувати ризиковані дії"), L.T("Autonomous (never ask)", "Автономний (не питати)") }, settings.Asks ? 0 : 1, i => { settings.Asks = i == 0; main.Save(); }));
        modeCard.Children.Add(Note(L.T(
            "Password fields and destructive shell commands are blocked in both modes. Instant commands (mute, volume, time, dark mode) run in parallel even during longer GUI tasks.",
            "Поля паролів і небезпечні команди заблоковано в обох режимах. Швидкі команди працюють паралельно.")));
        pageSys.Children.Add(modeCard.Parent as UIElement);

        // 08.4 Updates
        var updCard = Card(
            L.T("UPDATES // AUTO-UPDATER", "ОНОВЛЕННЯ // АВТООНОВЛЕННЯ"),
            8,
            "updates github release version auto-updater оновлення версія");
        updCard.Children.Add(updateStatus);
        var updBtns = new WrapPanel();
        checkUpdateBtn.Click += async (_, _) => { if (main.Updater is { } u) await u.CheckNowAsync(); };
        installUpdateBtn.Click += (_, _) => { if (main.Updater is { } u) _ = u.Update(); };
        updBtns.Children.Add(checkUpdateBtn);
        updBtns.Children.Add(installUpdateBtn);
        updCard.Children.Add(updBtns);
        updCard.Children.Add(new TextBlock { Text = L.T("Auto-check GitHub Releases daily", "Автоперевірка оновлень щодня"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        updCard.Children.Add(Chips("auto-updates", new[] { L.T("On (recommended)", "Увімк. (рекомендовано)"), L.T("Off", "Вимк.") }, settings.CheckUpdates ? 0 : 1, i =>
        {
            if (main.Updater is { } u) u.Enabled = i == 0;
            else { settings.CheckUpdates = i == 0; main.Save(); }
        }));
        updCard.Children.Add(Note(L.T(
            "Checks jurast17/JARVIS on GitHub Releases with SHA-256 verification and replaces files in place automatically. Zero personal data is sent.",
            "Перевіряє jurast17/JARVIS на GitHub Releases із перевіркою SHA-256 та оновлює програму автоматично.")));
        pageSys.Children.Add(updCard.Parent as UIElement);

        return pageSys;
    }

    // =========================================================================
    // REFRESH: TABS 04, 05, 06, 08
    // =========================================================================
    private void RefreshSystemAndConnectorsPages()
    {
        var e = main.Engine;
        var settings = main.Settings;

        // Local Semantic Brain status
        var emb = main.Embedder;
        var e5Installed = OnnxEmbedder.IsModelInstalled();
        bool e5Ready = emb?.IsReady == true;
        if (semanticDownloading)
        {
            semanticPillText.Text = L.T("DOWNLOADING...", "ЗАВАНТАЖЕННЯ...");
            semanticPillText.Foreground = Look.Accent;
            semanticPill.Background = new SolidColorBrush(Color.FromArgb(0x32, 0x00, 0xE5, 0xFF));
            semanticPill.BorderBrush = Look.Accent;
        }
        else if (e5Ready)
        {
            semanticPillText.Text = L.T($"ONLINE · ORT {emb!.OrtVersion} · 384d EN↔UA", $"ОНЛАЙН · ORT {emb!.OrtVersion} · 384d EN↔UA");
            semanticPillText.Foreground = Look.Good;
            semanticPill.Background = new SolidColorBrush(Color.FromArgb(0x32, 0x2C, 0xE5, 0x9B));
            semanticPill.BorderBrush = Look.Good;
        }
        else if (e5Installed)
        {
            semanticPillText.Text = L.T("INSTALLED · LOADING / CHECK", "ВСТАНОВЛЕНО · ПЕРЕВІРКА");
            semanticPillText.Foreground = Look.Warn;
            semanticPill.Background = new SolidColorBrush(Color.FromArgb(0x32, 0xFF, 0xB0, 0x20));
            semanticPill.BorderBrush = Look.Warn;
        }
        else
        {
            semanticPillText.Text = L.T("MODEL NOT INSTALLED (~120 MB OPTIONAL)", "МОДЕЛЬ НЕ ВСТАНОВЛЕНО (~120 МБ)");
            semanticPillText.Foreground = Look.Warn;
            semanticPill.Background = new SolidColorBrush(Color.FromArgb(0x32, 0xFF, 0xB0, 0x20));
            semanticPill.BorderBrush = Look.Warn;
        }

        if (!semanticDownloading)
        {
            semanticDiagText.Text = lastSemanticDiag
                ?? (e5Ready
                    ? L.T("multilingual-e5-small INT8 ready for bilingual semantic search across Memory, RAG & Timeline.", "multilingual-e5-small INT8 готовий до двомовного пошуку по пам'яті, документах та хронології.")
                    : emb?.LastError is { Length: > 0 } err
                        ? err
                        : L.T("Click Download (~120 MB) to unlock offline cross-lingual EN↔UA meaning search.", "Натисніть Завантажити (~120 МБ), щоб увімкнути офлайн пошук за змістом EN↔UA."));
            semanticDiagText.Foreground = lastSemanticOk == true || e5Ready ? Look.Good : lastSemanticOk == false ? Look.Warn : Look.Soft;
            semanticDownloadBtn.Visibility = e5Installed ? Visibility.Collapsed : Visibility.Visible;
            semanticDownloadBtn.IsEnabled = !semanticDownloading;
            semanticVerifyBtn.IsEnabled = !semanticDownloading;
        }

        // Memory, Playbooks, Knowledge, Workflows, Clipboard, Timeline
        if (!settings.MemoryEnabled)
        {
            memoryInfo.Text = L.T("Memory paused (stateless mode). Saved facts remain on disk until cleared.", "Пам'ять на паузі. Збережені факти залишаються на диску.");
            memoryPreview.Text = L.T("(paused)", "(пауза)");
        }
        else
        {
            memoryInfo.Text = L.MemoryCounts(e.MemoryFactCount, e.MemoryRecentCount);
            var latest = e.MemoryFacts().TakeLast(8).Select(f => "• " + f.Text).ToList();
            memoryPreview.Text = latest.Count > 0 ? string.Join("\n", latest) : L.T("(no saved facts yet — say \"remember that ...\")", "(ще немає збережених фактів — скажіть «запам'ятай, що...»)");
        }

        playbookInfo.Text = L.PlaybookCounts(e.PlaybookRuleCount, e.PlaybookAppCount);
        var pbLatest = e.PlaybookEntries().Take(8).Select(r => $"• [{r.App}] {r.Rule}").ToList();
        playbookPreview.Text = pbLatest.Count > 0
            ? string.Join("\n", pbLatest)
            : L.T("(no app rules yet — say \"learn that in CapCut Ctrl+B splits a clip\")", "(правил ще немає — скажіть «запам'ятай для CapCut: Ctrl+B ріже кліп»)");

        var kbStats = e.Knowledge.Stats(settings.KnowledgeFolders);
        knowledgeInfo.Text = e.Knowledge.Indexing
            ? L.T("Indexing folders locally...", "Локальна індексація...")
            : L.T($"Indexed: {kbStats.FileCount} files · {kbStats.ChunkCount} chunks", $"Проіндексовано: {kbStats.FileCount} файлів · {kbStats.ChunkCount} фрагментів");
        knowledgeFoldersPreview.Text = kbStats.Folders.Count > 0
            ? string.Join("\n", kbStats.Folders.Select(f => "• " + f))
            : L.T("(no folders added yet — click + Documents or + Browse...)", "(папки ще не додано — натисніть + Документи або + Обрати...)");

        var isRec = e.Recorder?.IsRecording == true;
        var savedWfs = e.Workflows.Snapshot();
        workflowInfo.Text = isRec
            ? L.T($"RECORDING — {e.Recorder!.RecordedCount} actions captured...", $"ЗАПИС — зафіксовано {e.Recorder!.RecordedCount} дій...")
            : L.T($"Saved routines: {savedWfs.Count}", $"Збережених сценаріїв: {savedWfs.Count}");
        workflowInfo.Foreground = isRec ? Look.Warn : Look.Soft;
        recordWorkflowBtn.Content = isRec ? L.T("Stop & save", "Зупинити й зберегти") : L.T("Record routine", "Записати сценарій");
        recordWorkflowBtn.BorderBrush = isRec ? Look.Warn : Look.Accent;
        workflowPreview.Text = savedWfs.Count > 0
            ? string.Join("\n", savedWfs.Take(8).Select(w => $"• {w.Name} ({w.App}, {w.Actions.Count} steps)"))
            : L.T("(no saved routines yet)", "(збережених сценаріїв ще немає)");

        clipboardRingInfo.Text = settings.ClipboardHistoryEnabled
            ? L.T($"Cached items: {main.ClipboardHistoryCount} / 30", $"У буфері: {main.ClipboardHistoryCount} / 30")
            : L.T("Paused.", "На паузі.");

        timelineStatusText.Text = main.Timeline?.Active == true
            ? L.T($"Active — {main.Timeline.Count()} snapshots (auto-pruned after {settings.TimelineRetention})", $"Активно — {main.Timeline.Count()} записів (збереження {settings.TimelineRetention})")
            : L.T($"Paused — {main.Timeline?.Count() ?? 0} snapshots saved locally.", $"На паузі — {main.Timeline?.Count() ?? 0} записів на диску.");

        // To-Do list
        if (lastTodoVer != e.TodoVersion)
        {
            lastTodoVer = e.TodoVersion;
            todoList.Children.Clear();
            var items = e.TodoItems();
            if (items.Count == 0)
            {
                todoList.Children.Add(new TextBlock { Text = L.T("(no tasks yet — add one above or say \"add ... to my to-do list\")", "(задач поки немає)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var it in items)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                    var del = new Button { Content = "×", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(6, 0, 0, 0) };
                    var id = it.Id;
                    del.Click += (_, _) => main.Engine.RemoveTodo(id);
                    DockPanel.SetDock(del, Dock.Right);
                    row.Children.Add(del);
                    var cb = new CheckBox
                    {
                        IsChecked = it.Done,
                        Content = new TextBlock
                        {
                            Text = it.Text,
                            Foreground = it.Done ? Look.Soft : Look.Ink,
                            TextDecorations = it.Done ? TextDecorations.Strikethrough : null,
                            TextWrapping = TextWrapping.Wrap,
                        },
                        VerticalContentAlignment = VerticalAlignment.Center,
                    };
                    cb.Checked += (_, _) => main.Engine.ToggleTodo(id, true);
                    cb.Unchecked += (_, _) => main.Engine.ToggleTodo(id, false);
                    row.Children.Add(cb);
                    todoList.Children.Add(row);
                }
            }
        }

        // Scheduled items
        if (lastScheduleVer != e.ScheduleVersion)
        {
            lastScheduleVer = e.ScheduleVersion;
            scheduleList.Children.Clear();
            var items = e.ScheduledItems();
            if (items.Count == 0)
            {
                scheduleList.Children.Add(new TextBlock { Text = L.T("(no active timers or schedules)", "(немає активних таймерів чи розкладів)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var it in items)
                {
                    var row = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x0B, 0x15)),
                        BorderBrush = Look.Line,
                        BorderThickness = new Thickness(0.8),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 0, 0, 6),
                    };
                    var dock = new DockPanel();
                    var btns = new StackPanel { Orientation = Orientation.Horizontal };
                    var id = it.Id;
                    var nextEnabled = !it.Enabled;
                    var toggle = new Button { Content = it.Enabled ? L.T("Pause", "Пауза") : L.T("Resume", "Відн."), Padding = new Thickness(7, 2, 7, 2), FontSize = 10, Margin = new Thickness(4, 0, 0, 0) };
                    toggle.Click += (_, _) => main.Engine.ToggleSchedule(id, nextEnabled);
                    var del = new Button { Content = "×", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(4, 0, 0, 0) };
                    del.Click += (_, _) => main.Engine.RemoveSchedule(id);
                    btns.Children.Add(toggle);
                    btns.Children.Add(del);
                    DockPanel.SetDock(btns, Dock.Right);
                    dock.Children.Add(btns);
                    var localNext = TimeZoneInfo.ConvertTime(it.NextRunUtc, TimeZoneInfo.Local);
                    var info = new StackPanel();
                    info.Children.Add(new TextBlock
                    {
                        Text = $"[{it.Kind.ToString().ToUpperInvariant()} · {it.Recurrence}]  {localNext:yyyy-MM-dd HH:mm}",
                        FontFamily = Look.Mono,
                        FontSize = 10,
                        Foreground = it.Enabled ? Look.Accent : Look.Soft,
                    });
                    info.Children.Add(new TextBlock { Text = it.Payload, Foreground = it.Enabled ? Look.Ink : Look.Soft, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                    dock.Children.Add(info);
                    row.Child = dock;
                    scheduleList.Children.Add(row);
                }
            }
        }

        // Automations
        if (main.Automations is { } autoEng && lastAutoVer != autoEng.Store.Version)
        {
            lastAutoVer = autoEng.Store.Version;
            automationsList.Children.Clear();
            var rules = autoEng.Store.Snapshot();
            if (rules.Count == 0)
            {
                automationsList.Children.Add(new TextBlock
                {
                    Text = L.T("(no automation rules yet)", "(правил ще немає)"),
                    Foreground = Look.Soft,
                    FontFamily = Look.Mono,
                    FontSize = 11,
                });
            }
            else
            {
                foreach (var r in rules)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                    var btns = new StackPanel { Orientation = Orientation.Horizontal };
                    var idCopy = r.Id;
                    var enCopy = r.Enabled;
                    var tBtn = new Button { Content = r.Enabled ? "ON" : "OFF", Padding = new Thickness(7, 1, 7, 1), FontSize = 9, Margin = new Thickness(4, 0, 3, 0), BorderBrush = r.Enabled ? Look.Good : Look.Line };
                    tBtn.Click += (_, _) => { autoEng.Store.SetEnabled(idCopy, !enCopy); autoEng.RebuildWatchers(); Refresh(); };
                    var dBtn = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 1), FontSize = 10, BorderBrush = Look.Line };
                    dBtn.Click += (_, _) => { autoEng.Store.Remove(idCopy); autoEng.RebuildWatchers(); Refresh(); };
                    btns.Children.Add(tBtn);
                    btns.Children.Add(dBtn);
                    DockPanel.SetDock(btns, Dock.Right);
                    row.Children.Add(btns);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{r.Name} ({r.Trigger} → {r.Action})",
                        Foreground = r.Enabled ? Look.Ink : Look.Soft,
                        FontFamily = Look.Mono,
                        FontSize = 10.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    automationsList.Children.Add(row);
                }
            }
        }

        // Widget toggle
        widgetToggleBtn.Content = settings.ShowHudWidget
            ? L.T("Hide HUD widget", "Сховати HUD-віджет")
            : L.T("Show HUD widget", "Показати HUD-віджет");

        // Remote Web, QR Code, Stark Intercom & Telegram
        if (main.RemoteWeb is { } rw)
        {
            if (rw.Running)
            {
                var urls = new List<string>();
                if (!string.IsNullOrEmpty(rw.LanUrl)) urls.Add($"LAN: {rw.LanUrl}");
                if (!string.IsNullOrEmpty(rw.TailscaleUrl)) urls.Add($"Tailscale: {rw.TailscaleUrl}");
                if (settings.TailscaleHttpsEnabled && !string.IsNullOrWhiteSpace(liveTailscaleHttpsUrl))
                    urls.Add($"Intercom HTTPS: {liveTailscaleHttpsUrl}");
                remoteWebStatus.Text = string.Join("  ·  ", urls);
                remoteWebStatus.Foreground = Look.Good;
            }
            else
            {
                remoteWebStatus.Text = rw.LastError is not null
                    ? L.T($"Error: {rw.LastError}", $"Помилка: {rw.LastError}")
                    : L.T("Mobile PWA server is stopped (opt-in).", "Сервер Mobile PWA зупинено (опційно).");
                remoteWebStatus.Foreground = rw.LastError is not null ? Look.Warn : Look.Soft;
            }
            RefreshQrCountdownAndCode();
        }

        if (!intercomBusy)
        {
            if (settings.TailscaleHttpsEnabled && !string.IsNullOrWhiteSpace(liveTailscaleHttpsUrl))
            {
                intercomStatusText.Text = L.T($"Stark Intercom HTTPS active: {liveTailscaleHttpsUrl}", $"Stark Intercom HTTPS активний: {liveTailscaleHttpsUrl}");
                intercomStatusText.Foreground = Look.Good;
                installTailscaleBtn.Visibility = Visibility.Collapsed;
            }
            else if (settings.TailscaleHttpsEnabled)
            {
                intercomStatusText.Text = L.T("Stark Intercom enabled — waiting for Tailscale Serve HTTPS URL...", "Stark Intercom увімк. — очікування Tailscale Serve HTTPS...");
                intercomStatusText.Foreground = Look.Accent;
            }
            else if (string.IsNullOrEmpty(intercomStatusText.Text))
            {
                intercomStatusText.Text = StarkIntercom.IsTailscaleInstalled()
                    ? L.T("Tailscale detected — toggle ON for instant HTTPS QR & 2-way voice intercom.", "Tailscale знайдено — увімкніть для HTTPS QR та голосового зв'язку.")
                    : L.T("Optional: install Tailscale for encrypted HTTPS Stark Intercom.", "Опційно: встановіть Tailscale для шифрованого HTTPS Stark Intercom.");
                intercomStatusText.Foreground = Look.Soft;
                installTailscaleBtn.Visibility = StarkIntercom.IsTailscaleInstalled() ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        var hasTgTok = main.Secrets.Has(TelegramRemoteBridge.TokenSecretKey);
        telegramStatusText.Text = !hasTgTok
            ? L.T("No Telegram bot token saved.", "Токен Telegram-бота ще не збережено.")
            : settings.TelegramChatId == 0
                ? L.T($"Bot ready ({(main.TelegramBridge?.Running == true ? "polling" : "paused")}) — send /pair {main.RemoteWeb?.PairingPin} to lock your chat.", $"Бот готовий — надішліть /pair {main.RemoteWeb?.PairingPin} для прив'язки чату.")
                : L.T($"Paired to Chat ID {settings.TelegramChatId} ({(main.TelegramBridge?.Running == true ? "active" : "paused")}).", $"Прив'язано до чату {settings.TelegramChatId}.");

        // Connectors
        if (lastConnVer != e.ConnectorsVersion)
        {
            lastConnVer = e.ConnectorsVersion;
            connectedConnectorsList.Children.Clear();
            availableConnectorsList.Children.Clear();
            var connected = e.Connectors.Where(c => c.Status == ConnectorStatus.Connected).ToList();
            var others = e.Connectors.Where(c => c.Status != ConnectorStatus.Connected).ToList();
            if (connected.Count == 0)
            {
                connectedConnectorsList.Children.Add(new TextBlock { Text = L.T("(none detected in ~/.gemini)", "(не знайдено в ~/.gemini)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var c in connected)
                {
                    var row = new Border { Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x16, 0x1A)), BorderBrush = Look.Line, BorderThickness = new Thickness(0.8), CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 0, 4) };
                    var dock = new DockPanel();
                    var rightSide = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var isOAuthPlugin = c.Source == "plugin" && c.Id is "gcalendar" or "gmail" or "gdrive" or "gdocs" or "gsheets" or "gslides" or "github";
                    if (isOAuthPlugin)
                    {
                        var authBtn = new Button
                        {
                            Content = L.T("Sign in (CLI)", "Вхід (CLI)"),
                            Padding = new Thickness(8, 2, 8, 2),
                            FontSize = 10,
                            Margin = new Thickness(0, 0, 8, 0),
                            ToolTip = L.T("Authenticate this plugin inside agy CLI so JARVIS MCP bridge can access it", "Авторизувати плагін у agy CLI для доступу з JARVIS"),
                        };
                        var targetConn = c;
                        authBtn.Click += (_, _) => main.AuthenticateConnector(targetConn);
                        rightSide.Children.Add(authBtn);
                    }
                    var badge = new TextBlock { Text = c.ToolCount > 0 ? $"{c.Source.ToUpperInvariant()} · {c.ToolCount} tools" : c.Source.ToUpperInvariant(), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Good, VerticalAlignment = VerticalAlignment.Center };
                    rightSide.Children.Add(badge);
                    DockPanel.SetDock(rightSide, Dock.Right);
                    dock.Children.Add(rightSide);
                    dock.Children.Add(new TextBlock { Text = $"{c.Name}  ({c.Category})", Foreground = Look.Ink, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                    row.Child = dock;
                    connectedConnectorsList.Children.Add(row);
                }
            }
            foreach (var c in others)
            {
                var row = new Border { Background = new SolidColorBrush(Color.FromArgb(0x40, 0x05, 0x0B, 0x15)), BorderBrush = Look.Line, BorderThickness = new Thickness(0.8), CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 0, 4) };
                var dock = new DockPanel();
                if (!string.IsNullOrWhiteSpace(c.InstallCommand))
                {
                    var btn = new Button { Content = c.Status == ConnectorStatus.Disabled ? L.T("Enable", "Увімк.") : L.T("Connect", "Підключити"), Padding = new Thickness(9, 2, 9, 2), FontSize = 10 };
                    var target = c;
                    btn.Click += (_, _) => main.InstallConnector(target);
                    DockPanel.SetDock(btn, Dock.Right);
                    dock.Children.Add(btn);
                }
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = $"{c.Name}  ({c.Category})", Foreground = Look.Soft, FontSize = 12 });
                info.Children.Add(new TextBlock { Text = c.Description, Foreground = Look.Soft, FontSize = 10, Opacity = 0.85, TextWrapping = TextWrapping.Wrap });
                dock.Children.Add(info);
                row.Child = dock;
                availableConnectorsList.Children.Add(row);
            }
        }

        // Notifications feed
        if (lastNotifVer != e.NotificationsVersion)
        {
            lastNotifVer = e.NotificationsVersion;
            notifFeedList.Children.Clear();
            var feed = e.RecentNotifications(8);
            if (feed.Count == 0)
            {
                notifFeedList.Children.Add(new TextBlock { Text = L.T("(no recent notifications captured)", "(сповіщень поки немає)"), Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11 });
            }
            else
            {
                foreach (var n in feed)
                {
                    var row = new Border { Background = new SolidColorBrush(Color.FromArgb(0x50, 0x05, 0x0B, 0x15)), BorderBrush = Look.Line, BorderThickness = new Thickness(0.8), CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 0, 0, 4) };
                    var stack = new StackPanel();
                    var local = TimeZoneInfo.ConvertTime(n.ArrivedAtUtc, TimeZoneInfo.Local);
                    stack.Children.Add(new TextBlock { Text = $"{n.AppName} · {local:HH:mm}" + (n.IsMessagingApp ? " · MSG" : ""), FontFamily = Look.Mono, FontSize = 10, Foreground = n.IsMessagingApp ? Look.Accent : Look.Soft });
                    stack.Children.Add(new TextBlock { Text = n.Title, Foreground = Look.Ink, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                    if (!string.IsNullOrWhiteSpace(n.Body))
                        stack.Children.Add(new TextBlock { Text = n.Body, Foreground = Look.Soft, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                    row.Child = stack;
                    notifFeedList.Children.Add(row);
                }
            }
        }

        // Auto-Updater
        var upd = main.Updater;
        if (upd?.Available is { } avail)
        {
            updateStatus.Text = upd.Working
                ? L.T($"Downloading {avail.Tag}... JARVIS will restart automatically.", $"Завантаження {avail.Tag}... JARVIS перезапуститься автоматично.")
                : L.T($"Update available: {avail.Tag} (installed: v{Updater.Current}).", $"Доступне оновлення: {avail.Tag} (встановлено: v{Updater.Current}).");
            updateStatus.Foreground = Look.Good;
            installUpdateBtn.Visibility = Visibility.Visible;
            installUpdateBtn.IsEnabled = !upd.Working;
            checkUpdateBtn.IsEnabled = !upd.Working && !upd.Checking;
        }
        else
        {
            updateStatus.Text = upd?.Checking == true
                ? L.T("Checking GitHub Releases...", "Перевірка оновлень на GitHub...")
                : upd?.LastCheckNote ?? L.T($"J.A.R.V.I.S v{Updater.Current}.", $"J.A.R.V.I.S v{Updater.Current}.");
            updateStatus.Foreground = Look.Soft;
            installUpdateBtn.Visibility = Visibility.Collapsed;
            checkUpdateBtn.IsEnabled = upd is not null && !upd.Checking && !upd.Working;
        }
    }
}
