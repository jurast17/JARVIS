using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Windows.Media.SpeechSynthesis;

namespace JARVIS.App;

/// <summary>
/// Toggleable spoken replies for J.A.R.V.I.S. (zero API keys, zero downloads).
/// Streams Edge neural MP3 chunks into a live WASAPI playback buffer for low-latency TTFA,
/// queues back-to-back sentences sequentially without cutting off in-flight audio,
/// supports instant barge-in via <see cref="Stop"/>, supports English and Ukrainian neural voices,
/// and falls back cleanly to buffered Edge-TTS or Windows OneCore offline automatically.
/// Raises <see cref="SpeechStarted"/> so <see cref="Core.SelfEcho"/> tracks spoken text for echo filtering.
/// </summary>
internal sealed class VoiceOut : IDisposable
{
    private const int WasapiLatencyMs = 35;
    private const int StreamPrebufferMs = 120;
    private const int PostSpeechTailMs = 60;

    public event Action<bool>? SpeakingChanged;
    public event Action<string>? SpeechStarted;

    private readonly object gate = new();
    private readonly Queue<string> queue = new();
    private readonly SemaphoreSlim queueSignal = new(0);
    private readonly CancellationTokenSource disposeCts = new();
    private readonly PiperTts piper = new();
    private CancellationTokenSource? activeCts;
    private Task? workerTask;
#pragma warning disable CS0618 // WasapiOut is stable and lets WASAPI resample cleanly to the endpoint mix format.
    private WasapiOut? player;
#pragma warning restore CS0618
    private bool speaking;
    private bool disposed;

    public string Mode { get; set; } = "cloud";
    public string Voice { get; set; } = EdgeTts.DefaultVoice;
    public string UkrainianVoice { get; set; } = EdgeTts.DefaultUkrainianVoice;
    public string LanguageMode { get; set; } = "auto";

    public bool IsSpeaking { get { lock (gate) return speaking; } }

    public void Speak(string text)
    {
        var clean = (text ?? "").Trim();
        if (clean.Length == 0 || Mode == "off") return;

        lock (gate)
        {
            if (disposed) return;
            queue.Enqueue(clean);
            workerTask ??= Task.Run(WorkerLoopAsync);
        }
        queueSignal.Release();
    }

    public void Stop()
    {
        bool wasSpeaking;
#pragma warning disable CS0618
        WasapiOut? activePlayer;
#pragma warning restore CS0618
        CancellationTokenSource? toCancel;

        lock (gate)
        {
            wasSpeaking = speaking;
            queue.Clear();
            toCancel = activeCts;
            activeCts = null;
            activePlayer = player;
            player = null;
            speaking = false;
        }

        try { toCancel?.Cancel(); } catch { }
        try { activePlayer?.Stop(); } catch { }
        try { piper.Dispose(); } catch { }
        AudioMeter.ResetVoice();
        if (wasSpeaking) SpeakingChanged?.Invoke(false);
    }

