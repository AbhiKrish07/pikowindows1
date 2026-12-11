using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;

namespace Piko.App;

/// A see-through, shapeless window whose picture is handed to Windows whole.
sealed class Layered : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Extent { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateWindowExW(int ex, string kind, string name, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint w);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint w, int how);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint w, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern nint GetDC(nint w);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint w, nint dc);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(nint w, nint screen, ref Point at, ref Extent size, nint source, ref Point from, int key, ref Blend blend, int flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, int usage, out nint bits, nint section, int offset);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint thing);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint thing);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);

    public nint Window { get; }
    public Point At;
    /// Draw here, then Present. Its units are the Mac's points.
    public CanvasRenderTarget Target { get; }
    public float Scale { get; }
    Extent size;
    readonly nint dc, bitmap, bits;

    /// `width` and `height` are in pixels.
    public Layered(string kind, bool clicksPass, int x, int y, int width, int height, bool onDesktop = false)
    {
        Scale = GetDpiForSystem() / 96f;
        At = new() { X = x, Y = y };
        size = new() { Width = width, Height = height };
        // Layered, no taskbar entry, topmost, never focused.
        var style = 0x00080000 | 0x80 | (onDesktop ? 0 : 0x8) | 0x08000000 | (clicksPass ? 0x20 : 0);
        Window = CreateWindowExW(style, kind, "Piko", unchecked((int)0x80000000), x, y, width, height, 0, 0, 0, 0);
        var screen = GetDC(0);
        dc = CreateCompatibleDC(screen);
        var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        bitmap = CreateDIBSection(dc, ref header, 0, out bits, 0, 0);
        SelectObject(dc, bitmap);
        ReleaseDC(0, screen);
        Target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), width / Scale, height / Scale, 96 * Scale);
        ShowWindow(Window, 8);
        // Under every other window, over the wallpaper.
        if (onDesktop) SetWindowPos(Window, 1, 0, 0, 0, 0, 0x0013);
    }

    public bool Visible { set => ShowWindow(Window, value ? 8 : 0); }

    public void Present(double opacity = 1)
    {
        var pixels = Target.GetPixelBytes();
        Marshal.Copy(pixels, 0, bits, Math.Min(pixels.Length, size.Width * size.Height * 4));
        var screen = GetDC(0);
        var zero = new Point();
        var blend = new Blend { Alpha = (byte)(255 * opacity), Format = 1 };
        UpdateLayeredWindow(Window, screen, ref At, ref size, dc, ref zero, 0, ref blend, 2);
        ReleaseDC(0, screen);
    }

    public void Dispose()
    {
        DestroyWindow(Window);
        DeleteDC(dc);
        DeleteObject(bitmap);
        Target.Dispose();
    }
}

/// Wisp on the desktop: drag to move, drop on the taskbar to sit, click to open the pocket,
/// right-click for the menu, drop files or links on it to keep them.
sealed class PetWindow : IDisposable
{
    delegate nint Procedure(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public uint Style;
        public Procedure Handler;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
    }

