namespace Uix.Platform.Windows;

/// <summary>Point in physical screen pixels.</summary>
public readonly record struct ScreenPoint(int X, int Y);

/// <summary>Rectangle in physical screen pixels.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public ScreenPoint Center => new(X + (Width / 2), Y + (Height / 2));
}
