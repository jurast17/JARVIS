using System.Formats.Tar;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using JARVIS.Core;
using SharpCompress.Compressors.BZip2;

namespace JARVIS.App;

internal enum SpeechStage { Downloading, Checking, Unpacking, Loading, Ready, Failed }

/// <summary>Where an install is. <see cref="Fraction"/> is 0 to 1 within the stage; bytes are for downloads.</summary>
internal sealed record SpeechProgress(SpeechEngine Engine, SpeechStage Stage, double Fraction, long Done = 0, long Total = 0);

/// <summary>A snapshot for the settings window. <see cref="Active"/> is the engine a transcription uses now; null means none is installed.</summary>
internal sealed record SpeechStatus(
    SpeechEngine Preferred,
    SpeechEngine? Active,
    bool ParakeetInstalled,
    bool ParakeetMultiInstalled,
    bool WhisperInstalled,
    string WhisperModel,
    SpeechProgress? Installing,
    string? Error)
{
    public bool Ready => Active is not null;
}

/// <summary>
/// Downloads and installs the speech models into %LOCALAPPDATA%\JARVIS\models. Downloads resume (HTTP Range on a
/// .part file), are checked against the published size and SHA-256, and Parakeet's .tar.bz2 is unpacked there.
/// Only an explicit <see cref="StartInstall"/> (the settings window) downloads anything; the talk key never does.
/// </summary>
internal static class SpeechSetup
{
    public const string RuntimeText =
        "Speech could not start because a Windows library is missing. Install the Microsoft Visual C++ Redistributable from https://aka.ms/vs/17/release/vc_redist.{0}.exe, then restart JARVIS.";

    /// <summary>Raised on a worker thread whenever status changes. UI code must move to its own thread.</summary>
    public static event Action? Changed;

    /// <summary>Parakeet v3 (multilingual EN+UA), Parakeet v2 (EN), or Whisper.</summary>
    public static SpeechEngine Preferred
    {
        get => preferred;
        set
        {
            preferred = value;
            lock (gate)
            {
                if (!broken.Contains(value) && Installed(value)) error = null;
            }
            Raise();
        }
    }
    private static SpeechEngine preferred = SpeechEngine.ParakeetMulti;

    /// <summary>"base.en", "small.en", "base", "small", or "large-v3-turbo".</summary>
    public static string WhisperModel
    {
        get => whisperModel;
        set
        {
            var v = value is "large-v3-turbo" or "small.en" or "base" or "small" or "base.en" ? value : "base.en";
            if (v == whisperModel) return;
            whisperModel = v;
            Raise();
        }
    }
    private static string whisperModel = "base.en";

    /// <summary>Speech language preference: "auto" (EN + UA), "en", or "uk".</summary>
    public static string Language
    {
        get => language;
        set
        {
            var v = value is "en" or "uk" or "auto" ? value : "auto";
            if (v == language) return;
            language = v;
            Raise();
        }
    }
    private static string language = "auto";

    public static string ModelsFolder => Path.Combine(Settings.LocalFolder, "models");

    public static string PathOf(SpeechModel m, string file) => Path.Combine(ModelsFolder, SpeechModels.Home(m), file);

    private static readonly object gate = new();
    private static Task? running;
    private static CancellationTokenSource? cancel;
    private static SpeechProgress? progressNow;
    private static string? error;
    private static readonly HashSet<SpeechEngine> broken = new();

    /// <summary>Set by <see cref="Speech"/>: loads the active engine and runs a second of silence through it.</summary>
    internal static Func<CancellationToken, Task>? Warmer;

    private static void Raise()
    {
        try { Changed?.Invoke(); } catch (Exception e) { Native.Log("speech changed", e); }
    }

    public static bool Installed(SpeechEngine engine, string? whisper = null)
    {
        var m = SpeechModels.For(engine, whisper ?? whisperModel);
        return SpeechModels.Installed(m,
            rel => { var f = new FileInfo(Path.Combine(ModelsFolder, rel)); return f.Exists ? f.Length : null; },
            rel => { try { var p = Path.Combine(ModelsFolder, rel); return File.Exists(p) ? File.ReadAllText(p) : null; } catch (IOException) { return null; } });
    }

