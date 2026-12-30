using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

public class TrayTests
{
    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]     // Quit from the tray
    [InlineData(true, false, true, false)]     // Windows shutting down is never held up
    public void Closing_stays_in_the_tray_only_from_the_close_button(bool keep, bool quitting, bool ending, bool stays) =>
        Assert.Equal(stays, Tray.StaysInTray(keep, quitting, ending));

    [Fact]
    public void The_laptop_offers_what_can_be_done_now()
    {
        Assert.Equal([TrayItem.Open, TrayItem.Connect, TrayItem.TabletOn, TrayItem.Quit],
            Tray.Menu(Role.Client, inSession: false, starting: true, canConnect: true, tabletOn: false));
        Assert.Equal([TrayItem.Open, TrayItem.Disconnect, TrayItem.TabletOff, TrayItem.Quit],
            Tray.Menu(Role.Client, inSession: true, starting: false, canConnect: false, tabletOn: true));
        Assert.Contains(TrayItem.Cancel, Tray.Menu(Role.Client, true, starting: true, false, false));
        Assert.DoesNotContain(TrayItem.Connect, Tray.Menu(Role.Client, false, true, canConnect: false, false));
    }

    [Theory]
    [InlineData(Role.Host)]
    [InlineData(null)]
    public void The_host_and_an_unchosen_side_only_open_and_quit(Role? role) =>
        Assert.Equal([TrayItem.Open, TrayItem.Quit], Tray.Menu(role, false, true, true, true));

    [Fact]
    public void The_sign_in_start_is_quiet() =>
        Assert.Equal("\"C:\\Program Files\\RemoteLauncher\\RemoteLauncher.exe\" --tray",
            Tray.StartCommand(@"C:\Program Files\RemoteLauncher\RemoteLauncher.exe"));

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(300, false, true)]
    [InlineData(301, false, false)]
    [InlineData(0, true, false)]
    public void A_stream_window_that_went_is_covered_only_at_once(int ms, bool minimized, bool covered) =>
        Assert.Equal(covered, Transition.WorthCovering(TimeSpan.FromMilliseconds(ms), minimized));

    [Fact]
    public void The_name_is_the_same_in_both_languages()
    {
        Assert.Equal("Ateliport", L.Brand);
        Assert.Equal(L.AppName.English, L.AppName.Korean);
    }
}