    [StructLayout(LayoutKind.Sequential)] struct Rectangle { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassW(ref WindowClass c);
    [DllImport("user32.dll")] static extern nint DefWindowProcW(nint w, uint m, nint wp, nint lp);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Layered.Point p);
    [DllImport("user32.dll")] static extern nint SetCapture(nint w);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern nint LoadCursorW(nint instance, nint name);
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint size, ref Rectangle area, uint flags);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("shell32.dll")] static extern void DragAcceptFiles(nint w, bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFileW(nint drop, uint index, StringBuilder? path, uint size);
    [DllImport("shell32.dll")] static extern void DragFinish(nint drop);

    static Procedure? shared; // Windows keeps calling it, so it must not be collected.
    static PetWindow? current;

    readonly Layered surface;
    readonly DispatcherQueueTimer timer;
    readonly string file;
    readonly Action click, menu;
    readonly Action<IReadOnlyList<string>> dropped;
    readonly int side;
    DateTime happyUntil;
    Layered.Point grab, origin;
    bool held, moved;

    public PetWindow(DispatcherQueue queue, string folder, Action click, Action menu, Action<IReadOnlyList<string>> dropped)
    {
        this.click = click;
        this.menu = menu;
        this.dropped = dropped;
        file = Path.Combine(folder, "windows-pet.json");
        current = this;
        if (shared is null)
        {
            shared = (w, m, wp, lp) => current?.Handle(w, m, wp) ?? DefWindowProcW(w, m, wp, lp);
            var kind = new WindowClass { Handler = shared, ClassName = "PikoPet", Cursor = LoadCursorW(0, 32649) };
            RegisterClassW(ref kind);
        }
        side = (int)(96 * Layered.GetDpiForSystem() / 96);
        var area = WorkArea();
        var (x, y) = (area.Right - side - 34, area.Bottom - side + 2);
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<int[]>(File.ReadAllText(file)) is [var sx, var sy]
                && sx > area.Left - side && sx < area.Right && sy > area.Top - side && sy < area.Bottom) (x, y) = (sx, sy);
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        surface = new Layered("PikoPet", false, x, y, side, side);
        DragAcceptFiles(surface.Window, true);
        timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(66);
        timer.Tick += (_, _) => Paint();
        timer.Start();
        Paint();
    }

    static Rectangle WorkArea()
    {
        var area = new Rectangle();
        SystemParametersInfoW(0x30, 0, ref area, 0);
        return area;
    }

    /// The line being sung, shown in a bubble above Wisp, or null.
    public Func<string?> Singing { get; set; } = () => null;
    Layered? bubble;
    string sung = "";

    void Sing()
    {
        var line = Singing() ?? "";
        var scale = Layered.GetDpiForSystem() / 96f;
        int wide = (int)(260 * scale), tall = (int)(70 * scale);
        var (x, y) = (surface.At.X + (side - wide) / 2, surface.At.Y - tall);
        if (line == sung && (bubble is null || (bubble.At.X == x && bubble.At.Y == y))) return;
        sung = line;
        if (line.Length == 0) { bubble?.Dispose(); bubble = null; return; }
        bubble ??= new Layered("Static", true, x, y, wide, tall);
        bubble.At = new() { X = x, Y = y };
        using (var s = bubble.Target.CreateDrawingSession())
        {
            s.Clear(Draw.Black(0));
            var size = bubble.Target.Size;
            s.FillRoundedRectangle(4, 4, (float)size.Width - 8, (float)size.Height - 8, 18, 18, Draw.Black(0.7));
            using var font = Draw.Font(14, 600);
            font.WordWrapping = Microsoft.Graphics.Canvas.Text.CanvasWordWrapping.WholeWord;
            font.HorizontalAlignment = Microsoft.Graphics.Canvas.Text.CanvasHorizontalAlignment.Center;
            font.VerticalAlignment = Microsoft.Graphics.Canvas.Text.CanvasVerticalAlignment.Center;
            s.DrawText("♪ " + line, new Windows.Foundation.Rect(12, 4, size.Width - 24, size.Height - 8), Draw.White(1), font);
        }
        bubble.Present();
    }

    Layered? shadow;
    DispatcherQueueTimer? trailing;

    /// A little Wisp that stays beside the mouse. Clicks pass through it.
    public bool Beside
    {
        set
        {
            if (value == (shadow is not null)) return;
            if (!value) { trailing?.Stop(); shadow?.Dispose(); shadow = null; return; }
            var size = (int)(44 * Layered.GetDpiForSystem() / 96f);
            var small = shadow = new Layered("Static", true, 0, 0, size, size);
            double x = 0, y = 0;
            trailing = DispatcherQueue.GetForCurrentThread().CreateTimer();
            trailing.Interval = TimeSpan.FromMilliseconds(33);
            trailing.Tick += (_, _) =>
            {
                if (!GetCursorPos(out var at)) return;
                x += (at.X + 20 - x) * 0.25;
                y += (at.Y + 20 - y) * 0.25;
                small.At = new() { X = (int)x, Y = (int)y };
                using (var s = small.Target.CreateDrawingSession())
                {
                    s.Clear(Draw.Black(0));
                    var half = small.Target.Size.Width / 2;
                    Wisp.Paint(s, half, half, half * 1.6, PetState.Idle, Environment.TickCount64 / 1000.0);
                }
                small.Present();
            };
            trailing.Start();
        }
    }

    /// Put away while ambient mode has its own Wisp.
    public bool Hidden
    {
        set
        {
            if (value) { timer.Stop(); bubble?.Dispose(); bubble = null; sung = ""; }
            else timer.Start();
            surface.Visible = !value;
            if (shadow is not null) shadow.Visible = !value;
        }
    }

    DateTime bouncedAt;

    PetState? trying;
    DateTime tryingUntil;

    /// A few seconds of one mood, from Settings.
    public void Try(PetState mood)
    {
        trying = mood;
        tryingUntil = DateTime.UtcNow.AddSeconds(4);
        if (mood == PetState.Happy) bouncedAt = DateTime.UtcNow;
    }

    public void Celebrate()
    {
        happyUntil = DateTime.UtcNow.AddSeconds(2);
        bouncedAt = DateTime.UtcNow;
    }

    /// Twenty minutes with no keyboard or mouse and it dozes off.
    static bool Idle()
    {
        var info = new LastInput { Size = 8 };
        return GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount - info.Time) > 20 * 60 * 1000;
    }

    void Paint()
    {
        var state = trying is { } mood && DateTime.UtcNow < tryingUntil ? mood : DateTime.UtcNow < happyUntil ? PetState.Happy : Idle() ? PetState.Sleeping : PetState.Idle;
        using (var s = surface.Target.CreateDrawingSession())
        {
            s.Clear(Draw.Black(0));
            var half = surface.Target.Size.Width / 2;
            // Stretched while carried, a wobble after being put down, a gulp after being fed.
            var seconds = (DateTime.UtcNow - bouncedAt).TotalSeconds;
            var squash = held && moved ? -0.08f : seconds < 0.9 ? (float)(Math.Sin(seconds * 18) * 0.16 * (1 - seconds / 0.9)) : 0;
            var now = Environment.TickCount64 / 1000.0;
            // Every so often when idle: a hop, a stretch or a wiggle.
            var antic = now % 17;
            var acting = state == PetState.Idle && !held && antic < 1.2 ? (int)(now / 17) % 3 : -1;
            var swing = Math.Sin(antic / 1.2 * Math.PI);
            var hop = acting == 0 ? (float)(-swing * 9) : 0;
            if (acting == 1) squash -= (float)(swing * 0.12);
            var degrees = acting == 2 ? Math.Sin(antic * 16) * swing * 9 : 0;
            double lookX = 0, lookY = 0;
            if (GetCursorPos(out var pointer))
            {
                lookX = Math.Clamp((pointer.X - surface.At.X - side / 2) / 300.0, -1, 1);
                lookY = Math.Clamp((pointer.Y - surface.At.Y - side / 2) / 300.0, -1, 1);
            }
            s.Transform = System.Numerics.Matrix3x2.CreateScale(1 + squash, 1 - squash, new System.Numerics.Vector2((float)half, (float)half * 1.7f))
                * System.Numerics.Matrix3x2.CreateTranslation(0, hop);
            Wisp.Paint(s, half, half, 96, state, now, degrees, lookX, lookY, held && moved);
        }
        surface.Present();
        Sing();
    }

    nint? Handle(nint window, uint message, nint wParam)
    {
        switch (message)
        {
            case 0x201: // left down
                held = true;
                moved = false;
                GetCursorPos(out grab);
                origin = surface.At;
                SetCapture(window);
                return 0;
            case 0x200 when held: // move
                GetCursorPos(out var now);
                int dx = now.X - grab.X, dy = now.Y - grab.Y;
                if (!moved && dx * dx + dy * dy < 25) return 0;
                moved = true;
                surface.At = new() { X = origin.X + dx, Y = origin.Y + dy };
                Paint();
                return 0;
            case 0x202 when held: // left up
                held = false;
                ReleaseCapture();
                if (!moved) { click(); return 0; }
                bouncedAt = DateTime.UtcNow;
                // Dropped near the taskbar, it sits on it.
                var bottom = WorkArea().Bottom - side + 2;
                if (surface.At.Y > bottom - 45) surface.At.Y = bottom;
                try { File.WriteAllText(file, JsonSerializer.Serialize(new[] { surface.At.X, surface.At.Y })); }
                catch (IOException) { }
                Paint();
                return 0;
            case 0x205: // right up
                menu();
                return 0;
            case 0x233: // files dropped
                var count = DragQueryFileW(wParam, 0xFFFFFFFF, null, 0);
                List<string> paths = [];
                for (uint i = 0; i < count; i++)
                {
                    var path = new StringBuilder(1024);
                    if (DragQueryFileW(wParam, i, path, 1024) > 0) paths.Add(path.ToString());
                }
                DragFinish(wParam);
                dropped(paths);
                Celebrate();
                return 0;
            default:
                return null;
        }
    }

    public void Dispose()
    {
        timer.Stop();
        Beside = false;
        bubble?.Dispose();
        surface.Dispose();
        current = null;
    }
}
