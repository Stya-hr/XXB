using System.Text.Json.Serialization;

namespace XXB.Core.Abstractions;

public readonly record struct WindowRegion(int X, int Y, int Width, int Height)
{
    public const int ReferenceWidth = 1920;
    public const int ReferenceHeight = 1080;
    public static WindowRegion Full => new(0, 0, ReferenceWidth, ReferenceHeight);

    [JsonIgnore] public int Right => X + Width;
    [JsonIgnore] public int Bottom => Y + Height;

    public WindowRegion Normalize()
    {
        var x = Math.Clamp(X, 0, ReferenceWidth - 1);
        var y = Math.Clamp(Y, 0, ReferenceHeight - 1);
        return new(x, y, Math.Clamp(Width, 1, ReferenceWidth - x), Math.Clamp(Height, 1, ReferenceHeight - y));
    }

    public static WindowRegion FromEdges(int left, int top, int right, int bottom)
    {
        var x = Math.Clamp(left, 0, ReferenceWidth - 1);
        var y = Math.Clamp(top, 0, ReferenceHeight - 1);
        return new(x, y, Math.Clamp(right, x + 1, ReferenceWidth) - x,
            Math.Clamp(bottom, y + 1, ReferenceHeight) - y);
    }

    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
}
