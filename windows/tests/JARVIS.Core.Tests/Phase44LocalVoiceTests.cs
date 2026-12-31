using JARVIS.Core;
using Xunit;

namespace JARVIS.Core.Tests;

public class Phase44LocalVoiceTests
{
    [Theory]
    [InlineData("supertonic", LocalVoiceProtocol.ModeSupertonic)]
    [InlineData("POCKET", LocalVoiceProtocol.ModePocket)]
    [InlineData("kokoro", LocalVoiceProtocol.ModeKokoro)]
    [InlineData("piper", LocalVoiceProtocol.ModePiper)]
    [InlineData("elevenlabs", LocalVoiceProtocol.ModeElevenLabs)]
    [InlineData("windows", LocalVoiceProtocol.ModeWindows)]
    [InlineData("off", LocalVoiceProtocol.ModeOff)]
    [InlineData("cloud", LocalVoiceProtocol.ModeCloud)]
    [InlineData("unknown", LocalVoiceProtocol.ModeCloud)]
    [InlineData(null, LocalVoiceProtocol.ModeCloud)]
    public void NormalizeTtsModeAcceptsAllEightModes(string? raw, string expected)
    {
        Assert.Equal(expected, LocalVoiceProtocol.NormalizeTtsMode(raw));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(-3, 5)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(5, 5)]
    [InlineData(8, 8)]
    [InlineData(15, 8)]
    public void NormalizeSupertonicStepsClampsCorrectly(int raw, int expected)
    {
        Assert.Equal(expected, LocalVoiceProtocol.NormalizeSupertonicSteps(raw));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(6, 6)]
    [InlineData(9, 9)]
    [InlineData(42, 9)]
    public void NormalizeSupertonicVoiceClampsCorrectly(int raw, int expected)
    {
        Assert.Equal(expected, LocalVoiceProtocol.NormalizeSupertonicVoice(raw));
    }

    [Theory]
    [InlineData(0.0f, 1.0f)]
    [InlineData(-1.0f, 1.0f)]
    [InlineData(float.NaN, 1.0f)]
    [InlineData(0.5f, 0.75f)]
    [InlineData(1.15f, 1.15f)]
    [InlineData(2.5f, 1.50f)]
    public void NormalizeSpeechSpeedClampsSafely(float raw, float expected)
    {
        Assert.Equal(expected, LocalVoiceProtocol.NormalizeSpeechSpeed(raw), precision: 3);
    }

    [Theory]
    [InlineData("Привіт, Джарвіс!", "auto", "uk")]
    [InlineData("Hello Jarvis", "uk", "uk")]
    [InlineData("Hello Jarvis", "auto", "en")]
    [InlineData("Hello Jarvis", "en", "en")]
    [InlineData("", "auto", "en")]
    public void SelectSupertonicLangRoutesUkrainianAndEnglish(string text, string langMode, string expected)
    {
        Assert.Equal(expected, LocalVoiceProtocol.SelectSupertonicLang(text, langMode));
    }

    [Fact]
    public void BuildVoiceEngineSummaryListsInstalledPacks()
    {
        var en = LocalVoiceProtocol.BuildVoiceEngineSummary("supertonic", true, true, false, true, true, uk: false);
        Assert.Contains("supertonic", en);
        Assert.Contains("Supertonic-3", en);
        Assert.Contains("Pocket-Clone", en);
        Assert.Contains("GTCRN-Denoise", en);
        Assert.DoesNotContain("Kokoro-82M", en);

        var uk = LocalVoiceProtocol.BuildVoiceEngineSummary("cloud", false, false, false, false, false, uk: true);
        Assert.Contains("немає", uk);
    }

    [Fact]
    public void WhisperLargeV3TurboMetadataIsPinned()
    {
        var m = SpeechModels.For(SpeechEngine.Whisper, "large-v3-turbo");
        Assert.Equal("large-v3-turbo", m.Id);
        Assert.Equal("ggml-large-v3-turbo-q5_0.bin", m.Files[0]);
        Assert.Equal(574_041_195L, m.Size);
        Assert.Equal(64, m.Sha256.Length);
    }

    [Fact]
    public void AuxiliaryEntrySafelyHandlesNewPhase44Models()
    {
        Assert.Equal("duration_predictor.int8.onnx",
            SpeechModels.AuxiliaryEntry(SpeechModels.Supertonic3, "sherpa-onnx-supertonic-3-tts-int8-2026-05-11/duration_predictor.int8.onnx"));
        Assert.Null(
            SpeechModels.AuxiliaryEntry(SpeechModels.Supertonic3, "../evil.onnx"));

        Assert.Equal("test_wavs/bria.wav",
            SpeechModels.AuxiliaryEntry(SpeechModels.PocketTts, "sherpa-onnx-pocket-tts-int8-2026-01-26/test_wavs/bria.wav"));
        Assert.Null(
            SpeechModels.AuxiliaryEntry(SpeechModels.PocketTts, "sherpa-onnx-pocket-tts-int8-2026-01-26/../../evil.wav"));

        Assert.Equal("lexicon-gb-en.txt",
            SpeechModels.AuxiliaryEntry(SpeechModels.KokoroMultiLang, "kokoro-int8-multi-lang-v1_0/lexicon-gb-en.txt"));

        Assert.Equal("uk_UA-ukrainian_tts-medium.int8.onnx",
            SpeechModels.AuxiliaryEntry(SpeechModels.PiperUk, "vits-piper-uk_UA-ukrainian_tts-medium-int8/uk_UA-ukrainian_tts-medium.int8.onnx"));
    }

    [Fact]
    public void CombineAsciiNativePathPreservesLowercaseExtensionForNonAsciiFolders()
    {
        // Pure ASCII path bypasses resolver completely.
        Assert.Equal(@"C:\JARVIS\models\unicode_indexer.bin",
            LocalVoiceProtocol.CombineAsciiNativePath(
                @"C:\JARVIS\models\unicode_indexer.bin",
                _ => throw new InvalidOperationException("should not resolve ASCII path")));

        // Non-ASCII user folder shortens ONLY the non-ASCII prefix and preserves lowercase tail (.bin).
        string? capturedPrefix = null;
        var resolved = LocalVoiceProtocol.CombineAsciiNativePath(
            @"C:\Users\Юра\AppData\Local\JARVIS\models\tts\supertonic-3\unicode_indexer.bin",
            p =>
            {
                capturedPrefix = p;
                return @"C:\Users\6EDA~1";
            });
        Assert.Equal(@"C:\Users\Юра", capturedPrefix);
        Assert.Equal(@"C:\Users\6EDA~1\AppData\Local\JARVIS\models\tts\supertonic-3\unicode_indexer.bin", resolved);

        // Non-ASCII filename falls back to full short path with lowercased final extension.
        var fileNonAscii = LocalVoiceProtocol.CombineAsciiNativePath(
            @"C:\Users\Юра\голос.wav",
            _ => @"C:\Users\6EDA~1\F0A1~1.WAV");
        Assert.Equal(@"C:\Users\6EDA~1\F0A1~1.wav", fileNonAscii);

        // Resolver returning null falls back safely to original path.
        const string orig = @"C:\Users\Юра\AppData\Local\JARVIS\models\tts\supertonic-3\unicode_indexer.bin";
        Assert.Equal(orig, LocalVoiceProtocol.CombineAsciiNativePath(orig, _ => null));
    }
}
