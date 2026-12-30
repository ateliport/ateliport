using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

public class TransitionTests
{
    static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void Connect_lifts_a_second_after_the_stream_window()
    {
        var t = new Transition(TransitionKind.Connect);
        t.On(StreamMoment.Started, S(0.5));
        Assert.Null(t.Due(S(3)));
        t.On(StreamMoment.Shown, S(3));
        Assert.Null(t.Due(S(3.9)));
        Assert.Equal(LiftReason.Done, t.Due(S(4)));
    }

    [Fact]
    public void It_never_outlasts_its_limit()
    {
        Assert.Equal(LiftReason.TimeLimit, new Transition(TransitionKind.Connect).Due(S(10)));
        Assert.Null(new Transition(TransitionKind.Connect).Due(S(9.9)));
        Assert.Equal(LiftReason.TimeLimit, new Transition(TransitionKind.Disconnect).Due(S(4)));
    }

    [Theory]
    [InlineData(StreamMoment.Ended)]     // Moonlight gave up without ever showing the host
    [InlineData(StreamMoment.Waiting)]   // Windows is asking something
    public void A_failed_or_waiting_start_is_uncovered_at_once(StreamMoment moment)
    {
        var t = new Transition(TransitionKind.Connect);
        t.On(moment, S(2));
        Assert.Equal(LiftReason.Failed, t.Due(S(2)));
    }

    [Theory]
    [InlineData(0.2, 1.4)]   // gone quickly: still seen for a moment
    [InlineData(2.5, 2.5)]
    public void Disconnect_stays_until_Moonlight_is_gone_and_at_least_a_moment(double endedAt, double liftAt)
    {
        var t = new Transition(TransitionKind.Disconnect);
        t.On(StreamMoment.Ended, S(endedAt));
        Assert.Null(t.Due(S(liftAt - 0.1)));
        Assert.Equal(LiftReason.Done, t.Due(S(liftAt)));
    }

    [Fact]
    public void The_other_setting_lifts_before_the_window_comes()
    {
        var t = new Transition(TransitionKind.Connect, LiftWhen.BeforeMoonlightWindow);
        t.On(StreamMoment.Started, S(0.3));
        Assert.Null(t.Due(S(0.9)));
        Assert.Equal(LiftReason.Done, t.Due(S(1)));
    }

    sealed class Moonlight : IRunningProgram
    {
        public readonly TaskCompletionSource Ended = new();
        public string? Title;
        public bool HasExited => Ended.Task.IsCompleted;
        public int Id => 1;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 0;
        public string? WindowTitle => Title;
        public Task WaitForExitAsync(CancellationToken ct) => Ended.Task.WaitAsync(ct);
        public bool TryStop() { Ended.TrySetResult(); return true; }
        public bool CloseWindow() { Ended.TrySetResult(); return true; }
    }

    sealed class Starter : IProgramStarter
    {
        public readonly List<Moonlight> Opened = [];
        public IRunningProgram Start(string exe, IReadOnlyList<string> args)
        {
            lock (Opened) Opened.Add(new Moonlight());
            return Opened[^1];
        }
    }

    sealed class Store : ISessionStore
    {
        public ServerMarker? Load() => null;
        public void Save(ServerMarker marker) { }
        public void Clear() { }
    }

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(5);
        Assert.True(condition());
    }

    static (Starter, ClientSession, List<StreamMoment>) Session(Action? also = null)
    {
        var starter = new Starter();
        var told = new List<StreamMoment>();
        var session = new ClientSession(new FakeProbe(), starter, FakeProbe.Paths, new Store(), new FakeTransport(), watchEvery: TimeSpan.FromMilliseconds(5),
            use: () => new UsbUse(false, []), moment: m => { lock (told) told.Add(m); also?.Invoke(); });
        return (starter, session, told);
    }

    static readonly TailscalePeer Host = new("DESKTOP", "windows", true, true, "", "tok", "100.0.0.1");

    static bool Has(List<StreamMoment> told, StreamMoment moment)
    {
        lock (told) return told.Contains(moment);
    }

    [Fact]
    public async Task The_session_tells_each_moment_once_and_a_reconnect_is_not_a_disconnect()
    {
        var (starter, session, told) = Session();
        var run = session.RunAsync(Host, new Progress<string>());
        await Until(() => starter.Opened.Count == 1);
        starter.Opened[0].Title = "DESKTOP - Moonlight";
        await Until(() => Has(told, StreamMoment.Shown));
        Assert.True(session.Reconnect());
        await Until(() => starter.Opened.Count == 2);
        starter.Opened[1].Title = "DESKTOP - Moonlight";
        await Until(() => { lock (told) return told.Count(m => m == StreamMoment.Shown) == 2; });
        session.EndStream();
        Assert.True((await run).Success);
        Assert.Equal([StreamMoment.Opening, StreamMoment.Started, StreamMoment.Shown,
            StreamMoment.Opening, StreamMoment.Started, StreamMoment.Shown, StreamMoment.Ended], told);
    }

    [Fact]
    public async Task A_listener_that_throws_changes_nothing()
    {
        var (starter, session, told) = Session(() => throw new InvalidOperationException("screen"));
        var run = session.RunAsync(Host, new Progress<string>());
        await Until(() => starter.Opened.Count == 1);
        starter.Opened[0].TryStop();
        Assert.True((await run).Success);
        Assert.Contains(StreamMoment.Ended, told);
    }
}

public class BackdropTests
{
    [Theory]
    [InlineData(true, false, true, true, true)]
    [InlineData(true, true, true, true, false)]     // minimized
    [InlineData(true, false, false, true, false)]   // in a window
    [InlineData(true, false, true, false, false)]   // another window in front
    [InlineData(false, false, true, true, false)]
    public void The_dark_window_waits_only_under_a_full_screen_stream_in_front(bool visible, bool minimized, bool fills, bool front, bool wanted) =>
        Assert.Equal(wanted, RemoteLauncher.Core.Transition.BackdropWanted(visible, minimized, fills, front));

    [Theory]
    [InlineData(true, 2000, false, true)]
    [InlineData(false, 100, false, true)]
    [InlineData(false, 400, false, false)]
    [InlineData(false, 0, true, false)]
    public void The_time_rule_is_only_for_a_window_with_nothing_under_it(bool under, int ms, bool minimized, bool covered) =>
        Assert.Equal(covered, RemoteLauncher.Core.Transition.CoverWhenGone(under, TimeSpan.FromMilliseconds(ms), minimized));

    [Fact]
    public void The_cover_is_drawn_by_the_processor_so_that_it_leaves_no_memory_behind()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "RemoteLauncher.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var screen = File.ReadAllText(Path.Combine(folder.FullName, "App", "TransitionScreen.cs"));
        Assert.Contains("target.RenderMode = RenderMode.SoftwareOnly", screen);
    }
}
