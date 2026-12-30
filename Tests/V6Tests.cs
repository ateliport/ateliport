using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

public class V6Tests
{
    readonly FakeProbe _probe = new();

    async Task<IReadOnlyList<CheckResult>> Diagnose(Role role)
    {
        var report = await new StatusChecker(_probe, FakeProbe.Paths).RunAsync(role, "LAPTOP");
        return await new Diagnosis(_probe, FakeProbe.Paths).RunAsync(role, report);
    }

    [Fact]
    public async Task Diagnosis_stops_at_the_first_blocked_point()
    {
        _probe.Tailscale = FakeProbe.TailscaleJson(online: true, state: "NeedsLogin");

        var found = await Diagnose(Role.Client);

        Assert.Equal(5, found.Count);
        Assert.All(found, c => Assert.Contains("Tailscale", c.Detail + (c.Id == "tablet-off" ? "Tailscale" : "")));
        Assert.Equal(Level.Problem, found.Single(c => c.Id == "unseen").Level);
    }

    [Fact]
    public async Task Diagnosis_says_when_it_cannot_know()
    {
        _probe.ServerInfo = null;

        var found = await Diagnose(Role.Client);

        Assert.Equal(Level.Problem, found.Single(c => c.Id == "connect").Level);
        Assert.Equal(Level.Unknown, found.Single(c => c.Id == "black").Level);
    }

    [Theory]
    [InlineData("PC 100.101.102.103 and fd7a:115c:a1e0::1234:5678", "100.101", "fd7a")]
    [InlineData("LAPTOP-EXAMPLE1: 온라인 / laptop-example1", "EXAMPLE1", "example1")]
    [InlineData("PIN 4821 으로 페어링, someone@example.com", "4821", "example.com")]
    [InlineData(@"C:\Users\someone\Downloads\setup.exe, pc.tail1234.ts.net", "someone", "tail1234")]
    [InlineData("지문 C490 EEBA E37E 58B8 7EEF C0ED 96C3 E678 AC47 EF72 F032 76A9 0628 02D2 1AF8 FF8B, 내이름PC", "C490", "내이름")]
    public void Private_values_are_taken_out(string text, string first, string second)
    {
        var clean = Redactor.Clean(text, ["내이름PC"]);

        Assert.DoesNotContain(first, clean);
        Assert.DoesNotContain(second, clean);
    }

    [Fact]
    public void The_log_is_cleaned_when_written_and_keeps_the_time()
    {
        var path = Path.Combine(Path.GetTempPath(), $"log-{Guid.NewGuid():N}.txt");
        try
        {
            var log = new ActivityLog(path, () => ["MYPC"]);
            log.Add("MYPC 100.1.2.3 at 12:34:56");

            var written = File.ReadAllText(path);
            Assert.DoesNotContain("MYPC", written);
            Assert.DoesNotContain("100.1.2.3", written);
            Assert.Contains("12:34:56", written);
            Assert.Contains("머리말", log.Export("머리말"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Sunshine_is_installed_in_the_checked_version()
    {
        var starter = new Recorder();
        var step = new WingetInstallStep("s", "S", "LizardByte.Sunshine", () => false, starter, Supported.Sunshine[^1]);

        var result = await step.ApplyAsync();

        Assert.Equal(["--version", "2026.516.143833"], starter.Args.TakeLast(2));
        Assert.False(result.Success);
        Assert.Contains("2026.516.143833", result.Message);
    }

    sealed class Recorder : IProgramStarter
    {
        public IReadOnlyList<string> Args = [];
        public IRunningProgram Start(string exe, IReadOnlyList<string> args) { Args = args; return new Done(); }
    }

    sealed class Done : IRunningProgram
    {
        public bool HasExited => true;
        public int Id => 1;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode => 1;
        public Task WaitForExitAsync(CancellationToken ct) => Task.CompletedTask;
        public bool TryStop() => true;
    }
}
