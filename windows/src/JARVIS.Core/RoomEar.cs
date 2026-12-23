namespace JARVIS.Core;

/// <summary>
/// Finds where speech starts and pauses in a room that is not silent. The floor is the quietest
/// moment of the last three seconds, so a fan or a video that starts mid-sentence raises it too.
/// </summary>
public sealed class RoomEar
{
    public enum Edge { Began, Ended }

    public bool Voiced { get; private set; }
    public double? Onset { get; private set; }
    public double? LastVoice { get; private set; }
    public double Quiet { get; private set; }

    private readonly List<float> recent = new();   // 50 ms averages
    private float sum;
    private int parts;
    private double above;
    private float loudest;

    public float Floor => recent.Count == 0 ? 0 : recent.Min();

    /// <summary>One window of about 10 ms.</summary>
    public Edge? Hear(float level, double seconds, double end)
    {
        sum += level; parts++;
        if (parts == 5)
        {
            recent.Add(sum / 5); sum = 0; parts = 0;
            if (recent.Count > 60) recent.RemoveAt(0);
        }
        if (recent.Count < 4) return null;   // the first 0.2 s only learn the room
        loudest = Math.Max(level, loudest * 0.998f);
        var line = Voiced ? Math.Max(Math.Max(0.0025f, Floor * 1.8f), loudest * 0.1f) : Math.Max(0.006f, Floor * 3);
        if (level >= line)
        {
            above += seconds; Quiet = Voiced ? 0 : Quiet; LastVoice = Voiced ? end : LastVoice;
            if (!Voiced && above >= 0.039)
            {
                Voiced = true; Quiet = 0; LastVoice = end; Onset = end - above; loudest = level;
                return Edge.Began;
            }
        }
        else
        {
            above = 0; Quiet += seconds;
            if (Voiced && Quiet >= 0.119) { Voiced = false; return Edge.Ended; }
        }
        return null;
    }
}
