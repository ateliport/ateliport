using System.Runtime.CompilerServices;
using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>No test and no tool may reach the settings of the person whose PC this is.</summary>
public class DataFolderTests
{
    static readonly string Own = Path.Combine(Path.GetTempPath(), $"RemoteLauncher-tests-{Guid.NewGuid():N}");

    [ModuleInitializer]
    internal static void KeepAway() => DataFolder.UseInstead(Own);

    [Theory]
    [InlineData("testhost")]
    [InlineData("ui")]
    [InlineData(null)]
    public void Only_the_launcher_gets_the_real_folder(string? program)
    {
        const Environment.SpecialFolder real = Environment.SpecialFolder.ApplicationData;
        Assert.Throws<InvalidOperationException>(() => DataFolder.Find(real, "settings", null, program));
        Assert.StartsWith(@"C:\scratch", DataFolder.Find(real, "settings", @"C:\scratch", program));
        // Unchanged for the launcher, so that an upgrade finds its settings.
        Assert.Equal(Path.Combine(Environment.GetFolderPath(real), "RemoteLauncher"), DataFolder.Find(real, "settings", null, "RemoteLauncher"));
    }

    [Fact]
    public void The_records_written_in_tests_go_to_the_temporary_folder()
    {
        var real = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        new RemoteLauncher.Adapters.FileChangeJournal().Add("test");

        Assert.True(File.Exists(Path.Combine(Own, "settings", "changes.json")));
        Assert.DoesNotContain(Path.Combine(real, "RemoteLauncher"), DataFolder.Settings);
        Assert.StartsWith(Own, DataFolder.Local);
        Directory.Delete(Own, recursive: true);
    }

    [Fact]
    public void Nothing_else_in_the_sources_names_the_real_folder()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "RemoteLauncher.slnx"))) folder = folder.Parent;
        var found = new[] { "App", "Core", "Adapters", "tools" }
            .SelectMany(part => Directory.EnumerateFiles(Path.Combine(folder.FullName, part), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains(@"\obj\") && Path.GetFileName(f) != "DataFolder.cs")
            .Where(f => File.ReadAllLines(f).Any(l => l.Contains("ApplicationData") && !l.Contains("WindowsApps")))
            .Select(Path.GetFileName);
        Assert.Empty(found);   // winget's own folder is only looked into
    }
}
