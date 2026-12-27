namespace JARVIS.Core;

/// <summary>
/// Complete zero-dependency English / Ukrainian bilingual catalog for J.A.R.V.I.S v3.0/v4.0 surfaces:
/// Radial Wheel, Spotlight AskBox, System Tray, HUD Mission Progress / Undo Toast / BG Approval Queue,
/// QR Pairing, Stark Intercom, Kokoro-82M British Butler, Owner Voice Lock, Semantic Brain,
/// Pre-Flight Health Deck, and Settings Search.
/// </summary>
public static class Localization
{
    private static volatile string currentLang = "en";

    public static string Lang
    {
        get => currentLang;
        set => currentLang = string.Equals(value, "uk", StringComparison.OrdinalIgnoreCase) ? "uk" : "en";
    }

    public static bool IsUk => string.Equals(currentLang, "uk", StringComparison.OrdinalIgnoreCase);

    public static string Pick(string en, string uk) => IsUk ? uk : en;

    public static string Pick(string lang, string en, string uk) =>
        string.Equals(lang, "uk", StringComparison.OrdinalIgnoreCase) ? uk : en;

    public static string T(string key) => T(key, currentLang);

    public static string T(string key, string lang)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        if (Catalog.TryGetValue(key, out var pair))
            return string.Equals(lang, "uk", StringComparison.OrdinalIgnoreCase) ? pair.Uk : pair.En;
        return key;
    }

    public static IReadOnlyDictionary<string, (string En, string Uk)> Entries => Catalog;

    private static readonly Dictionary<string, (string En, string Uk)> Catalog = new(StringComparer.OrdinalIgnoreCase)
    {
        // Radial Command Wheel
        ["radial.title"] = ("COMMAND WHEEL", "КОЛЕСО КОМАНД"),
        ["radial.snip"] = ("Snip & Ask", "Сніп і запит"),
        ["radial.translate"] = ("Translate Screen", "Перекласти екран"),
        ["radial.ask"] = ("Voice / Ask", "Голос / Запит"),
        ["radial.undo"] = ("Undo Last", "Скасувати дію"),
        ["radial.subtitles"] = ("Live Subtitles", "Живі субтитри"),
        ["radial.meeting"] = ("Meeting Notes", "Нотатки зустрічі"),
        ["radial.browser"] = ("JARVIS Browser", "Браузер JARVIS"),
        ["radial.timeline"] = ("Activity Timeline", "Хронологія екрана"),
        ["radial.workflow"] = ("Record Workflow", "Запис сценарію"),
        ["radial.mute_others"] = ("Mute Others", "Тиша інших програм"),
        ["radial.clipboard"] = ("Clipboard Ring", "Буфер обміну"),
        ["radial.ocr"] = ("Copy Screen OCR", "Копіювати текст OCR"),

        // Spotlight AskBox
        ["ask.placeholder"] = ("Ask J.A.R.V.I.S anything, or type / for commands...", "Запитайте J.A.R.V.I.S або введіть / для команд..."),
        ["ask.send"] = ("Send", "Надіслати"),
        ["ask.attach_image"] = ("Image attached", "Зображення прикріплено"),
        ["ask.slash_hint"] = ("Slash commands", "Швидкі команди"),
        ["ask.slash_snip"] = ("Snip & Ask region", "Виділити область і запитати"),
        ["ask.slash_translate"] = ("Translate active screen", "Перекласти активний екран"),
        ["ask.slash_undo"] = ("Undo last JARVIS action", "Скасувати останню дію JARVIS"),
        ["ask.slash_meeting"] = ("Start or stop meeting notes", "Почати або зупинити зустріч"),
        ["ask.slash_subtitles"] = ("Toggle live subtitles", "Перемкнути живі субтитри"),
        ["ask.slash_browser"] = ("Show or hide autonomous browser", "Показати або сховати браузер"),
        ["ask.slash_bg"] = ("Run task in background lane", "Запустити задачу у фоні"),
        ["ask.slash_wf"] = ("Run saved workflow", "Запустити збережений сценарій"),
        ["ask.slash_mute"] = ("Toggle mute other apps", "Приглушити інші програми"),
        ["ask.slash_settings"] = ("Jump to settings tab", "Перейти до налаштувань"),

        // System Tray
        ["tray.snip"] = ("Snip & Ask", "Сніп і запит"),
        ["tray.radial"] = ("Radial Command Wheel", "Радіальне меню команд"),
        ["tray.translate"] = ("Translate Screen", "Перекласти екран"),
        ["tray.subtitles"] = ("Toggle Live Subtitles", "Перемкнути живі субтитри"),
        ["tray.meeting_start"] = ("Start Meeting Notes", "Почати нотатки зустрічі"),
        ["tray.meeting_stop"] = ("Stop Meeting Notes", "Зупинити нотатки зустрічі"),
        ["tray.browser_show"] = ("Show Autonomous Browser", "Показати автономний браузер"),
        ["tray.browser_hide"] = ("Hide Autonomous Browser", "Сховати автономний браузер"),
        ["tray.undo"] = ("Undo Last JARVIS Action", "Скасувати останню дію JARVIS"),
        ["tray.settings"] = ("Open Settings", "Відкрити налаштування"),
        ["tray.quit"] = ("Quit J.A.R.V.I.S", "Вийти з J.A.R.V.I.S"),

        // HUD Progress, Undo Toast & Non-Blocking BG Approval Queue
        ["hud.copy"] = ("Copy", "Копіювати"),
        ["hud.copied"] = ("Copied", "Скопійовано"),
        ["hud.bg_badge"] = ("BG", "ФОН"),
        ["hud.undo_btn"] = ("Undo", "Скасувати"),
        ["hud.undo_done"] = ("Reverted last JARVIS action.", "Останню дію JARVIS скасовано."),
        ["hud.confirm_approve"] = ("Approve (Y)", "Дозволити (Y)"),
        ["hud.confirm_deny"] = ("Deny (N)", "Відхилити (N)"),
        ["hud.bg_approval_title"] = ("BACKGROUND APPROVAL", "ПІДТВЕРДЖЕННЯ У ФОНІ"),
        ["hud.stop_hint"] = ("to stop", "щоб зупинити"),

        // Subtitles Overlay
        ["sub.title"] = ("LIVE SUBTITLES", "ЖИВІ СУБТИТРИ"),
        ["sub.listening"] = ("Listening for speech...", "Очікування мовлення..."),
        ["sub.click_through_on"] = ("Click-through locked", "Крізь-клік увімкнено"),
        ["sub.click_through_off"] = ("Interactive overlay", "Інтерактивний режим"),
        ["sub.unlock"] = ("Unlock", "Розблокувати"),

        // Snip Overlay
        ["snip.ocr_empty"] = ("No readable text detected in selection.", "У виділеній області текст не знайдено."),
        ["snip.ocr_copied"] = ("Copied text from selection.", "Текст із виділеної області скопійовано."),

        // QR Pairing & Stark Intercom
        ["remote.qr_title"] = ("Phone QR Pairing", "QR-підключення телефону"),
        ["remote.qr_hint"] = ("Scan with phone camera for instant 1-tap pairing.", "Скануйте камерою телефону для миттєвого підключення."),
        ["remote.new_pin"] = ("New PIN", "Новий PIN"),
        ["remote.pin_expires"] = ("PIN expires in", "PIN дійсний ще"),
        ["remote.intercom_title"] = ("Stark Intercom (Tailscale HTTPS)", "Stark Intercom (Tailscale HTTPS)"),
        ["remote.intercom_desc"] = ("Enables 2-way live phone voice calls over HTTPS WebSocket via Tailscale Serve.", "Увімкнює двосторонні голосові дзвінки з телефону через HTTPS WebSocket (Tailscale Serve)."),
        ["remote.intercom_missing_ts"] = ("Tailscale CLI not found on this PC.", "Tailscale CLI не знайдено на цьому ПК."),
        ["remote.intercom_active"] = ("Tailscale HTTPS active", "Tailscale HTTPS активний"),
        ["remote.intercom_off"] = ("Tailscale HTTPS off (LAN HTTP only)", "Tailscale HTTPS вимкнено (лише LAN HTTP)"),

        // Kokoro-82M British Butler TTS
        ["voice.kokoro_title"] = ("Kokoro-82M British Butler (Offline)", "Kokoro-82M Британський дворецький (Офлайн)"),
        ["voice.kokoro_desc"] = ("Ultra-fast local INT8 neural voice with zero cloud latency.", "Надшвидкий локальний INT8 нейроголос без хмарних затримок."),
        ["voice.kokoro_download"] = ("Download Kokoro-82M Pack", "Завантажити пакет Kokoro-82M"),
        ["voice.kokoro_ready"] = ("Kokoro-82M installed and ready", "Kokoro-82M встановлено та готово"),
        ["voice.kokoro_voice"] = ("Kokoro Voice", "Голос Kokoro"),

        // Owner Voice Lock (Voiceprint Biometrics)
        ["voice.lock_title"] = ("Owner Voice Lock (Voiceprint)", "Голосовий замок власника (Біометрія)"),
        ["voice.lock_desc"] = ("Verifies your speaker embedding locally before running spoken commands.", "Локально перевіряє ваш голосовий відбиток перед виконанням команд."),
        ["voice.lock_download"] = ("Download Speaker Model", "Завантажити модель голосу"),
        ["voice.lock_enroll"] = ("Enroll My Voice (3 samples)", "Записати мій голос (3 зразки)"),
        ["voice.lock_clear"] = ("Clear Voiceprint", "Очистити відбиток"),
        ["voice.lock_enrolled"] = ("Voiceprint enrolled", "Голосовий відбиток збережено"),
        ["voice.lock_not_enrolled"] = ("Not enrolled yet", "Ще не налаштовано"),
        ["voice.lock_threshold"] = ("Match threshold", "Поріг збігу"),

        // Local Bilingual Semantic Brain
        ["brain.semantic_title"] = ("Local Bilingual Semantic Brain", "Локальний двомовний семантичний мозок"),
        ["brain.semantic_desc"] = ("Offline EN↔UA embeddings (multilingual-e5-small INT8) for memory, timeline & PC knowledge.", "Офлайн EN↔UA ембединги (multilingual-e5-small INT8) для пам'яті, хронології та бази знань."),
        ["brain.semantic_download"] = ("Download Semantic Model", "Завантажити семантичну модель"),
        ["brain.semantic_ready"] = ("Semantic Brain active", "Семантичний мозок активний"),
        ["brain.semantic_missing"] = ("Model not downloaded yet", "Модель ще не завантажено"),
        ["brain.semantic_verify"] = ("Verify Engine", "Перевірити рушій"),

        // Pre-Flight Health Deck
        ["health.title"] = ("PRE-FLIGHT HEALTH DECK", "ПЕРЕДПОЛІТНА ДІАГНОСТИКА"),
        ["health.ai_core"] = ("AI Core Auth", "Авторизація AI"),
        ["health.stt"] = ("Parakeet v3 STT", "Розпізнавання Parakeet v3"),
        ["health.mic"] = ("Live Mic VU", "Рівень мікрофона"),
        ["health.hotkeys"] = ("Global Hotkeys", "Гарячі клавіші"),
        ["health.webview2"] = ("WebView2 Runtime", "Середовище WebView2"),
        ["health.wake_pack"] = ("Wake Pack", "Пакет активації"),
        ["health.ok"] = ("OK", "ОК"),
        ["health.warn"] = ("CHECK", "ПЕРЕВІРТЕ"),
        ["health.fix"] = ("Fix", "Виправити"),

        // Settings Search & Orphaned Controls
        ["settings.search_placeholder"] = ("Search settings... (Ctrl+F)", "Пошук налаштувань... (Ctrl+F)"),
        ["settings.search_empty"] = ("No matching settings found.", "Відповідних налаштувань не знайдено."),
        ["settings.widget_telemetry"] = ("Show CPU / RAM / Battery bar in HUD widget", "Показувати CPU / RAM / Батарею у HUD-віджеті"),
        ["settings.remote_port"] = ("Companion server port", "Порт сервера компаньйона"),
        ["settings.live_idle_timeout"] = ("Live session idle timeout (sec)", "Тайм-аут простою Live-сесії (сек)"),
    };
}