    private async Task WorkerLoopAsync()
    {
        while (true)
        {
            try
            {
                await queueSignal.WaitAsync(disposeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            string? next;
            CancellationTokenSource? itemCts;
            lock (gate)
            {
                if (disposed) return;
                if (queue.Count == 0)
                {
                    next = null;
                    itemCts = null;
                }
                else
                {
                    next = queue.Dequeue();
                    itemCts = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token);
                    activeCts = itemCts;
                }
            }

            if (next is null || itemCts is null)
            {
                SetSpeaking(false);
                continue;
            }

            try
            {
                await SpeakOneAsync(next, itemCts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Native.Log("voice worker", e);
            }
            finally
            {
                bool queueEmpty;
                lock (gate)
                {
                    if (ReferenceEquals(activeCts, itemCts))
                        activeCts = null;
                    queueEmpty = queue.Count == 0;
                }
                itemCts.Dispose();
                if (queueEmpty)
                    SetSpeaking(false);
            }
        }
    }

    private async Task SpeakOneAsync(string clean, CancellationToken token)
    {
        if (Mode == "off") return;

        var started = false;
        try
        {
            var wantsUk = EdgeTts.HasCyrillic(clean) || LanguageMode == "uk";
            var pickedVoice = wantsUk
                ? (Voice.StartsWith("uk-", StringComparison.OrdinalIgnoreCase) ? Voice : UkrainianVoice)
                : (Voice.StartsWith("uk-", StringComparison.OrdinalIgnoreCase) ? EdgeTts.DefaultVoice : Voice);

            if (Mode == "piper")
            {
                var piperWav = await Task.Run(() => piper.SynthesizeWav(clean, wantsUk), token).ConfigureAwait(false);
                if (piperWav is { Length: > 0 })
                {
                    started = true;
                    AppLog.Info("voice", $"started mode=piper wav=true bytes={piperWav.Length} uk={wantsUk}");
                    SpeechStarted?.Invoke(clean);
                    SetSpeaking(true);
                    await PlayAsync(piperWav, isMp3: false, token).ConfigureAwait(false);
                    AppLog.Info("voice", "finished");
                    await DelayPostSpeechTailIfQueueEmptyAsync(token).ConfigureAwait(false);
                    return;
                }
            }

            if (Mode == "cloud")
            {
                var streamed = await TrySpeakStreamingCloudAsync(clean, pickedVoice, () => started = true, token).ConfigureAwait(false);
                if (streamed)
                {
                    AppLog.Info("voice", "finished");
                    await DelayPostSpeechTailIfQueueEmptyAsync(token).ConfigureAwait(false);
                    return;
                }
            }

            byte[]? audio = null;
            bool isMp3 = false;

            if (Mode == "cloud")
            {
                try
                {
                    audio = await EdgeTts.SynthesizeAsync(clean, pickedVoice, token).ConfigureAwait(false);
                    isMp3 = audio.Length > 0;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    Native.Log("edge tts fallback", e);
                }
            }

            // Offline neural Piper VITS fallback before Windows OneCore when cloud TTS is unavailable.
            if ((audio is null || audio.Length == 0) && Mode == "cloud" && PiperTts.AnyInstalled)
            {
                audio = await Task.Run(() => piper.SynthesizeWav(clean, wantsUk), token).ConfigureAwait(false);
                isMp3 = false;
            }

            if (audio is null || audio.Length == 0)
            {
                audio = await SynthesizeWindowsAsync(clean, token).ConfigureAwait(false);
                isMp3 = false;
            }

            token.ThrowIfCancellationRequested();
            if (audio.Length == 0)
            {
                AppLog.Info("voice", "empty audio payload");
                return;
            }

            started = true;
            AppLog.Info("voice", $"started mode={Mode} mp3={isMp3} bytes={audio.Length} voice={pickedVoice}");
            SpeechStarted?.Invoke(clean);
            SetSpeaking(true);
            await PlayAsync(audio, isMp3, token).ConfigureAwait(false);
            AppLog.Info("voice", "finished");
            await DelayPostSpeechTailIfQueueEmptyAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (started) AppLog.Info("voice", "stopped");
        }
        catch (Exception e)
        {
            Native.Log("voice out", e);
        }
    }

    private async Task DelayPostSpeechTailIfQueueEmptyAsync(CancellationToken token)
    {
        bool hasMore;
        lock (gate) hasMore = queue.Count > 0;
        if (!hasMore)
        {
            // Short tail lets room acoustics settle (Win11 WASAPI AEC is already active).
            await Task.Delay(PostSpeechTailMs, token).ConfigureAwait(false);
        }
    }

    private async Task<bool> TrySpeakStreamingCloudAsync(
        string clean,
        string pickedVoice,
        Action markStarted,
        CancellationToken token)
    {
        using var decoder = new ProgressiveMp3Decoder();
        BufferedWaveProvider? buffered = null;
#pragma warning disable CS0618
        WasapiOut? outDev = null;
#pragma warning restore CS0618
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration cancelReg = default;
        bool playbackStarted = false;
        int prebufferBytes = 0;
        int totalMp3Bytes = 0;

        void StartStreamingPlayback()
        {
            if (playbackStarted || buffered is null) return;
            token.ThrowIfCancellationRequested();

#pragma warning disable CS0618
            var dev = new WasapiOut(AudioClientShareMode.Shared, WasapiLatencyMs);
#pragma warning restore CS0618
            dev.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is not null) Native.Log("voice playback stopped", e.Exception);
                done.TrySetResult();
            };

            lock (gate)
            {
                if (token.IsCancellationRequested)
                {
                    dev.Dispose();
                    throw new OperationCanceledException(token);
                }
                player = dev;
            }
            outDev = dev;

            dev.Init(new MeteringWaveProvider(buffered));
            cancelReg = token.Register(() =>
            {
                try { dev.Stop(); } catch { }
                done.TrySetResult();
            });

            markStarted();
            playbackStarted = true;
            AppLog.Info("voice", $"started mode={Mode} stream=true voice={pickedVoice}");
            SpeechStarted?.Invoke(clean);
            SetSpeaking(true);
            dev.Play();
        }

        try
        {
            await EdgeTts.SynthesizeStreamAsync(clean, pickedVoice, async chunk =>
            {
                token.ThrowIfCancellationRequested();
                totalMp3Bytes += chunk.Length;
                decoder.Append(chunk.Span);

                while (decoder.TryDecodeNextFrame(out var pcm))
                {
                    token.ThrowIfCancellationRequested();
                    if (buffered is null)
                    {
                        var fmt = decoder.OutputFormat!;
                        buffered = new BufferedWaveProvider(fmt, TimeSpan.FromSeconds(20))
                        {
                            ReadFully = true,
                            DiscardOnBufferOverflow = false,
                        };
                        prebufferBytes = Math.Max(1, fmt.AverageBytesPerSecond * StreamPrebufferMs / 1000);
                    }

                    if (pcm.Length == 0) continue;

                    // Backpressure gently when Edge-TTS delivers faster than real-time playback.
                    while (buffered.BufferedBytes + pcm.Length > buffered.BufferLength - 4096)
                    {
                        if (!playbackStarted)
                            StartStreamingPlayback();
                        await Task.Delay(20, token).ConfigureAwait(false);
                    }

                    buffered.AddSamples(pcm.Span);

                    if (!playbackStarted && buffered.BufferedBytes >= prebufferBytes)
                        StartStreamingPlayback();
                }
            }, token).ConfigureAwait(false);

            // Handle short utterances whose total decoded PCM is below the 120ms prebuffer threshold.
            if (!playbackStarted && buffered is { BufferedBytes: > 0 })
                StartStreamingPlayback();

            if (!playbackStarted)
                return false;

            buffered!.ReadFully = false;
            buffered.CompleteAdding();
            await done.Task.ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            if (!playbackStarted)
            {
                Native.Log("edge tts stream fallback", e);
                return false;
            }

            Native.Log("edge tts stream", e);
            if (buffered is not null)
            {
                buffered.ReadFully = false;
                buffered.CompleteAdding();
                try { await done.Task.ConfigureAwait(false); } catch { }
            }
            return true;
        }
        finally
        {
            cancelReg.Dispose();
            if (outDev is not null)
            {
                lock (gate)
                {
                    if (ReferenceEquals(player, outDev))
                        player = null;
                }
                try { outDev.Stop(); } catch { }
                try { outDev.Dispose(); } catch { }
            }
        }
    }

