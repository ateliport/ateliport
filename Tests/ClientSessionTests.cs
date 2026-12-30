using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

public class ClientSessionTests
{
    static readonly TailscalePeer Host = new("DESKTOP", "windows", true, true, "", "tok", "100.0.0.1");
    const string Stream = "Moonlight.exe stream 100.0.0.1 Desktop --game-optimization --no-quit-after";

    sealed class Ended : IRunningProgram
    {
        public bool HasExited => true;
        public int Id => 42;
        public DateTime StartedUtc => new(2026, 1, 1);
        public int ExitCode => 0;
        public Task WaitForExitAsync(CancellationToken ct) => Task.CompletedTask;
        public bool TryStop() => true;
    }

    sealed class Starter(FakeTransport transport) : IProgramStarter
    {
        public List<string> Started { get; } = [];
        public Exception? Fail;
        public bool SharedBefore;
        public IRunningProgram Start(string exe, IReadOnlyList<string> args)
        {
            SharedBefore = transport.On;
            Started.Add($"{exe} {string.Join(' ', args)}".Trim());
            return Fail is null ? new Ended() : throw Fail;
        }
    }

    internal sealed class MemoryStore : ISessionStore
    {
        public ServerMarker? Marker;
        public ServerMarker? Load() => Marker;
        public void Save(ServerMarker marker) => Marker = marker;
        public void Clear() => Marker = null;
    }

    readonly FakeTransport _transport = new();
    readonly Starter _starter;

    public ClientSessionTests() => _starter = new Starter(_transport);

    ClientSession Session(Func<CancellationToken, Task<IReadOnlyList<string>>>? stream = null) =>
        new(new FakeProbe(), _starter, FakeProbe.Paths, new MemoryStore(), _transport, stream: stream);

    static readonly IProgress<string> Quiet = new Progress<string>();

    [Fact]
    public async Task The_chosen_picture_settings_follow_the_stream_command()
    {
        await Session(_ => Task.FromResult<IReadOnlyList<string>>(["--bitrate", "5000"])).RunAsync(Host, Quiet);

        Assert.Equal([Stream + " --bitrate 5000"], _starter.Started);
    }

    [Fact]
    public async Task Shares_tablet_streams_then_gives_it_back()
    {
        var result = await Session().RunAsync(Host, Quiet);

        Assert.True(result.Success);
        Assert.Equal([Stream], _starter.Started);
        Assert.True(_starter.SharedBefore);
        Assert.Equal(1, _transport.Releases);
        Assert.Contains("돌려놓음", result.Message);
    }

    [Fact]
    public async Task A_server_that_was_already_on_is_left_on()
    {
        _transport.AlreadyOn = true;
        Assert.Contains("그대로 두었습니다", (await Session().RunAsync(Host, Quiet)).Message);
        Assert.Equal(0, _transport.Releases);
    }

    [Fact]
    public async Task Cancelling_still_gives_the_tablet_back()
    {
        _starter.Fail = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Session().RunAsync(Host, Quiet));
        Assert.Equal(1, _transport.Releases);
    }

    [Fact]
    public async Task Moonlight_failure_still_gives_the_tablet_back()
    {
        _starter.Fail = new InvalidOperationException("no");
        Assert.False((await Session().RunAsync(Host, Quiet)).Success);
        Assert.Equal(1, _transport.Releases);
    }

    [Fact]
    public async Task A_tablet_that_cannot_be_lent_is_said_and_the_screen_starts_without_it()
    {
        _transport.Share = () => "USB 서버가 켜지지 않았습니다.";
        var session = Session();
        var result = await session.RunAsync(Host, Quiet);

        Assert.True(result.Success);
        Assert.True(session.WithoutTablet);
        Assert.True(session.ServerFailed);
        Assert.Contains("USB 서버가 켜지지 않았습니다", result.Message);
        Assert.Equal([Stream], _starter.Started);
    }

    [Fact]
    public async Task Offline_host_starts_nothing()
    {
        Assert.False((await Session().RunAsync(Host with { Online = false }, Quiet)).Success);
        Assert.Empty(_starter.Started);
        Assert.Equal(0, _transport.Shares);
    }
}
