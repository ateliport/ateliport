using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>Follows the stream window by Windows' own events instead of looking now and then: keeps the dark
/// window under it while it fills its screen in front, and says at once when it goes. Everything here runs on
/// the transition screen's thread.</summary>
sealed class StreamWindowWatch : IDisposable
{
    const uint Foreground = 0x3, MinimizeStart = 0x16, MinimizeEnd = 0x17, Destroyed = 0x8001, Hidden = 0x8003, Moved = 0x800B;

    readonly Action<bool, TimeSpan, bool> _gone;
    readonly Backdrop _backdrop = new();
    readonly nint _window;
    readonly EventProc _proc;   // kept, so that it is not collected while Windows may call it
    readonly List<nint> _hooks = [];
    // A moment before the dark window is taken away: a window on its way out may first stop filling the screen.
    readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(150) };
    bool _said;

    /// <param name="gone">Whether the dark window was under it, how long ago it went, whether it was minimized.</param>
    public StreamWindowWatch(int processId, Action<bool, TimeSpan, bool> gone)
    {
        _gone = gone;
        try
        {
            using var process = Process.GetProcessById(processId);
            _window = process.MainWindowHandle;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        _proc = OnEvent;
        _settle.Tick += (_, _) => { _settle.Stop(); Look(); };
        if (_window == 0) return;
        _hooks.Add(SetWinEventHook(Destroyed, Moved, 0, _proc, (uint)processId, 0, 0));
        _hooks.Add(SetWinEventHook(MinimizeStart, MinimizeEnd, 0, _proc, (uint)processId, 0, 0));
        _hooks.Add(SetWinEventHook(Foreground, Foreground, 0, _proc, 0, 0, 0));
        Look();
        _settle.Start();   // the window may still be on its way to full screen
    }

    /// <summary>The launcher's own screen is over everything: the dark window is no longer needed.</summary>
    public void Clear() => _backdrop.Hide();

    void OnEvent(nint hook, uint what, nint window, int item, int child, uint thread, uint time)
    {
        if (_said) return;
        var ours = window == _window && item == 0 && child == 0;
        if (what != Foreground && !ours) return;
        if (what is Destroyed or Hidden || !IsWindow(_window) || !IsWindowVisible(_window))
        {
            _said = true;
            _settle.Stop();
            var under = _backdrop.IsUp;
            if (under) _backdrop.Raise();
            var since = TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - time));
            _gone(under, since, IsIconic(window));
        }
        else if (what == MinimizeStart)
        {
            _settle.Stop();
            _backdrop.Hide();   // at once: the laptop's screen is what the user asked for
        }
        else if (what is MinimizeEnd or Foreground or Moved)
        {
            if (Wanted(out _)) Look();
            else if (_backdrop.IsUp && !_settle.IsEnabled) _settle.Start();
        }
    }

    bool Wanted(out Rect screen)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var known = GetMonitorInfo(MonitorFromWindow(_window, 2), ref info);
        screen = info.Monitor;
        var covers = known && GetWindowRect(_window, out var at)
            && at.Left <= screen.Left && at.Top <= screen.Top && at.Right >= screen.Right && at.Bottom >= screen.Bottom;
        return Transition.BackdropWanted(IsWindowVisible(_window), IsIconic(_window), covers, GetForegroundWindow() == _window);
    }

    void Look()
    {
        if (_said || !IsWindow(_window)) return;
        if (Wanted(out var screen)) _backdrop.Under(_window, screen.Left, screen.Top, screen.Right - screen.Left, screen.Bottom - screen.Top);
        else _backdrop.Hide();
    }

    public void Dispose()
    {
        _settle.Stop();
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        _backdrop.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect Monitor, Work; public int Flags; }
    delegate void EventProc(nint hook, uint what, nint window, int item, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint min, uint max, nint module, EventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
