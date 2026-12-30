using System.IO;
using System.Text.Json;

namespace RemoteLauncher.Adapters;

/// <summary>A small settings file that is not lost: it is swapped in whole, the last good one is kept beside it,
/// and a file that cannot be read is never written over with fresh values.</summary>
public sealed class KeptFile<T>(string path) where T : class, new()
{
    string Backup => path + ".bak";
    bool _locked;

    /// <summary>What was wrong when it was read, for the log; null when nothing was.</summary>
    public string? Trouble { get; private set; }

    public T Load()
    {
        Trouble = null;
        _locked = false;
        for (var attempt = 1; File.Exists(path); attempt++)
        {
            try
            {
                if (Parse(File.ReadAllText(path)) is { } value) return value;
                // Kept aside for the user to look at; the next save writes a good file in its place.
                File.Copy(path, path + ".damaged", overwrite: true);
                Trouble = "설정 파일이 손상되어 있습니다.";
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 3) { Thread.Sleep(100); continue; }
                _locked = true;
                Trouble = "설정 파일을 읽지 못해 이번에는 저장하지 않습니다.";
                break;
            }
        }
        if (Read(Backup) is { } kept)
        {
            if (Trouble is not null || !File.Exists(path)) Trouble += " 직전 설정을 불러왔습니다.";
            return kept;
        }
        return new T();
    }

    public void Save(T value)
    {
        if (_locked) return;
        try
        {
            if (Read(path) is not null) File.Copy(path, Backup, overwrite: true);
            SafeFile.Write(path, JsonSerializer.Serialize(value));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static T? Read(string file)
    {
        try { return File.Exists(file) ? Parse(File.ReadAllText(file)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static T? Parse(string text)
    {
        try { return JsonSerializer.Deserialize<T>(text); }
        catch (JsonException) { return null; }
    }
}
