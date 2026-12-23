namespace JARVIS.Core;

/// <summary>
/// Tracks phrases recently spoken by J.A.R.V.I.S. so microphone pickup of its own speaker output
/// is filtered out while explicit barge-in commands (stop/стоп/wake word) always pass through.
/// </summary>
public sealed class SelfEcho
{
    public const int WindowSeconds = 12;
    public const int MaxEntries = 8;

    private readonly object gate = new();
    private readonly List<(string Key, HashSet<string> Words, DateTimeOffset At)> recent = new();

    public void Record(string spoken, DateTimeOffset now)
    {
        var key = Router.Key(spoken);
        if (key.Length == 0) return;
        var words = new HashSet<string>(Core.Text.Split(key, ' '), StringComparer.Ordinal);
        lock (gate)
        {
            PruneLocked(now);
            recent.Add((key, words, now));
            if (recent.Count > MaxEntries) recent.RemoveRange(0, recent.Count - MaxEntries);
        }
    }

    public bool IsEcho(string heard, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(heard)) return false;

        // Explicit stops/off commands and bare wake-word calls always break through.
        if (OpenTalk.Kind(heard) is OpenTalkKind.Stop or OpenTalkKind.Off) return false;
        if (OpenTalk.Calls(heard)) return false;

        // If prefixed with wake word ("Jarvis ..."), check the remainder so "Jarvis ready at your service"
        // is still caught as self-echo while "Jarvis mute" / "Джарвіс відкрий Paint" breaks through.
        var candidate = OpenTalk.Direct(heard) ?? heard;
        if (OpenTalk.Kind(candidate) is OpenTalkKind.Stop or OpenTalkKind.Off) return false;

        var heardKey = Router.Key(candidate);
        if (heardKey.Length == 0) return false;
        var heardWords = Core.Text.Split(heardKey, ' ');
        if (heardWords.Count == 0) return false;

        lock (gate)
        {
            PruneLocked(now);
            if (recent.Count == 0) return false;

            if (heardKey.Length >= 4)
            {
                foreach (var entry in recent)
                    if (entry.Key.Contains(heardKey, StringComparison.Ordinal))
                        return true;
            }

            if (heardWords.Count >= 2)
            {
                var spokenBag = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in recent) spokenBag.UnionWith(entry.Words);
                int matches = 0;
                foreach (var w in heardWords)
                    if (spokenBag.Contains(w)) matches++;
                if ((double)matches / heardWords.Count >= 0.6) return true;
            }
        }
        return false;
    }

    public void Clear()
    {
        lock (gate) recent.Clear();
    }

    private void PruneLocked(DateTimeOffset now)
    {
        var cutoff = now.AddSeconds(-WindowSeconds);
        recent.RemoveAll(e => e.At < cutoff);
    }
}
