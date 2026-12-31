using System.Text;

namespace JARVIS.Core;

/// <summary>
/// Pure constants, validation, routing, and status formatting for JARVIS local neural TTS engines:
/// Supertonic 3 INT8 (EN + UK), Kyutai Pocket TTS INT8 (zero-shot local voice cloning),
/// Kokoro-82M v1.0 Multi-Lang / legacy v0.19, Piper VITS (EN-GB + UK Medium), and GTCRN denoiser.
/// </summary>
public static class LocalVoiceProtocol
{
    public const string ModeCloud = "cloud";
    public const string ModeSupertonic = "supertonic";
    public const string ModePocket = "pocket";
    public const string ModeKokoro = "kokoro";
    public const string ModePiper = "piper";
    public const string ModeElevenLabs = "elevenlabs";
    public const string ModeWindows = "windows";
    public const string ModeOff = "off";

    public const int DefaultSupertonicVoice = 6;
    public const int DefaultSupertonicSteps = 5;
    public const float DefaultSpeechSpeed = 1.0f;

    public sealed record SupertonicVoiceOption(int Id, string Label);

    public static readonly IReadOnlyList<SupertonicVoiceOption> SupertonicVoices = new[]
    {
        new SupertonicVoiceOption(0, "F1 (Clear)"),
        new SupertonicVoiceOption(1, "F2 (Warm)"),
        new SupertonicVoiceOption(2, "F3 (Crisp)"),
        new SupertonicVoiceOption(3, "F4 (Soft)"),
        new SupertonicVoiceOption(4, "F5 (Bright)"),
        new SupertonicVoiceOption(5, "M1 (Natural)"),
        new SupertonicVoiceOption(6, "M2 (Butler)"),
        new SupertonicVoiceOption(7, "M3 (Deep)"),
        new SupertonicVoiceOption(8, "M4 (Calm)"),
        new SupertonicVoiceOption(9, "M5 (Bold)"),
    };

    public static string NormalizeTtsMode(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        ModeSupertonic => ModeSupertonic,
        ModePocket => ModePocket,
        ModeKokoro => ModeKokoro,
        ModePiper => ModePiper,
        ModeElevenLabs => ModeElevenLabs,
        ModeWindows => ModeWindows,
        ModeOff => ModeOff,
        _ => ModeCloud,
    };

    public static int NormalizeSupertonicSteps(int steps) => Math.Clamp(steps <= 0 ? DefaultSupertonicSteps : steps, 2, 8);

    public static int NormalizeSupertonicVoice(int sid) => Math.Clamp(sid, 0, 9);

    public static float NormalizeSpeechSpeed(float speed) =>
        float.IsFinite(speed) && speed > 0f ? Math.Clamp(speed, 0.75f, 1.50f) : DefaultSpeechSpeed;

    public static string SelectSupertonicLang(string? text, string? languageMode)
    {
        if (string.Equals(languageMode, "uk", StringComparison.OrdinalIgnoreCase))
            return "uk";
        if (!string.IsNullOrEmpty(text))
        {
            foreach (var ch in text)
            {
                if (ch >= '\u0400' && ch <= '\u04FF')
                    return "uk";
            }
        }
        return "en";
    }

    public static string BuildVoiceEngineSummary(
        string ttsMode,
        bool supertonicInstalled,
        bool pocketInstalled,
        bool kokoroInstalled,
        bool piperInstalled,
        bool denoiserInstalled,
        bool uk)
    {
        var sb = new StringBuilder();
        var active = NormalizeTtsMode(ttsMode);
        sb.Append(uk ? $"Режим: {active}" : $"Mode: {active}");
        sb.Append(uk ? " · Встановлено: " : " · Local packs: ");
        var packs = new List<string>();
        if (supertonicInstalled) packs.Add("Supertonic-3");
        if (pocketInstalled) packs.Add("Pocket-Clone");
        if (kokoroInstalled) packs.Add("Kokoro-82M");
        if (piperInstalled) packs.Add("Piper");
        if (denoiserInstalled) packs.Add("GTCRN-Denoise");
        sb.Append(packs.Count > 0 ? string.Join(", ", packs) : (uk ? "немає" : "none"));
        return sb.ToString();
    }
}
