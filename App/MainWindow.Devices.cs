using System.Windows.Interop;

namespace RemoteLauncher.App;

/// <summary>When devices come and go on this PC: noted in the log, and no helper is started right then.</summary>
public partial class MainWindow
{
    long _devicesChanged;
    DateTime _devicesLogged;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(DeviceMessages);
    }

    IntPtr DeviceMessages(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int DeviceChange = 0x0219, NodesChanged = 0x0007;
        if (message != DeviceChange || wParam != NodesChanged) return IntPtr.Zero;
        Interlocked.Exchange(ref _devicesChanged, DateTime.UtcNow.Ticks);
        _auto.Soon();
        // One plug makes a burst of these.
        if (_role == Core.Role.Client && DateTime.UtcNow - _devicesLogged > TimeSpan.FromSeconds(3))
        {
            _devicesLogged = DateTime.UtcNow;
            _log.Add("장치 구성 변화");
        }
        return IntPtr.Zero;
    }
}
