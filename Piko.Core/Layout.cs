namespace Piko.Core;

public static class Layout
{
    /// Where each window goes: halves, a half and two quarters, or quarters. Port of SplitScreen.frames.
    public static List<(int X, int Y, int Width, int Height)> Split(int count, string side, int x, int y, int width, int height)
    {
        int half = width / 2, tall = height / 2;
        var left = (X: x, Y: y, Width: half, Height: height);
        var right = (X: x + half, Y: y, Width: width - half, Height: height);
        static (int X, int Y, int Width, int Height) Top((int X, int Y, int Width, int Height) r, int tall) => (r.X, r.Y, r.Width, tall);
        static (int X, int Y, int Width, int Height) Bottom((int X, int Y, int Width, int Height) r, int tall) => (r.X, r.Y + tall, r.Width, r.Height - tall);
        return count switch
        {
            1 => [side == "right" ? right : side == "full" ? (x, y, width, height) : left],
            2 => [left, right],
            3 => [left, Top(right, tall), Bottom(right, tall)],
            _ => [Top(left, tall), Top(right, tall), Bottom(left, tall), Bottom(right, tall)],
        };
    }
}
