using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>A session on the laptop with usbip: the service is on during it and only then, and whatever goes
/// wrong the screen starts.</summary>
public class UsbipTransportTests
{
    static readonly TailscalePeer Host = new("desktop", "windows", true, true, "", "", "100.64.0.1");
    static readonly UsbUse On = new(true, [new("56a/374", "Intuos S", true)]);

    sealed class Program(Action stopped) : IRunningProgram
    {
        public readonly TaskCompletionSource Ended = new();
        public bool CanStop = true;
        public string? WindowTitle => "DESKTOP - Moonlight";
        public bool HasExited => Ended.Task.IsCompleted;
        public int Id => 0;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 0;
        public Task WaitForExitAsync(CancellationToken ct) => Ended.Task.WaitAsync(ct);
        public bool TryStop()
        {
            if (!CanStop) return false;
            Ended.TrySetResult();
            stopped();
            return true;
        }
    }

    sealed class Laptop : ISystemProbe, IUsbipAdmin, IProgramStarter, ISessionStore
    {
        readonly FakeProbe _pc = new();
        public Laptop()
        {
            _pc.Files.Add("usbipd.exe");
            _pc.Services["usbipd"] = new("usbipd", false);
            _pc.Usb.Add(@"USB\VID_056A&PID_0374\1");
        }

        public FakeProbe Pc => _pc;
        public string State = Json("3-2", "g1");
        public bool Connected, Follows;
        public List<UsbipPolicy> Policies = [];
        public int StateAsked;
        public UsbipRecord? Setup = new(["56a/374"], "100.64.0.1", [], [], "auto", true, []);
        public bool Tasks = true, Opens = true, Late;
        public UsbipFirewall Rule = UsbipFirewall.Allowed;
        public Program? Service;
        public int Starts;
        public readonly Program Moonlight = new(() => { });
        public ServerMarker? Marker;

        public static string Json(string? bus, string? shared, string more = "") =>
            $$"""{"Devices":[{"BusId":{{Q(bus)}},"ClientIPAddress":null,"Description":"Intuos S","InstanceId":"USB\\VID_056A&PID_0374\\1","PersistedGuid":{{Q(shared)}}}{{more}}]}""";
        static string Q(string? s) => s is null ? "null" : $"\"{s}\"";

        public string MachineName => "LAPTOP";
        public ServiceInfo? GetService(string name) => name == "usbipd" && Service is { HasExited: false } ? new(name, true) : _pc.GetService(name);
        public IReadOnlyList<ProcessInfo> FindProcesses(string prefix) => _pc.FindProcesses(prefix);
        public bool IsTcpListening(int port) => _pc.IsTcpListening(port);
        public IReadOnlyList<string> PresentUsbIds() => _pc.Usb;
        public IReadOnlyList<TcpRow> TcpConnections() => Connected ? [new(3240, "100.64.0.1")] : [];
        public IReadOnlyList<UsbipPolicy>? Rules() => Policies;
        public bool CanFollow() => Follows;
        public InstalledApp? FindInstalledApp(string prefix) => null;
        public bool FileExists(string path) => _pc.FileExists(path);
        public string? ReadTextOrNull(string path) => null;
        public Task<string?> HttpGetAsync(string url, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default)
        {
            Assert.Equal("usbipd.exe", exe);
            Assert.Equal(["state"], args);   // nothing else is ever run without an approval
            StateAsked++;
            return Task.FromResult(new CommandResult(0, State));
        }

