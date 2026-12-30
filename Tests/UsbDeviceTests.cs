using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>Which devices may be chosen, and the list of those that were.</summary>
public class UsbDeviceTests
{
    static UsbFit Judge(string id, string parts, string kinds = "", string hid = "") => UsbKinds.Judge(id,
        parts.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('/')).Select(p => $@"USB\Class_{p[0]}&SubClass_{p[1]}&Prot_{p[2]}"),
        kinds.Split(' '), hid.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(u => $"HID_DEVICE_UP:{u.Split('/')[0]}_U:{u.Split('/')[1]}")).Fit;

    [Theory]
    // A tablet and a pad stay free although a mouse or a sound card is in them.
    [InlineData("56a/374", "03/01/02 03/00/00", "HIDClass", "0001/0002 000D/0001", UsbFit.Fine)]
    [InlineData("1234/1", "03/01/02 03/00/00", "HIDClass", "0001/0002 000D/0002", UsbFit.Fine)]
    [InlineData("256c/6d", "03/01/01 03/01/02 03/00/00", "HIDClass", "0001/0006 0001/0002 FF00/0001", UsbFit.Fine)]
    [InlineData("54c/ce6", "01/01/00 01/02/00 03/00/00", "MEDIA HIDClass", "0001/0005", UsbFit.Maybe)]
    [InlineData("45e/28e", "FF/5D/01", "XnaComposite", "", UsbFit.Unsure)]
    [InlineData("46d/c21d", "03/00/00", "HIDClass", "0001/0005", UsbFit.Fine)]
    // Nothing but a keyboard or a mouse, with its media keys.
    [InlineData("46d/c31c", "03/01/01 03/00/00", "HIDClass Keyboard", "0001/0006 000C/0001 0001/0080", UsbFit.KeyboardOnly)]
    [InlineData("46d/c077", "03/01/02", "HIDClass Mouse", "0001/0002", UsbFit.KeyboardOnly)]
    [InlineData("46d/c077", "03/01/02", "HIDClass Mouse", "", UsbFit.KeyboardOnly)]
    // A receiver or a keyboard with something of its maker's: it cannot be told.
    [InlineData("46d/c52b", "03/01/01 03/01/02 03/00/00", "HIDClass", "0001/0006 0001/0002 FF00/0001", UsbFit.Unsure)]
    [InlineData("5e3/610", "09/00/02", "USB USBHUB3", "", UsbFit.Hub)]
    [InlineData("8087/29", "E0/01/01", "Bluetooth BTHUSB", "", UsbFit.Bluetooth)]
    [InlineData("bda/8153", "02/06/00 0A/00/00", "Net", "", UsbFit.Network)]
    [InlineData("bda/8812", "FF/FF/FF", "Net", "", UsbFit.Network)]
    [InlineData("781/5581", "08/06/50", "USB USBSTOR", "", UsbFit.Storage)]
    [InlineData("46d/825", "0E/01/00 0E/02/00 01/01/00", "Camera", "", UsbFit.Maybe)]
    [InlineData("27c6/5395", "FF/00/00", "Biometric", "", UsbFit.Maybe)]
    [InlineData("d8c/14", "01/01/00 01/02/00 03/00/00", "MEDIA", "000C/0001", UsbFit.Maybe)]
    [InlineData("403/6001", "FF/FF/FF", "Ports", "", UsbFit.Unsure)]
    [InlineData("1/2", "", "", "", UsbFit.Unsure)]
    public void The_kind_is_told_from_what_Windows_knows(string id, string parts, string kinds, string hid, UsbFit fit) =>
        Assert.Equal(fit, Judge(id, parts, kinds, hid));

    [Fact]
    public void Only_four_kinds_cannot_be_chosen_and_every_doubt_is_said()
    {
        foreach (var fit in Enum.GetValues<UsbFit>())
        {
            var device = new UsbDevice("1/2", "x", fit);
            Assert.Equal(fit is UsbFit.Hub or UsbFit.KeyboardOnly or UsbFit.Bluetooth or UsbFit.Network, device.Blocked);
            Assert.Equal(fit == UsbFit.Fine, device.Warning is null);
        }
        Assert.Contains("손상", new UsbDevice("1/2", "x", UsbFit.Storage).Warning);
    }

    [Fact]
    public void The_tablet_of_the_version_before_is_the_first_of_the_list_once()
    {
        var old = new UsbPick("56a/374", "Intuos S");
        Assert.Equal([old with { Tablet = true }], UsbPick.TakeOver(old, null));
        Assert.Empty(UsbPick.TakeOver(null, []));   // taken off the list later: it does not come back
        Assert.Equal(["54c/ce6"], UsbPick.TakeOver(null, [new("54c/ce6", "Pad"), new("54c/ce6", "Pad"), new("bad --all", "?"), null!]).Select(p => p.Id));
    }

    [Theory]
    [InlineData("56a/374", "056a:0374")]
    [InlineData("54c/ce6", "054c:0ce6")]
    public void The_number_is_written_for_usbipd_and_read_back(string id, string hardware)
    {
        Assert.Equal(hardware, UsbId.ToHardware(id));
        Assert.Equal(id, UsbId.FromHardware(hardware.ToUpperInvariant()));
        Assert.Throws<FormatException>(() => UsbId.ToHardware(id + " --all"));
        Assert.Null(UsbId.FromHardware("056a"));
    }

    [Theory]
    [InlineData("56a/374", null, true, true, false)]
    [InlineData("56a/374", "1-1", true, false, false)]
    [InlineData("1/2", null, true, false, true)]
    [InlineData(null, "1-1", true, false, true)]
    [InlineData(null, null, false, false, false)]
    public void A_rule_follows_a_product_or_lends_too_much(string? id, string? bus, bool allow, bool follows, bool lends)
    {
        var rule = new UsbipPolicy("g", allow, id, bus);
        Assert.Equal(follows, rule.Follows("56a/374"));
        Assert.Equal(lends, rule.Lends(["56a/374"]));
    }
}

