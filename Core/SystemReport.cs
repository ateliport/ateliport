namespace RemoteLauncher.Core;

/// <summary>What helps to find a cause from far away. It goes through the same cleaning as the rest of the log.</summary>
public sealed record SystemReport(
    IReadOnlyList<(string Name, string Driver)> Graphics, int Width, int Height, int Refresh,
    IReadOnlyList<(string Name, string? Version)> Programs, bool Winget)
{
    public string Text() => string.Join("\n",
    [
        .. Graphics.Select(g => $"그래픽: {g.Name} (드라이버 {g.Driver})"),
        Width > 0 ? $"화면: {Width}x{Height} {Refresh}Hz" : "화면: 읽지 못함",
        .. Programs.Select(p => $"{p.Name}: {p.Version ?? "없음 또는 확인 불가"}"),
        $"winget: {(Winget ? "있음" : "없음")}",
    ]);

    /// <summary>Told to the cleaner, so that a version is not taken for an address.</summary>
    public IEnumerable<string> VersionNumbers =>
        Graphics.Select(g => g.Driver).Concat(Programs.Select(p => p.Version).OfType<string>());
}
