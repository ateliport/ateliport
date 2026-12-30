using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

public class OpenMoonlightTests
{
    sealed class Program(string? title, bool closes = true, bool survives = false) : IRunningProgram
    {
        readonly TaskCompletionSource _exit = new();
        public bool Forced { get; private set; }
        public bool HasExited => _exit.Task.IsCompleted;
        public int Id => 1;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 0;
        public string? WindowTitle => title;
        public Task WaitForExitAsync(CancellationToken ct) => _exit.Task.WaitAsync(ct);
        public bool CloseWindow()
        {
            if (closes) _exit.TrySetResult();
            return closes;
        }
        public bool TryStop()
        {
            Forced = true;
            if (!survives) _exit.TrySetResult();
            return !survives;
        }
    }

    [Theory]
    [InlineData("Moonlight", MoonlightWindow.Idle)]
    [InlineData("PC - Moonlight", MoonlightWindow.Streaming)]
    [InlineData("", MoonlightWindow.Unknown)]
    [InlineData(null, MoonlightWindow.Unknown)]
    public void The_window_title_tells_whether_it_is_streaming(string? title, MoonlightWindow expected) =>
        Assert.Equal(expected, OpenMoonlight.Look([new Program(title)]));

    [Fact]
    public void Nothing_running_is_nothing() => Assert.Equal(MoonlightWindow.None, OpenMoonlight.Look([]));

    [Fact]
    public async Task A_window_is_asked_first_and_what_stays_is_ended()
    {
        var polite = new Program("Moonlight");
        Assert.True(await OpenMoonlight.CloseAsync([polite], TimeSpan.FromSeconds(1)));
        Assert.False(polite.Forced);

        var stuck = new Program("Moonlight", closes: false);
        Assert.True(await OpenMoonlight.CloseAsync([stuck], TimeSpan.FromMilliseconds(100)));
        Assert.True(stuck.Forced);

        var protectedOne = new Program(null, closes: false, survives: true);
        Assert.False(await OpenMoonlight.CloseAsync([protectedOne], TimeSpan.FromMilliseconds(100)));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Moonlight Game Streaming\\Moonlight.exe\" list 100.0.0.1", null, true)]
    [InlineData("\"C:\\M\\Moonlight.exe\" pair 100.0.0.1 --pin 1234", "", true)]
    [InlineData("\"C:\\M\\Moonlight.exe\" pair 100.0.0.1 --pin 1234", "Moonlight", false)]
    [InlineData("\"C:\\M\\Moonlight.exe\" stream 100.0.0.1 Desktop", "", false)]
    [InlineData("\"C:\\M\\Moonlight.exe\"", "", false)]
    public void Only_a_windowless_helper_counts_as_left_over(string line, string? title, bool expected) =>
        Assert.Equal(expected, OpenMoonlight.IsLeftoverHelper(line, title));
}