        public UsbipRecord? Record() => Setup;
        public bool TasksExist() => Tasks;
        public UsbipFirewall Firewall(string host) => Rule;
        public Action WhileStarting = () => { };
        public IRunningProgram? StartService()
        {
            Starts++;
            WhileStarting();
            if (Opens) _pc.Ports.Add(3240);
            Service = new Program(() => _pc.Ports.Remove(3240));
            return Late ? null : Service;
        }
        public IRunningProgram? RunningService() => Service is { HasExited: false } ? Service : null;
        public Task<SessionResult> SetupAsync(IReadOnlyList<string> devices, string host, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SessionResult> RemoveAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public IRunningProgram Start(string exe, IReadOnlyList<string> args) => exe == "Moonlight.exe" ? Moonlight : throw new InvalidOperationException(exe);

        ServerMarker? ISessionStore.Load() => Marker;
        void ISessionStore.Save(ServerMarker marker) => Marker = marker;
        void ISessionStore.Clear() => Marker = null;

        public UsbipTransport Transport() => new(this, FakeProbe.Paths, this, this, TimeSpan.FromSeconds(Opens ? 20 : 0.1));
        public ClientSession Session(List<string> said, Func<UsbUse> use) => new(this, this, FakeProbe.Paths, this,
            watchEvery: TimeSpan.FromMilliseconds(5), tablet: text => { lock (said) said.Add(text); },
            tabletGrace: TimeSpan.Zero, tabletLimit: TimeSpan.Zero, use: use, transport: Transport());
    }

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 600 && !condition(); i++) await Task.Delay(5);
        Assert.True(condition());
    }

    static bool Has(List<string> said, string part)
    {
        lock (said) return said.Any(t => t.Contains(part, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_service_is_on_during_the_session_and_off_after_it()
    {
        var laptop = new Laptop();
        var said = new List<string>();
        var run = laptop.Session(said, () => On).RunAsync(Host, new Progress<string>());
        await Until(() => Has(said, "아직 연결되지 않았습니다"));
        Assert.Contains(3240, laptop.Pc.Ports);
        Assert.NotNull(laptop.Marker);

        // While the desktop has the tablet, Windows shows usbipd's own device in its place.
        laptop.Pc.Usb[0] = @"USB\VID_80EE&PID_CAFE\1";
        laptop.Connected = true;
        await Until(() => Has(said, ClientSession.PenHint));
        Assert.False(run.IsCompleted);
        laptop.Moonlight.Ended.SetResult();

        Assert.Contains("돌려놓았습니다", (await run).Message);
        Assert.True(laptop.Service!.HasExited);
        Assert.Null(laptop.Marker);
        Assert.Equal(1, laptop.StateAsked);   // before the start, and never during the session
    }

    [Theory]
    [InlineData("not-installed", "usbipd-win이 설치되어 있지 않아")]
    [InlineData("other-shared", "다른 장치도 공유")]
    [InlineData("other-rule", "규칙이 있어")]
    [InlineData("other-place", "다른 USB 단자")]
    [InlineData("not-shared", "공유되어 있지 않습니다")]
    [InlineData("other-host", "주소가 설정할 때와 다릅니다")]
    [InlineData("no-task", "예약 작업이 없습니다")]
    [InlineData("too-wide", "본체가 아닌 곳에도")]
    [InlineData("blocked", "차단")]
    [InlineData("open-range", "모든 프로그램에 포트 3240")]
    [InlineData("firewall-off", "방화벽이 꺼져")]
    [InlineData("firewall-unknown", "방화벽의 상태를 읽지 못해")]
    [InlineData("port-taken", "다른 프로그램이 3240 포트를")]
    [InlineData("broken-state", "상태를 읽지 못했습니다")]
    [InlineData("never-opens", "켜지지 않아")]
    public async Task The_reason_is_said_and_the_screen_starts(string failure, string reason)
    {
        var laptop = new Laptop();
        switch (failure)
        {
            case "not-installed": laptop.Pc.Files.Remove("usbipd.exe"); break;
            case "other-shared": laptop.State = Laptop.Json("3-2", "g1", """,{"BusId":null,"Description":"Stick","InstanceId":"USB\\VID_1234&PID_0001\\1","PersistedGuid":"g2"}"""); break;
            case "other-rule": laptop.Policies.Add(new("g", true, null, "1-1")); break;
            case "other-place": laptop.State = Laptop.Json("3-5", null); break;
            case "not-shared": laptop.State = """{"Devices":[]}"""; break;
            case "other-host": laptop.Setup = laptop.Setup! with { Host = "100.64.0.9" }; break;
            case "no-task": laptop.Tasks = false; break;
            case "too-wide": laptop.Rule = UsbipFirewall.TooWide; break;
            case "blocked": laptop.Rule = UsbipFirewall.Blocked; break;
            case "open-range": laptop.Rule = UsbipFirewall.OpenRange; break;
            case "firewall-off": laptop.Rule = UsbipFirewall.Off; break;
            case "firewall-unknown": laptop.Rule = UsbipFirewall.Unknown; break;
            case "port-taken": laptop.Pc.Ports.Add(3240); break;
            case "broken-state": laptop.State = "?"; break;
            case "never-opens": laptop.Opens = false; break;
        }
        var said = new List<string>();
        var session = laptop.Session(said, () => On);

        var run = session.RunAsync(Host, new Progress<string>());
        await Until(() => Has(said, reason));
        await Until(() => session.WasConnected);
        Assert.False(run.IsCompleted);
        laptop.Moonlight.Ended.SetResult();

        var result = await run;
        Assert.True(result.Success);
        Assert.Contains(reason, result.Message);
        Assert.Equal(failure == "never-opens" ? 1 : 0, laptop.Starts);
        if (failure != "port-taken") Assert.DoesNotContain(3240, laptop.Pc.Ports);
        Assert.NotEqual(false, laptop.Service?.HasExited);
    }

    [Fact]
    public async Task Without_the_setup_nothing_is_started()
    {
        var laptop = new Laptop { Setup = null };
        laptop.Moonlight.Ended.SetResult();
        Assert.True((await laptop.Session([], () => On).RunAsync(Host, new Progress<string>())).Success);
        Assert.Equal(0, laptop.Starts);
    }

    [Fact]
    public async Task The_switch_turns_the_service_off_and_on_and_the_screen_stays()
    {
        var laptop = new Laptop();
        var use = On;
        var run = laptop.Session([], () => use).RunAsync(Host, new Progress<string>());
        await Until(() => laptop.Pc.Ports.Contains(3240));
        use = On with { On = false };
        await Until(() => laptop.Service!.HasExited);
        use = On;
        await Until(() => laptop.Starts == 2);
        Assert.False(run.IsCompleted);
        laptop.Moonlight.Ended.SetResult();
        await run;
        Assert.True(laptop.Service!.HasExited);
    }

    [Fact]
    public async Task The_switch_turned_while_the_session_starts_is_not_missed()
    {
        var use = On;
        var laptop = new Laptop { WhileStarting = () => use = On with { On = false } };
        var run = laptop.Session([], () => use).RunAsync(Host, new Progress<string>());
        await Until(() => laptop.Service is { HasExited: true });
        Assert.False(run.IsCompleted);   // at once, not only at the end
        laptop.Moonlight.Ended.SetResult();
        await run;
        Assert.Equal(1, laptop.Starts);
    }

    [Fact]
    public async Task A_service_left_by_a_crash_is_taken_over_and_one_of_somebody_else_stays_on()
    {
        var left = new Laptop { Marker = new(0, DateTime.UnixEpoch, "usbipd.exe") };
        left.StartService();
        left.Moonlight.Ended.SetResult();
        await left.Session([], () => On).RunAsync(Host, new Progress<string>());
        Assert.Equal(1, left.Starts);
        Assert.True(left.Service!.HasExited);

        var theirs = new Laptop();
        theirs.StartService();
        theirs.Moonlight.Ended.SetResult();
        await theirs.Session([], () => On).RunAsync(Host, new Progress<string>());
        Assert.False(theirs.Service!.HasExited);
    }

    [Fact]
    public async Task Cancelling_the_start_switches_the_service_off()
    {
        var laptop = new Laptop();
        using var cancel = new CancellationTokenSource();
        var session = new ClientSession(laptop, laptop, FakeProbe.Paths, laptop, use: () => On, transport: laptop.Transport(),
            stream: async ct => { cancel.Cancel(); await Task.Delay(1000, ct); return []; });

        Assert.False((await session.RunAsync(Host, new Progress<string>(), cancel.Token)).Success);

        Assert.Equal(1, laptop.Starts);
        Assert.True(laptop.Service!.HasExited);
        Assert.Null(laptop.Marker);
    }

    [Fact]
    public async Task A_service_that_came_up_too_late_is_switched_off_at_the_end()
    {
        var laptop = new Laptop { Late = true };
        laptop.Moonlight.Ended.SetResult();
        await laptop.Session([], () => On).RunAsync(Host, new Progress<string>());
        Assert.Equal(1, laptop.Starts);
        Assert.True(laptop.Service!.HasExited);
        Assert.Null(laptop.Marker);
    }

    [Fact]
    public async Task A_service_that_does_not_stop_is_said_and_remembered()
    {
        var laptop = new Laptop();
        var run = laptop.Session([], () => On).RunAsync(Host, new Progress<string>());
        await Until(() => laptop.Pc.Ports.Contains(3240));
        laptop.Service!.CanStop = false;
        laptop.Moonlight.Ended.SetResult();

        Assert.Contains("usbipd를 중지", (await run).Message);
        Assert.NotNull(laptop.Marker);
    }

    static readonly UsbUse Both = new(true, [new("56a/374", "Intuos S", true), new("54c/ce6", "Pad")]);
    const string Pad = """,{"BusId":"1-1","ClientIPAddress":null,"Description":"Pad","InstanceId":"USB\\VID_054C&PID_0CE6\\1","PersistedGuid":null}""";

    [Fact]
    public async Task In_another_socket_it_is_lent_when_a_rule_follows_the_product()
    {
        var laptop = new Laptop { State = Laptop.Json("3-5", null), Follows = true, Policies = { new("g", true, "56a/374", null) } };
        Assert.Null(await laptop.Transport().CheckAsync(On.Picks, Host.Ip));
        laptop.State = """{"Devices":[]}""";   // not plugged in at all
        Assert.Null(await laptop.Transport().CheckAsync(On.Picks, Host.Ip));
        laptop.Follows = false;   // an older usbipd-win misreads such a rule
        Assert.True((await laptop.Transport().CheckAsync(On.Picks, Host.Ip))!.SetupFixes);
    }

    [Fact]
    public async Task One_that_cannot_be_lent_does_not_keep_the_others()
    {
        var laptop = new Laptop { State = Laptop.Json("3-2", "g1", Pad), Setup = new(["54c/ce6", "56a/374"], "100.64.0.1", [], [], "auto", true, []) };
        var problem = await laptop.Transport().CheckAsync(Both.Picks, Host.Ip);
        Assert.False(problem!.Blocks);
        Assert.Contains("Pad", problem.Text);
        Assert.DoesNotContain("Intuos", problem.Text);

        var run = laptop.Session([], () => Both).RunAsync(Host, new Progress<string>());
        await Until(() => laptop.Pc.Ports.Contains(3240));
        laptop.Moonlight.Ended.SetResult();
        await run;
    }

    [Fact]
    public async Task Each_device_has_a_line_and_the_server_is_asked_only_when_it_cannot_be_told()
    {
        var laptop = new Laptop { State = Laptop.Json("3-2", "g1", Pad.Replace(":null}", ":\"g2\"}")), Setup = new(["56a/374", "54c/ce6"], "100.64.0.1", [], [], "auto", true, []) };
        laptop.Pc.Usb.Add(@"USB\VID_054C&PID_0CE6\1");
        var said = new List<string>();
        var run = laptop.Session(said, () => Both).RunAsync(Host, new Progress<string>());
        await Until(() => Has(said, "Pad: "));

        laptop.Pc.Usb[0] = @"USB\VID_80EE&PID_CAFE\1";
        laptop.Connected = true;
        await Until(() => Has(said, $"Intuos S: {ClientSession.Linked}\nPad: 아직"));
        laptop.Pc.Usb[1] = @"USB\VID_80EE&PID_CAFE\2";
        await Until(() => Has(said, $"Intuos S: {ClientSession.Linked}\nPad: {ClientSession.Linked}"));
        Assert.Equal(1, laptop.StateAsked);

        // Two are away and one of them is lent: only usbipd knows which.
        laptop.State = laptop.State.Replace("\"BusId\":\"1-1\",\"ClientIPAddress\":null", "\"BusId\":\"1-1\",\"ClientIPAddress\":\"100.64.0.1\"");
        laptop.Pc.Usb.RemoveAt(0);
        await Until(() => Has(said, $"Intuos S: {ClientSession.Unplugged}\nPad: {ClientSession.Linked}"));
        await Task.Delay(50);
        Assert.Equal(2, laptop.StateAsked);
        laptop.Moonlight.Ended.SetResult();
        await run;
    }
}
