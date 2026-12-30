using System.Runtime.InteropServices;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>A still, dark window kept directly under the stream window, so that whatever takes that window away
/// uncovers this and not the laptop's screen. A plain Windows window: nothing is drawn while it waits. It takes
/// no focus and no clicks and is not in Alt+Tab, and it goes with the process that made it.</summary>
sealed class Backdrop : IDisposable
{
    const string ClassName = "RemoteLauncherBackdrop";
    const int Popup = unchecked((int)0x80000000), Layered = 0x80000, ClickThrough = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
    const uint NoSize = 0x1, NoMove = 0x2, DoNotActivate = 0x10, Show = 0x40, Hide_ = 0x80;
    static bool _registered;
    readonly nint _window;

    public bool IsUp { get; private set; }

    public Backdrop()
    {
        var instance = GetModuleHandle(null);
        if (!_registered)
        {
            var user32 = GetModuleHandle("user32.dll");
            var kind = new WindowClass
            {
                Size = Marshal.SizeOf<WindowClass>(), Procedure = GetProcAddress(user32, "DefWindowProcW"), Instance = instance,
                Background = CreateSolidBrush(0x0E0E0E), Name = ClassName,
            };
            _registered = RegisterClassEx(ref kind) != 0;
        }
        _window = CreateWindowEx(Layered | ClickThrough | ToolWindow | NoActivate, ClassName, L.Brand + " backdrop", Popup,
            0, 0, 1, 1, 0, 0, instance, 0);
        SetLayeredWindowAttributes(_window, 0, 255, 2);
    }

    /// <summary>Lays it over the monitor of <paramref name="stream"/>, just below that window.</summary>
    public void Under(nint stream, int x, int y, int width, int height)
    {
        IsUp = SetWindowPos(_window, stream, x, y, width, height, DoNotActivate | Show);
        UpdateWindow(_window);
    }

    /// <summary>In front of everything: the stream window is gone.</summary>
    public void Raise() => SetWindowPos(_window, -1, 0, 0, 0, 0, NoSize | NoMove | DoNotActivate | Show);

    public void Hide()
    {
        if (!IsUp) return;
        IsUp = false;
        SetWindowPos(_window, -2, 0, 0, 0, 0, NoSize | NoMove | DoNotActivate | Hide_);
    }

    public void Dispose()
    {
        IsUp = false;
        DestroyWindow(_window);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public int Size, Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu;
        public string Name;
        public nint SmallIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern nint GetProcAddress(nint module, string name);
    [DllImport("gdi32.dll")] static extern nint CreateSolidBrush(int color);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW")] static extern ushort RegisterClassEx(ref WindowClass kind);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    static extern nint CreateWindowEx(int extended, string kind, string title, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint window, int color, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool UpdateWindow(nint window);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint window);
}
