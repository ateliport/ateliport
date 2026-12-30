using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

// Waits, covers every screen with one colour without taking the focus or the mouse, and goes away.
// What had the focus before, during and after is written beside the program (program names only).
//   OverlayTest.exe [--delay 10] [--cover 2]
static class Program
{
    const int ExStyle = -20;
    const long Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
    const int Longest = 6;   // seconds: it closes by then whatever else happens

    [STAThread]
    static void Main(string[] args)
    {
        var delay = Number(args, "--delay", 10, 0, 60);
        var cover = Number(args, "--cover", 2, 1, Longest);
        // Ends the process even if the window's own timers never run.
        new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(delay + Longest + 2)); Environment.Exit(2); }) { IsBackground = true }.Start();
        Thread.Sleep(TimeSpan.FromSeconds(delay));

        var log = Path.Combine(AppContext.BaseDirectory, "overlay-test.log");
        var file = Environment.ProcessPath is { } own ? Path.Combine(Path.GetDirectoryName(own)!, "overlay-test.log") : log;
        void Note(string text)
        {
            try { File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Note($"before: {Foreground()}");

        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x16)), ShowActivated = false,
            ShowInTaskbar = false, Topmost = true, Focusable = false, Width = 200, Height = 200,
            Content = new TextBlock
            {
                Text = "전환 화면 시험", Foreground = Brushes.White, FontSize = 24,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            SetWindowLongPtr(handle, ExStyle, GetWindowLongPtr(handle, ExStyle) | (nint)(Transparent | ToolWindow | NoActivate));
            // The whole desktop in pixels, over all monitors.
            SetWindowPos(handle, -1, GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79), 0x0010);
        };
        window.ContentRendered += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            GetWindowRect(handle, out var r);
            Note($"shown {r.Right - r.Left}x{r.Bottom - r.Top}, focus taken: {GetForegroundWindow() == handle}, during: {Foreground()}");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(cover) };
            timer.Tick += (_, _) => { timer.Stop(); window.Close(); };
            timer.Start();
        };
        new Application { ShutdownMode = ShutdownMode.OnMainWindowClose }.Run(window);
        Thread.Sleep(500);
        Note($"after: {Foreground()}");
    }

    static int Number(string[] args, string name, int otherwise, int least, int most)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out var value) ? Math.Clamp(value, least, most) : otherwise;
    }

    static string Foreground()
    {
        var handle = GetForegroundWindow();
        if (handle == 0) return "nothing";
        GetWindowThreadProcessId(handle, out var id);
        GetWindowRect(handle, out var r);
        try { return $"{Process.GetProcessById(id).ProcessName} {r.Right - r.Left}x{r.Bottom - r.Top}"; }
        catch (ArgumentException) { return "ended"; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
