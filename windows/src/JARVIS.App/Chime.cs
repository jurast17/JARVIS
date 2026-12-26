#pragma warning disable CS0618
using System.IO;
using NAudio.Wave;

namespace JARVIS.App;

/// <summary>
/// Synthesizes a clean futuristic harmonic chime in memory (zero audio files, zero API calls)
/// for timers, alarms, reminders, and scheduled autonomous tasks.
/// </summary>
internal static class Chime
{
    private const int SampleRate = 24000;

    public static void Play(bool subtle = false)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var pcm = Synthesize(subtle);
                var fmt = new WaveFormat(SampleRate, 16, 1);
                var ms = new MemoryStream(pcm);
                var reader = new RawSourceWaveStream(ms, fmt);
                var output = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 120);
                output.PlaybackStopped += (_, _) =>
                {
                    try { output.Dispose(); } catch { }
                    try { reader.Dispose(); } catch { }
                    try { ms.Dispose(); } catch { }
                };
                output.Init(reader);
                output.Play();
            }
            catch (Exception e)
            {
                Native.Log("chime", e);
            }
        });
    }

    private static byte[] Synthesize(bool subtle)
    {
        var durationSec = subtle ? 0.38 : 0.62;
        var count = (int)(SampleRate * durationSec);
        var buf = new byte[count * 2];
        var gain = subtle ? 0.14 : 0.24;

        // Rising E-major shimmer triad: E5 -> B5 -> E6
        (double Freq, double Start, double Decay)[] notes = subtle
            ? new[] { (659.25, 0.00, 9.0), (987.77, 0.07, 8.0) }
            : new[] { (659.25, 0.00, 6.0), (987.77, 0.10, 5.5), (1318.51, 0.20, 4.8) };

        for (int i = 0; i < count; i++)
        {
            var t = (double)i / SampleRate;
            double sample = 0;
            foreach (var (freq, start, decay) in notes)
            {
                var dt = t - start;
                if (dt < 0) continue;
                var attack = Math.Min(1.0, dt / 0.012);
                var env = attack * Math.Exp(-decay * dt);
                sample += env * (0.78 * Math.Sin(2 * Math.PI * freq * dt) + 0.22 * Math.Sin(2 * Math.PI * freq * 2 * dt));
            }
            var clamped = Math.Clamp(sample * gain, -1.0, 1.0);
            var pcm16 = (short)Math.Round(clamped * short.MaxValue);
            buf[i * 2] = (byte)(pcm16 & 0xFF);
            buf[i * 2 + 1] = (byte)((pcm16 >> 8) & 0xFF);
        }
        return buf;
    }
}
