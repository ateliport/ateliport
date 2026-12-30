using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

public class SetupTests
{
    sealed class FakeSunshine : ISunshineSystem
    {
        public string Config = "encoder = nvenc\r\ndd_configuration_option = disabled\r\n# note = keep\r\n";
        public List<string> Backups = [];
        public Queue<bool> Restarts = new();
        public string ReadConfig() => Config;
        public string? Log;
        public string? ReadLog() => Log;
        public void WriteConfig(string text) => Config = text;
        public List<string> Copies = [];
        public void Backup(string text) => Backups.Add(text);
        public void RetireBackup() => Backups.RemoveAt(Backups.Count - 1);
        public void KeepCopy(string text) => Copies.Add(text);
        public string? LatestBackup() => Backups.LastOrDefault();
        public Task<bool> RestartAsync(CancellationToken ct) => Task.FromResult(Restarts.Count == 0 || Restarts.Dequeue());
    }

    internal sealed class MemoryJournal : IChangeJournal
    {
        readonly HashSet<string> _ids = [];
        public bool Contains(string id) => _ids.Contains(id);
        public void Add(string id) => _ids.Add(id);
        public void Remove(string id) => _ids.Remove(id);
        public string? Find(string prefix) => _ids.FirstOrDefault(e => e.StartsWith(prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sunshine_apply_backs_up_and_keeps_other_lines()
    {
        var system = new FakeSunshine();
        var original = system.Config;
        Assert.Equal(SunshineOutcome.Done, await SunshineSetup.ApplyAsync(system));
        Assert.Equal([original], system.Backups);
        Assert.Contains("encoder = nvenc", system.Config);
        Assert.Contains("# note = keep", system.Config);
        Assert.DoesNotContain("disabled", system.Config);
        Assert.Empty(SunshineConfig.Plan(system.Config));
        Assert.Equal(SunshineOutcome.NothingToDo, await SunshineSetup.ApplyAsync(system));
        Assert.Single(system.Backups);
    }

    static string Found(string encoder) => $"[2026]: Info: Found H.264 encoder: h264_{encoder} [{encoder}]\n";

    [Theory]
    [InlineData("encoder = nvenc", null, true)]
    [InlineData("encoder = quicksync", "nvenc", false)]   // the setting wins over an older log
    [InlineData("", "nvenc", true)]
    [InlineData("", "amdvce", false)]
    [InlineData("", null, false)]                         // unknown: leave it alone
    public void The_nvidia_setting_is_only_for_hosts_that_encode_with_nvidia(string config, string? logged, bool expected)
    {
        var changes = SunshineConfig.Plan(config, logged is null ? null : Found(logged));

        Assert.Equal(expected, changes.Any(c => c.Key == "nvenc_spatial_aq"));
    }

    [Fact]
    public async Task Sunshine_apply_reads_the_encoder_from_the_log()
    {
        var system = new FakeSunshine { Config = "", Log = Found("amdvce") + Found("nvenc") };

        await SunshineSetup.ApplyAsync(system);

        Assert.Contains("nvenc_spatial_aq = enabled", system.Config);
    }

    [Fact]
    public async Task Tuning_values_the_user_set_are_never_written()
    {
        const string mine = "packetsize = 1200\r\ncontroller = disabled\r\nencoder = nvenc\r\nfec_percentage = 35\r\nping_timeout = 3000\r\n";
        var system = new FakeSunshine { Config = mine };

        await SunshineSetup.ApplyAsync(system);

        Assert.StartsWith(mine, system.Config);
        Assert.Equal(["dd_configuration_option", "dd_config_revert_on_disconnect", "nvenc_spatial_aq"],
            SunshineConfig.Recommended.Select(r => r.Key));
    }

    static IEnumerable<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Order();

    [Fact]
    public async Task Undo_keeps_what_was_edited_after_applying()
    {
        var system = new FakeSunshine();
        await SunshineSetup.ApplyAsync(system);
        system.Config = system.Config.Replace("nvenc_spatial_aq = enabled", "nvenc_spatial_aq = disabled") + "min_log_level = 1\r\n";

        await SunshineSetup.UndoAsync(system);

        Assert.Contains("nvenc_spatial_aq = disabled", system.Config);
        Assert.Contains("min_log_level = 1", system.Config);
        Assert.Contains("dd_configuration_option = disabled", system.Config);
        Assert.DoesNotContain("dd_config_revert_on_disconnect", system.Config);
    }

    [Fact]
    public async Task A_config_that_is_not_utf8_is_not_rewritten()
    {
        var system = new FakeSunshine { Config = "sunshine_name = \uFFFD\r\n" };

        Assert.Equal(SunshineOutcome.Failed, await SunshineSetup.ApplyAsync(system));
        Assert.Empty(system.Backups);
    }

    [Fact]
    public async Task Sunshine_that_does_not_come_back_is_restored()
    {
        var system = new FakeSunshine { Restarts = new([false, true]) };
        var original = system.Config;
        Assert.Equal(SunshineOutcome.RolledBack, await SunshineSetup.ApplyAsync(system));
        Assert.Equal(original, system.Config);
        Assert.Empty(system.Backups);
    }

    [Fact]
    public async Task Sunshine_undo_restores_and_needs_a_backup()
    {
        var system = new FakeSunshine();
        Assert.Equal(SunshineOutcome.NoBackup, await SunshineSetup.UndoAsync(system));
        var original = system.Config;
        await SunshineSetup.ApplyAsync(system);
        Assert.Equal(SunshineOutcome.Done, await SunshineSetup.UndoAsync(system));
        Assert.Equal(Lines(original), Lines(system.Config));
        Assert.Empty(system.Backups);
        // A second press must not apply the change again.
        Assert.Equal(SunshineOutcome.NoBackup, await SunshineSetup.UndoAsync(system));
    }

    sealed class Installer(Action whenRun, List<string> log) : IProgramStarter
    {
        sealed class Ended : IRunningProgram
        {
            public Task WaitForExitAsync(CancellationToken ct) => Task.CompletedTask;
            public bool TryStop() => true;
            public bool HasExited => true;
            public int Id => 1;
            public DateTime StartedUtc => default;
            public int ExitCode => 5;
        }

        public IRunningProgram Start(string exe, IReadOnlyList<string> args)
        {
            log.Add($"{exe} {string.Join(' ', args)}");
            whenRun();
            return new Ended();
        }

    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Install_success_is_what_is_found_afterwards(bool works)
    {
        var present = false;
        var log = new List<string>();
        var step = new WingetInstallStep("t", "T", "Vendor.App", () => present, new Installer(() => present = works, log));
        Assert.Equal(works, (await step.ApplyAsync()).Success);
        Assert.Equal([$"{WingetInstallStep.WingetPath} install --id Vendor.App --exact --source winget"], log);
    }
}
