namespace SupOCR.Domain;

/// <summary>Axis-aligned integer rectangle in video pixel space.</summary>
public readonly record struct Rect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static Rect FromBounds(int x0, int y0, int x1, int y1)
        => new(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));

    public Rect Intersect(Rect other)
    {
        int x0 = Math.Max(X, other.X);
        int y0 = Math.Max(Y, other.Y);
        int x1 = Math.Min(Right, other.Right);
        int y1 = Math.Min(Bottom, other.Bottom);
        return x1 <= x0 || y1 <= y0 ? default : FromBounds(x0, y0, x1, y1);
    }

    public bool Contains(Rect other)
        => other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;

    public override string ToString() => $"{X},{Y} {Width}x{Height}";
}
