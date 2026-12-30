using System.Windows;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

public partial class App : System.Windows.Application
{
    void OnStartup(object sender, StartupEventArgs e)
    {
        // The administrator copy does its one job and ends without showing a window.
        if (e.Args is [ElevatedSunshine.Argument, var action])
        {
            Shutdown(ElevatedSunshine.RunElevated(action));
            return;
        }
        if (e.Args is [WindowsUsbipAdmin.SetupArgument, var tablet, var address, var who])
        {
            Shutdown(WindowsUsbipAdmin.RunElevated(WindowsUsbipAdmin.SetupArgument, tablet, address, who));
            return;
        }
        if (e.Args is [WindowsUsbipAdmin.RemoveArgument, .. var whose] && whose.Length <= 1)
        {
            Shutdown(WindowsUsbipAdmin.RunElevated(WindowsUsbipAdmin.RemoveArgument, sid: whose.FirstOrDefault()));
            return;
        }
        if (e.Args is [WindowsComponentAdmin.InstallArgument, var component, var file])
        {
            Shutdown(WindowsComponentAdmin.RunElevated(WindowsComponentAdmin.InstallArgument, component, file));
            return;
        }
        if (e.Args is [WindowsComponentAdmin.RemoveArgument, var installed])
        {
            Shutdown(WindowsComponentAdmin.RunElevated(WindowsComponentAdmin.RemoveArgument, installed));
            return;
        }
        // Two launchers would each think the other's USB server is a leftover and could switch it off.
        _onlyOne = new Mutex(true, @"Local\RemoteLauncher" + DataFolder.Mark, out var first);
        var hidden = e.Args.Contains(Tray.Argument);
        if (!first)
        {
            // Started again: the one that runs comes to the front. An earlier version cannot be asked.
            if (!hidden && !Signal(ShowSignal))
                Dialogs.Show(null, $"{L.Brand}가 이미 켜져 있습니다. 작업 표시줄에서 확인하세요.", L.Brand);
            Shutdown();
            return;
        }
        ShutdownMode = ShutdownMode.OnExplicitShutdown;   // a hidden window is still a running launcher
        var window = new MainWindow();
        Listen(ShowSignal, window.ShowFromTray);
        Listen(QuitSignal, window.QuitIfIdle);
        if (hidden) window.StartHidden();
        else window.Show();
    }

    static string ShowSignal => @"Local\RemoteLauncher.Show" + DataFolder.Mark;
    /// <summary>Set by the installer before it replaces or removes the program.</summary>
    static string QuitSignal => @"Local\RemoteLauncher.Quit" + DataFolder.Mark;

    void Listen(string name, Action then)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => Dispatcher.BeginInvoke(then), null, Timeout.Infinite, false);
        _signals.Add(signal);
    }

    static bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var signal)) return false;
        using (signal)
        {
            AllowSetForegroundWindow(-1);   // this process was just started by the user, the other one was not
            return signal.Set();
        }
    }

    readonly List<EventWaitHandle> _signals = [];

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);

    Mutex? _onlyOne;
}