using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

/// <summary>Situations on other people's PCs.</summary>
public class ReleaseTests
{
    sealed class NoStarter(Exception? error = null) : IProgramStarter
    {
        public int Started;
        public IRunningProgram Start(string exe, IReadOnlyList<string> args)
        {
            Started++;
            throw error ?? new InvalidOperationException("not expected");
        }
    }

    static WingetInstallStep Sunshine(FakeProbe probe, IProgramStarter starter, bool winget = true) => new(
        "sunshine", "S", "LizardByte.Sunshine", () => probe.GetService("SunshineService") is not null, starter,
        Supported.Sunshine[^1], page: OfficialPages.Sunshine, winget: () => winget,
        blocked: () => OtherHost.Why(probe), note: () => OtherHost.VersionNote(probe));

    [Fact]
    public async Task Without_winget_the_reason_and_the_official_page_are_given()
    {
        var probe = new FakeProbe();
        probe.Services.Remove("SunshineService");

        var state = await Sunshine(probe, new NoStarter(), winget: false).DetectAsync();

        Assert.False(state.CanApply);
        Assert.Equal(OfficialPages.Sunshine, state.Link);
        Assert.Contains("winget", state.Text);
        var failed = await Sunshine(probe, new NoStarter(new System.ComponentModel.Win32Exception(2))).ApplyAsync();
        Assert.Contains(WingetInstallStep.NoWinget, failed.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_is_installed_over_Apollo_or_a_taken_port(bool apollo)
    {
        var probe = new FakeProbe();
        probe.Services.Remove("SunshineService");
        if (apollo) probe.Services[OtherHost.ApolloService] = new(OtherHost.ApolloService, false);
        else probe.Ports.Add(47989);
        var starter = new NoStarter();
        var step = Sunshine(probe, starter);

        Assert.False((await step.DetectAsync()).Needed);
        Assert.False((await step.ApplyAsync()).Success);
        Assert.Equal(0, starter.Started);
    }

    [Fact]
    public async Task Another_Sunshine_version_is_said_and_left_alone()
    {
        var probe = new FakeProbe();
        probe.Versions["Sunshine"] = "2025.1.1";

        var state = await Sunshine(probe, new NoStarter()).DetectAsync();

        Assert.False(state.Needed);
        Assert.Contains("2025.1.1", state.Text);
    }

    [Fact]
    public void The_exported_hardware_lines_keep_versions_and_hide_names()
    {
        var report = new SystemReport([("GPU of DESKTOP-ABC123", "10.0.26100.1")], 2560, 1440, 144,
            [("Sunshine", "2026.516.143833"), ("usbipd-win", "5.8.9"), ("Moonlight", null)], false);
        var path = Path.Combine(Path.GetTempPath(), $"report-{Guid.NewGuid():N}.log");

        var text = new ActivityLog(path, () => ["DESKTOP-ABC123"])
            .Export($"{report.Text()}\n주소 100.64.1.2", report.VersionNumbers);

        Assert.Contains("2560x1440 144Hz", text);
        Assert.Contains("2026.516.143833", text);
        Assert.Contains("5.8.9", text);
        Assert.Contains("winget: 없음", text);
        Assert.DoesNotContain("DESKTOP-ABC123", text);
        Assert.DoesNotContain("100.64.1.2", text);
    }
}
