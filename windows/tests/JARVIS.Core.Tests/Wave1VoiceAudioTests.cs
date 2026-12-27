using JARVIS.Core;

namespace JARVIS.Core.Tests;

public class Wave1VoiceAudioTests
{
    private static float[] Sine(double hz, int rate, double seconds) =>
        Enumerable.Range(0, (int)(rate * seconds)).Select(i => (float)Math.Sin(2 * Math.PI * hz * i / rate)).ToArray();

    private static double Rms(ReadOnlySpan<float> x, int skip)
    {
        double sum = 0;
        int n = x.Length - 2 * skip;
        for (int i = skip; i < x.Length - skip; i++) sum += (double)x[i] * x[i];
        return Math.Sqrt(sum / n);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("Yeah.")]
    [InlineData("yep")]
    [InlineData("sure")]
    [InlineData("OK")]
    [InlineData("confirm")]
    [InlineData("approve")]
    [InlineData("go ahead")]
    [InlineData("do it")]
    [InlineData("так")]
    [InlineData("Так!")]
    [InlineData("да")]
    [InlineData("добре")]
    [InlineData("підтверджую")]
    [InlineData("давай")]
    [InlineData("виконуй")]
    public void MatchConfirmationApprovesEnAndUaWhenQuiet(string spoken)
    {
        Assert.Equal(ConfirmationAnswer.Approve, OpenTalk.MatchConfirmation(spoken, ambientAudioActive: false, ownerVerified: false));
    }

    [Theory]
    [InlineData("no")]
    [InlineData("nope")]
    [InlineData("cancel")]
    [InlineData("stop")]
    [InlineData("abort")]
    [InlineData("don't")]
    [InlineData("ні")]
    [InlineData("скасуй")]
    [InlineData("не треба")]
    [InlineData("стоп")]
    [InlineData("відміна")]
    [InlineData("Jarvis, no")]
    [InlineData("Джарвіс, скасуй")]
    public void MatchConfirmationAlwaysDeniesEvenUnderAmbientAudio(string spoken)
    {
        Assert.Equal(ConfirmationAnswer.Deny, OpenTalk.MatchConfirmation(spoken, ambientAudioActive: false, ownerVerified: false));
        Assert.Equal(ConfirmationAnswer.Deny, OpenTalk.MatchConfirmation(spoken, ambientAudioActive: true, ownerVerified: false));
        Assert.Equal(ConfirmationAnswer.Deny, OpenTalk.MatchConfirmation(spoken, ambientAudioActive: true, ownerVerified: true));
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("yeah")]
    [InlineData("ok")]
    [InlineData("sure")]
    [InlineData("так")]
    [InlineData("да")]
    [InlineData("добре")]
    public void MatchConfirmationBlocksBareAffirmationDuringAmbientAudioWhenUnverified(string bare)
    {
        // Critical safety guard: TV/videos/roommates cannot approve risky actions with bare "yes"/"так".
        Assert.Equal(ConfirmationAnswer.NeedExplicit, OpenTalk.MatchConfirmation(bare, ambientAudioActive: true, ownerVerified: false));
        // Owner voiceprint verification permits natural bare confirmations even with music/TV playing.
        Assert.Equal(ConfirmationAnswer.Approve, OpenTalk.MatchConfirmation(bare, ambientAudioActive: true, ownerVerified: true));
    }

    [Theory]
    [InlineData("Jarvis yes")]
    [InlineData("Hey Jarvis, yes.")]
    [InlineData("Джарвіс так")]
    [InlineData("Привіт, Джарвіс, так")]
    [InlineData("confirm")]
    [InlineData("approve")]
    [InlineData("підтверджую")]
    public void MatchConfirmationAcceptsWakePrefixOrExplicitPhraseDuringAmbientAudio(string explicitPhrase)
    {
        Assert.Equal(ConfirmationAnswer.Approve, OpenTalk.MatchConfirmation(explicitPhrase, ambientAudioActive: true, ownerVerified: false));
    }

    [Fact]
    public void MatchConfirmationIgnoresUnrelatedSpeechAndPreservesExistingKindBehavior()
    {
        Assert.Equal(ConfirmationAnswer.None, OpenTalk.MatchConfirmation("open Chrome", ambientAudioActive: false, ownerVerified: true));
        Assert.Equal(ConfirmationAnswer.None, OpenTalk.MatchConfirmation("   ", ambientAudioActive: false, ownerVerified: true));
        // Existing OpenTalk.Kind filler semantics remain backwards-compatible.
        Assert.Equal(OpenTalkKind.Ignore, OpenTalk.Kind("yes"));
        Assert.Equal(OpenTalkKind.Ignore, OpenTalk.Kind("так"));
        Assert.Equal(OpenTalkKind.Stop, OpenTalk.Kind("stop"));
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(32000)]
    [InlineData(24000)]
    [InlineData(16000)]
    [InlineData(8000)]
    public void SimdResamplerMatchesSpanAndPreservesSignalAccuracy(int rate)
    {
        var input = Sine(1000, rate, 0.5);
        var fromList = AudioMath.Resample((IReadOnlyList<float>)input, rate);
        var destLen = AudioMath.ResampledLength(input.Length, rate);
        var fromSpan = new float[destLen];
        var written = AudioMath.Resample(input.AsSpan(), fromSpan.AsSpan(), rate);

        Assert.Equal(8000, written);
        Assert.Equal(8000, fromList.Length);
        Assert.InRange(Rms(fromSpan, 200), 0.68, 0.73);

        for (int i = 0; i < written; i++)
            Assert.True(MathF.Abs(fromList[i] - fromSpan[i]) < 1e-5f, $"Mismatch at sample {i}");
    }

