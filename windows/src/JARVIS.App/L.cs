using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// Instant English / Ukrainian UI localization helper.
/// Keeps every label, button, tab, tray item, and status toast bilingual with zero resource-file overhead,
/// backed by <see cref="Localization"/> so Core and App always stay in sync.
/// </summary>
internal static class L
{
    public static string Lang
    {
        get => Localization.Lang;
        set => Localization.Lang = value;
    }

    public static bool IsUk => Localization.IsUk;

    public static string T(string en, string uk) => Localization.Pick(en, uk);

    public static string T(string key) => Localization.T(key);

    public static string Pick(string en, string uk) => Localization.Pick(en, uk);

    public static string TransparencyLabel(int pct) => pct switch
    {
        0 => T("OPAQUE", "НЕПРОЗОРИЙ"),
        <= 35 => T("TINTED", "ТОНОВАНИЙ"),
        <= 70 => T("LIQUID GLASS", "РІДКЕ СКЛО"),
        _ => T("CRYSTAL", "КРИШТАЛЬ"),
    };

    public static string MicCount(int count) => count switch
    {
        0 => T("No microphone detected.", "Мікрофон не знайдено."),
        1 => T("1 active microphone.", "1 активний мікрофон."),
        _ => IsUk ? $"Активних мікрофонів: {count}." : $"{count} active microphones.",
    };

    public static string MemoryCounts(int facts, int turns) => IsUk
        ? $"Збережено фактів: {facts} · останніх реплік: {turns}"
        : $"{facts} saved {(facts == 1 ? "fact" : "facts")} · {turns} recent {(turns == 1 ? "turn" : "turns")} remembered";

    public static string PlaybookCounts(int rules, int apps) => IsUk
        ? $"Правил: {rules} · програм: {apps}"
        : $"{rules} learned {(rules == 1 ? "rule" : "rules")} across {apps} {(apps == 1 ? "app" : "apps")}";
}
