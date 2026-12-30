using System.Windows;
using System.Windows.Interop;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>The window may be away while the launcher keeps running by the clock.</summary>
public partial class MainWindow
{
    TrayIcon? _tray;
    bool _quitting, _windowsEnding;
    /// <summary>Opened by the uninstaller, which waits for this window: closing it ends the launcher.</summary>
    bool _undoOnly;

    void SetUpTray()
    {
        _tray = new TrayIcon(ShowFromTray, TrayItems);
        ShowTooltip();
    }

    void ShowTooltip()
    {
        if (_tray is null) return;
        _tray.Tooltip = RolePanel.Visibility == Visibility.Visible || Heading.Text.Length == 0
            ? L.AppName : $"{L.AppName} · {Heading.Text}";
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>A start at sign-in: everything runs as usual and no window is shown.</summary>
    public async void StartHidden()
    {
        new WindowInteropHelper(this).EnsureHandle();   // device changes are heard from the start
        if (_settings.LastRole is { } role) await ShowStatus(role);
    }

    IEnumerable<(string, Action)> TrayItems()
    {
        var chosen = RolePanel.Visibility == Visibility.Visible ? (Role?)null : _role;
        var canConnect = !_busy && !_preparing && StartButton.Visibility == Visibility.Visible && StartButton.IsEnabled;
        return Tray.Menu(chosen, _inSession, _session?.Starting != false, canConnect, _settings.TabletOn == true)
            .Select<TrayItem, (string, Action)>(item => item switch
            {
                TrayItem.Open => (L.Open, ShowFromTray),
                TrayItem.Connect => (L.Connect, () => { ShowFromTray(); Start_Click(this, new RoutedEventArgs()); }),
                TrayItem.Disconnect => (L.Disconnect, () => End_Click(this, new RoutedEventArgs())),
                TrayItem.Cancel => (L.Cancel, () => End_Click(this, new RoutedEventArgs())),
                TrayItem.TabletOn => (L.TurnTabletOn, () => SwitchTablet(true)),
                TrayItem.TabletOff => (L.TurnTabletOff, () => SwitchTablet(false)),
                _ => (L.Quit, Quit),
            });
    }

    void SwitchTablet(bool on)
    {
        if (!TabletBox.IsEnabled) return;
        // Switching it on may ask which device, or for an approval.
        if (on) ShowFromTray();
        TabletBox.IsChecked = on;
        Tablet_Click(this, new RoutedEventArgs());
    }

    /// <summary>The same questions as closing the window: nothing ends a session or half a change.</summary>
    void Quit()
    {
        if (_inSession || _busy) ShowFromTray();
        _quitting = true;
        try { Close(); }
        finally { _quitting = false; }
    }

    /// <summary>Asked by the installer before an upgrade or removal. A session, or a change half done, is left
    /// alone; the installer then says what to do.</summary>
    public void QuitIfIdle()
    {
        if (!_inSession && !(_busy && SetupPanel.Visibility == Visibility.Visible)) Quit();
    }

    /// <summary>True when the close button only put the window away.</summary>
    bool PutAway()
    {
        if (_tray is null || !Tray.StaysInTray(_settings.CloseToTray, _quitting || _undoOnly, _windowsEnding)) return false;
        Hide();
        if (!_settings.TrayHintShown)
        {
            _settings.TrayHintShown = true;
            _settings.Save();
            _tray.Say(L.AppName, $"창을 닫아도 작업 표시줄 오른쪽 알림 영역에 남아 있습니다. {L.Setup.Named("의", "화면")} '{L.WhenClose.Text}'에서 바꿉니다.");
        }
        return true;
    }

    void ShowTraySettings()
    {
        (_settings.CloseToTray ? ToTrayRadio : QuitRadio).IsChecked = true;
        StartBox.IsChecked = StartWithWindows.IsOn;
    }

    void Close_Click(object sender, RoutedEventArgs e)
    {
        _settings.CloseToTray = ToTrayRadio.IsChecked == true;
        _settings.Save();
    }

    void StartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        try { StartWithWindows.Set(StartBox.IsChecked == true); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            SetupSummary.Text = $"바꾸지 못했습니다. {Failure.Say(ex)}";
        }
        StartBox.IsChecked = StartWithWindows.IsOn;
    }

    protected override void OnClosed(EventArgs e)
    {
        _tray?.Dispose();
        _tray = null;
        _usbipLife.Cancel();
        base.OnClosed(e);
        System.Windows.Application.Current.Shutdown();
    }
}
