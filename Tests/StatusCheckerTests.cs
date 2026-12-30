using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

public class PeerNameTests
{
    [Theory]
    [InlineData("laptop-1.tail0000.ts.net.", "laptop-1")]
    [InlineData("", "LAPTOP")]
    public void The_name_Tailscale_resolves_is_used_when_there_is_one(string dns, string expected) =>
        Assert.Equal(expected, new TailscalePeer("LAPTOP", "windows", true, true, "", "", "100.0.0.2", null, dns).Name);
}

public class StatusCheckerTests
{
    static async Task<Dictionary<string, CheckResult>> Run(FakeProbe probe, Role role, string? peer = null, UsbipHostStatus? link = null) =>
        (await new StatusChecker(probe, FakeProbe.Paths, use: new(true, [new("56a/374", "Intuos S")]), usbip: link).RunAsync(role, peer)).Checks.ToDictionary(c => c.Id);

    [Fact]
    public async Task Healthy_host_is_all_ok()
    {
        var checks = await Run(new FakeProbe(), Role.Host, link: new(UsbipLink.Linked, "연결됨", "Intuos S"));
        Assert.Equal(["tailscale", "peer", "sunshine", "usb", "tablet"], checks.Keys);
        Assert.All(checks.Values, c => Assert.Equal(Level.Ok, c.Level));
    }

    [Fact]
    public async Task Healthy_client_is_all_ok()
    {
        var probe = new FakeProbe { MachineName = "LAPTOP" };
        probe.Files.Add("usbipd.exe");
        probe.Services[UsbipTransport.Service] = new(UsbipTransport.Service, false);
        probe.Usb.Add(@"USB\VID_056A&PID_0374\1");
        var checks = await Run(probe, Role.Client);
        Assert.All(checks.Values, c => Assert.Equal(Level.Ok, c.Level));
    }

    [Fact]
    public async Task Stopped_programs_are_problems()
    {
        var probe = new FakeProbe { Tailscale = FakeProbe.TailscaleJson(online: false) };
        probe.Services["SunshineService"] = new("SunshineService", false);
        probe.Services.Remove("WTabletServicePro");
        var checks = await Run(probe, Role.Host, "LAPTOP", new(UsbipLink.NotInstalled, "usbip-win2가 없습니다"));
        Assert.Equal(Level.Problem, checks["peer"].Level);
        Assert.Equal(Level.Problem, checks["sunshine"].Level);
        Assert.Equal(Level.Problem, checks["usb"].Level);
        Assert.Equal(Level.Unknown, checks["tablet"].Level);
    }

    [Fact]
    public async Task Unreadable_sources_are_unknown_not_ok()
    {
        var probe = new FakeProbe { Tailscale = "not json", ServerInfo = "<html/>" };
        var checks = await Run(probe, Role.Host);
        foreach (var id in new[] { "tailscale", "peer", "sunshine", "usb", "tablet" })
            Assert.Equal(Level.Unknown, checks[id].Level);

        probe.ThrowOnUsb = true;
        Assert.Equal(Level.Unknown, (await Run(probe, Role.Client))["tablet"].Level);
    }

    [Fact]
    public async Task Logged_out_tailscale_is_a_problem()
    {
        var probe = new FakeProbe { Tailscale = FakeProbe.TailscaleJson(true, "NeedsLogin") };
        Assert.Equal(Level.Problem, (await Run(probe, Role.Host))["tailscale"].Level);
    }

    [Fact]
    public async Task A_saved_peer_that_is_missing_is_not_silently_replaced()
    {
        Assert.Equal(Level.Problem, (await Run(new FakeProbe(), Role.Host, "OLD-PC"))["peer"].Level);
    }

    [Fact]
    public async Task Busy_sunshine_is_reported()
    {
        var probe = new FakeProbe { ServerInfo = "<root><state>SUNSHINE_SERVER_BUSY</state></root>" };
        Assert.Contains("실행 중", (await Run(probe, Role.Host))["sunshine"].Detail);
    }
}
