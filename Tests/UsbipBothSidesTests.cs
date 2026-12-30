using System.Text;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>A whole remote session with the laptop's launcher and the desktop's launcher at once: the only thing
/// they have in common is the server's port, as between the two real PCs.</summary>
public sealed class UsbipBothSidesTests : IDisposable
{
    static readonly TailscalePeer Desktop = new("desktop", "windows", true, true, "", "", "100.64.0.1");

    sealed class Moonlight : IRunningProgram
    {
        public readonly TaskCompletionSource Ended = new();
        public string? WindowTitle => "DESKTOP - Moonlight";
        public bool HasExited => Ended.Task.IsCompleted;
        public int Id => 0;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 0;
        public Task WaitForExitAsync(CancellationToken ct) => Ended.Task.WaitAsync(ct);
        public bool TryStop() => Ended.TrySetResult();
    }

    sealed class Service(UsbServer server) : IRunningProgram
    {
        public bool HasExited => !server.On;
        public int Id => 0;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 0;
        public Task WaitForExitAsync(CancellationToken ct) => throw new NotSupportedException();
        public bool TryStop()
        {
            server.Stop();
            return true;
        }
    }

    /// <summary>The laptop: Windows' own answers follow from what the server is doing.</summary>
    sealed class Laptop(UsbServer server, string usbipd) : RigProbe, IUsbipAdmin, IProgramStarter, ISessionStore
    {
        public volatile Moonlight Screen = new();
        /// <summary>The desktop knocks at this very moment.</summary>
        public volatile bool Knock;
        public int Starts;
        ServerMarker? _marker;

        public override ServiceInfo? GetService(string name) => name == UsbipTransport.Service ? new(name, server.On) : null;
        public override bool FileExists(string path) => path == "Moonlight.exe" || base.FileExists(path);
        public override bool IsTcpListening(int port) => port == UsbipTransport.UsbipPort && server.On;
        public override IReadOnlyList<string> PresentUsbIds() => [server.Lent ? @"USB\VID_80EE&PID_CAFE\1" : @"USB\VID_056A&PID_0374\1"];
        public override IReadOnlyList<TcpRow> TcpConnections()
        {
            var knock = Knock;
            Knock = false;
            return server.Lent || knock ? [new(3240, "100.64.0.1")] : [];
        }
        public override Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default) =>
            exe == usbipd ? base.RunAsync(exe, args, ct) : throw new InvalidOperationException("during a session nothing is started: " + exe);

        public UsbipRecord? Record() => new(["56a/374"], "100.64.0.1", [], [], "auto", true, []);
        public IReadOnlyList<UsbipPolicy>? Rules() => [];
        public bool CanFollow() => false;
        public bool TasksExist() => true;
        public UsbipFirewall Firewall(string host) => UsbipFirewall.Allowed;
        public IRunningProgram? StartService()
        {
            Starts++;
            server.Start();
            return new Service(server);
        }
        public IRunningProgram? RunningService() => server.On ? new Service(server) : null;
        public Task<SessionResult> SetupAsync(IReadOnlyList<string> devices, string host, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SessionResult> RemoveAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public IRunningProgram Start(string exe, IReadOnlyList<string> args) => exe == "Moonlight.exe" ? Screen : throw new InvalidOperationException(exe);
        public ServerMarker? Load() => _marker;
        public void Save(ServerMarker marker) => _marker = marker;
        public void Clear() => _marker = null;
    }

    readonly UsbServer _server = new();
    readonly UsbipDriver _driver;
    readonly FakePrograms _programs;
    readonly UsbipHost _host;
    readonly Laptop _laptop;
    readonly List<string> _said = [];
    readonly KnownPaths _paths;
    readonly UsbUse _use = new(true, [new("56a/374", "Intuos S", true)]);

