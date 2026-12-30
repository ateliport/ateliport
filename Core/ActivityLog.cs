using System.Text.RegularExpressions;

namespace RemoteLauncher.Core;

/// <summary>Takes addresses, account and machine names, PINs and fingerprints out of a text.</summary>
public static partial class Redactor
{
    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b")] private static partial Regex IPv4();
    [GeneratedRegex(@"(?<![\w:])(?:[0-9a-fA-F]{0,4}:){3,7}[0-9a-fA-F]{0,4}(?![\w:])")] private static partial Regex IPv6();
    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{2}[-:]){5}[0-9A-Fa-f]{2}\b")] private static partial Regex Mac();
    [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")] private static partial Regex Email();
    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{4}[ :]){7,}[0-9A-Fa-f]{4}\b|\b[0-9A-Fa-f]{40,}\b")] private static partial Regex Fingerprints();
    [GeneratedRegex(@"(?i)(\bpin\b\D{0,6})\d{4,8}")] private static partial Regex Pin();
    [GeneratedRegex(@"(?i)([A-Z]:\\Users\\)[^\\\r\n""]+")] private static partial Regex UserFolder();
    [GeneratedRegex(@"(?i)\b(?:(?:DESKTOP|LAPTOP)-[A-Z0-9]+|[\w-]+(\.[\w-]+)*\.ts\.net)\b")] private static partial Regex Hosts();

    /// <summary>Version numbers that came from the programs themselves. One that could be a local or
    /// Tailscale address is not kept: when in doubt it is hidden.</summary>
    static bool Keepable(string version) =>
        version.Contains('.') && version.All(c => char.IsAsciiDigit(c) || c == '.') &&
        version.Split('.')[0] is not ("10" or "100" or "127" or "169" or "172" or "192");

    /// <summary>A name of two letters is also a piece of many words, so it is hidden only where it stands by
    /// itself. Words the log needs, and numbers, are never taken for one.</summary>
    static bool Short(string name) =>
        name.Length == 2 && name.All(char.IsLetterOrDigit) && !name.All(char.IsDigit) && !Needed.Contains(name);

    static readonly HashSet<string> Needed = new(StringComparer.OrdinalIgnoreCase)
    {
        "PC", "OK", "ID", "IP", "TV", "KB", "MB", "GB", "on", "no", "to", "in", "at", "of", "본체", "화면", "연결", "확인", "설정",
    };

    static string HideShort(string text, string name)
    {
        // A Korean name is usually followed by a particle, which is not part of a longer word.
        var particle = name.Any(c => c is >= '가' and <= '힣') ? @"|(?:의|님|은|는|이|가|을|를|와|과|에게)(?![\p{L}\p{N}])" : "";
        return Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?=$|[^\p{{L}}\p{{N}}]{particle})", "<이름>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static string Clean(string text, IEnumerable<string> names, IEnumerable<string>? versions = null)
    {
        var kept = (versions ?? []).Where(Keepable).Distinct().OrderByDescending(v => v.Length).ToList();
        // Set aside as a private-use character, which none of the rules below matches.
        for (var i = 0; i < kept.Count; i++)
            text = Regex.Replace(text, $@"(?<![\d.]){Regex.Escape(kept[i])}(?![\d:]|\.\d)", ((char)(0xE000 + i)).ToString());
        text = UserFolder().Replace(text, "$1<사용자>");
        text = Email().Replace(text, "<계정>");
        text = Fingerprints().Replace(text, "<지문>");
        text = Mac().Replace(text, "<주소>");
        text = IPv4().Replace(text, "<주소>");
        // A clock time such as 12:34:56 has only two colons and is left alone.
        text = IPv6().Replace(text, "<주소>");
        text = Pin().Replace(text, "$1<PIN>");
        foreach (var name in names.Where(n => n.Length >= 3).OrderByDescending(n => n.Length))
            text = text.Replace(name, "<이름>", StringComparison.OrdinalIgnoreCase);
        text = Hosts().Replace(text, "<이름>");
        foreach (var name in names.Where(Short)) text = HideShort(text, name);
        for (var i = 0; i < kept.Count; i++) text = text.Replace(((char)(0xE000 + i)).ToString(), kept[i]);
        return text;
    }
}

/// <summary>What the launcher showed, kept for export. Lines are cleaned before they are written.</summary>
public sealed class ActivityLog(
    string path, Func<IEnumerable<string>> names, TimeProvider? clock = null, Func<IEnumerable<string>>? versions = null)
{
    const int KeepLines = 500;

    readonly Lock _writing = new();

    public void Add(string text)
    {
        lock (_writing) Write(text);
    }

    void Write(string text)
    {
        try
        {
            var now = (clock ?? TimeProvider.System).GetLocalNow();
            var line = $"{now:yyyy-MM-dd HH:mm:ss} {Redactor.Clean(text, names(), versions?.Invoke()).ReplaceLineEndings(" / ")}";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
            lines.Add(line);
            File.WriteAllLines(path, lines.TakeLast(KeepLines));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // logging never stops the work
    }

    readonly Dictionary<string, string> _last = [];

    /// <summary>For things read again every few seconds: written only when it differs from last time.</summary>
    public void AddIfChanged(string key, string text)
    {
        if (_last.TryGetValue(key, out var before) && before == text) return;
        _last[key] = text;
        Add(text);
    }

    /// <param name="more">Further version numbers that appear in the header and must stay readable.</param>
    public string Export(string header, IEnumerable<string>? more = null)
    {
        var lines = "";
        try { if (File.Exists(path)) lines = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lines = "기록을 읽지 못했습니다."; }
        // Cleaned once more with the names known now.
        return Redactor.Clean($"{header}\n\n--- 기록 ---\n{lines}", names(), [.. versions?.Invoke() ?? [], .. more ?? []]);
    }
}
