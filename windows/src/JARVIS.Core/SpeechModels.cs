namespace JARVIS.Core;

/// <summary>The speech engines on Windows. ParakeetMulti supports 25 European languages including EN and UA.</summary>
public enum SpeechEngine { Parakeet, Whisper, ParakeetMulti }

/// <summary>
/// One downloadable speech model. <see cref="Size"/> and <see cref="Sha256"/> describe the download itself (the archive
/// for Parakeet), as published by its source. <see cref="Files"/> are what must exist after install.
/// </summary>
public sealed record SpeechModel(string Id, SpeechEngine Engine, string Url, long Size, string Sha256, bool Archive, string Folder, IReadOnlyList<string> Files, IReadOnlyList<string>? LegacySha256s = null)
{
    public string SizeText => $"{Size / 1_000_000} MB";
}

/// <summary>The pinned models and the rules for installing them. No file or network calls, so they are tested anywhere.</summary>
public static class SpeechModels
{
    /// <summary>
    /// NVIDIA Parakeet TDT 0.6B v2 (English), the official sherpa-onnx int8 export. Release "asr-models" of k2-fsa/sherpa-onnx.
    /// Size and SHA-256 are the asset's own, from the GitHub release API (asset digest), refreshed on 2026-12-26 after upstream re-upload on 2026-12-25.
    /// </summary>
    public static readonly SpeechModel Parakeet = new(
        "parakeet-tdt-0.6b-v2-int8", SpeechEngine.Parakeet,
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2",
        482_423_982, "32138e576b4f074155bb3c51f3a7c242c741948b5fce2c6e670cfbf43ccd4775", true,
        "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8",
        new[] { "encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx", "tokens.txt" },
        new[] { "6fc4426b54aa549a0019b8a75b8dea59164e71790a37ac56a045ad57f915f714" });

    /// <summary>
    /// NVIDIA Parakeet TDT 0.6B v3 (Multilingual: EN, UA, and 23 other European languages), official sherpa-onnx int8 export.
    /// Size and SHA-256 from GitHub release API, refreshed on 2026-12-26 after upstream re-upload on 2026-12-25.
    /// </summary>
    public static readonly SpeechModel ParakeetV3 = new(
        "parakeet-tdt-0.6b-v3-int8", SpeechEngine.ParakeetMulti,
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2",
        488_140_948, "45894326b0394a80b928be7f80dad937e94275acd0ebbd8de356c95f4d539f9d", true,
        "sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8",
        new[] { "encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx", "tokens.txt" },
        new[] { "a2bc508667e1016024d4a335627c1f3d866a0b9e70a2279fed299b18e756e3d1" });

    // From https://huggingface.co/api/models/ggerganov/whisper.cpp/tree/main (lfs.oid is the file's SHA-256).
    public static readonly SpeechModel WhisperBase = new(
        "base.en", SpeechEngine.Whisper, "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin",
        147_964_211, "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002", false, "", new[] { "ggml-base.en.bin" });

    public static readonly SpeechModel WhisperSmall = new(
        "small.en", SpeechEngine.Whisper, "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin",
        487_614_201, "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d", false, "", new[] { "ggml-small.en.bin" });

    public static readonly SpeechModel WhisperBaseMulti = new(
        "base", SpeechEngine.Whisper, "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin",
        147_951_465, "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe", false, "", new[] { "ggml-base.bin" });

    public static readonly SpeechModel WhisperSmallMulti = new(
        "small", SpeechEngine.Whisper, "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin",
        487_601_967, "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b", false, "", new[] { "ggml-small.bin" });

