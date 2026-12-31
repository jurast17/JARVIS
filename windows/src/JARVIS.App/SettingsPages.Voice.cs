using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using JARVIS.Core;
using static JARVIS.App.Native;

namespace JARVIS.App;

/// <summary>Local STT setup panel supporting Parakeet v3 Multilingual (EN + UA), Parakeet v2 (EN), and Whisper.</summary>
internal sealed class SpeechSetupPanel : StackPanel
{
    private readonly Main main;
    private readonly TextBlock state = new() { Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock stage = new() { Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar bar = new() { Height = 6, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 8, 0, 0), Foreground = Look.Accent, Background = Look.Line, BorderThickness = new Thickness(0) };
    private readonly Button setup = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(18, 7, 18, 7), FontWeight = FontWeights.SemiBold, BorderBrush = Look.Accent };
    private readonly Button retry = new() { Content = L.T("Retry download", "Повторити завантаження"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button cancel = new() { Content = L.T("Cancel", "Скасувати"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button pruneBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly WrapPanel whisperChips;
    private CancellationTokenSource? install;

    public SpeechSetupPanel(Main main)
    {
        this.main = main;
        var s = main.Settings;
        Children.Add(state);
        Children.Add(new TextBlock { Text = L.T("Recognition engine", "Рушій розпізнавання"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var curIdx = s.Engine switch { "parakeet-v3" => 0, "parakeet" => 1, _ => 2 };
        Children.Add(SettingsWindow.Chips("stt-engine", new[] { "Parakeet v3 (EN + UA)", "Parakeet v2 (EN)", "Whisper" }, curIdx, i =>
        {
            var next = i switch { 0 => SpeechEngine.ParakeetMulti, 1 => SpeechEngine.Parakeet, _ => SpeechEngine.Whisper };
            SpeechSetup.Preferred = next;
            s.Engine = i switch { 0 => "parakeet-v3", 1 => "parakeet", _ => "whisper" };
            main.Save();
            if (!SpeechSetup.Installed(next)) Start(next);
            Refresh();
        }));
        Children.Add(setup);
        Children.Add(retry);
        Children.Add(bar);
        Children.Add(stage);
        Children.Add(cancel);

        var wModels = new[] { "base", "small", "large-v3-turbo", "base.en", "small.en" };
        var wLabels = new[] { "Base (EN+UA)", "Small (EN+UA)", "Large-v3-Turbo (574 MB)", "Base (EN)", "Small (EN)" };
        whisperChips = SettingsWindow.Chips("speech", wLabels, Math.Max(0, Array.IndexOf(wModels, s.Speech)), i =>
        {
            s.Speech = wModels[i];
            SpeechSetup.WhisperModel = s.Speech;
            main.Save();
            if (!SpeechSetup.Installed(SpeechEngine.Whisper, s.Speech)) Start(SpeechEngine.Whisper);
            Refresh();
        });
        whisperChips.Margin = new Thickness(0, 8, 0, 0);
        Children.Add(whisperChips);
        Children.Add(pruneBtn);
        Children.Add(SettingsWindow.Note(L.T(
            "Voice transcription runs 100% locally on this PC. Parakeet v3 automatically detects English and Ukrainian.",
            "Розпізнавання мовлення працює 100% локально на ПК. Parakeet v3 автоматично розпізнає англійську та українську.")));
        setup.Click += (_, _) => Start(SpeechSetup.Preferred);
        retry.Click += (_, _) => Start(SpeechSetup.Preferred);
        cancel.Click += (_, _) => SpeechSetup.Cancel();
        pruneBtn.Click += (_, _) => { SpeechSetup.PruneUnusedModels(); Refresh(); };
        Loaded += (_, _) => { SpeechSetup.Changed -= OnChanged; SpeechSetup.Changed += OnChanged; Refresh(); };
        Unloaded += (_, _) => SpeechSetup.Changed -= OnChanged;
        Refresh();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);
    public void Detach() => SpeechSetup.Changed -= OnChanged;

    private async void Start(SpeechEngine engine)
    {
        install?.Dispose();
        install = new CancellationTokenSource();
        try { await SpeechSetup.StartInstall(engine, new Progress<SpeechProgress>(_ => Refresh()), install.Token); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is DiveError) { }
        catch (Exception e) { Log("speech setup", e); }
        Refresh();
    }

    private static string EngineName(SpeechEngine e) => e switch
    {
        SpeechEngine.ParakeetMulti => "Parakeet v3 (EN + UA)",
        SpeechEngine.Parakeet => "Parakeet v2 (EN)",
        _ => "Whisper",
    };

    public void Refresh()
    {
        var st = SpeechSetup.Status;
        var pref = st.Preferred;
        var prefInstalled = pref switch
        {
            SpeechEngine.ParakeetMulti => st.ParakeetMultiInstalled,
            SpeechEngine.Parakeet => st.ParakeetInstalled,
            _ => st.WhisperInstalled,
        };
        var busy = st.Installing is not null;
        var ready = st.Active == pref;
        var errorText = busy ? null : st.Error;

        state.Text = errorText ?? (busy ? L.T($"Installing {EngineName(st.Installing!.Engine)}...", $"Встановлюю {EngineName(st.Installing!.Engine)}...") : ready ? L.T($"{EngineName(pref)} online.", $"{EngineName(pref)} онлайн.")
            : st.Active is { } a ? L.T($"{EngineName(a)} online. {EngineName(pref)} not installed yet.", $"{EngineName(a)} онлайн. {EngineName(pref)} ще не встановлено.")
            : L.T("Local speech recognition not installed yet.", "Локальне розпізнавання ще не встановлено."));
        state.Foreground = errorText is not null ? Look.Warn : ready || (st.Active is not null && !busy) ? Look.Good : busy ? Look.Soft : Look.Warn;

        setup.Content = L.T($"Install {EngineName(pref)} ({SpeechSetup.SizeText(pref)})", $"Встановити {EngineName(pref)} ({SpeechSetup.SizeText(pref)})");
        setup.Visibility = !prefInstalled && !busy && errorText is null ? Visibility.Visible : Visibility.Collapsed;
        retry.Visibility = errorText is not null ? Visibility.Visible : Visibility.Collapsed;

        bar.Visibility = stage.Visibility = cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (st.Installing is { } p)
        {
            bar.IsIndeterminate = p.Stage != SpeechStage.Downloading;
            bar.Value = p.Fraction * 100;
            stage.Text = p.Stage switch
            {
                SpeechStage.Downloading => L.T($"Downloading {(int)(p.Fraction * 100)}%", $"Завантаження {(int)(p.Fraction * 100)}%"),
                SpeechStage.Checking => L.T("Verifying SHA-256", "Перевірка SHA-256"),
                SpeechStage.Unpacking => L.T("Extracting archive", "Розпакування архіву"),
                SpeechStage.Loading => L.T("Initializing engine", "Ініціалізація рушія"),
                SpeechStage.Ready => L.T("Online", "Онлайн"),
                _ => L.T("Working", "Виконання"),
            };
        }

        whisperChips.Visibility = pref == SpeechEngine.Whisper ? Visibility.Visible : Visibility.Collapsed;
        var unused = SpeechSetup.UnusedModelBytes();
        if (!busy && unused >= 10L * 1024 * 1024)
        {
            pruneBtn.Content = L.T($"Clean unused models (free {unused / (1024 * 1024)} MB)", $"Очистити зайві моделі ({unused / (1024 * 1024)} МБ)");
            pruneBtn.Visibility = Visibility.Visible;
        }
        else
        {
            pruneBtn.Visibility = Visibility.Collapsed;
        }
    }
}

internal sealed partial class SettingsWindow
{
    // ---- Tab 02 Voice & Tab 03 Input Fields ----
    private readonly SpeechSetupPanel speech;
    private readonly TextBlock piperStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button piperInstallBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), BorderBrush = Look.Accent };

    // Kokoro-82M British Butler controls
    private readonly TextBlock kokoroStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button kokoroInstallBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 8, 0), BorderBrush = Look.Accent };

    // Next-Gen Local Neural Voices (Supertonic 3 EN+UA & Kyutai Pocket Clone) + GTCRN Denoiser
    private readonly TextBlock supertonicStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button supertonicInstallBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 8, 0), BorderBrush = Look.Accent };
    private readonly TextBlock pocketStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button pocketInstallBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 8, 0), BorderBrush = Look.Accent };
    private readonly Button pocketRecordBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 8, 0), BorderBrush = Look.Good };
    private readonly TextBlock pocketRefLabel = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock denoiserStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button denoiserInstallBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4), BorderBrush = Look.Accent };
    private bool pocketRecordBusy;

    // Optional ElevenLabs v4 / v4 Turbo controls
    private readonly TextBlock elevenKeyStatus = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly ComboBox elevenVoicePick = new() { MinWidth = 220, Margin = new Thickness(0, 6, 8, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock elevenFetchNote = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private bool fillingElevenVoices;

    // Owner Voice Lock (Voiceprint Biometrics) controls
    private readonly TextBlock voiceLockModelStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button voiceLockDownloadBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 8, 0), BorderBrush = Look.Accent };
    private readonly Button voiceLockEnrollBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 8, 0), BorderBrush = Look.Good };
    private readonly Button voiceLockClearBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), BorderBrush = Look.Line };
    private readonly TextBlock voiceLockEnrollFeedback = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Border[] voiceSamplePills = new Border[3];
    private readonly TextBlock[] voiceSampleLabels = new TextBlock[3];
    private bool voiceEnrollBusy;

    private readonly TextBlock mediaPill = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock muteOthersStatus = new() { FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button muteOthersBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Accent };
    private readonly TextBlock mic = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly ComboBox micPick = new() { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
    private bool fillingMics;

    private readonly TextBlock meetingStatusText = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button meetingToggleBtn = new() { Margin = new Thickness(0, 0, 8, 6), BorderBrush = Look.Accent };
    private readonly Button subtitlesToggleBtn = new() { Margin = new Thickness(0, 0, 8, 6) };

    private readonly TextBlock wakePackStatus = new() { Foreground = Look.Soft, FontFamily = Look.Mono, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button wakePackBtn = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), BorderBrush = Look.Accent };
    private readonly TextBlock typed = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock muteComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock stopComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock snipComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock radialComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock spatialComboText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Look.Soft, Margin = new Thickness(0, 2, 0, 0) };

    private StackPanel BuildVoicePage()
    {
        var settings = main.Settings;
        var pageVoice = new StackPanel();

        // 02.1 Voice Response (Cloud / Kokoro / Piper / Windows / Off)
        var ttsCard = Card(
            L.T("VOICE RESPONSE // J.A.R.V.I.S SPEECH", "ГОЛОСОВА ВІДПОВІДЬ // МОВЛЕННЯ J.A.R.V.I.S"),
            2,
            "voice tts speech edge neural piper kokoro audio commentary голос мовлення озвучка");
        var ttsIds = new[] { "cloud", "supertonic", "pocket", "kokoro", "piper", "elevenlabs", "windows", "off" };
        var ttsLabels = new[]
        {
            L.T("Cloud Neural (EN+UA)", "Хмарний (EN+UA)"),
            L.T("Supertonic 3 (EN+UA)", "Supertonic 3 (EN+UA)"),
            L.T("Pocket Clone (Local)", "Pocket Clone (Локальний)"),
            L.T("Kokoro-82M (British)", "Kokoro-82M (Британський)"),
            L.T("Offline Neural (Piper)", "Офлайн (Piper)"),
            L.T("ElevenLabs v4 (API)", "ElevenLabs v4 (API)"),
            L.T("Windows Built-in", "Windows (офлайн)"),
            L.T("Muted", "Вимкнено"),
        };
        ttsCard.Children.Add(Chips("tts-mode", ttsLabels, Math.Max(0, Array.IndexOf(ttsIds, settings.TtsMode)), i =>
        {
            settings.TtsMode = ttsIds[i];
            if (settings.TtsMode == "kokoro") settings.KokoroEnabled = true;
            main.Save();
        }));
        ttsCard.Children.Add(piperStatus);
        piperInstallBtn.Content = L.T("Install Piper Offline Voices (EN-GB + UA Med, ~89 MB)", "Завантажити офлайн-голоси Piper (EN-GB + UA Med, ~89 МБ)");
        piperInstallBtn.Click += async (_, _) =>
        {
            piperInstallBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallPiperPackAsync(new Progress<string>(msg => Dispatcher.BeginInvoke(() => piperStatus.Text = msg)), CancellationToken.None);
            }
            catch (Exception ex) { piperStatus.Text = ex.Message; }
            finally { Refresh(); }
        };
        ttsCard.Children.Add(piperInstallBtn);
        ttsCard.Children.Add(new TextBlock { Text = L.T("English neural voice (Cloud Edge TTS)", "Англійський нейроголос (Cloud Edge TTS)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var enVoices = EdgeTts.Voices.Where(v => !v.Id.StartsWith("uk-", StringComparison.OrdinalIgnoreCase)).ToList();
        var enIdx = Math.Max(0, enVoices.FindIndex(v => v.Id == settings.TtsVoice));
        ttsCard.Children.Add(Chips("tts-voice-en", enVoices.Select(v => v.Label).ToArray(), enIdx, i =>
        {
            settings.TtsVoice = enVoices[i].Id;
            main.Save();
        }));
        ttsCard.Children.Add(new TextBlock { Text = L.T("Ukrainian neural voice", "Український нейроголос"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var ukVoices = EdgeTts.Voices.Where(v => v.Id.StartsWith("uk-", StringComparison.OrdinalIgnoreCase)).ToList();
        var ukIdx = Math.Max(0, ukVoices.FindIndex(v => v.Id == settings.TtsUkrainianVoice));
        ttsCard.Children.Add(Chips("tts-voice-uk", ukVoices.Select(v => v.Label).ToArray(), ukIdx, i =>
        {
            settings.TtsUkrainianVoice = ukVoices[i].Id;
            main.Save();
        }));
        ttsCard.Children.Add(new TextBlock { Text = L.T("Real-time action commentary", "Коментування дій у реальному часі"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        ttsCard.Children.Add(Chips("comment-actions", new[] { L.T("On (narrate steps)", "Увімк. (озвучувати кроки)"), L.T("Off (replies only)", "Вимк. (лише відповіді)") }, settings.CommentActions ? 0 : 1, i =>
        {
            settings.CommentActions = i == 0;
            main.Save();
        }));
        var testVoice = new Button { Content = L.T("Test voice", "Перевірити голос"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Look.Accent };
        testVoice.Click += (_, _) => main.TestVoice();
        ttsCard.Children.Add(testVoice);
        pageVoice.Children.Add(ttsCard.Parent as UIElement);

        // 02.1b Optional ElevenLabs v4 Streaming TTS Card
        var elevenCard = Card(
            L.T("ELEVENLABS V4 // ULTRA-REALISTIC VOICE (OPTIONAL API)", "ELEVENLABS V4 // РЕАЛІСТИЧНИЙ ГОЛОС (ОПЦІЙНИЙ API)"),
            2,
            "elevenlabs v4 turbo v3 tts api key voice clone реалістичний голос");
        var elKeyBox = Look.GlassPasswordBox(width: 240);
        var elSaveBtn = new Button { Content = L.T("Save key (DPAPI)", "Зберегти ключ"), Margin = new Thickness(8, 0, 6, 0), BorderBrush = Look.Accent };
        elSaveBtn.Click += (_, _) =>
        {
            var s = elKeyBox.Password.Trim();
            if (s.Length == 0) return;
            elKeyBox.Clear();
            main.SaveElevenLabsKey(s);
        };
        var elDelBtn = new Button { Content = L.T("Delete", "Видалити") };
        elDelBtn.Click += (_, _) => main.DeleteElevenLabsKey();
        var elKeyRow = new WrapPanel();
        elKeyRow.Children.Add(elKeyBox);
        elKeyRow.Children.Add(elSaveBtn);
        elKeyRow.Children.Add(elDelBtn);
        elevenCard.Children.Add(new TextBlock { Text = L.T("Optional ElevenLabs API key (encrypted with Windows DPAPI)", "Опційний ключ ElevenLabs (шифрується DPAPI)"), FontFamily = Look.Mono, FontSize = 10, Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 4) });
        elevenCard.Children.Add(elKeyRow);
        elevenCard.Children.Add(elevenKeyStatus);

        elevenCard.Children.Add(new TextBlock { Text = L.T("Model", "Модель"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var elModels = ElevenLabsTts.Models;
        var elModelLabels = new[] { "Eleven v4 Turbo (Fastest)", "Eleven v4 (Flagship)", "Eleven v3" };
        elevenCard.Children.Add(Chips("eleven-model", elModelLabels, Math.Max(0, Array.IndexOf(elModels, settings.ElevenLabsModel)), i =>
        {
            settings.ElevenLabsModel = elModels[i];
            main.Save();
        }));

        var elVoiceIdBox = Look.GlassTextBox(L.T("Voice ID (e.g. JBFqnCBsd6RMkjVDRZzb)", "Voice ID"), multiLine: false, monospace: true);
        elVoiceIdBox.Width = 250;
        elVoiceIdBox.Text = settings.ElevenLabsVoiceId;
        elVoiceIdBox.LostFocus += (_, _) =>
        {
            var vid = elVoiceIdBox.Text.Trim();
            if (vid.Length > 0) { settings.ElevenLabsVoiceId = vid; main.Save(); }
        };
        var elFetchBtn = new Button { Content = L.T("Fetch Account Voices", "Завантажити голоси"), Margin = new Thickness(8, 0, 0, 0), BorderBrush = Look.Accent };
        elFetchBtn.Click += async (_, _) =>
        {
            var key = main.Secrets.GetElevenLabsKey();
            if (string.IsNullOrWhiteSpace(key)) { elevenFetchNote.Text = L.T("Save an ElevenLabs API key first.", "Спершу збережіть ключ ElevenLabs."); return; }
            elFetchBtn.IsEnabled = false;
            elevenFetchNote.Text = L.T("Fetching voices...", "Завантаження голосів...");
            try
            {
                var list = await ElevenLabsTts.ListVoicesAsync(key);
                fillingElevenVoices = true;
                elevenVoicePick.Items.Clear();
                foreach (var v in list)
                {
                    var label = string.IsNullOrWhiteSpace(v.Category) ? v.Name : $"{v.Name} [{v.Category}]";
                    elevenVoicePick.Items.Add(new ComboBoxItem { Content = label, Tag = v.Id });
                }
                var idx = list.ToList().FindIndex(v => string.Equals(v.Id, settings.ElevenLabsVoiceId, StringComparison.Ordinal));
                elevenVoicePick.SelectedIndex = Math.Max(0, idx);
                fillingElevenVoices = false;
                elevenVoicePick.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                elevenFetchNote.Text = L.T($"Loaded {list.Count} voice(s).", $"Завантажено голосів: {list.Count}.");
            }
            catch (Exception ex) { fillingElevenVoices = false; elevenFetchNote.Text = ex.Message; }
            finally { elFetchBtn.IsEnabled = true; }
        };
        elevenVoicePick.SelectionChanged += (_, _) =>
        {
            if (fillingElevenVoices || elevenVoicePick.SelectedItem is not ComboBoxItem { Tag: string id, Content: string label }) return;
            settings.ElevenLabsVoiceId = id;
            settings.ElevenLabsVoiceName = label.Split(" [")[0];
            elVoiceIdBox.Text = id;
            main.Save();
        };
        var elVoiceRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        elVoiceRow.Children.Add(elVoiceIdBox);
        elVoiceRow.Children.Add(elFetchBtn);
        elevenCard.Children.Add(elVoiceRow);
        elevenCard.Children.Add(elevenVoicePick);
        elevenCard.Children.Add(elevenFetchNote);
        elevenCard.Children.Add(Note(L.T(
            "100% optional. Streams ElevenLabs MP3 directly through JARVIS's 25 ms playback buffer with instant barge-in. Automatically falls back to Cloud Edge / Kokoro if offline or out of credits.",
            "100% опційно. Стрімить MP3 із ElevenLabs напряму через 25 мс буфер із миттєвим перебиванням. Автоматично перемикається на Edge / Kokoro при помилці.")));
        pageVoice.Children.Add(elevenCard.Parent as UIElement);

        // 02.2 Kokoro-82M British Butler Offline Neural Voice Card
        var kokoroCard = Card(
            L.T("KOKORO-82M // BRITISH BUTLER NEURAL VOICE", "KOKORO-82M // БРИТАНСЬКИЙ ГОЛОС ДВОРЕЦЬКОГО"),
            2,
            "kokoro british butler offline neural tts bm_george bm_lewis bf_emma британський дворецький голос офлайн");
        kokoroCard.Children.Add(Chips("kokoro-enabled", new[]
        {
            L.T("Prefer Kokoro-82M for English", "Увімк. Kokoro-82M для англійської"),
            L.T("Off (use Cloud / Piper)", "Вимк. (хмарний / Piper)"),
        }, settings.KokoroEnabled ? 0 : 1, i =>
        {
            settings.KokoroEnabled = i == 0;
            main.Save();
        }));
        kokoroCard.Children.Add(new TextBlock { Text = L.T("Butler voice profile", "Профіль голосу"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 6) });
        var kVoices = PiperTts.KokoroVoices;
        var kIdx = Math.Max(0, kVoices.ToList().FindIndex(v => string.Equals(v.Id, settings.KokoroVoice, StringComparison.OrdinalIgnoreCase)));
        kokoroCard.Children.Add(Chips("kokoro-voice", kVoices.Select(v => v.Label).ToArray(), kIdx, i =>
        {
            settings.KokoroVoice = kVoices[i].Id;
            main.Save();
        }));
        kokoroCard.Children.Add(kokoroStatus);
        var kokoroBtns = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        kokoroInstallBtn.Content = L.T("Download Kokoro-82M v1.0 (~126 MB, 53 Voices)", "Завантажити Kokoro-82M v1.0 (~126 МБ)");
        kokoroInstallBtn.Click += async (_, _) =>
        {
            kokoroInstallBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallKokoroPackAsync(
                    new Progress<string>(msg => Dispatcher.BeginInvoke(() => kokoroStatus.Text = msg)),
                    CancellationToken.None);
            }
            catch (Exception ex) { kokoroStatus.Text = ex.Message; }
            finally { Refresh(); }
        };
        var testKokoroBtn = new Button { Content = L.T("Test Butler Voice", "Тест голосу"), Margin = new Thickness(0, 6, 0, 0) };
        testKokoroBtn.Click += (_, _) => main.TestVoice();
        kokoroBtns.Children.Add(kokoroInstallBtn);
        kokoroBtns.Children.Add(testKokoroBtn);
        kokoroCard.Children.Add(kokoroBtns);
        kokoroCard.Children.Add(Note(L.T(
            "100% offline British butler synthesis (bm_george, bm_lewis, bf_emma) via bundled sherpa-onnx INT8. Ukrainian text automatically routes to Ukrainian neural TTS.",
            "100% офлайн британський синтез (bm_george, bm_lewis, bf_emma) через вбудований sherpa-onnx INT8. Український текст автоматично озвучується українським нейроголосом.")));
        pageVoice.Children.Add(kokoroCard.Parent as UIElement);

        // 02.2b Next-Gen Local Voices: Supertonic 3 (EN+UA) & Kyutai Pocket TTS (Local Voice Clone)
        var nextLocalCard = Card(
            L.T("NEXT-GEN LOCAL VOICES // SUPERTONIC 3 & POCKET CLONE", "НОВІ ЛОКАЛЬНІ ГОЛОСИ // SUPERTONIC 3 ТА POCKET CLONE"),
            2,
            "supertonic pocket clone local voice ukrainian english cpu офлайн голос клонування українська");
        nextLocalCard.Children.Add(new TextBlock { Text = L.T("Supertonic 3 INT8 — English + Ukrainian (31 languages, ultra-fast CPU flow-matching)", "Supertonic 3 INT8 — англійська + українська (швидкий локальний синтез)"), Foreground = Look.Ink, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        nextLocalCard.Children.Add(supertonicStatus);
        supertonicInstallBtn.Content = L.T("Download Supertonic 3 INT8 (~123 MB)", "Завантажити Supertonic 3 (~123 МБ)");
        supertonicInstallBtn.Click += async (_, _) =>
        {
            supertonicInstallBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallSupertonicPackAsync(
                    new Progress<string>(msg => Dispatcher.BeginInvoke(() => supertonicStatus.Text = msg)),
                    CancellationToken.None);
            }
            catch (Exception ex) { supertonicStatus.Text = ex.Message; }
            finally { Refresh(); }
        };
        var supBtns = new WrapPanel { Margin = new Thickness(0, 2, 0, 6) };
        supBtns.Children.Add(supertonicInstallBtn);
        var testSupBtn = new Button { Content = L.T("Test Voice", "Тест"), Margin = new Thickness(0, 6, 0, 0) };
        testSupBtn.Click += (_, _) => main.TestVoice();
        supBtns.Children.Add(testSupBtn);
        nextLocalCard.Children.Add(supBtns);

        nextLocalCard.Children.Add(new TextBlock { Text = L.T("Supertonic voice profile", "Профіль Supertonic"), Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 5) });
        var sVoices = LocalVoiceProtocol.SupertonicVoices;
        nextLocalCard.Children.Add(Chips("supertonic-voice", sVoices.Select(v => v.Label).ToArray(),
            Math.Max(0, sVoices.ToList().FindIndex(v => v.Id == settings.SupertonicVoice)), i =>
        {
            settings.SupertonicVoice = sVoices[i].Id;
            main.Save();
        }));

        nextLocalCard.Children.Add(new TextBlock { Text = L.T("Supertonic quality / speed steps", "Якість / швидкість Supertonic"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 5) });
        var supSteps = new[] { 2, 5, 8 };
        var supStepLabels = new[] { L.T("Fast (2 steps)", "Швидко (2)"), L.T("Balanced (5 steps)", "Баланс (5)"), L.T("Studio (8 steps)", "Студія (8)") };
        nextLocalCard.Children.Add(Chips("supertonic-steps", supStepLabels, Math.Max(0, Array.IndexOf(supSteps, settings.SupertonicSteps)), i =>
        {
            settings.SupertonicSteps = supSteps[i];
            main.Save();
        }));

        nextLocalCard.Children.Add(new TextBlock { Text = L.T("Local speech speed", "Швидкість мовлення"), Foreground = Look.Soft, Margin = new Thickness(0, 8, 0, 5) });
        var speeds = new[] { 0.90f, 1.00f, 1.15f, 1.25f };
        var speedLabels = new[] { "0.9×", "1.0×", "1.15×", "1.25×" };
        var spdIdx = Math.Max(0, Array.FindIndex(speeds, v => Math.Abs(v - settings.SpeechSpeed) <= 0.04f));
        nextLocalCard.Children.Add(Chips("speech-speed", speedLabels, spdIdx, i =>
        {
            settings.SpeechSpeed = speeds[i];
            main.Save();
        }));

        nextLocalCard.Children.Add(new Border { Height = 1, Background = Look.Line, Margin = new Thickness(0, 12, 0, 6) });
        nextLocalCard.Children.Add(new TextBlock { Text = L.T("Kyutai Pocket TTS INT8 — Local Zero-Shot Voice Cloning (3–10 s WAV)", "Kyutai Pocket TTS INT8 — локальне клонування голосу (3–10 с WAV)"), Foreground = Look.Ink, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        nextLocalCard.Children.Add(pocketStatus);
        nextLocalCard.Children.Add(pocketRefLabel);
        var pBtns = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
        pocketInstallBtn.Content = L.T("Download Pocket Clone (~94 MB)", "Завантажити Pocket (~94 МБ)");
        pocketInstallBtn.Click += async (_, _) =>
        {
            pocketInstallBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallPocketPackAsync(
                    new Progress<string>(msg => Dispatcher.BeginInvoke(() => pocketStatus.Text = msg)),
                    CancellationToken.None);
            }
            catch (Exception ex) { pocketStatus.Text = ex.Message; }
            finally { Refresh(); }
        };
        var pickWavBtn = new Button { Content = L.T("Pick .wav Clip", "Вибрати .wav"), Margin = new Thickness(0, 6, 8, 0) };
        pickWavBtn.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = L.T("Select 3–10 second clean voice WAV clip", "Виберіть чистий аудіокліп WAV (3–10 с)"),
                Filter = "WAV Audio (*.wav)|*.wav|All Files (*.*)|*.*",
            };
            if (dlg.ShowDialog() == true)
            {
                settings.PocketRefWav = dlg.FileName;
                main.Save();
                Refresh();
            }
        };
        pocketRecordBtn.Content = L.T("Record 6s Clone", "Записати 6с");
        pocketRecordBtn.Click += async (_, _) =>
        {
            if (pocketRecordBusy) return;
            pocketRecordBusy = true;
            pocketRecordBtn.IsEnabled = false;
            try
            {
                var (ok, msg) = await main.RecordPocketCloneSampleAsync(s => Dispatcher.BeginInvoke(() => pocketRefLabel.Text = s));
                pocketRefLabel.Text = msg;
                pocketRefLabel.Foreground = ok ? Look.Good : Look.Warn;
            }
            finally
            {
                pocketRecordBusy = false;
                pocketRecordBtn.IsEnabled = true;
                Refresh();
            }
        };
        var resetWavBtn = new Button { Content = L.T("Reset Default", "Скинути"), Margin = new Thickness(0, 6, 0, 0), BorderBrush = Look.Line };
        resetWavBtn.Click += (_, _) =>
        {
            settings.PocketRefWav = null;
            main.Save();
            Refresh();
        };
        pBtns.Children.Add(pocketInstallBtn);
        pBtns.Children.Add(pickWavBtn);
        pBtns.Children.Add(pocketRecordBtn);
        pBtns.Children.Add(resetWavBtn);
        nextLocalCard.Children.Add(pBtns);
        nextLocalCard.Children.Add(Note(L.T(
            "Both run 100% offline on CPU via bundled sherpa-onnx (zero API keys, zero gated logins). Ukrainian speech in Pocket mode auto-routes to Supertonic 3 or UK neural TTS.",
            "Обидва рушії працюють 100% офлайн на ЦП через вбудований sherpa-onnx (без API-ключів і реєстрації). Український текст у режимі Pocket автоматично озвучується Supertonic 3 або українським нейроголосом.")));
        pageVoice.Children.Add(nextLocalCard.Parent as UIElement);

        // 02.3 Owner Voice Lock (Voiceprint Biometrics) Card
        var lockCard = Card(
            L.T("OWNER VOICE LOCK // VOICEPRINT BIOMETRICS", "ГОЛОСОВИЙ ЗАМОК ВЛАСНИКА // БІОМЕТРІЯ"),
            2,
            "voice lock biometrics voiceprint owner enroll speaker verification біометрія голос власник захист");
        lockCard.Children.Add(Chips("voice-lock-enabled", new[]
        {
            L.T("Voice Lock Enabled", "Голосовий замок увімк."),
            L.T("Off (anyone can speak)", "Вимкнено"),
        }, settings.VoiceLockEnabled ? 0 : 1, i =>
        {
            settings.VoiceLockEnabled = i == 0;
            main.Save();
        }));
        lockCard.Children.Add(voiceLockModelStatus);

        // 3-Sample visual enrollment progress pills
        var sampleRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        for (int i = 0; i < 3; i++)
        {
            var lbl = new TextBlock
            {
                Text = L.T($"Sample {i + 1}/3", $"Зразок {i + 1}/3"),
                FontFamily = Look.Mono,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = Look.Soft,
            };
            var pill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x55, 0x05, 0x0D, 0x1A)),
                BorderBrush = Look.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 8, 4),
                Child = lbl,
            };
            voiceSamplePills[i] = pill;
            voiceSampleLabels[i] = lbl;
            sampleRow.Children.Add(pill);
        }
        lockCard.Children.Add(sampleRow);

        lockCard.Children.Add(new TextBlock
        {
            Text = L.T(
                "Prompt to read aloud during enrollment: \"Hey Jarvis, verify my voiceprint and unlock desktop control.\"",
                "Фраза для запису зразка: «Привіт Джарвіс, підтвердь мій голос та розблокуй керування комп'ютером.»"),
            Foreground = Look.Soft,
            FontSize = 11.5,
            FontStyle = FontStyles.Italic,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 4),
        });

        var lockBtns = new WrapPanel();
        voiceLockDownloadBtn.Content = L.T("Download Speaker Model (~26 MB)", "Завантажити модель (~26 МБ)");
        voiceLockDownloadBtn.Click += async (_, _) =>
        {
            voiceLockDownloadBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallSpeakerModelAsync(
                    new Progress<string>(msg => Dispatcher.BeginInvoke(() => voiceLockModelStatus.Text = msg)),
                    CancellationToken.None);
                main.Biometrics?.ResetModelState();
            }
            catch (Exception ex) { voiceLockModelStatus.Text = ex.Message; }
            finally { Refresh(); }
        };

        voiceLockEnrollBtn.Content = L.T("Enroll My Voice (Record 3s)", "Записати мій голос (3с)");
        voiceLockEnrollBtn.Click += async (_, _) => await RunVoiceEnrollmentSampleAsync();

        voiceLockClearBtn.Content = L.T("Clear Voiceprint", "Очистити зразки");
        voiceLockClearBtn.Click += (_, _) =>
        {
            main.Biometrics?.ClearEnrollment();
            voiceLockEnrollFeedback.Text = L.T("Cleared all enrolled voiceprint samples.", "Усі голосові зразки видалено.");
            voiceLockEnrollFeedback.Foreground = Look.Soft;
            Refresh();
        };

        lockBtns.Children.Add(voiceLockDownloadBtn);
        lockBtns.Children.Add(voiceLockEnrollBtn);
        lockBtns.Children.Add(voiceLockClearBtn);
        lockCard.Children.Add(lockBtns);
        lockCard.Children.Add(voiceLockEnrollFeedback);

        lockCard.Children.Add(new TextBlock { Text = L.T("Match sensitivity threshold", "Поріг схожості голосу"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var thresholds = new[] { 0.42f, 0.52f, 0.62f };
        var threshLabels = new[] { L.T("Relaxed (0.42)", "М'який (0.42)"), L.T("Balanced (0.52)", "Збаланс. (0.52)"), L.T("Strict (0.62)", "Суворий (0.62)") };
        var thIdx = Math.Max(0, Array.FindIndex(thresholds, v => Math.Abs(v - settings.VoiceLockThreshold) <= 0.055f));
        lockCard.Children.Add(Chips("voice-lock-thresh", threshLabels, thIdx, i =>
        {
            settings.VoiceLockThreshold = thresholds[i];
            main.Save();
        }));
        lockCard.Children.Add(Note(L.T(
            "100% local 3D-Speaker ONNX voiceprint verification (zero cloud uploads). Short urgent commands (< 1s like \"stop\" / \"cancel\") always stay responsive.",
            "100% локальна перевірка голосу 3D-Speaker ONNX (без хмари). Короткі термінові команди (< 1с як «стоп» / «скасуй») завжди спрацьовують миттєво.")));
        pageVoice.Children.Add(lockCard.Parent as UIElement);

        // 02.4 Barge-In, Audio Focus & Microphone
        var guardCard = Card(
            L.T("BARGE-IN, AUDIO FOCUS & MICROPHONE", "ПЕРЕБИВАННЯ, АУДІОФОКУС ТА МІКРОФОН"),
            2,
            "microphone mic barge-in audio focus mute media aec echo call pause мікрофон звук луна дзвінок");
        guardCard.Children.Add(new TextBlock { Text = L.T("Auto-mute other PC apps during voice session (Whispr-style)", "Автоматично приглушати інші програми під час голосу"), Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 6) });
        guardCard.Children.Add(Chips("auto-mute", new[] { L.T("On (mute media, keep JARVIS)", "Увімк. (JARVIS чутно)"), L.T("Off", "Вимк.") }, settings.AutoMuteMedia ? 0 : 1, i =>
        {
            settings.AutoMuteMedia = i == 0;
            main.Save();
        }));
        guardCard.Children.Add(muteOthersStatus);
        muteOthersBtn.Click += (_, _) => main.ToggleMuteOtherApps();
        guardCard.Children.Add(muteOthersBtn);
        guardCard.Children.Add(new TextBlock { Text = L.T("Music / phone-call wake-word guard", "Захист від музики та дзвінків"), Foreground = Look.Soft, Margin = new Thickness(0, 12, 0, 6) });
        var gIds = new[] { "auto", "always", "off" };
        var gLabels = new[] { L.T("Auto (when media plays)", "Авто (коли грає медіа)"), L.T("Always require \"Jarvis\"", "Завжди вимагати «Джарвіс»"), L.T("Off (open mic)", "Вимкнено") };
        guardCard.Children.Add(Chips("wake-guard", gLabels, Math.Max(0, Array.IndexOf(gIds, settings.WakeWordGuard)), i =>
        {
            settings.WakeWordGuard = gIds[i];
            main.Save();
        }));
        guardCard.Children.Add(new TextBlock { Text = L.T("Pause during calls / meetings", "Пауза під час дзвінків / мітингів"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        guardCard.Children.Add(Chips("call-auto-pause", new[] { L.T("On (require \"Jarvis\")", "Увімк. (лише «Джарвіс»)"), L.T("Off", "Вимк.") }, settings.CallAutoPause ? 0 : 1, i =>
        {
            settings.CallAutoPause = i == 0;
            main.Save();
        }));
        guardCard.Children.Add(new TextBlock { Text = L.T("Hardware echo cancellation (Win 11+)", "Апаратне шумозаглушення луни (Win 11+)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        guardCard.Children.Add(Chips("hardware-aec", new[] { L.T("Auto (Win 11 22H2+)", "Авто (Win 11 22H2+)"), L.T("Off (Win 10 / compat)", "Вимк. (Win 10 / сумісність)") }, settings.HardwareAec ? 0 : 1, i =>
        {
            settings.HardwareAec = i == 0;
            main.Save();
        }));
        guardCard.Children.Add(new TextBlock { Text = L.T("Neural mic denoiser (GTCRN, 535 KB ONNX)", "Нейронне шумозаглушення мікрофона (GTCRN, 535 КБ)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        guardCard.Children.Add(Chips("mic-denoise", new[] { L.T("On (strip fan/keyboard)", "Увімк. (без шуму)"), L.T("Off", "Вимк.") }, settings.MicDenoiseEnabled ? 0 : 1, i =>
        {
            settings.MicDenoiseEnabled = i == 0;
            main.Save();
        }));
        guardCard.Children.Add(denoiserStatus);
        denoiserInstallBtn.Content = L.T("Download GTCRN Denoiser (535 KB)", "Завантажити GTCRN (535 КБ)");
        denoiserInstallBtn.Click += async (_, _) =>
        {
            denoiserInstallBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallDenoiserPackAsync(
                    new Progress<string>(msg => Dispatcher.BeginInvoke(() => denoiserStatus.Text = msg)),
                    CancellationToken.None);
            }
            catch (Exception ex) { denoiserStatus.Text = ex.Message; }
            finally { Refresh(); }
        };
        guardCard.Children.Add(denoiserInstallBtn);
        guardCard.Children.Add(mediaPill);
        guardCard.Children.Add(mic);
        guardCard.Children.Add(micPick);
        micPick.SelectionChanged += (_, _) =>
        {
            if (fillingMics || micPick.SelectedItem is not ComboBoxItem { Tag: var tag }) return;
            main.SetMic(tag as string);
        };
        var micBtns = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var refreshMicsBtn = new Button { Content = L.T("Refresh mics", "Оновити мікрофони"), Margin = new Thickness(0, 0, 8, 0) };
        refreshMicsBtn.Click += (_, _) => RefreshMic();
        var privacy = new Button { Content = L.T("Windows microphone privacy", "Дозволи мікрофона Windows") };
        privacy.Click += (_, _) => Apps.Shell("ms-settings:privacy-microphone");
        micBtns.Children.Add(refreshMicsBtn);
        micBtns.Children.Add(privacy);
        guardCard.Children.Add(micBtns);
        guardCard.Children.Add(Note(L.T(
            "JARVIS tracks its own spoken output to filter echoes, ducks playback when you speak, and stops mid-sentence on barge-in.",
            "JARVIS фільтрує власну луну з динаміків і миттєво замовкає, коли ви перебиваєте або натискаєте гарячу клавішу зупинки.")));
        pageVoice.Children.Add(guardCard.Parent as UIElement);

        // 02.5 Meeting Co-Pilot & Live Subtitles
        var meetingCard = Card(
            L.T("MEETING CO-PILOT & LIVE SUBTITLES", "НОТАТКИ ЗУСТРІЧЕЙ ТА ЖИВІ СУБТИТРИ"),
            2,
            "meeting notes subtitles live translation loopback speakers зустрічі нотатки субтитри переклад");
        meetingCard.Children.Add(meetingStatusText);
        var meetBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        meetingToggleBtn.Click += (_, _) => main.ToggleMeetingNotes();
        var exportMeetBtn = new Button { Content = L.T("Export Notes (.md)", "Експортувати (.md)"), Margin = new Thickness(0, 0, 8, 6) };
        exportMeetBtn.Click += (_, _) =>
        {
            if (main.AudioHub is null) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var res = await main.AudioHub.ExportNotesAsync("md", null, main.Engine.TodosStore, addTodos: true);
                    _ = Dispatcher.BeginInvoke(() => main.Engine.Finish(res, longer: true));
                }
                catch (Exception ex) { _ = Dispatcher.BeginInvoke(() => main.Engine.Finish(ex.Message)); }
            });
        };
        subtitlesToggleBtn.Click += (_, _) => main.ToggleSubtitles();
        meetBtns.Children.Add(meetingToggleBtn);
        meetBtns.Children.Add(exportMeetBtn);
        meetBtns.Children.Add(subtitlesToggleBtn);
        meetingCard.Children.Add(meetBtns);
        meetingCard.Children.Add(new TextBlock { Text = L.T("Live subtitle translation", "Живий переклад субтитрів"), Foreground = Look.Soft, Margin = new Thickness(0, 4, 0, 5) });
        var subModes = new[] { "off", "to_uk", "to_en" };
        meetingCard.Children.Add(Chips("sub-tr", new[] { L.T("Off (original)", "Вимкнено (оригінал)"), "EN → UA", "UA → EN" }, Math.Max(0, Array.IndexOf(subModes, settings.SubtitleTranslate)), i =>
        {
            main.SetSubtitleTranslateMode(subModes[i]);
        }));
        meetingCard.Children.Add(Note(L.T(
            "Uses WASAPI loopback + your mic locally via Parakeet v3 (zero cloud audio uploads, zero API keys).",
            "Використовує звук ПК + мікрофон локально через Parakeet v3 (без хмари та без API-ключів).")));
        pageVoice.Children.Add(meetingCard.Parent as UIElement);

        return pageVoice;
    }

    private async Task RunVoiceEnrollmentSampleAsync()
    {
        if (voiceEnrollBusy) return;
        if (main.Biometrics is null)
        {
            voiceLockEnrollFeedback.Text = L.T("Voice biometrics subsystem unavailable.", "Модуль голосової біометрії недоступний.");
            voiceLockEnrollFeedback.Foreground = Look.Warn;
            return;
        }
        if (!VoiceBiometrics.ModelInstalled)
        {
            voiceLockEnrollFeedback.Text = L.T("Download the Speaker Model (~26 MB) first.", "Спочатку завантажте модель (~26 МБ).");
            voiceLockEnrollFeedback.Foreground = Look.Warn;
            return;
        }

        voiceEnrollBusy = true;
        voiceLockEnrollBtn.IsEnabled = false;
        voiceLockEnrollFeedback.Foreground = Look.Accent;

        try
        {
            using var rec = new Mic { DeviceId = main.Settings.MicDevice };
            if (!rec.Begin())
            {
                voiceLockEnrollFeedback.Text = L.T("Could not open microphone. Check Windows microphone privacy.", "Не вдалося відкрити мікрофон.");
                voiceLockEnrollFeedback.Foreground = Look.Warn;
                return;
            }

            for (int sec = 3; sec >= 1; sec--)
            {
                voiceLockEnrollFeedback.Text = L.T($"● Recording voiceprint sample... Speak naturally ({sec}s)", $"● Запис зразка голосу... Говоріть природно ({sec}с)");
                await Task.Delay(1000);
            }

            voiceLockEnrollFeedback.Text = L.T("Extracting 3D-Speaker embedding...", "Обробка голосового відбитка...");
            var captured = await rec.End();
            if (captured is null || captured.Value.Audio.Length < AudioMath.SpeechRate * 4 / 5)
            {
                voiceLockEnrollFeedback.Text = L.T("Audio too short — speak clearly for 2–3 seconds and try again.", "Запис закороткий — говоріть чітко 2–3 секунди.");
                voiceLockEnrollFeedback.Foreground = Look.Warn;
                return;
            }
            if (captured.Value.Loudest < 0.01f)
            {
                voiceLockEnrollFeedback.Text = L.T("No voice heard — check microphone input level.", "Голос не почуто — перевірте рівень мікрофона.");
                voiceLockEnrollFeedback.Foreground = Look.Warn;
                return;
            }

            var ok = await Task.Run(() => main.Biometrics.EnrollSample(captured.Value.Audio, "default"));
            if (ok)
            {
                var count = main.Biometrics.EnrolledSampleCount;
                voiceLockEnrollFeedback.Text = count >= 3
                    ? L.T($"✓ Voiceprint ready ({count} samples enrolled). You can enable Voice Lock above!", $"✓ Голосовий відбиток готовий (зразків: {count}). Можна вмикати замок!")
                    : L.T($"✓ Captured sample {count}/3 — record {3 - count} more for best accuracy.", $"✓ Записано зразок {count}/3 — запишіть ще {3 - count} для високої точності.");
                voiceLockEnrollFeedback.Foreground = Look.Good;
            }
            else
            {
                voiceLockEnrollFeedback.Text = L.T("Could not extract speaker embedding. Try speaking clearly for 3 seconds.", "Не вдалося створити відбиток. Спробуйте ще раз.");
                voiceLockEnrollFeedback.Foreground = Look.Warn;
            }
        }
        catch (Exception ex)
        {
            voiceLockEnrollFeedback.Text = ex.Message;
            voiceLockEnrollFeedback.Foreground = Look.Warn;
        }
        finally
        {
            voiceEnrollBusy = false;
            Refresh();
        }
    }

    private StackPanel BuildInputPage()
    {
        var settings = main.Settings;
        var pageInput = new StackPanel();

        // 03.1 Language
        var langCard = Card(
            L.T("LANGUAGE // ENGLISH & UKRAINIAN", "МОВА // АНГЛІЙСЬКА ТА УКРАЇНСЬКА"),
            3,
            "language ui english ukrainian localization мова інтерфейс українська англійська");
        langCard.Children.Add(new TextBlock { Text = L.T("Interface language", "Мова інтерфейсу"), Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 6) });
        langCard.Children.Add(Chips("ui-language", new[] { "English", "Українська" }, L.IsUk ? 1 : 0, i =>
        {
            main.SetUiLanguage(i == 1 ? "uk" : "en");
        }));
        langCard.Children.Add(new TextBlock { Text = L.T("Speech & assistant reply language", "Мова розпізнавання та відповідей"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var langIds = new[] { "auto", "en", "uk" };
        var langLabels = new[] { L.T("Auto (EN + UA)", "Авто (EN + UA)"), "English", "Українська" };
        langCard.Children.Add(Chips("language", langLabels, Math.Max(0, Array.IndexOf(langIds, settings.Language)), i =>
        {
            settings.Language = langIds[i];
            main.Save();
        }));
        langCard.Children.Add(Note(L.T(
            "Say \"перейди на українську\" / \"switch to english\" anytime. Say \"український інтерфейс\" to toggle the UI language by voice.",
            "Скажіть «перейди на українську» або «український інтерфейс» будь-коли.")));
        pageInput.Children.Add(langCard.Parent as UIElement);

        // 03.2 Local Speech Recognition
        var speechCard = Card(
            L.T("LOCAL SPEECH RECOGNITION // STT", "ЛОКАЛЬНЕ РОЗПІЗНАВАННЯ МОВЛЕННЯ // STT"),
            3,
            "speech stt parakeet whisper transcription model розпізнавання мовлення");
        speechCard.Children.Add(speech);
        pageInput.Children.Add(speechCard.Parent as UIElement);

        // 03.3 Hotkeys & Activation
        var talkCard = Card(
            L.T("HOTKEYS & ACTIVATION", "ГАРЯЧІ КЛАВІШІ ТА АКТИВАЦІЯ"),
            3,
            "hotkey shortcut talk key wake word tenvad kws directive mute stop snip radial гарячі клавіші активація");
        var keys = Desktop.TalkKeys.ToList();
        var main4 = keys.Take(4).ToList();
        var fkeys = keys.Skip(4).ToList();
        var fPick = new ComboBox { Width = 120, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var k in fkeys) fPick.Items.Add(new ComboBoxItem { Content = k.Name, Tag = k.Id });
        var current = fkeys.FindIndex(k => k.Id == settings.Hotkey);
        fPick.SelectedIndex = Math.Max(0, current);
        fPick.Visibility = current >= 0 ? Visibility.Visible : Visibility.Collapsed;
        fPick.SelectionChanged += (_, _) =>
        {
            if (fPick.SelectedItem is ComboBoxItem { Tag: string id } && fPick.IsVisible) { settings.Hotkey = id; main.Save(); }
        };
        void PickTalk(Desktop.TalkKey k) { settings.Hotkey = k.Id; main.Save(); }
        var names = main4.Select(k => Capital(k.Name)).Append(L.T("Other key", "Інша клавіша")).ToArray();
        talkCard.Children.Add(new TextBlock { Text = L.T("Talk key", "Клавіша мікрофона"), Foreground = Look.Soft, Margin = new Thickness(0, 0, 0, 6) });
        talkCard.Children.Add(Chips("talk", names, current >= 0 ? 4 : main4.FindIndex(k => k.Id == settings.Hotkey), i =>
        {
            if (i < 4) { fPick.Visibility = Visibility.Collapsed; PickTalk(main4[i]); }
            else { fPick.Visibility = Visibility.Visible; PickTalk(fkeys[Math.Max(0, fPick.SelectedIndex)]); }
        }));
        talkCard.Children.Add(fPick);
        talkCard.Children.Add(Chips("voicemode", new[] { L.T("Toggle (press once)", "Перемикач (1 натиск)"), L.T("Hold key to talk", "Утримувати") }, settings.VoiceMode == "hold" ? 1 : 0, i =>
        {
            settings.VoiceMode = i == 1 ? "hold" : "toggle";
            main.Save();
        }));
        talkCard.Children.Add(new TextBlock { Text = L.T("Wake-on-Word (\"Hey Jarvis\" / \"Джарвіс\")", "Активація за словом («Hey Jarvis» / «Джарвіс»)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        talkCard.Children.Add(Chips("wakeword", new[] { L.T("On (standby ready)", "Увімк. (режим очікування)"), L.T("Off (hotkey only)", "Вимк. (лише клавіша)") }, settings.WakeOnWord ? 0 : 1, i =>
        {
            settings.WakeOnWord = i == 0;
            main.Save();
        }));
        talkCard.Children.Add(wakePackStatus);
        wakePackBtn.Content = L.T("Install Low-CPU Wake Pack (TenVad + KWS, ~18 MB)", "Встановити легкий Wake Pack (TenVad + KWS, ~18 МБ)");
        wakePackBtn.Click += async (_, _) =>
        {
            wakePackBtn.IsEnabled = false;
            try
            {
                await SpeechSetup.InstallWakePackAsync(new Progress<string>(msg => Dispatcher.BeginInvoke(() => wakePackStatus.Text = msg)), CancellationToken.None);
                main.RestartOpenMicForNewModels();
            }
            catch (Exception ex) { wakePackStatus.Text = ex.Message; }
            finally { Refresh(); }
        };
        talkCard.Children.Add(wakePackBtn);
        talkCard.Children.Add(new TextBlock { Text = L.T("Directive console shortcut", "Гаряча клавіша консолі команд"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var combos = Desktop.TypeCombos.ToList();
        talkCard.Children.Add(Chips("typed", combos.Select(c => c.Name).ToArray(), combos.FindIndex(c => c.Id == settings.TypeHotkey), i =>
        {
            settings.TypeHotkey = combos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(typed);
        talkCard.Children.Add(new TextBlock { Text = L.T("Mute other apps shortcut (keeps JARVIS audible)", "Приглушити інші програми (JARVIS чутно)"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var muteCombos = Desktop.MuteOthersCombos.ToList();
        talkCard.Children.Add(Chips("mute-others", muteCombos.Select(c => c.Name).ToArray(), Math.Max(0, muteCombos.FindIndex(c => c.Id == settings.MuteOthersHotkey)), i =>
        {
            settings.MuteOthersHotkey = muteCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(muteComboText);
        talkCard.Children.Add(new TextBlock { Text = L.T("Stop / silence response shortcut", "Зупинити / замовкнути JARVIS"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var stopCombos = Desktop.StopCombos.ToList();
        talkCard.Children.Add(Chips("stop-response", stopCombos.Select(c => c.Name).ToArray(), Math.Max(0, stopCombos.FindIndex(c => c.Id == settings.StopHotkey)), i =>
        {
            settings.StopHotkey = stopCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(stopComboText);
        talkCard.Children.Add(new TextBlock { Text = L.T("Snip & Ask visual lasso shortcut", "Гаряча клавіша «Виділити й запитати»"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var snipCombos = Desktop.SnipCombos.ToList();
        talkCard.Children.Add(Chips("snip-lasso", snipCombos.Select(c => c.Name).ToArray(), Math.Max(0, snipCombos.FindIndex(c => c.Id == settings.SnipHotkey)), i =>
        {
            settings.SnipHotkey = snipCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(snipComboText);
        talkCard.Children.Add(new TextBlock { Text = L.T("Stark Radial Command Wheel shortcut", "Радіальне меню JARVIS"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var radialCombos = Desktop.RadialCombos.ToList();
        talkCard.Children.Add(Chips("radial-wheel", radialCombos.Select(c => c.Name).ToArray(), Math.Max(0, radialCombos.FindIndex(c => c.Id == settings.RadialHotkey)), i =>
        {
            settings.RadialHotkey = radialCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(radialComboText);
        talkCard.Children.Add(new TextBlock { Text = L.T("Stark Spatial Lab shortcut", "Клавіша просторового HUD"), Foreground = Look.Soft, Margin = new Thickness(0, 10, 0, 6) });
        var spatialCombos = Desktop.SpatialCombos.ToList();
        talkCard.Children.Add(Chips("spatial-lab", spatialCombos.Select(c => c.Name).ToArray(), Math.Max(0, spatialCombos.FindIndex(c => c.Id == settings.SpatialHotkey)), i =>
        {
            settings.SpatialHotkey = spatialCombos[i].Id;
            main.Save();
        }));
        talkCard.Children.Add(spatialComboText);
        pageInput.Children.Add(talkCard.Parent as UIElement);

        return pageInput;
    }

    public void RefreshMics() => RefreshMic();

    private void RefreshMic()
    {
        List<MicDevice> devices = new();
        try { devices = main.MicDevices(); } catch (Exception ex) { Log("mic list", ex); }
        var count = devices.Count;
        cachedMicCount = count;
        fillingMics = true;
        try
        {
            micPick.Items.Clear();
            micPick.Items.Add(new ComboBoxItem { Content = L.T("Windows default (auto-switches headphones)", "Системний за замовчуванням (авто-навушники)"), Tag = null });
            foreach (var d in devices) micPick.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Id });
            var saved = main.Settings.MicDevice;
            var at = saved is null ? 0 : micPick.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => i.Tag as string == saved);
            micPick.SelectedIndex = Math.Max(0, at);
        }
        finally { fillingMics = false; }
        micPick.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        mic.Text = L.MicCount(count);
        mic.Foreground = count == 0 ? Look.Warn : Look.Good;
    }

    private void RefreshVoicePage()
    {
        // Kokoro-82M status
        var elHasKey = main.Secrets.HasElevenLabsKey();
        elevenKeyStatus.Text = elHasKey
            ? L.T($"ElevenLabs key saved in DPAPI · voice: {main.Settings.ElevenLabsVoiceName} ({main.Settings.ElevenLabsModel})", $"Ключ ElevenLabs збережено в DPAPI · голос: {main.Settings.ElevenLabsVoiceName}")
            : L.T("No ElevenLabs key saved (100% optional).", "Ключ ElevenLabs не збережено (100% опційно).");
        elevenKeyStatus.Foreground = elHasKey ? Look.Good : Look.Soft;

        var kokoroReady = SpeechSetup.KokoroInstalled;
        var kokoroTag = PiperTts.KokoroV1Installed ? "v1.0 Multi-Lang (53 voices)" : "v0.19 (piper-phonemize)";
        kokoroStatus.Text = kokoroReady
            ? L.T($"Kokoro-82M {kokoroTag} installed · voice: {main.Settings.KokoroVoice}", $"Kokoro-82M {kokoroTag} · голос: {main.Settings.KokoroVoice}")
            : L.T("Kokoro-82M not installed yet (~126 MB offline v1.0 INT8 pack).", "Kokoro-82M ще не встановлено (~126 МБ v1.0 INT8).");
        kokoroStatus.Foreground = kokoroReady ? Look.Good : Look.Soft;
        kokoroInstallBtn.Visibility = PiperTts.KokoroV1Installed ? Visibility.Collapsed : Visibility.Visible;
        kokoroInstallBtn.IsEnabled = !SpeechSetup.AuxBusy;

        // Supertonic 3, Pocket Clone & GTCRN Denoiser status
        var supReady = SpeechSetup.SupertonicInstalled;
        supertonicStatus.Text = supReady
            ? L.T($"Supertonic 3 ready · voice #{main.Settings.SupertonicVoice} · {main.Settings.SupertonicSteps} steps · {main.Settings.SpeechSpeed:0.00}×",
                  $"Supertonic 3 готовий · голос #{main.Settings.SupertonicVoice} · {main.Settings.SupertonicSteps} кроків · {main.Settings.SpeechSpeed:0.00}×")
            : L.T("Not installed (~123 MB INT8 EN+UA flow-matching pack).", "Не встановлено (~123 МБ INT8 EN+UA).");
        supertonicStatus.Foreground = supReady ? Look.Good : Look.Soft;
        supertonicInstallBtn.Visibility = supReady ? Visibility.Collapsed : Visibility.Visible;
        supertonicInstallBtn.IsEnabled = !SpeechSetup.AuxBusy;

        var pocketReady = SpeechSetup.PocketInstalled;
        pocketStatus.Text = pocketReady
            ? L.T("Pocket TTS ready (CPU zero-shot voice cloning active).", "Pocket TTS готовий (локальне клонування голосу).")
            : L.T("Not installed (~94 MB INT8 zero-shot cloning pack).", "Не встановлено (~94 МБ INT8 клонування).");
        pocketStatus.Foreground = pocketReady ? Look.Good : Look.Soft;
        pocketInstallBtn.Visibility = pocketReady ? Visibility.Collapsed : Visibility.Visible;
        pocketInstallBtn.IsEnabled = !SpeechSetup.AuxBusy;
        if (!pocketRecordBusy)
        {
            var refWav = main.Settings.PocketRefWav;
            pocketRefLabel.Text = !string.IsNullOrWhiteSpace(refWav)
                ? L.T($"Reference clip: {System.IO.Path.GetFileName(refWav)}", $"Зразок голосу: {System.IO.Path.GetFileName(refWav)}")
                : L.T("Reference clip: bundled default (bria.wav)", "Зразок голосу: стандартний (bria.wav)");
            pocketRefLabel.Foreground = Look.Soft;
        }

        var denoiseReady = SpeechSetup.DenoiserInstalled;
        denoiserStatus.Text = denoiseReady
            ? L.T("GTCRN denoiser installed (535 KB).", "GTCRN шумозаглушення встановлено (535 КБ).")
            : L.T("GTCRN denoiser not installed yet (optional 535 KB ONNX).", "GTCRN ще не встановлено (опційно 535 КБ).");
        denoiserStatus.Foreground = denoiseReady ? Look.Good : Look.Soft;
        denoiserInstallBtn.Visibility = denoiseReady ? Visibility.Collapsed : Visibility.Visible;
        denoiserInstallBtn.IsEnabled = !SpeechSetup.AuxBusy;

        // Owner Voice Lock status & 3-sample pills
        var spkInstalled = SpeechSetup.SpeakerModelInstalled;
        var enrolledCount = main.Biometrics?.EnrolledSampleCount ?? 0;
        var profileCount = main.Biometrics?.ProfileNames.Count ?? 0;
        voiceLockModelStatus.Text = !spkInstalled
            ? L.T("Speaker model not installed (~26 MB 3D-Speaker ONNX).", "Модель голосу не встановлено (~26 МБ 3D-Speaker ONNX).")
            : enrolledCount > 0
                ? L.T($"Speaker model ready · {enrolledCount} sample(s) enrolled across {Math.Max(1, profileCount)} profile(s) · threshold {main.Settings.VoiceLockThreshold:0.00}",
                      $"Модель готова · записано зразків: {enrolledCount} (профілів: {Math.Max(1, profileCount)}) · поріг {main.Settings.VoiceLockThreshold:0.00}")
                : L.T("Speaker model installed · record 3 samples below to enroll your voice.", "Модель встановлено · запишіть 3 зразки нижче.");
        voiceLockModelStatus.Foreground = spkInstalled && enrolledCount >= 3 ? Look.Good : spkInstalled ? Look.Accent : Look.Warn;
        voiceLockDownloadBtn.Visibility = spkInstalled ? Visibility.Collapsed : Visibility.Visible;
        voiceLockDownloadBtn.IsEnabled = !SpeechSetup.AuxBusy;
        voiceLockEnrollBtn.IsEnabled = spkInstalled && !voiceEnrollBusy;
        voiceLockEnrollBtn.Content = enrolledCount >= 3
            ? L.T("Add Extra Voice Sample (3s)", "Додати ще зразок (3с)")
            : L.T($"Enroll My Voice — Sample {Math.Min(3, enrolledCount + 1)}/3 (3s)", $"Записати голос — Зразок {Math.Min(3, enrolledCount + 1)}/3 (3с)");
        voiceLockClearBtn.IsEnabled = enrolledCount > 0 && !voiceEnrollBusy;

        for (int i = 0; i < 3; i++)
        {
            bool done = enrolledCount > i;
            voiceSamplePills[i].BorderBrush = done ? Look.Good : Look.Line;
            voiceSamplePills[i].Background = new SolidColorBrush(done ? Color.FromArgb(0x36, 0x2C, 0xE5, 0x9B) : Color.FromArgb(0x55, 0x05, 0x0D, 0x1A));
            voiceSampleLabels[i].Foreground = done ? Look.Good : Look.Soft;
            voiceSampleLabels[i].Text = done
                ? L.T($"✓ Sample {i + 1}", $"✓ Зразок {i + 1}")
                : L.T($"○ Sample {i + 1}", $"○ Зразок {i + 1}");
        }

        // Piper & Wake Pack status
        var piperReady = SpeechSetup.PiperPackInstalled;
        piperStatus.Text = piperReady
            ? L.T("Piper offline voices: Installed (EN-GB Alan + UA Lada)", "Офлайн-голоси Piper: встановлено (EN-GB Alan + UA Lada)")
            : L.T("Piper offline voices: Not installed (optional ~93 MB fallback)", "Офлайн-голоси Piper: не встановлено (опційно ~93 МБ)");
        piperStatus.Foreground = piperReady ? Look.Good : Look.Soft;
        piperInstallBtn.Visibility = piperReady ? Visibility.Collapsed : Visibility.Visible;
        piperInstallBtn.IsEnabled = !SpeechSetup.AuxBusy;

        var wakeReady = SpeechSetup.WakePackInstalled;
        wakePackStatus.Text = wakeReady
            ? L.T("Wake Pack: Installed (TenVad + KWS ultra-low-CPU standby active)", "Wake Pack: встановлено (низьке навантаження на ЦП)")
            : L.T("Wake Pack: Not installed (optional ~18 MB for ~95% lower standby CPU)", "Wake Pack: не встановлено (опційно ~18 МБ)");
        wakePackStatus.Foreground = wakeReady ? Look.Good : Look.Soft;
        wakePackBtn.Visibility = wakeReady ? Visibility.Collapsed : Visibility.Visible;
        wakePackBtn.IsEnabled = !SpeechSetup.AuxBusy;

        // Audio focus, calls, media
        muteOthersBtn.Content = main.MutingOthers
            ? L.T("Unmute other apps", "Повернути звук іншим програмам")
            : L.T("Mute other apps (keep JARVIS)", "Приглушити інші програми (JARVIS чутно)");
        muteOthersStatus.Text = main.ManualMuteOthers
            ? L.T("Audio focus: Manual mute ON (other PC apps muted, JARVIS audible)", "Аудіофокус: ручний режим (інші приглушено)")
            : main.MutingOthers
                ? L.T("Audio focus: Auto-muted for voice session (JARVIS audible)", "Аудіофокус: авто-приглушення під час голосу")
                : L.T("Audio focus: Normal (all apps audible)", "Аудіофокус: звичайний (усі програми чутно)");
        muteOthersStatus.Foreground = main.MutingOthers ? Look.Accent : Look.Soft;

        if (main.ActiveCallApp is { } callApp)
        {
            mediaPill.Text = L.T($"Call/mic active ({callApp}) — wake-word only", $"Активний дзвінок ({callApp}) — лише «Джарвіс»");
            mediaPill.Foreground = Look.Warn;
        }
        else
        {
            mediaPill.Text = main.MediaDetected
                ? L.T("Speaker monitor: Active media/audio detected", "Монітор звуку: виявлено медіа/аудіо")
                : L.T("Speaker monitor: Quiet (normal conversation mode)", "Монітор звуку: тиша");
            mediaPill.Foreground = main.MediaDetected ? Look.Warn : Look.Soft;
        }

        // Meeting & Subtitles
        var meetOn = main.AudioHub?.MeetingActive == true;
        var subsOn = main.AudioHub?.SubtitlesActive == true;
        meetingToggleBtn.Content = meetOn ? L.T("Stop Meeting Notes", "Зупинити запис зустрічі") : L.T("Start Meeting Notes", "Почати запис зустрічі");
        meetingToggleBtn.BorderBrush = meetOn ? Look.Warn : Look.Accent;
        subtitlesToggleBtn.Content = subsOn ? L.T("Hide Live Subtitles", "Сховати субтитри") : L.T("Show Live Subtitles", "Показати субтитри");
        subtitlesToggleBtn.BorderBrush = subsOn ? Look.Good : Look.Line;
        meetingStatusText.Text = L.T(
            $"Meeting: {(meetOn ? "RECORDING" : "idle")} ({main.AudioHub?.Session.Count ?? 0} segments) · Subtitles: {(subsOn ? "ON" : "off")} ({main.Settings.SubtitleTranslate})",
            $"Зустріч: {(meetOn ? "ЗАПИС" : "очікування")} ({main.AudioHub?.Session.Count ?? 0} сегм.) · Субтитри: {(subsOn ? "УВІМК." : "вимк.")} ({main.Settings.SubtitleTranslate})");

        // Hotkeys readout
        typed.Text = main.TypeComboText;
        muteComboText.Text = main.MuteOthersComboText;
        stopComboText.Text = main.StopComboText;
        snipComboText.Text = main.SnipComboText;
        radialComboText.Text = main.RadialComboText;
        spatialComboText.Text = main.SpatialComboText;
    }
}
