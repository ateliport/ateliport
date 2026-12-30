using RemoteLauncher.Adapters;
using Xunit;

namespace RemoteLauncher.Tests;

public sealed class KeptFileTests : IDisposable
{
    public sealed class Sample
    {
        public string Name { get; set; } = "fresh";
    }

    readonly string _folder = Directory.CreateTempSubdirectory("kept").FullName;
    string Path_ => Path.Combine(_folder, "settings.json");
    public void Dispose() => Directory.Delete(_folder, true);

    KeptFile<Sample> Written(params string[] names)
    {
        var file = new KeptFile<Sample>(Path_);
        foreach (var name in names) file.Save(new Sample { Name = name });
        return file;
    }

    [Fact]
    public void What_was_saved_is_read_back_and_no_partial_file_stays()
    {
        Assert.Equal("b", Written("a", "b").Load().Name);
        Assert.Equal(2, Directory.GetFiles(_folder).Length);   // the file and the one before it
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"Name\":\"b")]
    [InlineData("null")]
    public void A_damaged_file_gives_the_one_before_it_and_is_kept_aside(string damaged)
    {
        var file = Written("a", "b");
        File.WriteAllText(Path_, damaged);
        Assert.Equal("a", file.Load().Name);
        Assert.NotNull(file.Trouble);
        Assert.Equal(damaged, File.ReadAllText(Path_ + ".damaged"));
        file.Save(new Sample { Name = "c" });
        Assert.Equal("c", file.Load().Name);
        File.WriteAllText(Path_, damaged);
        Assert.Equal("a", file.Load().Name);   // the damaged file never became the backup
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_not_written_over()
    {
        var file = Written("a", "b");
        using (new FileStream(Path_, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal("a", file.Load().Name);
            Assert.NotNull(file.Trouble);
        }
        file.Save(new Sample { Name = "fresh" });
        Assert.Contains("\"b\"", File.ReadAllText(Path_));
    }

    [Fact]
    public void A_missing_file_is_a_first_run()
    {
        var file = new KeptFile<Sample>(Path_);
        Assert.Equal("fresh", file.Load().Name);
        Assert.Null(file.Trouble);
    }
}
