using RemoteLauncher.Adapters;

namespace RemoteLauncher.Tests;

public class SafeFileTests
{
    [Fact]
    public void Replaces_a_file_in_a_folder_with_korean_letters_and_spaces()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"원격 시험 {Guid.NewGuid():N}");
        var path = Path.Combine(folder, "설정.json");
        try
        {
            SafeFile.Write(path, "처음");
            SafeFile.Write(path, "다음");

            Assert.Equal("다음", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(folder));   // no half-written file left over
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);   // the folder this test made
        }
    }
}
