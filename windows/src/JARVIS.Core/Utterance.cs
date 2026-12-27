using System.Text.RegularExpressions;

namespace JARVIS.Core;

/// <summary>
/// Unwraps conversational speech padding around a command (adapted from Hover's utterance.rs)
/// and recognizes canonical instant system commands (mute, volume, media, dark/light mode).
/// </summary>
public static class Utterance
{
    private static readonly Regex LeadRx = new(
        @"(?i)^(?:(?:okay|ok|great|alright|all right|cool|nice|perfect|awesome|thanks|thank you|now(?!\s+playing\b)|so|and|well|hey|yo|um+|uh+|er+|yeah|yes|yep|sure|jarvis|j\.a\.r\.v\.i\.s\.?|osmodive|osmo dive|dive|please|kindly|can you|could you|would you|will you|i want you to|i need you to|i'd like you to|i would like you to|go ahead and|let's|just|окей|ок|добре|гаразд|чудово|дякую|ей|привіт|слухай|джарвіс|джарвісе|джарвис|будь ласка|чи можеш|можеш|давай|просто|ну)\b[\s,.!]*)+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TailRx = new(
        @"(?i)(?:[\s,]+(?:please|for me|right now|now|real quick|thanks|thank you|if you can|okay|ok|(?<!\b(?:undo|revert)\s+)jarvis|будь ласка|зараз|дякую|окей|ок|джарвіс|джарвісе))*[\s.!?]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private const string Sound = @"(?:the |my )?(?:volume|sound|audio)";
    private const string Bright = @"(?:the |my )?(?:screen |display |monitor )?brightness";
    private const string Bit = @"(?: (?:a )?(?:bit|little|little bit|touch|notch|tad))?";

    private static readonly (Regex Pattern, string Command)[] SystemRules =
    {
        (Rx(@"^(?:what(?:'s| is) the time|what time is it|current time|tell me the time|time now|котра година|скільки зараз часу|який зараз час|який час)$"), "time"),
        (Rx(@"^(?:what(?:'s| is) the date|what date is it|what day is it|today'?s date|яке сьогодні число|яка сьогодні дата|який сьогодні день|дата)$"), "date"),
        (Rx(@"^(?:clear (?:the )?(?:drawings?|highlights?|screen|annotations?)|remove (?:the )?(?:drawings?|highlights?|annotations?)|прибери (?:підсвітку|малюнки|позначки)|очисти екран)$"), "clear annotations"),
        (Rx(@"^(?:stop watching|end watch(?: mode)?|turn off watch(?: mode)?|watch(?: mode)? off|припини стежити|зупини спостереження|не стеж|вимкни спостереження)$"), "watch stop"),
        (Rx(@"^(?:switch to ukrainian|speak ukrainian|ukrainian language|use ukrainian|перейди на українську|говори українською|українська мова|ввімкни українську|увімкни українську)$"), "lang uk"),
        (Rx(@"^(?:switch to english|speak english|english language|use english|перейди на англійську|говори англійською|англійська мова|ввімкни англійську|увімкни англійську)$"), "lang en"),
        (Rx(@"^(?:auto language|both languages|bilingual mode|автоматична мова|обидві мови)$"), "lang auto"),
        (Rx(@"^(?:ukrainian interface|switch interface to ukrainian|український інтерфейс|перемкни інтерфейс на українську)$"), "ui lang uk"),
        (Rx(@"^(?:english interface|switch interface to english|англійський інтерфейс|перемкни інтерфейс на англійську)$"), "ui lang en"),
        (Rx(@"^(?:mute (?:all )?(?:other|background) apps|mute others|(?:приглуши|вимкни) (?:інші|фонові) програми|вимкни звук в інших програмах)$"), "mute others"),
        (Rx(@"^(?:unmute (?:all )?(?:other|background) apps|unmute others|(?:поверни|увімкни|ввімкни) (?:інші|фонові) програми|поверни звук інших програм)$"), "unmute others"),
        (Rx(@"^(?:mute(?: (?:the |my )?(?:volume|sound|audio|pc|computer|speakers?))?|вимкни звук|без звуку|приглуши звук)$"), "mute"),
        (Rx(@"^(?:unmute(?: (?:the |my )?(?:volume|sound|audio|pc|computer|speakers?))?|увімкни звук|ввімкни звук|поверни звук)$"), "unmute"),
        (Rx($@"^(?:(?:turn|crank|bring) {Sound} up|(?:turn|crank) up {Sound}|(?:raise|increase) {Sound}|volume up|louder|make it louder){Bit}$|^(?:гучніше|зроби гучніше|додай гучності)(?: трохи)?$"), "volume up"),
        (Rx($@"^(?:(?:turn|bring) {Sound} down|turn down {Sound}|(?:lower|decrease|reduce) {Sound}|volume down|quieter|make it quieter){Bit}$|^(?:тихіше|зроби тихіше|зменш гучність)(?: трохи)?$"), "volume down"),
        (Rx(@"^(?:what(?:'s| is)(?: currently| now)? playing|what (?:song|track|music) is(?: currently| now)? playing|now playing|current (?:song|track)|що(?: зараз)? грає|яка(?: зараз)? пісня(?: зараз)? грає|яка пісня|який(?: зараз)? трек(?: грає)?)$"), "media info"),
        (Rx(@"^(?:pause|resume)(?: (?:the )?(?:music|song|track|video|media|playback))?$|^play\s*/?\s*pause$|^(?:пауза|продовжити музику|постав на паузу)$"), "media play"),
        (Rx(@"^(?:next|skip)(?: (?:song|track|video))?$|^(?:наступний трек|наступна пісня|пропусти трек)$"), "media next"),
        (Rx(@"^(?:previous|last|prev) (?:song|track|video)$|^(?:попередній трек|попередня пісня)$"), "media previous"),
        (Rx($@"^(?:(?:turn|crank|bring) {Bright} up|(?:turn|crank) up {Bright}|(?:raise|increase) {Bright}|(?:screen )?brightness up|(?:make (?:the )?(?:screen|display|it) )?brighter|screen brighter){Bit}$|^(?:яскравіше|зроби яскравіше|(?:збільш|підвищ|додай) яскравість(?: екрана| екрану)?)(?: трохи)?$"), "brightness up"),
        (Rx($@"^(?:(?:turn|bring) {Bright} down|turn down {Bright}|(?:lower|decrease|reduce) {Bright}|(?:screen )?brightness down|(?:make (?:the )?(?:screen|display|it) )?dimmer|screen dimmer|dim (?:the )?(?:screen|display)){Bit}$|^(?:темніше|зроби темніше|(?:зменш|знизь|приглуши) яскравість(?: екрана| екрану)?)(?: трохи)?$"), "brightness down"),
        (Rx(@"^(?:(?:snap|tile|move)(?: (?:the |this )?window)?(?: to(?: the)?)? left|(?:перемісти |прикріпи )?вікно (?:ліворуч|вліво))$"), "tile left"),
        (Rx(@"^(?:(?:snap|tile|move)(?: (?:the |this )?window)?(?: to(?: the)?)? right|(?:перемісти |прикріпи )?вікно (?:праворуч|вправо))$"), "tile right"),
        (Rx(@"^(?:maximize(?: (?:the |this )?window)?|розгорни(?: це)? вікно)$"), "tile max"),
        (Rx(@"^(?:minimize(?: (?:the |this )?window)?|згорни(?: це)? вікно)$"), "tile min"),
        (Rx(@"^(?:battery(?: (?:level|status|percentage|life))?|how much battery(?: is left| do i have)?|check(?: the| my)? battery|system (?:status|info)|ram(?: usage)?|memory usage|cpu(?: usage)?|disk(?: space| usage| free)?|батарея|рівень (?:заряду|батареї)|скільки (?:заряду|батареї)|заряд батареї|стан системи|використання пам'яті|оперативна пам'ять|завантаження процесора|вільне місце на диску)$"), "sysinfo"),
        (Rx(@"^(?:what(?:'s| is) in (?:my |the )?clipboard|read(?: my| the)? clipboard|show(?: my| the)? clipboard|що в буфері(?: обміну)?|прочитай буфер(?: обміну)?)$"), "clipboard"),
        (Rx(@"^(?:repeat(?: (?:that|the last answer|last answer|what you said))?|say that again|what did you say|повтори(?: останню відповідь| відповідь| це)?|що ти сказав)$"), "repeat answer"),
        (Rx(@"^(?:copy(?: (?:that|the))?(?: last)? answer|copy what you said|скопіюй(?: останню)? відповідь)$"), "copy answer"),
        (Rx(@"^(?:show(?: the| my)?(?: status| hud)? widgets?|open(?: the)?(?: status| hud)? widgets?|(?:покажи|увімкни|ввімкни)(?: статус| hud)? віджет(?:и)?)$"), "widget show"),
        (Rx(@"^(?:hide(?: the| my)?(?: status| hud)? widgets?|close(?: the)?(?: status| hud)? widgets?|(?:сховай|прибери|вимкни)(?: статус| hud)? віджет(?:и)?)$"), "widget hide"),
        (Rx(@"^(?:(?:read|check|show|what are)(?: my| the)?(?: latest| recent| new| unread)? notifications?|what notifications did i get|які(?: нові| останні)? сповіщення|прочитай(?: останні| нові)? сповіщення)$"), "live notifications"),
        (Rx(@"^(?:dark mode(?: on)?|(?:enable|turn on|switch to|use|go to) (?:the )?dark mode|темна тема|(?:увімкни|ввімкни) темну тему)$"), "dark mode on"),
        (Rx(@"^(?:light mode(?: on)?|dark mode off|(?:disable|turn off) (?:the )?dark mode|(?:enable|turn on|switch to|use|go to) (?:the )?light mode|світла тема|(?:увімкни|ввімкни) світлу тему)$"), "dark mode off"),
        (Rx(@"^toggle (?:the )?(?:dark mode|light mode|appearance|theme)$"), "toggle dark mode"),

        // v3.0 / v4.0 instant 0-LLM EN + Ukrainian feature commands (<20 ms, zero cloud call)
        (Rx(@"^(?:snip(?: (?:the |my )?screen| and ask| & ask| region| area)?|screen snip|take a snip|зроби сніп|сніп(?: екрана| екрану)?|виріж екран|виділи область)$"), "snip"),
        (Rx(@"^(?:(?:open |show )?(?:the )?(?:radial(?: (?:menu|wheel))?|command wheel)|(?:відкрий |покажи )?(?:радіальне меню|колесо команд))$"), "radial"),
        (Rx(@"^(?:translate (?:this |the )?(?:screen|window|page)|translate this|переклади (?:цей )?(?:екран|вікно)|переклади це)$"), "translate_screen"),
        (Rx(@"^(?:(?:turn on|enable|show|start) (?:the )?(?:live )?subtitles|(?:live )?subtitles on|(?:увімкни|ввімкни|покажи) (?:живі )?субтитри)$"), "subtitles_on"),
        (Rx(@"^(?:(?:turn off|disable|hide|stop) (?:the )?(?:live )?subtitles|(?:live )?subtitles off|(?:вимкни|сховай|прибери) (?:живі )?субтитри)$"), "subtitles_off"),
        (Rx(@"^(?:(?:toggle )?(?:live )?subtitles|(?:перемкни )?(?:живі )?субтитри)$"), "subtitles_toggle"),
        (Rx(@"^(?:(?:start|begin|record) (?:a |the )?meeting(?: notes)?|start recording (?:the )?meeting|(?:почни|розпочни|запиши|записуй) (?:мітинг|зустріч|нотатки зустрічі))$"), "meeting_start"),
        (Rx(@"^(?:(?:stop|end|finish) (?:the )?meeting(?: notes)?|stop recording (?:the )?meeting|(?:зупини|заверши) (?:мітинг|зустріч|запис зустрічі|нотатки зустрічі))$"), "meeting_stop"),
        (Rx(@"^(?:(?:export|save) (?:the )?meeting(?: notes)?|(?:експорт|експортуй|збережи) (?:мітингу|мітинг|зустрічі|зустріч|нотатки зустрічі))$"), "meeting_export"),
        (Rx(@"^(?:toggle (?:the )?meeting(?: notes)?|перемкни (?:мітинг|зустріч))$"), "meeting_toggle"),
        (Rx(@"^(?:undo (?:last )?jarvis(?: action)?|revert (?:the )?(?:last )?(?:jarvis )?action|revert jarvis|(?:скасуй|відміни|відкоти) (?:останню )?(?:дію джарвіса|зміну))$"), "undo_jarvis"),
        (Rx(@"^(?:(?:show|open) (?:the )?(?:jarvis|autonomous|hidden) browser|(?:покажи|відкрий) (?:браузер джарвіса|автономний браузер))$"), "browser_show"),
        (Rx(@"^(?:(?:hide|close) (?:the )?(?:jarvis|autonomous|hidden) browser|(?:сховай|приховай|закрий) (?:браузер джарвіса|автономний браузер))$"), "browser_hide"),
        (Rx(@"^(?:(?:record|start recording) (?:a |the )?(?:workflow|macro)|watch me|watch what i do|learn my actions|(?:запиши|почни запис) (?:сценарій|сценарію)|запам'ятай мої дії|слідкуй за моїми діями)$"), "workflow_record"),
        (Rx(@"^(?:(?:stop|finish|end) (?:recording )?(?:the )?(?:workflow|macro)(?: recording)?|save (?:the )?workflow|done watching me|(?:зупини|заверши) (?:запис )?(?:сценарію|сценарій)|збережи сценарій)$"), "workflow_stop"),
    };

    private static readonly Regex VolumeLevel = Rx(@"^(?:(?:set|put|change|turn) )?(?:the |my )?(?:volume|sound)(?: (?:to|at))? ([0-9]{1,3})(?: ?%| percent)?$|^(?:(?:постав|зроби) )?(?:гучність|звук)(?: на)? ([0-9]{1,3})(?: ?%| відсотків)?$");

    private static readonly Regex BrightnessLevel = Rx(@"^(?:(?:set|put|change|turn) )?(?:the |my )?(?:screen |display |monitor )?brightness(?: (?:to|at))? ([0-9]{1,3})(?: ?%| percent)?$|^(?:(?:постав|зроби|встанови) )?яскравість(?: екрана| екрану| монітора| дисплея)?(?: на)? ([0-9]{1,3})(?: ?%| відсотків)?$");

    private static Regex Rx(string p) => new(p, RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Text after leading fillers and politeness. Never returns empty for non-empty input.</summary>
    public static string Lead(string text)
    {
        var t = text.Trim();
        var m = LeadRx.Match(t);
        return m.Success && m.Index == 0 && m.Length < t.Length ? t[m.Length..].TrimStart() : t;
    }

    /// <summary>Text before trailing politeness and punctuation.</summary>
    public static string Tail(string text)
    {
        var t = text.Trim();
        var m = TailRx.Match(t);
        return m.Success && m.Index > 0 ? t[..m.Index].TrimEnd() : t;
    }

    /// <summary>The core command with conversational wrapping removed from both ends.</summary>
    public static string Core(string text) => Tail(Lead(text));

    /// <summary>Returns a canonical instant system command, or null if not one.</summary>
    public static string? SystemCommand(string raw)
    {
        var low = Core(raw).Replace('’', '\'').ToLowerInvariant();
        if (low.Length == 0) return null;
        var level = VolumeLevel.Match(low);
        if (level.Success)
        {
            var numStr = level.Groups[1].Success ? level.Groups[1].Value : level.Groups[2].Value;
            if (int.TryParse(numStr, out var pct))
                return "volume " + Math.Clamp(pct, 0, 100);
        }
        var bright = BrightnessLevel.Match(low);
        if (bright.Success)
        {
            var numStr = bright.Groups[1].Success ? bright.Groups[1].Value : bright.Groups[2].Value;
            if (int.TryParse(numStr, out var pct))
                return "brightness " + Math.Clamp(pct, 0, 100);
        }
        foreach (var (pattern, command) in SystemRules)
            if (pattern.IsMatch(low)) return command;
        return null;
    }
}
