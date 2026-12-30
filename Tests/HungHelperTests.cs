using RemoteLauncher.Adapters;
using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

/// <summary>A host that does not answer: "moonlight list" never ends.</summary>
public class HungHelperTests
{
    sealed class Hung : IProgramStarter, IRunningProgram
    {
        readonly TaskCompletionSource _exit = new();
        public bool Stopped, Unkillable;
        public int Starts;
        public string Command = "";
        public IRunningProgram Start(string exe, IReadOnlyList<string> args) => throw new InvalidOperationException("a helper must not be started this way");
        public IRunningProgram StartHelper(string exe, IReadOnlyList<string> args)
        {
            Command = string.Join(' ', args);
            Starts++;
            Stopped = false;
            return this;
        }
        public Task WaitForExitAsync(CancellationToken ct) => _exit.Task.WaitAsync(ct);
        public bool TryStop() => Stopped = !Unkillable;
        public string? StopError => Unkillable ? "Win32 오류 5" : null;
        public bool HasExited => Stopped;
        public int Id => 1;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 1;
    }

    static Pairing Pairing(Hung starter, TimeSpan limit) => new(
        new FakeProbe(), starter, FakeProbe.Paths, null!, null!,
        new PairingTimes(TimeSpan.Zero, limit, limit, limit));

    [Fact]
    public async Task A_list_that_runs_out_of_time_is_ended_and_says_nothing()
    {
        var hung = new Hung();

        Assert.Null(await Pairing(hung, TimeSpan.FromMilliseconds(100)).ListAsync("100.0.0.1"));
        Assert.True(hung.Stopped);
        Assert.StartsWith("list", hung.Command);
    }

    [Fact]
    public async Task A_slow_list_is_ended_and_asked_once_more_with_both_noted()
    {
        var hung = new Hung();
        var notes = new List<string>();
        var limit = TimeSpan.FromMilliseconds(50);
        var pairing = new Pairing(new FakeProbe(), hung, FakeProbe.Paths, null!, null!,
            new PairingTimes(TimeSpan.Zero, limit, limit, limit), notes.Add);

        Assert.Null(await pairing.ListAsync("100.0.0.1"));

        Assert.Equal(2, hung.Starts);
        Assert.Equal(2, notes.Count(n => n == "페어링 조회 시작"));
        Assert.Equal(2, notes.Count(n => n.Contains("시간 초과, 강제 종료함")));
    }

    [Fact]
    public async Task A_list_that_cannot_be_ended_is_not_asked_again_and_the_reason_is_noted()
    {
        var hung = new Hung { Unkillable = true };
        var notes = new List<string>();
        var limit = TimeSpan.FromMilliseconds(50);
        var pairing = new Pairing(new FakeProbe(), hung, FakeProbe.Paths, null!, null!,
            new PairingTimes(TimeSpan.Zero, limit, limit, limit), notes.Add);

        Assert.Null(await pairing.ListAsync("100.0.0.1"));

        Assert.Equal(1, hung.Starts);
        Assert.Contains(notes, n => n.Contains("강제 종료 실패 (Win32 오류 5)"));
        hung.Unkillable = false;   // lets the clean-up that goes on beside finish
    }

    [Fact]
    public async Task The_clean_up_beside_keeps_trying_and_says_how_it_ended()
    {
        var hung = new Hung { Unkillable = true };
        var notes = new List<string>();

        await RemoteLauncher.Core.Pairing.EndLaterAsync(hung, notes.Add, TimeSpan.FromMilliseconds(1), tries: 3);

        Assert.Contains("원격 시작은 막지 않습니다", Assert.Single(notes));
    }

    [Fact]
    public async Task Waiting_for_quiet_starts_over_when_something_changes()
    {
        var reads = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await Quiet.WaitAsync(() => (++reads < 5 ? reads : 5).ToString(),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(10));

        Assert.True(reads > 5);
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task A_cancelled_list_is_ended_at_once()
    {
        var hung = new Hung();
        using var cancel = new CancellationTokenSource();
        var looking = Pairing(hung, TimeSpan.FromMinutes(5)).ListAsync("100.0.0.1", cancel.Token);

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => looking);
        Assert.True(hung.Stopped);
    }

    [Fact]
    public async Task Ending_a_real_helper_ends_what_it_started()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var helper = new WindowsProgramStarter().StartHelper(cmd, ["/c", "ping -n 30 127.0.0.1 > nul"]);

        Assert.True(helper.TryStop());
        await helper.WaitForExitAsync(default);
        Assert.True(helper.HasExited);
    }
}