    [Fact]
    public void SimdResamplerRejectsAliasingAboveNyquistAndSupportsZeroAllocDecode()
    {
        var highFreq = Sine(11000, 48000, 0.5);
        var resampled = AudioMath.Resample(highFreq.AsSpan(), 48000);
        Assert.True(Rms(resampled, 200) < 0.015, $"Aliasing RMS too high: {Rms(resampled, 200)}");

        var floatBytes = new[] { 0.25f, -0.75f, 0.5f, 1.5f }.SelectMany(BitConverter.GetBytes).ToArray();
        Span<float> decoded = stackalloc float[4];
        var count = AudioMath.DecodeMono(floatBytes, SampleKind.Float32, 1, decoded, out var peak);
        Assert.Equal(4, count);
        Assert.Equal(1.0f, peak, 4);
        Assert.Equal(0.25f, decoded[0], 4);
        Assert.Equal(-0.75f, decoded[1], 4);
        Assert.Equal(1.0f, decoded[3], 4);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(192)]
    [InlineData(513)]
    public void SimdVectorMathMatchesScalarAcrossAllTailLengths(int length)
    {
        var a = new float[length];
        var b = new float[length];
        double expectedDot = 0, expectedSq = 0;
        for (int i = 0; i < length; i++)
        {
            a[i] = MathF.Sin(i * 0.13f + 0.2f);
            b[i] = MathF.Cos(i * 0.07f - 0.1f);
            expectedDot += (double)a[i] * b[i];
            expectedSq += (double)a[i] * a[i];
        }

        Assert.InRange(Math.Abs(AudioMath.DotProduct(a, b) - expectedDot), 0, 1e-3);
        Assert.InRange(Math.Abs(AudioMath.ComputeRms(a) - Math.Sqrt(expectedSq / length)), 0, 1e-4);
        Assert.InRange(AudioMath.CosineSimilarity(a, a), 0.9999f, 1.0001f);
    }

    [Fact]
    public void ParakeetThreadsClampsToTwoThroughFourWithoutBreakingLegacyThreads()
    {
        Assert.Equal(2, AudioMath.ParakeetThreads(1));
        Assert.Equal(2, AudioMath.ParakeetThreads(4));
        Assert.Equal(3, AudioMath.ParakeetThreads(6));
        Assert.Equal(4, AudioMath.ParakeetThreads(8));
        Assert.Equal(4, AudioMath.ParakeetThreads(32));

        // Legacy Threads() contract remains intact for existing Whisper/quality tests.
        Assert.Equal(7, AudioMath.Threads(8));
        Assert.Equal(8, AudioMath.Threads(32));
    }

    [Fact]
    public void MeetingSessionBufferSupportsSpeakerRenamingAndThreadSafeConcurrentAccess()
    {
        var buf = new MeetingSessionBuffer();
        var t0 = DateTimeOffset.UtcNow;
        buf.Start("Architecture Review");

        buf.AddSegment("Speaker 1", "Let's review the voice pipeline.", t0);
        buf.AddSegment("You", "Sounds good, latency is down to 300ms.", t0.AddSeconds(10));
        buf.AddSegment("Speaker 1", "Great, ship Kokoro too.", t0.AddSeconds(20));

        var updated = buf.RenameSpeaker("speaker 1", "Alex");
        Assert.Equal(2, updated);

        // Subsequent segments under the old diarized label automatically inherit the renamed label.
        buf.AddSegment("Speaker 1", "I will test it tomorrow.", t0.AddSeconds(35));

        var snap = buf.Snapshot();
        Assert.Equal(4, snap.Count);
        Assert.Equal("Alex", snap[0].Speaker);
        Assert.Equal("You", snap[1].Speaker);
        Assert.Equal("Alex", snap[2].Speaker);
        Assert.Equal("Alex", snap[3].Speaker);
        Assert.Equal(new[] { "Alex", "You" }, buf.Speakers());

        // Stress test concurrent writers, readers, searches, and renames.
        var stress = new MeetingSessionBuffer();
        stress.Start("Concurrent Test");
        Parallel.For(0, 120, i =>
        {
            var spk = (i % 3) switch { 0 => "You", 1 => "Speaker 1", _ => "Speaker 2" };
            stress.AddSegment(spk, $"Message payload number {i} for verification", t0.AddSeconds(i * 10));
            if (i % 15 == 0) _ = stress.Snapshot();
            if (i % 20 == 0) _ = stress.Search("payload");
            if (i == 60) stress.RenameSpeaker("Speaker 2", "Dana");
            if (i % 25 == 0) _ = stress.FullTranscriptText(4000);
        });

        Assert.True(stress.Count > 0);
        var finalSpeakers = stress.Speakers();
        Assert.Contains("Dana", finalSpeakers);
        Assert.DoesNotContain("Speaker 2", finalSpeakers);
    }
}
