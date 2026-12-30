using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>The open page is read again by itself every few seconds and right after something changed.</summary>
public partial class MainWindow
{
    readonly AutoCheck _auto = new();
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// <summary>One more with each action. A look that began in an earlier one shows nothing.</summary>
    long _era;

    void WatchThePage()
    {
        Activated += (_, _) => Changed();
        IsVisibleChanged += (_, _) => Changed();
        _watch.Tick += async (_, _) => await LookIfDue();
        _watch.Start();
    }

    /// <summary>What was read more recently than this is not asked again because something happened.</summary>
    static readonly TimeSpan JustNow = TimeSpan.FromSeconds(5);

    /// <summary>The next look comes soon, and outside a session it also asks the programs and the network again.</summary>
    void Changed()
    {
        if (!_inSession) _pace.Forget(JustNow);
        _auto.Soon();
    }

    async Task LookIfDue()
    {
        if (_busy || _preparing || _refreshing || RolePanel.Visibility == Visibility.Visible) return;
        if (!_auto.Due(DateTime.UtcNow, IsVisible && WindowState != WindowState.Minimized, _inSession)) return;
        _auto.Started();
        var took = Stopwatch.StartNew();
        await RefreshList();
        _auto.Ended(DateTime.UtcNow, took.Elapsed);
    }

    /// <summary>Puts rows into a list only when they differ, so that nothing flickers or loses its place.</summary>
    static void Fill<T>(ItemsControl list, IEnumerable<T> rows, Func<T, T, bool> same)
    {
        var next = rows.ToList();
        if (list.ItemsSource is List<T> now && now.Count == next.Count && now.Zip(next).All(p => same(p.First, p.Second))) return;
        list.ItemsSource = next;
    }
}
