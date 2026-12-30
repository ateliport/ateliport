using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

public class SessionWindowTests
{
    static readonly TailscalePeer Host = new("DESKTOP", "windows", true, true, "", "tok", "100.0.0.1");

    sealed class Program_ : IRunningProgram
    {
        public readonly TaskCompletionSource Ended = new();
        public string? Title;
        public int Closed;
        public bool HasExited => Ended.Task.IsCompleted;
        public int Id => 1;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 0;
        public string? WindowTitle => Title;
        public Task WaitForExitAsync(CancellationToken ct) => Ended.Task.WaitAsync(ct);
        public bool TryStop() { Ended.TrySetResult(); return true; }
        public bool CloseWindow() { Closed++; Ended.TrySetResult(); return true; }
    }

    sealed class Starter : IProgramStarter
    {
        public readonly Program_ Moonlight = new();
        public int Started;
        public IRunningProgram Start(string exe, IReadOnlyList<string> args) { Started++; return Moonlight; }
    }

    sealed class Store : ISessionStore
    {
        ServerMarker? _marker;
        public ServerMarker? Load() => _marker;
        public void Save(ServerMarker marker) => _marker = marker;
        public void Clear() => _marker = null;
    }

    sealed class Said : IProgress<string>
    {
        public readonly List<string> All = [];
        public void Report(string value) { lock (All) All.Add(value); }
        public bool Has(string value) { lock (All) return All.Contains(value); }
    }

    static ClientSession Session(IProgramStarter starter, FakeTransport? transport = null, TimeSpan? slowAfter = null) =>
        new(new FakeProbe(), starter, FakeProbe.Paths, new Store(), transport ?? new(), TimeSpan.FromMilliseconds(5), slowAfter);

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(5);
        Assert.True(condition());
    }

    [Fact]
    public async Task Connected_is_only_said_once_the_stream_window_is_there()
    {
        var starter = new Starter();
        var session = Session(starter);
        var said = new Said();
        var run = session.RunAsync(Host, said);

        await Until(() => said.Has(ClientSession.Running));
        starter.Moonlight.Title = "Moonlight";   // the launching window is not a connection
        await Task.Delay(30);
        Assert.False(said.Has(ClientSession.Connected));
        starter.Moonlight.Title = "DESKTOP - Moonlight";
        await Until(() => said.Has(ClientSession.Connected));

        Assert.True(session.EndStream());
        Assert.True((await run).Success);
        Assert.Equal(1, starter.Moonlight.Closed);
        Assert.False(session.EndStream());   // nothing of ours is running any more
    }

    [Fact]
    public async Task While_closing_it_is_not_called_unconfirmed_again_and_diagnosing_disturbs_nothing()
    {
        var probe = new FakeProbe();
        var starter = new Starter();
        var transport = new FakeTransport();
        var session = Session(starter, transport);
        var said = new Said();
        starter.Moonlight.Title = "DESKTOP - Moonlight";
        var run = session.RunAsync(Host, said);
        await Until(() => said.Has(ClientSession.Connected));

        for (var i = 0; i < 3; i++)
        {
            var report = await new StatusChecker(probe, FakeProbe.Paths).RunAsync(Role.Client, "LAPTOP");
            await new Diagnosis(probe, FakeProbe.Paths).RunAsync(Role.Client, report, inSession: true);
        }
        Assert.Equal(1, starter.Started);
        Assert.Equal(1, transport.Shares);
        Assert.True(transport.On);
        Assert.False(run.IsCompleted);

        starter.Moonlight.Title = "";   // the window is gone, the process not yet
        await Until(() => said.Has(ClientSession.Ending));
        Assert.DoesNotContain(ClientSession.Running, said.All);
        starter.Moonlight.Ended.SetResult();
        await run;
    }

    sealed class Held(ManualResetEventSlim prompt, Program_ program) : IProgramStarter
    {
        public IRunningProgram Start(string exe, IReadOnlyList<string> args)
        {
            prompt.Wait();   // as when Windows is asking the user about the program
            return program;
        }
    }

    [Fact]
    public async Task A_start_that_Windows_holds_is_explained_and_can_be_cancelled()
    {
        using var prompt = new ManualResetEventSlim();
        var program = new Program_();
        var transport = new FakeTransport();
        var session = Session(new Held(prompt, program), transport, slowAfter: TimeSpan.FromMilliseconds(20));
        var said = new Said();
        using var cancel = new CancellationTokenSource();

        var run = session.RunAsync(Host, said, cancel.Token);   // returns at once although the start does not
        await Until(() => said.Has(ClientSession.Slow));
        cancel.Cancel();
        var result = await run;

        Assert.False(result.Success);
        Assert.Contains("취소", result.Message);
        Assert.False(session.Abandoned!.IsCompleted);
        prompt.Set();
        await session.Abandoned.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(transport.On);
        Assert.True(program.HasExited);   // what came up afterwards was switched off
    }

    [Theory]
    [InlineData(true, null, Level.Unknown, "켜는 중")]
    [InlineData(false, null, Level.Problem, "꺼져")]
    public async Task A_server_that_is_still_starting_is_not_yet_a_problem(bool starting, string? failure, Level level, string says)
    {
        var rows = await new Diagnosis(new FakeProbe(), FakeProbe.Paths)
            .RunAsync(Role.Client, new StatusReport([], [], Host), inSession: true, default, starting, failure);

        var row = rows.Single(r => r.Id == "tablet-off");
        Assert.Equal(level, row.Level);
        Assert.Contains(says, row.Detail);
    }

    [Fact]
    public async Task A_start_that_could_not_switch_the_server_on_stays_a_problem()
    {
        var rows = await new Diagnosis(new FakeProbe(), FakeProbe.Paths)
            .RunAsync(Role.Client, new StatusReport([], [], Host), startFailure: "USB 서버가 켜지지 않았습니다.");

        Assert.Equal(Level.Problem, rows.Single(r => r.Id == "tablet-off").Level);
    }

    [Fact]
    public void Repeated_readings_are_logged_only_when_they_change()
    {
        var path = Path.Combine(Path.GetTempPath(), $"log-{Guid.NewGuid():N}.txt");
        try
        {
            var log = new ActivityLog(path, () => []);
            foreach (var text in new[] { "가", "가", "나", "나", "가" }) log.AddIfChanged("row", text);
            log.AddIfChanged("other", "가");

            Assert.Equal(4, File.ReadAllLines(path).Length);
        }
        finally { File.Delete(path); }
    }
}
