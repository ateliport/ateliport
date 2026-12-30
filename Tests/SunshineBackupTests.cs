using RemoteLauncher.Core;
using Xunit;

namespace RemoteLauncher.Tests;

public class SunshineBackupTests
{
    static string Name(string kind, int n) => $"sunshine.conf.launcher-{kind}-202601{n:00}-120000-000";

    [Fact]
    public void The_first_copy_and_the_latest_of_each_kind_stay()
    {
        // The first one has been used by an undo since; it is still the original.
        List<string> names = [Name("used", 1), .. Enumerable.Range(2, 8).Select(n => Name("bak", n)),
            .. Enumerable.Range(10, 7).Select(n => Name("before-undo", n))];

        var removed = SunshineBackups.ToRemove(names.AsEnumerable().Reverse());

        Assert.Equal(new[] { Name("bak", 2), Name("bak", 3), Name("bak", 4), Name("before-undo", 10), Name("before-undo", 11) }.Order(),
            removed.Order());
    }

    [Fact]
    public void Few_copies_and_files_of_other_names_are_left_alone()
    {
        Assert.Empty(SunshineBackups.ToRemove(Enumerable.Range(1, 6).Select(n => Name("bak", n))));
        Assert.Empty(SunshineBackups.ToRemove(Enumerable.Range(1, 20)
            .SelectMany(n => new[] { $"sunshine.conf.mine-{n}", Name("bak", n) + ".keep" }).Append("sunshine.conf")));
    }
}
