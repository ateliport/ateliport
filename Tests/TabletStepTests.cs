using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>The setup steps of the tablet, and the small parts they stand on.</summary>
public class TabletStepTests
{
    [Theory]
    [InlineData(Role.Host, "tailscale sunshine sunshine-config unattended sleep usbip-laptop")]
    [InlineData(Role.Client, "tailscale moonlight usbip-laptop")]
    public void Each_side_has_its_steps_and_the_tablet_comes_last(Role role, string ids)
    {
        var component = new UsbComponentStep(UsbComponents.For(role), null!, () => false);
        var tablet = new TabletLaptopStep(() => null, () => Task.FromResult<string?>(null));

        var steps = SetupCatalog.For(role, new FakeProbe(), FakeProbe.Paths, null!, new SetupTests.MemoryJournal(), null!, null!, component, tablet);

        Assert.Equal(ids.Split(' '), steps.Where(s => s != component).Select(s => s.Id));
        Assert.Equal([component, tablet], steps.TakeLast(2));
    }

    [Fact]
    public async Task The_laptop_is_asked_for_and_kept()
    {
        string? chosen = null, answer = null;
        var step = new TabletLaptopStep(() => chosen, () => Task.FromResult(chosen = answer));
        Assert.True((await step.DetectAsync()).Needed);
        Assert.False((await step.ApplyAsync()).Success);
        answer = "LAPTOP";
        Assert.True((await step.ApplyAsync()).Success);
        Assert.Contains("LAPTOP", (await step.DetectAsync()).Text);
    }

    [Fact]
    public void A_stop_counts_only_when_the_program_is_gone()
    {
        var left = 3;
        Assert.True(StopCheck.StopAndWait(() => { }, () => left-- > 0, TimeSpan.FromSeconds(5)));
        Assert.False(StopCheck.StopAndWait(() => { }, () => true, TimeSpan.FromMilliseconds(250)));
    }

    [Fact]
    public void Maker_and_product_numbers_are_read_and_checked()
    {
        Assert.Equal("56a/374", UsbId.FromInstance(@"USB\VID_056A&PID_0374\5&1"));
        Assert.Null(UsbId.FromInstance(@"USB\ROOT_HUB30\4&1"));
        Assert.True(UsbId.Valid("56a/374"));
        foreach (var bad in new[] { null, "", "56a", "56a/374\n", "56A/374", "56a/374,1" }) Assert.False(UsbId.Valid(bad));
    }

    [Fact]
    public void A_folder_in_the_log_has_no_user_name()
    {
        var line = Redactor.Clean(@"C:\Users\Somebody\AppData\Local\RemoteLauncher\setup", []);
        Assert.Contains(@"C:\Users\<사용자>\AppData", line);
    }

    [Fact]
    public async Task Undo_all_takes_back_what_was_changed_and_names_what_is_left()
    {
        var journal = new SetupTests.MemoryJournal();
        journal.Add("unattended");
        var report = await UndoAll.RunAsync([], journal);
        Assert.Contains("아직 남음: Tailscale unattended", report);
        journal.Remove("unattended");
        Assert.Contains("바꾼 것이 없습니다", await UndoAll.RunAsync([], journal));
    }

    [Fact]
    public void A_test_build_says_what_it_is_and_takes_no_ordinary_file_s_place()
    {
        // The tests are built without the property, as an ordinary build is.
        Assert.Null(L.TestEdition);
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "RemoteLauncher.slnx"))) folder = folder.Parent;
        string Read(params string[] path) => File.ReadAllText(Path.Combine([folder.FullName, .. path]));

        Assert.Contains("<TestEdition></TestEdition>", Read("Directory.Build.props"));
        var script = Read("installer", "RemoteLauncher.iss");
        Assert.Contains("AppName + \"-Test-\"", script);
        Assert.Contains("OutputBaseFilename={#OutputName}", script);
    }
}
