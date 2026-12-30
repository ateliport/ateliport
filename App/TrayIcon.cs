using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace RemoteLauncher.App;

/// <summary>The icon by the clock. Windows' own NotifyIcon is used, which also puts the icon back after
/// Explorer has been restarted. Its menu is one of ours, so that it looks like the rest.</summary>
sealed class TrayIcon : IDisposable
{
    readonly Forms.NotifyIcon _icon = new();
    ContextMenu? _menu;

    public TrayIcon(Action open, Func<IEnumerable<(string Text, Action Run)>> items)
    {
        using var picture = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream;
        _icon.Icon = new System.Drawing.Icon(picture, Forms.SystemInformation.SmallIconSize);
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        _icon.MouseDoubleClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        _icon.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Right) Show(items()); };
        _icon.Visible = true;
    }

    public string Tooltip
    {
        set => _icon.Text = value.Length > 63 ? value[..63] : value;
    }

    public void Say(string title, string text) => _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None);

    void Show(IEnumerable<(string Text, Action Run)> items)
    {
        if (_menu is { IsOpen: true }) _menu.IsOpen = false;
        _menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        foreach (var (text, run) in items)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            _menu.Items.Add(item);
        }
        _menu.IsOpen = true;
        // Without the focus a click elsewhere would not close it.
        if (PresentationSource.FromVisual(_menu) is HwndSource source) SetForegroundWindow(source.Handle);
    }

    public void Dispose()
    {
        // An open menu holds the mouse; it is not to outlive the launcher.
        if (_menu is { IsOpen: true }) _menu.IsOpen = false;
        _icon.Visible = false;
        _icon.Dispose();
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
}