    public static SpeechStatus Status
    {
        get
        {
            var parakeet = Installed(SpeechEngine.Parakeet);
            var parakeetMulti = Installed(SpeechEngine.ParakeetMulti);
            var whisper = Installed(SpeechEngine.Whisper);
            SpeechEngine? active;
            lock (gate)
            {
                bool Usable(SpeechEngine e) => e switch
                {
                    SpeechEngine.ParakeetMulti => parakeetMulti && !broken.Contains(e),
                    SpeechEngine.Parakeet => parakeet && !broken.Contains(e),
                    _ => whisper && !broken.Contains(e),
                };
                var order = new[] { preferred, SpeechEngine.ParakeetMulti, SpeechEngine.Parakeet, SpeechEngine.Whisper };
                active = order.Cast<SpeechEngine?>().FirstOrDefault(e => Usable(e!.Value));
                return new SpeechStatus(preferred, active, parakeet, parakeetMulti, whisper, whisperModel, running is { IsCompleted: false } ? progressNow : null, error);
            }
        }
    }

    /// <summary>The engine would not load. Status skips it until it is installed again.</summary>
    internal static void MarkBroken(SpeechEngine engine, string message)
    {
        lock (gate) { broken.Add(engine); error = message; }
        Raise();
    }

    internal static void ClearError() { lock (gate) error = null; Raise(); }

    public static string SizeText(SpeechEngine engine, string? whisper = null) => SpeechModels.For(engine, whisper ?? whisperModel).SizeText;

    /// <summary>
    /// Downloads, checks, unpacks and loads the engine's model. Returns the running install if one is already going for
    /// the same engine. Progress is reported on the caller's IProgress (use Progress&lt;T&gt; on the UI thread).
    /// Cancelling keeps the .part file, so the next start resumes.
    /// </summary>
    public static Task StartInstall(SpeechEngine engine, IProgress<SpeechProgress>? progress, CancellationToken token)
    {
        lock (gate)
        {
            if (running is { IsCompleted: false })
            {
                if (progressNow?.Engine == engine) return running;
                throw new DiveError("Another speech download is running. Wait for it or cancel it first.");
            }
            cancel?.Dispose();
            cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            error = null;
            var m = SpeechModels.For(engine, whisperModel);
            var ct = cancel.Token;
            running = Task.Run(() => Install(m, progress, ct), ct);
            return running;
        }
    }

    /// <summary>Stops a running install. What was downloaded stays for the next start.</summary>
    public static void Cancel()
    {
        lock (gate) cancel?.Cancel();
    }

    private static readonly HttpClient Http = MakeHttp();