/// <summary>The looks nobody asked for start a program or ask the network only now and then.</summary>
public class PacedProbeTests
{
    sealed class Counting : ISystemProbe
    {
        readonly FakeProbe _pc = new();
        public int Runs, Gets, Looks;
        public Func<Task> Meanwhile = () => Task.CompletedTask;
        public string MachineName => "PC";
        public ServiceInfo? GetService(string name) { Looks++; return _pc.GetService(name); }
        public IReadOnlyList<ProcessInfo> FindProcesses(string prefix) => [];
        public bool IsTcpListening(int port) => false;
        public IReadOnlyList<string> PresentUsbIds() => [];
        public InstalledApp? FindInstalledApp(string prefix) => null;
        public bool FileExists(string path) => true;
        public string? ReadTextOrNull(string path) => null;
        public async Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Runs);
            await Meanwhile();
            return new(0, _pc.Tailscale);
        }
        public Task<string?> HttpGetAsync(string url, CancellationToken ct = default) { Gets++; return Task.FromResult(_pc.ServerInfo); }
    }

    readonly Counting _pc = new();
    readonly HandClock _clock = new();
    bool _remote;

    PacedProbe Pace() => new(_pc, () => _remote, _clock);

    static Task Look(ISystemProbe probe) => new StatusChecker(probe, FakeProbe.Paths).RunAsync(Role.Host, "LAPTOP");

    [Fact]
    public async Task Looks_every_three_seconds_ask_twice_a_minute_and_not_at_all_during_a_session()
    {
        var pace = Pace();
        for (var second = 0; second < 60; second += 3)
        {
            await Look(pace);
            _clock.Now += TimeSpan.FromSeconds(3);
        }
        Assert.Equal((2, 2), (_pc.Runs, _pc.Gets));
        Assert.True(_pc.Looks >= 20);   // what Windows itself knows is read each time

        _remote = true;
        for (var minute = 0; minute < 60; minute++)
        {
            await Look(pace);
            _clock.Now += TimeSpan.FromMinutes(1);
        }
        Assert.Equal((2, 2), (_pc.Runs, _pc.Gets));
        Assert.Equal(4, pace.Asked);
    }

    [Fact]
    public async Task A_check_the_user_asked_for_always_asks_and_the_quiet_ones_use_it()
    {
        var pace = Pace();
        await Look(pace);
        await Look(pace.Now);
        Assert.Equal(2, _pc.Runs);
        await Look(pace);
        Assert.Equal(2, _pc.Runs);

        // Something happened. What has only just been read is not read again.
        pace.Forget(TimeSpan.FromSeconds(5));
        await Look(pace);
        Assert.Equal(2, _pc.Runs);
        _clock.Now += TimeSpan.FromSeconds(6);
        pace.Forget(TimeSpan.FromSeconds(5));
        await Look(pace);
        Assert.Equal(3, _pc.Runs);
    }

    [Fact]
    public async Task Two_of_the_same_never_run_at_once_and_a_failure_is_not_repeated_at_every_look()
    {
        var go = new TaskCompletionSource();
        _pc.Meanwhile = () => go.Task;
        var pace = Pace();
        using var tired = new CancellationTokenSource();
        var first = pace.RunAsync("a", ["b"], tired.Token);
        var second = pace.Now.RunAsync("a", ["b"]);
        tired.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        go.SetException(new TimeoutException("stuck"));
        await Assert.ThrowsAsync<TimeoutException>(() => second);
        await Assert.ThrowsAsync<TimeoutException>(() => pace.RunAsync("a", ["b"]));
        Assert.Equal(1, _pc.Runs);
        _clock.Now += PacedProbe.Every;
        _pc.Meanwhile = () => Task.CompletedTask;
        await pace.RunAsync("a", ["b"]);
        Assert.Equal(2, _pc.Runs);
    }

    [Fact]
    public async Task A_program_nobody_waits_for_any_more_is_ended()
    {
        using var programs = new FakePrograms((_, _) => Task.FromResult<(int, byte[])?>(null), "stuck");
        using var cancel = new CancellationTokenSource();
        var run = new RemoteLauncher.Adapters.WindowsProbe().RunAsync(programs.Exe("stuck"), ["x"], cancel.Token);
        for (var i = 0; i < 400 && programs.Started.IsEmpty; i++) await Task.Delay(10);
        Assert.Contains(programs.Started, FakePrograms.Alive);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        for (var i = 0; i < 200 && programs.Started.Any(FakePrograms.Alive); i++) await Task.Delay(10);
        Assert.DoesNotContain(programs.Started, FakePrograms.Alive);
    }
}
