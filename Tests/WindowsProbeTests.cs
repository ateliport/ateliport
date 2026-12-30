using RemoteLauncher.Adapters;

namespace RemoteLauncher.Tests;

public class WindowsProbeTests
{
    [Fact]
    public void A_log_another_program_is_writing_can_be_read()
    {
        var path = Path.Combine(Path.GetTempPath(), $"remote-launcher-test-{Guid.NewGuid():N}.log");
        try
        {
            using var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            writer.Write("line");
            writer.Flush();

            Assert.Equal("line", new WindowsProbe().ReadTextOrNull(path));
        }
        finally
        {
            File.Delete(path);   // the file this test made
        }
    }

    [Fact]
    public async Task What_a_program_writes_as_errors_is_kept_apart_and_never_holds_it_up()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var run = await new WindowsProbe().RunAsync(cmd, ["/d", "/c", "(for /l %i in (1,1,2000) do @echo problem %i 1>&2) & echo fine & exit 3"]);
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("fine", run.Output.Trim());
        Assert.Contains("problem 2000", run.Error);
    }
}