    public static readonly SpeechModel WhisperLargeTurbo = new(
        "large-v3-turbo", SpeechEngine.Whisper, "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin",
        574_041_195, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2", false, "", new[] { "ggml-large-v3-turbo-q5_0.bin" });

    /// <summary>The model for an engine. Whisper takes "base.en", "small.en", "base", "small", or "large-v3-turbo"; anything else is base.en.</summary>
    public static SpeechModel For(SpeechEngine engine, string? whisper = null) => engine switch
    {
        SpeechEngine.Parakeet => Parakeet,
        SpeechEngine.ParakeetMulti => ParakeetV3,
        _ => whisper switch
        {
            "large-v3-turbo" => WhisperLargeTurbo,
            "small.en" => WhisperSmall,
            "small" => WhisperSmallMulti,
            "base" => WhisperBaseMulti,
            _ => WhisperBase,
        },
    };

    /// <summary>The written mark that an archive model was unpacked in full. It holds the archive's SHA-256.</summary>
    public const string Marker = "installed.txt";

    /// <summary>The folder (relative to the models folder) that holds an installed model's files.</summary>
    public static string Home(SpeechModel m) => m.Archive ? m.Id : "";

    /// <summary>True when <paramref name="raw"/> matches the pinned SHA-256, a legacy SHA-256, or a GitHub-API-verified digest.</summary>
    public static bool IsValidMarker(SpeechModel m, string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) return false;
        if (string.Equals(value, m.Sha256, StringComparison.OrdinalIgnoreCase)) return true;
        if (m.LegacySha256s is { Count: > 0 } legacy && legacy.Any(h => string.Equals(value, h, StringComparison.OrdinalIgnoreCase))) return true;
        const string prefix = "verified:";
        if (value.StartsWith(prefix, StringComparison.Ordinal))
            return IsValidNonZeroSha256(value[prefix.Length..]);
        return false;
    }

