using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

public class KeyExpiryTests
{
    sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    static async Task<CheckResult> Tailscale(string now, string self)
    {
        var probe = new FakeProbe
        {
            Tailscale = "{\"BackendState\":\"Running\",\"Self\":{" + self + "},\"Peer\":{}}",
        };
        var report = await new StatusChecker(probe, FakeProbe.Paths, new At(DateTimeOffset.Parse(now)))
            .RunAsync(Role.Client, null);
        return report.Checks.Single(c => c.Id == "tailscale");
    }

    const string Expiry = "\"KeyExpiry\":\"2027-01-27T18:00:00Z\"";

    [Theory]
    [InlineData("2026-12-28T00:00:00Z", Level.Ok)]
    [InlineData("2027-01-20T00:00:00Z", Level.Problem)]
    [InlineData("2027-02-01T00:00:00Z", Level.Problem)]
    public async Task A_key_that_runs_out_soon_is_flagged(string now, Level expected) =>
        Assert.Equal(expected, (await Tailscale(now, Expiry)).Level);

    [Fact]
    public async Task A_key_that_never_runs_out_is_fine() =>
        Assert.Equal(Level.Ok, (await Tailscale("2030-01-01T00:00:00Z", "")).Level);
}