    private static HttpClient MakeHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.None })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("JARVIS");
        return h;
    }

    private static void Report(IProgress<SpeechProgress>? progress, SpeechProgress p)
    {
        lock (gate) progressNow = p;
        progress?.Report(p);
        Raise();
    }

    private static async Task Install(SpeechModel m, IProgress<SpeechProgress>? progress, CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var fresh = false;
        try
        {
            if (!Installed(m.Engine, m.Id))
            {
                fresh = true;
                var effective = await ResolveLiveModelAsync(m, token);
                var dynamicDigest = !string.Equals(effective.Sha256, m.Sha256, StringComparison.OrdinalIgnoreCase);
                Usage.Setup("speech", "started");
                Directory.CreateDirectory(ModelsFolder);
                var download = Path.Combine(ModelsFolder, effective.Archive ? effective.Id + ".tar.bz2" : effective.Files[0]);
                var part = download + ".part";
                var have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (!File.Exists(download)) CheckSpace(effective, have);
                if (!File.Exists(download) || new FileInfo(download).Length != effective.Size)
                    await Download(effective, part, progress, token);
                else File.Move(download, part, true);   // A finished archive whose unpack stopped: check it again first.
                await Check(effective, part, progress, token);
                File.Move(part, download, true);
                if (effective.Archive)
                {
                    Unpack(effective, download, progress, token, dynamicDigest);
                    File.Delete(download);
                }
            }
            lock (gate) broken.Remove(m.Engine);
            if (Warmer is { } warm)
            {
                Report(progress, new SpeechProgress(m.Engine, SpeechStage.Loading, 0));
                await warm(token);
            }
            Report(progress, new SpeechProgress(m.Engine, SpeechStage.Ready, 1));
            if (fresh)
            {
                Usage.Setup("speech", "done", seconds: clock.Elapsed.TotalSeconds);
                Usage.Speech(m.Engine, installSeconds: clock.Elapsed.TotalSeconds);
            }
        }
        catch (OperationCanceledException)
        {
            if (fresh) Usage.Setup("speech", "failed", "cancelled", clock.Elapsed.TotalSeconds);
            lock (gate) progressNow = null;
            Raise();
            throw;
        }
        catch (Exception e)
        {
            Native.Log("speech install", e);
            Usage.Setup("speech", "failed", e.GetType().Name, clock.Elapsed.TotalSeconds);
            var text = e switch
            {
                DiveError d => d.Message,
                HttpRequestException or IOException when e is not FileNotFoundException => "Could not download the speech model. Check the internet connection and try again; it goes on where it stopped.",
                _ => "Could not install the speech model. Try again.",
            };
            lock (gate) error = text;
            Report(progress, new SpeechProgress(m.Engine, SpeechStage.Failed, 0));
            throw new DiveError(text);
        }
    }

    /// <summary>Refreshes size and SHA-256 from the official GitHub Releases API so upstream re-uploads never break installs.</summary>
    private static async Task<SpeechModel> ResolveLiveModelAsync(SpeechModel m, CancellationToken token)
    {
        if (SpeechModels.ParseGitHubReleaseAssetUrl(m.Url) is not { } parsed) return m;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var apiUrl = $"https://api.github.com/repos/{Uri.EscapeDataString(parsed.Owner)}/{Uri.EscapeDataString(parsed.Repo)}/releases/tags/{Uri.EscapeDataString(parsed.Tag)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Http.SendAsync(req, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return m;
            var json = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (SpeechModels.ParseGitHubAssetMetadata(json, parsed.Asset) is not { } meta || string.IsNullOrEmpty(meta.Sha256)) return m;
            if (meta.Size != m.Size || !string.Equals(meta.Sha256, m.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                AppLog.Info("speech", $"refreshed {m.Id} metadata from GitHub release: size={meta.Size} sha256={meta.Sha256[..12]}...");
                return m with { Size = meta.Size, Sha256 = meta.Sha256 };
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e) { Native.Log("speech metadata", e); }
        return m;
    }

    private static async Task<AuxiliaryModel> ResolveLiveAuxiliaryAsync(AuxiliaryModel m, CancellationToken token)
    {
        if (SpeechModels.ParseGitHubReleaseAssetUrl(m.Url) is not { } parsed) return m;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var apiUrl = $"https://api.github.com/repos/{Uri.EscapeDataString(parsed.Owner)}/{Uri.EscapeDataString(parsed.Repo)}/releases/tags/{Uri.EscapeDataString(parsed.Tag)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Http.SendAsync(req, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return m;
            var json = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (SpeechModels.ParseGitHubAssetMetadata(json, parsed.Asset) is not { } meta) return m;
            if (meta.Sha256 is not null && (meta.Size != m.Size || !string.Equals(meta.Sha256, m.Sha256, StringComparison.OrdinalIgnoreCase)))
            {
                AppLog.Info("speech", $"refreshed {m.Id} metadata from GitHub release: size={meta.Size} sha256={meta.Sha256[..12]}...");
                return m with { Size = meta.Size, Sha256 = meta.Sha256 };
            }
            if (meta.Sha256 is null && m.Sha256 is null && meta.Size != m.Size)
            {
                AppLog.Info("speech", $"refreshed {m.Id} size from GitHub release: size={meta.Size}");
                return m with { Size = meta.Size };
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e) { Native.Log("speech metadata", e); }
        return m;
    }

    private static void CheckSpace(SpeechModel m, long have)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(ModelsFolder));
            if (string.IsNullOrEmpty(root)) return;
            var need = SpeechModels.SpaceNeeded(m) - have;
            if (new DriveInfo(root).AvailableFreeSpace < need)
                throw new DiveError($"Not enough free disk space for the speech model. It needs about {need / 1_000_000} MB on {root}.");
        }
        catch (DiveError) { throw; }
        catch (Exception e) { Native.Log("disk space", e); }
    }

    /// <summary>Downloads to the .part file, going on from its end when the server allows it.</summary>
    private static async Task Download(SpeechModel m, string part, IProgress<SpeechProgress>? progress, CancellationToken token)
    {
        var have = SpeechModels.ResumeFrom(File.Exists(part) ? new FileInfo(part).Length : 0, m.Size);
        if (have == m.Size) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, m.Url);
        if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        var next = have == 0
            ? response.StatusCode == HttpStatusCode.OK ? SpeechModels.Next.Restart : SpeechModels.Next.Fail
            : SpeechModels.AfterRange((int)response.StatusCode, have, response.Content.Headers.ContentRange?.From, have, m.Size);
        switch (next)
        {
            case SpeechModels.Next.Complete: return;
            case SpeechModels.Next.Fail: throw new HttpRequestException($"Speech model download answered {(int)response.StatusCode}.");
            case SpeechModels.Next.Restart: have = 0; break;
        }
        await using var output = new FileStream(part, have == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, 1 << 20, true);
        await using var input = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[1 << 20];
        long got = have, lastShown = -1;
        while (true)
        {
            // A stalled connection fails after a minute instead of hanging; the .part file keeps what came.
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
            stall.CancelAfter(TimeSpan.FromSeconds(60));
            int read;
            try { read = await input.ReadAsync(buffer, stall.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new HttpRequestException("The speech model download stalled."); }
            if (read == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), token);
            got += read;
            if (got > m.Size) throw new DiveError("The speech model download is larger than expected. Try again.");
            if (got - lastShown >= m.Size / 400 || got == m.Size)
            {
                lastShown = got;
                Report(progress, new SpeechProgress(m.Engine, SpeechStage.Downloading, (double)got / m.Size, got, m.Size));
            }
        }
    }

    /// <summary>Size and SHA-256 of the whole file against the pinned values. A bad file is deleted, so the next try starts clean.</summary>
    private static async Task Check(SpeechModel m, string part, IProgress<SpeechProgress>? progress, CancellationToken token)
    {
        Report(progress, new SpeechProgress(m.Engine, SpeechStage.Checking, 0));
        string hex; long size;
        await using (var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true))
        {
            size = input.Length;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 20];
            long done = 0; int read, n = 0;
            while ((read = await input.ReadAsync(buffer, token)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                done += read;
                if (++n % 32 == 0) Report(progress, new SpeechProgress(m.Engine, SpeechStage.Checking, (double)done / Math.Max(1, size)));
            }
            hex = Convert.ToHexString(sha.GetHashAndReset());
        }
        if (SpeechModels.Check(m, size, hex) is { } why)
        {
            File.Delete(part);
            throw new DiveError(why);
        }
    }

    /// <summary>
    /// Unpacks only the expected files of the archive into a temporary folder, then moves the folder into place and
    /// writes the marker last. .NET reads tar itself; bzip2 comes from SharpCompress.
    /// </summary>
    private static void Unpack(SpeechModel m, string archive, IProgress<SpeechProgress>? progress, CancellationToken token, bool dynamicDigest = false)
    {
        var final = Path.Combine(ModelsFolder, SpeechModels.Home(m));
        var temp = final + ".unpack";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        try
        {
            using (var file = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            // true: archives made by parallel bzip2 tools are several bzip2 streams in a row.
            using (var bz = new BZip2Stream(file, SharpCompress.Compressors.CompressionMode.Decompress, true))
            using (var tar = new TarReader(bz))
            {
                var written = new HashSet<string>();
                var buffer = new byte[1 << 20];
                var shown = -1;
                while (tar.GetNextEntry() is { } entry)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null) continue;
                    if (SpeechModels.Entry(m, entry.Name) is not { } name) continue;
                    using (var output = File.Create(Path.Combine(temp, name)))
                    {
                        int read;
                        while ((read = entry.DataStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                            var pct = (int)(100 * file.Position / Math.Max(1, file.Length));
                            if (pct != shown) { shown = pct; Report(progress, new SpeechProgress(m.Engine, SpeechStage.Unpacking, pct / 100.0)); }
                        }
                    }
                    written.Add(name);
                }
                if (m.Files.Any(f => !written.Contains(f))) throw new DiveError("The speech model archive is missing files. Try again.");
            }
            if (Directory.Exists(final)) Directory.Delete(final, true);
            Directory.Move(temp, final);
            File.WriteAllText(Path.Combine(final, SpeechModels.Marker), dynamicDigest ? "verified:" + m.Sha256 : m.Sha256);
        }
        catch
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (Exception e) { Native.Log("unpack cleanup", e); }
            throw;
        }
    }

    /// <summary>Total bytes occupied by unused speech model folders/files in ModelsFolder.</summary>
    public static long UnusedModelBytes()
    {
        try
        {
            if (!Directory.Exists(ModelsFolder)) return 0;
            var keep = SpeechModels.Home(SpeechModels.For(preferred, whisperModel));
            long bytes = 0;
            foreach (var dir in Directory.EnumerateDirectories(ModelsFolder))
            {
                var name = Path.GetFileName(dir);
                if (string.Equals(name, keep, StringComparison.OrdinalIgnoreCase)) continue;
                if (IsProtectedAuxFolder(name)) continue;
                bytes += DirBytes(dir);
            }
            foreach (var file in Directory.EnumerateFiles(ModelsFolder))
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, keep, StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) && Status.Installing is not null) continue;
                try { bytes += new FileInfo(file).Length; } catch { }
            }
            return bytes;
        }
        catch { return 0; }
    }

    /// <summary>Deletes unused speech model folders/files while strictly protecting the currently selected model.</summary>
    public static long PruneUnusedModels()
    {
        if (Status.Installing is not null) return 0;
        long freed = 0;
        try
        {
            if (!Directory.Exists(ModelsFolder)) return 0;
            var keep = SpeechModels.Home(SpeechModels.For(preferred, whisperModel));
            foreach (var dir in Directory.EnumerateDirectories(ModelsFolder).ToList())
            {
                var name = Path.GetFileName(dir);
                if (string.Equals(name, keep, StringComparison.OrdinalIgnoreCase)) continue;
                if (IsProtectedAuxFolder(name)) continue;
                var size = DirBytes(dir);
                try { Directory.Delete(dir, true); freed += size; } catch (Exception e) { Native.Log("prune model dir", e); }
            }
            foreach (var file in Directory.EnumerateFiles(ModelsFolder).ToList())
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, keep, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var len = new FileInfo(file).Length;
                    File.Delete(file);
                    freed += len;
                }
                catch (Exception e) { Native.Log("prune model file", e); }
            }
            if (freed > 0) AppLog.Info("speech", $"pruned {freed / (1024 * 1024)} MB of unused models");
        }
        catch (Exception e) { Native.Log("prune models", e); }
        Raise();
        return freed;
    }

    private static bool IsProtectedAuxFolder(string name) =>
        string.Equals(name, "vad", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "kws", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "tts", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "speaker", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "denoise", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "voice-clones", StringComparison.OrdinalIgnoreCase);

    private static long DirBytes(string path)
    {
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                try { total += new FileInfo(f).Length; } catch { }
        }
        catch { }
        return total;
    }

    /// <summary><see cref="RuntimeText"/> for this PC's processor (x64 or arm64).</summary>
    public static string RuntimeMessage =>
        string.Format(RuntimeText, RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64");

    // ---- Optional lightweight auxiliary packs (TenVad + KWS, Piper TTS, Kokoro-82M INT8, Speaker Embeddings) --

    /// <summary>
    /// Kokoro-82M INT8 English TTS (~103 MB, official sherpa-onnx tts-models release).
    /// Includes iconic British voices (bm_george, bm_lewis, bf_emma, bf_isabella) with zero API keys.
    /// </summary>
    public static readonly AuxiliaryModel KokoroEnModel = new(
        "kokoro-int8-en-v0_19",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-int8-en-v0_19.tar.bz2",
        103_248_205,
        "c9f0dd393615805b0bab050c340834d5e684e732aec91c0e860cd30e982c08bd",
        Archive: true,
        ArchiveRoot: "kokoro-int8-en-v0_19",
        TargetSubfolder: Path.Combine("tts", "kokoro-en"),
        Files: new[] { "model.int8.onnx", "voices.bin", "tokens.txt" },
        AllowSubfolder: "espeak-ng-data");

    /// <summary>
    /// 3D-Speaker ERes2Net VoxCeleb 16 kHz speaker embedding model (~26 MB, official sherpa-onnx speaker-recongition-models release).
    /// Powers Owner Voiceprint Biometrics ("Voice Lock") and Multi-Speaker Meeting Diarization locally.
    /// </summary>
    public static readonly AuxiliaryModel SpeakerEmbeddingModel = new(
        "3dspeaker-eres2net-en-voxceleb",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx",
        26_485_264,
        "c4947caf150b8502fdd75bbe4089b971ab1ec42e90ee3ba547faca2cde44d9ee",
        Archive: false,
        ArchiveRoot: "",
        TargetSubfolder: "speaker",
        Files: new[] { "3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx" },
        AllowSubfolder: null);

    private static readonly object auxGate = new();
    private static bool auxBusy;

    public static bool AuxBusy { get { lock (auxGate) return auxBusy; } }

    public static bool TenVadInstalled => File.Exists(Path.Combine(ModelsFolder, "vad", "ten-vad.onnx"));

    public static bool KwsInstalled
    {
        get
        {
            var dir = Path.Combine(ModelsFolder, SpeechModels.KwsGigaSpeech.TargetSubfolder);
            if (!Directory.Exists(dir)) return false;
            return SpeechModels.KwsGigaSpeech.Files.All(f => File.Exists(Path.Combine(dir, f)))
                && File.Exists(Path.Combine(dir, "keywords.txt"));
        }
    }

    public static bool WakePackInstalled => TenVadInstalled && KwsInstalled;
    public static bool PiperPackInstalled => PiperTts.EnInstalled && PiperTts.UkInstalled;
    public static bool KokoroInstalled => PiperTts.KokoroInstalled;
    public static bool SupertonicInstalled => PiperTts.SupertonicInstalled;
    public static bool PocketInstalled => PiperTts.PocketInstalled;
    public static bool DenoiserInstalled => NeuralDenoiser.ModelInstalled;
    public static bool SpeakerModelInstalled => VoiceBiometrics.ModelInstalled;

    public static async Task InstallWakePackAsync(IProgress<string>? status, CancellationToken token)
    {
        lock (auxGate)
        {
            if (auxBusy) throw new DiveError("Another pack download is already running.");
            auxBusy = true;
        }
        try
        {
            if (!TenVadInstalled)
            {
                status?.Report("Downloading TenVad (324 KB)...");
                await DownloadAuxiliaryAsync(SpeechModels.TenVad, status, token).ConfigureAwait(false);
            }
            if (!KwsInstalled)
            {
                status?.Report("Downloading Wake-Word KWS (17 MB)...");
                await DownloadAuxiliaryAsync(SpeechModels.KwsGigaSpeech, status, token).ConfigureAwait(false);
                var kwsDir = Path.Combine(ModelsFolder, SpeechModels.KwsGigaSpeech.TargetSubfolder);
                WriteKwsKeywords(kwsDir);
            }
            status?.Report("Wake Pack ready!");
            Raise();
        }
        finally
        {
            lock (auxGate) auxBusy = false;
            Raise();
        }
    }

    public static async Task InstallPiperPackAsync(IProgress<string>? status, CancellationToken token)
    {
        lock (auxGate)
        {
            if (auxBusy) throw new DiveError("Another pack download is already running.");
            auxBusy = true;
        }
        try
        {
            if (!PiperTts.EnInstalled)
            {
                status?.Report("Downloading Piper EN-GB Alan (67 MB)...");
                await DownloadAuxiliaryAsync(SpeechModels.PiperEn, status, token).ConfigureAwait(false);
            }
            if (!PiperTts.UkInstalled)
            {
                status?.Report($"Downloading Piper Ukrainian Medium INT8 ({SpeechModels.PiperUk.SizeText})...");
                await DownloadAuxiliaryAsync(SpeechModels.PiperUk, status, token).ConfigureAwait(false);
            }
            status?.Report("Offline neural voices ready!");
            Raise();
        }
        finally
        {
            lock (auxGate) auxBusy = false;
            Raise();
        }
    }

    public static async Task InstallKokoroPackAsync(IProgress<string>? status, CancellationToken token)
    {
        lock (auxGate)
        {
            if (auxBusy) throw new DiveError("Another pack download is already running.");
            auxBusy = true;
        }
        try
        {
            if (!PiperTts.KokoroV1Installed)
            {
                status?.Report($"Downloading Kokoro-82M v1.0 Multi-Lang ({SpeechModels.KokoroMultiLang.SizeText})...");
                await DownloadAuxiliaryAsync(SpeechModels.KokoroMultiLang, status, token).ConfigureAwait(false);
            }
            status?.Report("Kokoro-82M v1.0 neural voice ready!");
            Raise();
        }
        finally
        {
            lock (auxGate) auxBusy = false;
            Raise();
        }
    }

    public static async Task InstallSupertonicPackAsync(IProgress<string>? status, CancellationToken token)
    {
        lock (auxGate)
        {
            if (auxBusy) throw new DiveError("Another pack download is already running.");
            auxBusy = true;
        }
        try
        {
            if (!PiperTts.SupertonicInstalled)
            {
                status?.Report($"Downloading Supertonic 3 INT8 EN+UA ({SpeechModels.Supertonic3.SizeText})...");
                await DownloadAuxiliaryAsync(SpeechModels.Supertonic3, status, token).ConfigureAwait(false);
            }
            status?.Report("Supertonic 3 EN+UA ready!");
            Raise();
        }
        finally
        {
            lock (auxGate) auxBusy = false;
            Raise();
        }
    }

    public static async Task InstallPocketPackAsync(IProgress<string>? status, CancellationToken token)
    {
        lock (auxGate)
        {
            if (auxBusy) throw new DiveError("Another pack download is already running.");
            auxBusy = true;
        }
        try
        {
            if (!PiperTts.PocketInstalled)
            {
                status?.Report($"Downloading Pocket TTS Voice Clone ({SpeechModels.PocketTts.SizeText})...");
                await DownloadAuxiliaryAsync(SpeechModels.PocketTts, status, token).ConfigureAwait(false);
            }
            status?.Report("Pocket TTS local voice clone ready!");
            Raise();
        }
        finally
        {
            lock (auxGate) auxBusy = false;
            Raise();
        }
    }

    public static async Task InstallDenoiserPackAsync(IProgress<string>? status, CancellationToken token)
    {
        lock (auxGate)
        {
            if (auxBusy) throw new DiveError("Another pack download is already running.");
            auxBusy = true;
        }
        try
        {
            if (!NeuralDenoiser.ModelInstalled)
            {
                status?.Report($"Downloading GTCRN Neural Denoiser ({SpeechModels.GtcrnDenoiser.SizeText})...");
                await DownloadAuxiliaryAsync(SpeechModels.GtcrnDenoiser, status, token).ConfigureAwait(false);
            }
            status?.Report("GTCRN mic denoiser ready!");
            Raise();
        }
        finally
        {
            lock (auxGate) auxBusy = false;
            Raise();
        }
    }

    public static async Task InstallSpeakerModelAsync(IProgress<string>? status, CancellationToken token)
    {
        lock (auxGate)
        {
            if (auxBusy) throw new DiveError("Another pack download is already running.");
            auxBusy = true;
        }
        try
        {
            if (!VoiceBiometrics.ModelInstalled)
            {
                status?.Report($"Downloading Speaker Voiceprint ONNX ({SpeakerEmbeddingModel.SizeText})...");
                await DownloadAuxiliaryAsync(SpeakerEmbeddingModel, status, token).ConfigureAwait(false);
            }
            status?.Report("Voiceprint & diarization model ready!");
            Raise();
        }
        finally
        {
            lock (auxGate) auxBusy = false;
            Raise();
        }
    }

    private static async Task DownloadAuxiliaryAsync(AuxiliaryModel m, IProgress<string>? status, CancellationToken token)
    {
        m = await ResolveLiveAuxiliaryAsync(m, token).ConfigureAwait(false);
        Directory.CreateDirectory(ModelsFolder);
        var targetDir = Path.Combine(ModelsFolder, m.TargetSubfolder);
        var tempFile = Path.Combine(ModelsFolder, m.Id + (m.Archive ? ".tar.bz2" : ".bin") + ".part");
        var deleteTemp = false;
        try
        {
            var have = SpeechModels.ResumeFrom(File.Exists(tempFile) ? new FileInfo(tempFile).Length : 0, m.Size);
            if (have < m.Size)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, m.Url);
                if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                var next = have == 0
                    ? resp.StatusCode == HttpStatusCode.OK ? SpeechModels.Next.Restart : SpeechModels.Next.Fail
                    : SpeechModels.AfterRange((int)resp.StatusCode, have, resp.Content.Headers.ContentRange?.From, have, m.Size);
                switch (next)
                {
                    case SpeechModels.Next.Complete:
                        have = m.Size;
                        break;
                    case SpeechModels.Next.Fail:
                        throw new HttpRequestException($"Auxiliary model download answered {(int)resp.StatusCode}.");
                    case SpeechModels.Next.Restart:
                        have = 0;
                        break;
                }

                if (have < m.Size)
                {
                    await using var input = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    await using var output = new FileStream(
                        tempFile,
                        have == 0 ? FileMode.Create : FileMode.Append,
                        FileAccess.Write,
                        FileShare.None,
                        1 << 18,
                        true);
                    var buf = new byte[1 << 16];
                    long got = have;
                    int lastPct = -1;
                    while (true)
                    {
                        using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
                        stall.CancelAfter(TimeSpan.FromSeconds(60));
                        int read;
                        try { read = await input.ReadAsync(buf, stall.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        {
                            throw new HttpRequestException($"Download stalled for {m.Id}; retry to resume.");
                        }
                        if (read == 0) break;
                        await output.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
                        got += read;
                        if (got > m.Size)
                        {
                            deleteTemp = true;
                            throw new DiveError($"Download exceeded expected size for {m.Id}.");
                        }
                        var pct = (int)(100 * got / Math.Max(1, m.Size));
                        if (pct != lastPct && (pct % 5 == 0 || pct == 100))
                        {
                            lastPct = pct;
                            status?.Report($"{m.Id}: {pct}%");
                        }
                    }
                }
            }

            var info = new FileInfo(tempFile);
            if (info.Length != m.Size)
            {
                deleteTemp = true;
                throw new DiveError($"Download size mismatch for {m.Id} ({info.Length} vs {m.Size}).");
            }

            if (!string.IsNullOrEmpty(m.Sha256))
            {
                status?.Report($"Verifying {m.Id}...");
                await using var fs = File.OpenRead(tempFile);
                var hex = Convert.ToHexString(await SHA256.HashDataAsync(fs, token).ConfigureAwait(false));
                if (!string.Equals(hex, m.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    deleteTemp = true;
                    throw new DiveError($"SHA-256 mismatch for {m.Id}.");
                }
            }

            if (!m.Archive)
            {
                Directory.CreateDirectory(targetDir);
                File.Move(tempFile, Path.Combine(targetDir, m.Files[0]), true);
                return;
            }

            status?.Report($"Unpacking {m.Id}...");
            var unpackDir = targetDir + ".unpack";
            if (Directory.Exists(unpackDir)) Directory.Delete(unpackDir, true);
            Directory.CreateDirectory(unpackDir);

            using (var file = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 18))
            using (var bz = new BZip2Stream(file, SharpCompress.Compressors.CompressionMode.Decompress, true))
            using (var tar = new TarReader(bz))
            {
                var buf = new byte[1 << 18];
                while (tar.GetNextEntry() is { } entry)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null) continue;
                    if (SpeechModels.AuxiliaryEntry(m, entry.Name) is not { } rel) continue;
                    var dest = Path.Combine(unpackDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    var parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    using var outFs = File.Create(dest);
                    int r;
                    while ((r = entry.DataStream.Read(buf, 0, buf.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        outFs.Write(buf, 0, r);
                    }
                }
            }

            foreach (var required in m.Files)
                if (!File.Exists(Path.Combine(unpackDir, required)))
                {
                    deleteTemp = true;
                    throw new DiveError($"Archive for {m.Id} is missing {required}.");
                }

            Directory.CreateDirectory(Path.GetDirectoryName(targetDir)!);
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
            Directory.Move(unpackDir, targetDir);
            deleteTemp = true;
        }
        finally
        {
            if (deleteTemp)
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        }
    }

    /// <summary>
    /// Builds a guaranteed-valid <c>keywords.txt</c> for sherpa-onnx KWS by greedily tokenizing wake phrases
    /// against the installed <c>tokens.txt</c> BPE vocabulary.
    /// </summary>
    private static void WriteKwsKeywords(string kwsDir)
    {
        var tokensPath = Path.Combine(kwsDir, "tokens.txt");
        if (!File.Exists(tokensPath)) return;

        var vocab = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(tokensPath))
        {
            var sp = line.LastIndexOf(' ');
            var tok = sp > 0 ? line[..sp].Trim() : line.Trim();
            if (tok.Length > 0) vocab.Add(tok);
        }

        string? EncodePhrase(string phrase)
        {
            var parts = new List<string>();
            foreach (var rawWord in phrase.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var remaining = "\u2581" + rawWord;
                while (remaining.Length > 0)
                {
                    string? best = null;
                    for (int len = remaining.Length; len >= 1; len--)
                    {
                        var candidate = remaining[..len];
                        if (vocab.Contains(candidate)) { best = candidate; break; }
                    }
                    if (best is null) return null;
                    parts.Add(best);
                    remaining = remaining[best.Length..];
                }
            }
            return parts.Count > 0 ? string.Join(" ", parts) : null;
        }

        var lines = new List<string>();
        foreach (var (phrase, label) in new[] { ("HEY JARVIS", "HEY_JARVIS"), ("JARVIS", "JARVIS") })
        {
            if (EncodePhrase(phrase) is { } encoded)
                lines.Add($"{encoded} @{label}");
        }
        if (lines.Count > 0)
            File.WriteAllLines(Path.Combine(kwsDir, "keywords.txt"), lines);
    }
}