    private static bool IsValidNonZeroSha256(string hex)
    {
        if (hex.Length != 64) return false;
        var allZero = true;
        foreach (var c in hex)
        {
            var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!isHex) return false;
            if (c != '0') allZero = false;
        }
        return !allZero;
    }

    /// <summary>Parses a strict <c>https://github.com/{owner}/{repo}/releases/download/{tag}/{asset}</c> URL.</summary>
    public static (string Owner, string Repo, string Tag, string Asset)? ParseGitHubReleaseAssetUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 6) return null;
        if (!string.Equals(parts[2], "releases", StringComparison.Ordinal) || !string.Equals(parts[3], "download", StringComparison.Ordinal)) return null;
        var decoded = parts.Select(Uri.UnescapeDataString).ToArray();
        if (decoded.Any(p => string.IsNullOrWhiteSpace(p) || p.Contains("..", StringComparison.Ordinal))) return null;
        return (decoded[0], decoded[1], decoded[4], decoded[5]);
    }

    /// <summary>Reads <c>size</c> and optional <c>sha256:</c> <c>digest</c> for <paramref name="assetName"/> from a GitHub Release API JSON payload.</summary>
    public static (long Size, string? Sha256)? ParseGitHubAssetMetadata(string releaseJson, string assetName)
    {
        if (string.IsNullOrWhiteSpace(releaseJson) || string.IsNullOrWhiteSpace(assetName)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(releaseJson);
            if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != System.Text.Json.JsonValueKind.Array)
                return null;
            foreach (var item in assets.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                if (!string.Equals(nameEl.GetString(), assetName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!item.TryGetProperty("size", out var sizeEl) || sizeEl.ValueKind != System.Text.Json.JsonValueKind.Number) return null;
                if (!sizeEl.TryGetInt64(out var size) || size <= 0) return null;
                string? sha256 = null;
                if (item.TryGetProperty("digest", out var digestEl) && digestEl.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var raw = digestEl.GetString();
                    const string prefix = "sha256:";
                    if (raw is not null && raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var hex = raw[prefix.Length..].Trim().ToLowerInvariant();
                        if (IsValidNonZeroSha256(hex)) sha256 = hex;
                    }
                }
                return (size, sha256);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Installed: every file is there and not empty; a single-file model has exactly its published size; an archive model
    /// also has its marker with the right hash, so a half-unpacked folder never counts.
    /// </summary>
    /// <param name="sizeOf">File size by path relative to the models folder, or null when missing.</param>
    /// <param name="read">Text of a small file by relative path, or null.</param>
    public static bool Installed(SpeechModel m, Func<string, long?> sizeOf, Func<string, string?> read)
    {
        foreach (var f in m.Files)
        {
            var size = sizeOf(Path.Combine(Home(m), f));
            if (size is not > 0) return false;
            if (!m.Archive && size != m.Size) return false;
        }
        return !m.Archive || IsValidMarker(m, read(Path.Combine(Home(m), Marker)));
    }

    /// <summary>Where a download goes on: the bytes already in the .part file, or 0 to start over.</summary>
    public static long ResumeFrom(long partLength, long expected) => partLength > 0 && partLength <= expected ? partLength : 0;

    public enum Next { Append, Restart, Complete, Fail }

    /// <summary>
    /// What to do with the answer to a ranged request. 206 from the asked byte: append. 200: the server sent the whole
    /// file, so start over. 416 with a full .part: it is all there. Anything else fails.
    /// </summary>
    public static Next AfterRange(int status, long askedFrom, long? rangeStart, long partLength, long expected) => status switch
    {
        206 when rangeStart == askedFrom => Next.Append,
        206 => Next.Restart,
        200 => Next.Restart,
        416 when partLength == expected => Next.Complete,
        416 => Next.Restart,
        _ => Next.Fail,
    };

    /// <summary>Null when the download is whole and right, else the reason for the owner.</summary>
    public static string? Check(SpeechModel m, long size, string sha256Hex) =>
        size != m.Size ? $"The speech model download has the wrong size ({size} of {m.Size} bytes). Try again."
        : !string.Equals(sha256Hex, m.Sha256, StringComparison.OrdinalIgnoreCase) ? "The speech model download was damaged. Try again."
        : null;

    /// <summary>
    /// The file name to unpack an archive entry to, or null to skip it. Only the expected files inside the expected top
    /// folder count, so an entry can never write outside the model folder ("../", absolute paths, extra files).
    /// </summary>
    public static string? Entry(SpeechModel m, string name)
    {
        var n = name.Replace('\\', '/');
        if (n.StartsWith("./", StringComparison.Ordinal)) n = n[2..];
        var parts = n.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0] != m.Folder) return null;
        return m.Files.Contains(parts[1]) ? parts[1] : null;
    }

    /// <summary>Free space needed: the download, plus the unpacked files for an archive (about 1.35 times the archive here).</summary>
    public static long SpaceNeeded(SpeechModel m) => m.Archive ? m.Size + m.Size * 135 / 100 : m.Size;

    /// <summary>Whisper's initial prompt: the app names, so it spells them right. Kept short, since Whisper reads only the last 224 tokens.</summary>
    public static string Prompt(IEnumerable<string> names, int most = 600)
    {
        var picked = new List<string>();
        var length = 0;
        foreach (var raw in names)
        {
            var n = raw.Trim();
            if (n.Length == 0 || picked.Contains(n, StringComparer.OrdinalIgnoreCase)) continue;
            if (length + n.Length + 2 > most) break;
            picked.Add(n);
            length += n.Length + 2;
        }
        return string.Join(", ", picked);
    }

    // ---- Optional lightweight auxiliary models (VAD, KWS wake-word, Piper offline neural TTS) ------------------

    /// <summary>TenVad ONNX (324 KB) — cuts idle Standby CPU drastically.</summary>
    public static readonly AuxiliaryModel TenVad = new(
        "ten-vad",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/ten-vad.onnx",
        332_211,
        "718cb7eef47e3cf5ddbe7e967a7503f46b8b469c0706872f494dfa921b486206",
        Archive: false,
        ArchiveRoot: "",
        TargetSubfolder: "vad",
        Files: new[] { "ten-vad.onnx" },
        AllowSubfolder: null);

    /// <summary>sherpa-onnx KWS Zipformer GigaSpeech 3.3M int8 (~17 MB) — local wake-word spotting.</summary>
    public static readonly AuxiliaryModel KwsGigaSpeech = new(
        "kws-gigaspeech-3.3m",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/kws-models/sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01.tar.bz2",
        17_626_723,
        null,
        Archive: true,
        ArchiveRoot: "sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01",
        TargetSubfolder: "kws",
        Files: new[]
        {
            "encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx",
            "decoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx",
            "joiner-epoch-12-avg-2-chunk-16-left-64.int8.onnx",
            "tokens.txt",
            "bpe.model",
        },
        AllowSubfolder: null);

    /// <summary>Piper VITS British English (Alan, medium) — offline neural JARVIS voice (~67 MB).</summary>
    public static readonly AuxiliaryModel PiperEn = new(
        "piper-en-gb-alan-medium",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/vits-piper-en_GB-alan-medium.tar.bz2",
        67_220_121,
        "a48d4017da0f77668b27bed63fe6e04dd64c6397e1fadad4f460efb0ef7c9012",
        Archive: true,
        ArchiveRoot: "vits-piper-en_GB-alan-medium",
        TargetSubfolder: Path.Combine("tts", "piper-en"),
        Files: new[] { "en_GB-alan-medium.onnx", "tokens.txt" },
        AllowSubfolder: "espeak-ng-data");

    /// <summary>Piper VITS Ukrainian (ukrainian_tts medium INT8) — upgraded offline neural Ukrainian voice (~22 MB).</summary>
    public static readonly AuxiliaryModel PiperUk = new(
        "piper-uk-ua-ukrainian-tts-medium-int8",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/vits-piper-uk_UA-ukrainian_tts-medium-int8.tar.bz2",
        22_767_075,
        "9e3e20f311e3c486d989c3d481d9537741deb7beaeed1aa63c737574498b1e75",
        Archive: true,
        ArchiveRoot: "vits-piper-uk_UA-ukrainian_tts-medium-int8",
        TargetSubfolder: Path.Combine("tts", "piper-uk-med"),
        Files: new[] { "uk_UA-ukrainian_tts-medium.int8.onnx", "tokens.txt" },
        AllowSubfolder: "espeak-ng-data");

    /// <summary>Legacy Piper VITS Ukrainian (Lada x_low) retained for backwards compatibility with existing installs.</summary>
    public static readonly AuxiliaryModel PiperUkLegacy = new(
        "piper-uk-ua-lada-xlow",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/vits-piper-uk_UA-lada-x_low.tar.bz2",
        26_520_908,
        "7a2228f249299d19016cd6ca170bf6916f8664231bcbd9e61f447b861a039cf",
        Archive: true,
        ArchiveRoot: "vits-piper-uk_UA-lada-x_low",
        TargetSubfolder: Path.Combine("tts", "piper-uk"),
        Files: new[] { "uk_UA-lada-x_low.onnx", "tokens.txt" },
        AllowSubfolder: "espeak-ng-data");

    /// <summary>Supertonic 3 INT8 (~123 MB) — 31 languages including English AND Ukrainian in one fast CPU flow-matching model.</summary>
    public static readonly AuxiliaryModel Supertonic3 = new(
        "supertonic-3-tts-int8",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/sherpa-onnx-supertonic-3-tts-int8-2026-05-11.tar.bz2",
        128_774_318,
        "82fa96f91c4ef8abaae3a14a3f4153facf88bed821d1f7331cec2700f432c427",
        Archive: true,
        ArchiveRoot: "sherpa-onnx-supertonic-3-tts-int8-2026-05-11",
        TargetSubfolder: Path.Combine("tts", "supertonic-3"),
        Files: new[]
        {
            "duration_predictor.int8.onnx",
            "text_encoder.int8.onnx",
            "vector_estimator.int8.onnx",
            "vocoder.int8.onnx",
            "tts.json",
            "unicode_indexer.bin",
            "voice.bin",
        },
        AllowSubfolder: null);

    /// <summary>Kyutai Pocket TTS INT8 (~94 MB) — 100% local CPU zero-shot voice cloning from any 3–10 s WAV clip.</summary>
    public static readonly AuxiliaryModel PocketTts = new(
        "pocket-tts-int8",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/sherpa-onnx-pocket-tts-int8-2026-01-26.tar.bz2",
        98_337_865,
        "f4da7c7bd465f7b91e89191487fe90504396a51d6f0bcf94d0787633e2657293",
        Archive: true,
        ArchiveRoot: "sherpa-onnx-pocket-tts-int8-2026-01-26",
        TargetSubfolder: Path.Combine("tts", "pocket-tts"),
        Files: new[]
        {
            "lm_flow.int8.onnx",
            "lm_main.int8.onnx",
            "encoder.onnx",
            "decoder.int8.onnx",
            "text_conditioner.onnx",
            "vocab.json",
            "token_scores.json",
        },
        AllowSubfolder: "test_wavs");

    /// <summary>Kokoro-82M INT8 Multi-Lang v1.0 (~126 MB, 53 speakers with built-in GB/US lexicons — zero espeak-ng needed).</summary>
    public static readonly AuxiliaryModel KokoroMultiLang = new(
        "kokoro-int8-multi-lang-v1_0",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-int8-multi-lang-v1_0.tar.bz2",
        132_371_493,
        "986f8279096a8feeba7debbb229c9d878cb52caed46ad53279b2a0557bf121d7",
        Archive: true,
        ArchiveRoot: "kokoro-int8-multi-lang-v1_0",
        TargetSubfolder: Path.Combine("tts", "kokoro-v1"),
        Files: new[]
        {
            "model.int8.onnx",
            "voices.bin",
            "tokens.txt",
            "lexicon-gb-en.txt",
            "lexicon-us-en.txt",
        },
        AllowSubfolder: "dict");

    /// <summary>GTCRN Simple neural speech denoiser (535 KB ONNX) — strips fan/keyboard hum before STT.</summary>
    public static readonly AuxiliaryModel GtcrnDenoiser = new(
        "gtcrn-simple",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx",
        535_638,
        null,
        Archive: false,
        ArchiveRoot: "",
        TargetSubfolder: "denoise",
        Files: new[] { "gtcrn_simple.onnx" },
        AllowSubfolder: null);

    /// <summary>
    /// Validates an archive entry path for an <see cref="AuxiliaryModel"/> and returns the safe relative destination
    /// path (using forward slashes), or null to skip. Strictly blocks path traversal, absolute paths, and unexpected files.
    /// </summary>
    public static string? AuxiliaryEntry(AuxiliaryModel m, string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName)) return null;
        var n = entryName.Replace('\\', '/');
        if (n.StartsWith("./", StringComparison.Ordinal)) n = n[2..];
        if (n.StartsWith('/') || n.Contains(':') || n.Contains("..", StringComparison.Ordinal)) return null;
        var parts = n.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != m.ArchiveRoot) return null;
        if (parts.Length == 2 && m.Files.Contains(parts[1])) return parts[1];
        if (m.AllowSubfolder is not null && parts[1] == m.AllowSubfolder && parts.Length >= 3)
            return string.Join('/', parts.Skip(1));
        return null;
    }
}

/// <summary>Metadata for optional lightweight VAD, KWS wake-word, and offline Piper TTS packs.</summary>
public sealed record AuxiliaryModel(
    string Id,
    string Url,
    long Size,
    string? Sha256,
    bool Archive,
    string ArchiveRoot,
    string TargetSubfolder,
    IReadOnlyList<string> Files,
    string? AllowSubfolder = null)
{
    public string SizeText => Size >= 1_000_000 ? $"{Size / 1_000_000} MB" : $"{Math.Max(1, Size / 1024)} KB";
}
