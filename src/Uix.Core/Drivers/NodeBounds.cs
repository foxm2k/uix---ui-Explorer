namespace Uix.Core.Drivers;

/// <summary>
/// Snapshot rectangle of a node in physical screen pixels (CLAUDE.md invariant 7), half-open: <c>[Left, Right) × [Top, Bottom)</c>.
/// Core's own type (invariant 1: no Windows types in <c>Uix.Core</c>); drivers convert their native rectangles.
/// </summary>
public readonly record struct NodeBounds(int X, int Y, int Width, int Height)
{
    public int Left => X;

    public int Top => Y;

    /// <summary>Exclusive. 64-bit safe: computed in <see cref="long"/> by the geometry helpers.</summary>
    public long Right => (long)X + Width;

    /// <summary>Exclusive.</summary>
    public long Bottom => (long)Y + Height;

    /// <summary>A rectangle with a positive area.</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary><paramref name="other"/> lies completely inside this rectangle (edges may touch).</summary>
    public bool Contains(NodeBounds other) =>
        other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;

    public override string ToString() => $"{X},{Y},{Width},{Height}";
}
