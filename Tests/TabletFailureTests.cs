using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

/// <summary>Whatever goes wrong with the tablet, the screen starts and is not cut.</summary>
public class TabletFailureTests
{
    static readonly TailscalePeer Host = new("desktop", "windows", true, true, "", "", "100.0.0.1", null);
    static readonly UsbUse On = new(true, [new("56a/374", "Intuos S", true)]);

    sealed class Running : IRunningProgram
    {
        public readonly TaskCompletionSource Ended = new();
        public string? WindowTitle => "DESKTOP - Moonlight";
        public bool HasExited => Ended.Task.IsCompleted;
        public int Id => 1;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 0;
        public Task WaitForExitAsync(CancellationToken ct) => Ended.Task.WaitAsync(ct);
        public bool TryStop() { Ended.TrySetResult(); return true; }
    }

    sealed class Starter : IProgramStarter
    {
        public readonly Running Moonlight = new();
        public int Helper;
        public bool IsHelper(int processId) => processId == Helper;
        public IRunningProgram Start(string exe, IReadOnlyList<string> args) => Moonlight;
    }

    sealed class Quiet : IProgress<string>
    {
        public void Report(string value) { }
    }

    readonly FakeProbe _probe = new() { Usb = { @"USB\VID_056A&PID_0374\1" } };
    readonly Starter _starter = new();
    readonly FakeTransport _transport = new();

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 600 && !condition(); i++) await Task.Delay(5);
        Assert.True(condition());
    }

    ClientSession Session(List<string> said, Func<UsbUse> use) => new(_probe, _starter, FakeProbe.Paths,
        new ClientSessionTests.MemoryStore(), _transport, TimeSpan.FromMilliseconds(5),
        tablet: text => { lock (said) said.Add(text); }, tabletGrace: TimeSpan.Zero, tabletLimit: TimeSpan.Zero, use: use);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_switch_turned_while_the_session_starts_is_not_missed(bool turnedOn)
    {
        var use = On with { On = !turnedOn };
        var reads = 0;
        // The first read is the one the start goes by; the switch is turned right after it.
        var session = Session([], () =>
        {
            var now = use;
            if (reads++ == 0) use = On with { On = turnedOn };
            return now;
        });

        var run = session.RunAsync(Host, new Quiet());

        await Until(() => turnedOn ? _transport.On : _transport is { Shares: 1, On: false });
        _starter.Moonlight.Ended.SetResult();
        Assert.True((await run).Success);
    }

    static bool Has(List<string> said, string part)
    {
        lock (said) return said.Any(t => t.Contains(part, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_left_over_list_never_stands_in_the_way_of_a_start(bool ours)
    {
        _probe.Processes.Add(new(42, "Moonlight", null));
        _starter.Helper = ours ? 42 : 0;
        _starter.Moonlight.Ended.TrySetResult();
        var session = Session([], () => On);

        var result = await session.RunAsync(Host, new Quiet());

        Assert.Equal(ours, result.Success);
    }

    [Theory]
    [InlineData("said")]
    [InlineData("declined")]
    [InlineData("broken")]
    [InlineData("settings-not-written")]
    [InlineData("host-not-connected")]
    public async Task The_screen_starts_and_stays(string failure)
    {
        _transport.Share = failure switch
        {
            "said" => () => "켜지지 않았습니다",
            "declined" => () => throw new System.ComponentModel.Win32Exception(1223),
            "broken" => () => throw new InvalidOperationException("broken"),
            _ => () => null,
        };
        _transport.Set = failure != "settings-not-written";
        var said = new List<string>();
        var session = Session(said, () => On);

        var run = session.RunAsync(Host, new Quiet());
        await Until(() => { lock (said) return said.Count > 0; });
        await Task.Delay(30);
        Assert.False(run.IsCompleted);
        if (failure == "settings-not-written") Assert.Equal(0, _transport.Shares);
        if (failure == "declined") Assert.True(Has(said, "관리자 승인이 취소되어"));
        if (failure == "host-not-connected") Assert.True(Has(said, _transport.NotYet));
        _starter.Moonlight.Ended.SetResult();

        Assert.True((await run).Success);
    }

    [Fact]
    public async Task Switching_off_and_on_leaves_the_screen_and_says_nothing_about_a_missing_connection()
    {
        var use = On with { On = false };
        var said = new List<string>();
        var session = Session(said, () => use);
        var run = session.RunAsync(Host, new Quiet());
        await Until(() => Has(said, ClientSession.ScreenOnly));
        Assert.Equal(0, _transport.Shares);
        Assert.False(Has(said, _transport.NotYet));

        use = On;
        await Until(() => _transport.On);
        use = On with { On = false };
        await Until(() => !_transport.On);

        Assert.False(run.IsCompleted);
        _starter.Moonlight.Ended.SetResult();
        Assert.True((await run).Success);
    }
}
