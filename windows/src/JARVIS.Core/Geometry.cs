namespace JARVIS.Core;

/// <summary>A point on the desktop. Stands in for CGPoint.</summary>
public readonly record struct PointD(double X, double Y);

/// <summary>A rectangle on the desktop, top left origin. Stands in for CGRect.</summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public static readonly RectD Zero = new(0, 0, 0, 0);
    public double MinX => X;
    public double MinY => Y;
    public double MaxX => X + Width;
    public double MaxY => Y + Height;

    /// <summary>Like CGRect.contains: the left and top edges are inside, the right and bottom are not.</summary>
    public bool Contains(PointD p) => p.X >= MinX && p.X < MaxX && p.Y >= MinY && p.Y < MaxY;
}
