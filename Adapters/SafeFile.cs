using System.IO;
using System.Text;

namespace RemoteLauncher.Adapters;

public static class SafeFile
{
    /// <summary>Writes beside the file and then swaps it in, so a crash never leaves half a file.</summary>
    public static void Write(string path, string text)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var partial = path + $".{Guid.NewGuid():N}.partial";
        try
        {
            File.WriteAllText(partial, text, new UTF8Encoding(false));
            File.Move(partial, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(partial)) File.Delete(partial);
        }
    }
}
