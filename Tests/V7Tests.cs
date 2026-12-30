using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

public class V7Tests
{
    [Fact]
    public void Versions_from_the_programs_are_kept_and_addresses_are_not()
    {
        var clean = Redactor.Clean("Moonlight (버전 6.2.0.0), 런처 1.0.0.0, 상대 100.113.1.2 와 203.0.113.7:47989", [], ["6.2.0.0", "1.0.0.0"]);

        Assert.Contains("6.2.0.0", clean);
        Assert.Contains("1.0.0.0", clean);
        Assert.DoesNotContain("100.113.1.2", clean);
        Assert.DoesNotContain("203.0.113.7", clean);
    }

    [Theory]
    [InlineData("192.168.0.5", "192.168.0.5", "192.168.0.5")]   // looks like a home address, so not kept
    [InlineData("100.64.0.1", "100.64.0.1", "100.64.0.1")]      // Tailscale range
    [InlineData("8.8.8.8", "dns 8.8.8.8:53", "8.8.8.8")]        // followed by a port: an address
    [InlineData("6.2.0.0", "host 26.2.0.0", "26.2.0.0")]        // only the whole number is the version
    public void When_in_doubt_it_is_hidden(string version, string text, string mustGo) =>
        Assert.DoesNotContain(mustGo, Redactor.Clean(text, [], [version]));

    [Fact]
    public async Task Diagnosis_titles_read_as_states_and_the_symptom_shows_only_on_a_problem()
    {
        var probe = new FakeProbe();
        probe.ServerInfo = null;
        var report = await new StatusChecker(probe, FakeProbe.Paths).RunAsync(Role.Client, "LAPTOP");

        var found = await new Diagnosis(probe, FakeProbe.Paths).RunAsync(Role.Client, report);

        Assert.Equal(["본체 찾기", "접속", "연결 속도", "화면", "USB 연결"], found.Select(c => c.Title));
        Assert.DoesNotContain("증상", found[0].Detail);
        Assert.Null(found[0].Hint);
        Assert.StartsWith("증상: 접속이 안 됨.", found[1].Detail);
        Assert.NotNull(found[1].Hint);
    }

    [Theory]
    [InlineData(true, Level.Unknown)]
    [InlineData(false, Level.Problem)]
    public async Task During_a_session_the_tablet_row_says_only_what_the_laptop_can_see(bool serverOn, Level expected)
    {
        var probe = new FakeProbe();
        if (serverOn) probe.Ports.Add(3240);
        var report = await new StatusChecker(probe, FakeProbe.Paths).RunAsync(Role.Client, "LAPTOP");

        var found = await new Diagnosis(probe, FakeProbe.Paths).RunAsync(Role.Client, report, inSession: true);

        Assert.Equal(expected, found.Single(c => c.Id == "tablet-off").Level);
    }
}