    private void SetSpeaking(bool on)
    {
        bool changed;
        lock (gate)
        {
            changed = speaking != on;
            speaking = on;
        }
        if (!on) AudioMeter.ResetVoice();
        if (changed) SpeakingChanged?.Invoke(on);
    }

    private async Task PlayAsync(byte[] bytes, bool isMp3, CancellationToken token)
    {
        using var ms = new MemoryStream(bytes);
        using WaveStream reader = isMp3 ? new StreamMediaFoundationReader(ms) : new WaveFileReader(ms);
#pragma warning disable CS0618
        using var outDev = new WasapiOut(AudioClientShareMode.Shared, WasapiLatencyMs);
#pragma warning restore CS0618
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        outDev.PlaybackStopped += (_, e) =>
        {
            if (e.Exception is not null) Native.Log("voice playback stopped", e.Exception);
            done.TrySetResult();
        };

        lock (gate)
        {
            if (token.IsCancellationRequested) return;
            player = outDev;
        }

        try
        {
            outDev.Init(new MeteringWaveProvider(reader));
            outDev.Play();
            using var _ = token.Register(() => { try { outDev.Stop(); } catch { } done.TrySetResult(); });
            await done.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(player, outDev)) player = null;
            }
        }
    }

    /// <summary>Synthesizes WAV bytes using built-in Windows OneCore speech (prefers Ukrainian voice for Cyrillic, else UK male George).</summary>
    public static async Task<byte[]> SynthesizeWindowsAsync(string text, CancellationToken token)
    {
        using var synth = new SpeechSynthesizer();
        var cyrillic = EdgeTts.HasCyrillic(text);
        var preferred = cyrillic
            ? SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("uk", StringComparison.OrdinalIgnoreCase))
              ?? SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            : SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.DisplayName.Contains("George", StringComparison.OrdinalIgnoreCase))
              ?? SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("en-GB", StringComparison.OrdinalIgnoreCase))
              ?? SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        if (preferred is not null) synth.Voice = preferred;
        using var stream = await synth.SynthesizeTextToStreamAsync(text).AsTask(token).ConfigureAwait(false);
        using var netStream = stream.AsStreamForRead();
        using var ms = new MemoryStream();
        await netStream.CopyToAsync(ms, token).ConfigureAwait(false);
        return ms.ToArray();
    }

    public void Dispose()
    {
        bool wasSpeaking;
#pragma warning disable CS0618
        WasapiOut? activePlayer;
#pragma warning restore CS0618
        CancellationTokenSource? toCancel;

        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            wasSpeaking = speaking;
            queue.Clear();
            toCancel = activeCts;
            activeCts = null;
            activePlayer = player;
            player = null;
            speaking = false;
        }

        try { toCancel?.Cancel(); } catch { }
        try { disposeCts.Cancel(); } catch { }
        try { activePlayer?.Stop(); } catch { }
        try { piper.Dispose(); } catch { }
        if (wasSpeaking) SpeakingChanged?.Invoke(false);
    }

    /// <summary>
    /// Frame-by-frame progressive MP3 -> 16-bit PCM decoder built on NAudio's <see cref="Mp3Frame"/>
    /// parser and Windows' built-in <c>msacm32.dll</c> MP3 ACM codec (0 extra NuGet dependencies).
    /// Handles arbitrary WebSocket chunk boundaries cleanly.
    /// </summary>
    private sealed class ProgressiveMp3Decoder : IDisposable
    {
        private const int MaxPendingWithoutFrame = 65536;
        private const int AcmStreamConvertBlockAlign = 0x00000004;

        private byte[] pending = new byte[8192];
        private int pendingOffset;
        private int pendingLen;

        private IntPtr hStream;
        private readonly byte[] srcBuf = new byte[16384];
        private readonly byte[] dstBuf = new byte[65536];
        private GCHandle srcPin;
        private GCHandle dstPin;
        private ACMSTREAMHEADER header;
        private bool prepared;

        public WaveFormat? OutputFormat { get; private set; }

        public void Append(ReadOnlySpan<byte> chunk)
        {
            if (chunk.Length == 0) return;
            Compact();
            EnsureCapacity(pendingLen + chunk.Length);
            chunk.CopyTo(pending.AsSpan(pendingLen));
            pendingLen += chunk.Length;
        }

        public bool TryDecodeNextFrame(out ReadOnlyMemory<byte> pcm)
        {
            pcm = ReadOnlyMemory<byte>.Empty;
            int available = pendingLen - pendingOffset;
            if (available < 4)
            {
                Compact();
                return false;
            }

            using var ms = new MemoryStream(pending, pendingOffset, available, writable: false);
            Mp3Frame? frame;
            try
            {
                frame = Mp3Frame.LoadFromStream(ms);
            }
            catch (EndOfStreamException)
            {
                Compact();
                return false;
            }

            if (frame is null || frame.RawData is null || frame.RawData.Length < frame.FrameLength)
            {
                Compact();
                if (pendingLen > MaxPendingWithoutFrame)
                    throw new InvalidDataException("Invalid MP3 stream: no valid frame found.");
                return false;
            }

            pendingOffset += (int)ms.Position;
            EnsureAcmOpen(frame);

            int written = DecompressFrame(frame);
            pcm = written > 0 ? dstBuf.AsMemory(0, written) : ReadOnlyMemory<byte>.Empty;
            return true;
        }

        private void Compact()
        {
            if (pendingOffset == 0) return;
            int rem = pendingLen - pendingOffset;
            if (rem > 0)
                Buffer.BlockCopy(pending, pendingOffset, pending, 0, rem);
            pendingOffset = 0;
            pendingLen = rem;
        }

        private void EnsureCapacity(int needed)
        {
            if (needed <= pending.Length) return;
            int cap = pending.Length * 2;
            while (cap < needed) cap *= 2;
            Array.Resize(ref pending, cap);
        }

        private void EnsureAcmOpen(Mp3Frame frame)
        {
            if (hStream != IntPtr.Zero) return;
            if (IntPtr.Size != 8)
                throw new PlatformNotSupportedException("ACM progressive decoder expects 64-bit Windows.");

            int channels = frame.ChannelMode == ChannelMode.Mono ? 1 : 2;
            OutputFormat = new WaveFormat(frame.SampleRate, 16, channels);

            var srcFmt = new MPEGLAYER3WAVEFORMAT
            {
                wFormatTag = 0x0055,
                nChannels = (ushort)channels,
                nSamplesPerSec = (uint)frame.SampleRate,
                nAvgBytesPerSec = (uint)Math.Max(1, frame.BitRate / 8),
                nBlockAlign = 1,
                wBitsPerSample = 0,
                cbSize = 12,
                wID = 1,
                fdwFlags = 2,
                nBlockSize = (ushort)frame.FrameLength,
                nFramesPerBlock = 1,
                nCodecDelay = 0,
            };
            var dstFmt = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = (ushort)channels,
                nSamplesPerSec = (uint)frame.SampleRate,
                nAvgBytesPerSec = (uint)(frame.SampleRate * channels * 2),
                nBlockAlign = (ushort)(channels * 2),
                wBitsPerSample = 16,
                cbSize = 0,
            };

            int mmr = acmStreamOpen(out hStream, IntPtr.Zero, ref srcFmt, ref dstFmt, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0);
            if (mmr != 0) throw new InvalidOperationException($"acmStreamOpen failed: {mmr}");

            srcPin = GCHandle.Alloc(srcBuf, GCHandleType.Pinned);
            dstPin = GCHandle.Alloc(dstBuf, GCHandleType.Pinned);
            header = new ACMSTREAMHEADER
            {
                cbStruct = Marshal.SizeOf<ACMSTREAMHEADER>(),
                pbSrc = srcPin.AddrOfPinnedObject(),
                cbSrcLength = srcBuf.Length,
                pbDst = dstPin.AddrOfPinnedObject(),
                cbDstLength = dstBuf.Length,
            };
            mmr = acmStreamPrepareHeader(hStream, ref header, 0);
            if (mmr != 0) throw new InvalidOperationException($"acmStreamPrepareHeader failed: {mmr}");
            prepared = true;
        }

        private int DecompressFrame(Mp3Frame frame)
        {
            if (frame.FrameLength > srcBuf.Length)
                throw new InvalidOperationException($"MP3 frame exceeds decode buffer: {frame.FrameLength}");
            Buffer.BlockCopy(frame.RawData!, 0, srcBuf, 0, frame.FrameLength);
            header.cbSrcLength = frame.FrameLength;
            header.cbSrcLengthUsed = 0;
            header.cbDstLength = dstBuf.Length;
            header.cbDstLengthUsed = 0;
            int mmr = acmStreamConvert(hStream, ref header, AcmStreamConvertBlockAlign);
            if (mmr != 0) throw new InvalidOperationException($"acmStreamConvert failed: {mmr}");
            return header.cbDstLengthUsed;
        }

        public void Dispose()
        {
            if (prepared && hStream != IntPtr.Zero)
            {
                header.cbSrcLength = srcBuf.Length;
                header.cbDstLength = dstBuf.Length;
                acmStreamUnprepareHeader(hStream, ref header, 0);
                prepared = false;
            }
            if (hStream != IntPtr.Zero)
            {
                acmStreamClose(hStream, 0);
                hStream = IntPtr.Zero;
            }
            if (srcPin.IsAllocated) srcPin.Free();
            if (dstPin.IsAllocated) dstPin.Free();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct MPEGLAYER3WAVEFORMAT
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
            public ushort wID;
            public uint fdwFlags;
            public ushort nBlockSize;
            public ushort nFramesPerBlock;
            public ushort nCodecDelay;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ACMSTREAMHEADER
        {
            public int cbStruct;
            public int fdwStatus;
            public IntPtr dwUser;
            public IntPtr pbSrc;
            public int cbSrcLength;
            public int cbSrcLengthUsed;
            public IntPtr dwSrcUser;
            public IntPtr pbDst;
            public int cbDstLength;
            public int cbDstLengthUsed;
            public IntPtr dwDstUser;
            public IntPtr r0, r1, r2, r3, r4, r5, r6, r7, r8, r9;
        }

        [DllImport("msacm32.dll")]
        private static extern int acmStreamOpen(out IntPtr phas, IntPtr had, ref MPEGLAYER3WAVEFORMAT pwfxSrc, ref WAVEFORMATEX pwfxDst, IntPtr pwfltr, IntPtr dwCallback, IntPtr dwInstance, int fdwOpen);
        [DllImport("msacm32.dll")]
        private static extern int acmStreamClose(IntPtr has, int fdwClose);
        [DllImport("msacm32.dll")]
        private static extern int acmStreamPrepareHeader(IntPtr has, ref ACMSTREAMHEADER pash, int fdwPrepare);
        [DllImport("msacm32.dll")]
        private static extern int acmStreamUnprepareHeader(IntPtr has, ref ACMSTREAMHEADER pash, int fdwUnprepare);
        [DllImport("msacm32.dll")]
        private static extern int acmStreamConvert(IntPtr has, ref ACMSTREAMHEADER pash, int fdwConvert);
    }
}
