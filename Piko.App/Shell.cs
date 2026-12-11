using System.Runtime.InteropServices;

namespace Piko.App;

/// The notification-area icon, its menu and the global shortcuts, on one hidden Win32 window.
sealed class Shell : IDisposable
{
    const int WmDestroy = 0x0002, WmHotkey = 0x0312, WmTray = 0x8001, WmLeftUp = 0x0202, WmRightUp = 0x0205;
    const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NifMessage = 1, NifIcon = 2, NifTip = 4, NifInfo = 16;
    const uint ModAlt = 1, ModControl = 2, ModNoRepeat = 0x4000;

    delegate nint WndProc(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public uint Style;
        public WndProc Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassW(ref WindowClass c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern nint DefWindowProcW(nint w, uint m, nint wp, nint lp);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint w);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint w, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(nint menu, uint flags, nint id, string text);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint w);
    [DllImport("user32.dll")] static extern nint LoadIconW(nint instance, nint name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern nint ExtractIconW(nint instance, string file, int index);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(uint message, ref IconData data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);

    readonly WndProc procedure; // Held so it is not collected while Windows still calls it.
    readonly nint window;
    readonly (string Title, Action Run)[] menu;
    readonly Action open;
    readonly List<Action> hotkeys = [];
    readonly uint taskbarCreated;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);

    public Shell((string, Action)[] menu, Action open)
    {
        this.menu = menu;
        this.open = open;
        procedure = Handle;
        var instance = GetModuleHandleW(null);
        var cls = new WindowClass { Procedure = procedure, Instance = instance, ClassName = "PikoShell" };
        RegisterClassW(ref cls);
        // A top-level (never shown) window, so it hears when the taskbar restarts.
        window = CreateWindowExW(0, "PikoShell", "Piko", 0, 0, 0, 0, 0, 0, 0, instance, 0);
        if (window == 0) throw new InvalidOperationException("Could not create the tray window.");
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        AddIcon();
    }

    IconData Data(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<IconData>(),
        Window = window,
        Id = 1,
        Flags = flags,
        CallbackMessage = WmTray,
        Icon = ExtractIconW(0, Environment.ProcessPath!, 0) is var own && own > 1 ? own : LoadIconW(0, 32512),
        Tip = "Piko",
        Info = "",
        InfoTitle = "",
    };

    void AddIcon()
    {
        var data = Data(NifMessage | NifIcon | NifTip);
        Shell_NotifyIconW(NimAdd, ref data);
    }

    public void Rename(int item, string title) => menu[item].Title = title;

    public void Notify(string title, string text)
    {
        var data = Data(NifInfo);
        data.InfoTitle = title.Length > 63 ? title[..63] : title;
        data.Info = text.Length > 255 ? text[..255] : text;
        Shell_NotifyIconW(NimModify, ref data);
    }

    /// Ctrl+Alt+key, the Mac's Control+Option. False if another app already has it.
    public bool Hotkey(char key, Action run)
    {
        if (!RegisterHotKey(window, hotkeys.Count, ModControl | ModAlt | ModNoRepeat, key)) return false;
        hotkeys.Add(run);
        return true;
    }

    nint Handle(nint w, uint message, nint wParam, nint lParam)
    {
        if (message == WmHotkey && wParam >= 0 && wParam < hotkeys.Count) hotkeys[(int)wParam]();
        else if (message == WmTray && lParam == WmLeftUp) open();
        else if (message == WmTray && lParam == WmRightUp) ShowMenu();
        else if (message == taskbarCreated) AddIcon();
        else if (message != WmDestroy) return DefWindowProcW(w, message, wParam, lParam);
        return 0;
    }

    public void ShowMenu()
    {
        var popup = CreatePopupMenu();
        for (var i = 0; i < menu.Length; i++) AppendMenuW(popup, 0, i + 1, menu[i].Title);
        GetCursorPos(out var p);
        SetForegroundWindow(window);
        var chosen = TrackPopupMenu(popup, 0x0100 | 0x0002, p.X, p.Y, 0, window, 0); // return the choice, right button
        DestroyMenu(popup);
        if (chosen > 0) menu[chosen - 1].Run();
    }

    public void Dispose()
    {
        var data = Data(0);
        Shell_NotifyIconW(NimDelete, ref data);
        DestroyWindow(window);
    }
}