    public UsbipBothSidesTests()
    {
        _driver = new(() => _server.Port);
        _programs = new((program, args) => program == "usbip" ? _driver.Answer(program, args) : State(args), "usbip", "usbipd");
        _paths = FakeProbe.Paths with { UsbipExe = _programs.Exe("usbip"), UsbipdExe = _programs.Exe("usbipd") };
        _host = new(new RigProbe(), _paths, _ => Task.FromResult<string?>("127.0.0.1"),
            (host, ct) => TcpProbe.AnswersAsync(host, _server.Port, TimeSpan.FromMilliseconds(400), ct), (_, _) => Task.FromResult(true));
        _laptop = new(_server, _programs.Exe("usbipd"));
    }

    Task<(int, byte[])?> State(string[] args)
    {
        if (args is not ["state"]) return Task.FromResult<(int, byte[])?>((1, []));
        var user = _server.Lent ? "\"100.64.0.1\"" : "null";
        return Task.FromResult<(int, byte[])?>((0, Encoding.UTF8.GetBytes(
            $$"""{"Devices":[{"BusId":"3-2","ClientIPAddress":{{user}},"Description":"Intuos S","InstanceId":"USB\\VID_056A&PID_0374\\1","PersistedGuid":"g1"}]}""")));
    }

    public void Dispose()
    {
        _server.Dispose();
        _driver.Dispose();
        _programs.Dispose();
    }

    Task<SessionResult> Session() => new ClientSession(_laptop, _laptop, _paths, _laptop, watchEvery: TimeSpan.FromMilliseconds(5),
        tablet: text => { lock (_said) _said.Add(text); }, tabletGrace: TimeSpan.Zero, tabletLimit: TimeSpan.Zero, use: () => _use,
        transport: new UsbipTransport(_laptop, _paths, _laptop, _laptop)).RunAsync(Desktop, new Progress<string>());

    string Last() { lock (_said) return _said.LastOrDefault() ?? ""; }

    static async Task Until(Func<bool> condition)
    {
        for (var end = DateTime.UtcNow.AddSeconds(20); DateTime.UtcNow < end && !condition();) await Task.Delay(5);
        Assert.True(condition());
    }

    [Fact]
    public async Task Two_sessions_one_after_the_other()
    {
        for (var i = 1; i <= 2; i++)
        {
            _laptop.Screen = new();
            await _host.StepAsync();
            Assert.Equal(UsbipLink.Waiting, _host.Status!.Link);

            var session = Session();
            await Until(() => _server.On && Last().Contains("아직 연결되지 않았습니다", StringComparison.Ordinal));
            await _host.StepAsync();
            Assert.Equal(UsbipLink.Linked, _host.Status!.Link);
            await Until(() => Last().StartsWith(ClientSession.Linked));

            _laptop.Screen.Ended.SetResult();
            Assert.Contains("돌려놓았습니다", (await session).Message);
            Assert.False(_server.On);
            Assert.False(_server.Lent);   // the tablet is the laptop's again
            Assert.Null(_laptop.Load());
            await Until(() => _driver.Count == 0);
            Assert.Equal(i, _laptop.Starts);
        }
        Assert.Equal(2, _server.Imports);
    }

    [Fact]
    public async Task The_desktop_knocking_is_not_shown_as_connected()
    {
        var session = Session();
        await Until(() => _server.On && Last().Length > 0);
        for (var i = 0; i < 10; i++)
        {
            _laptop.Knock = true;
            await Until(() => !_laptop.Knock);
            await Task.Delay(20);
        }
        lock (_said) Assert.DoesNotContain(_said, t => t.StartsWith(ClientSession.Linked));
        _laptop.Screen.Ended.SetResult();
        await session;
    }

    [Fact]
    public async Task The_laptops_launcher_ends_during_the_session_and_the_next_start_puts_it_right()
    {
        var first = Session();
        await Until(() => _server.On);
        await _host.StepAsync();
        // It was killed: the service, the marker and the connection stay behind.
        Assert.True(_server.Lent);
        Assert.NotNull(_laptop.Load());

        var next = new ClientSession(_laptop, _laptop, _paths, _laptop, transport: new UsbipTransport(_laptop, _paths, _laptop, _laptop));
        Assert.True(next.ReturnTablet().Success);
        Assert.False(_server.On);
        Assert.False(_server.Lent);
        Assert.Null(_laptop.Load());
        _laptop.Screen.Ended.SetResult();
        await first;
    }
}
