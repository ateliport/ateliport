using System.Text.RegularExpressions;

namespace RemoteLauncher.Core;

public sealed record SettingChange(string Key, string? Before, string After, string Why);

public static class SunshineConfig
{
    /// <summary>Only the values that differ from Sunshine's defaults and do not depend on a particular desktop.
    /// (fec_percentage 20 and ping_timeout 10000 are already the documented defaults.)</summary>
    public static readonly IReadOnlyList<(string Key, string Value, string Why)> Recommended =
    [
        ("dd_configuration_option", "ensure_active", "접속할 때 화면이 꺼져 있으면 켭니다"),
        ("dd_config_revert_on_disconnect", "enabled", "접속이 끝나면 화면 설정을 원래대로 돌립니다"),
        ("nvenc_spatial_aq", "enabled", "평평한 면의 화질 개선 (NVIDIA 인코더를 쓰는 본체)"),
    ];

    static (string Key, string Value)? Split(string line)
    {
        var parts = line.Split('=', 2);
        return parts.Length == 2 && !line.TrimStart().StartsWith('#') ? (parts[0].Trim(), parts[1].Trim()) : null;
    }

    /// <summary>The configured encoder, otherwise the one Sunshine reported in its log. Unknown counts as not NVIDIA.</summary>
    static bool UsesNvenc(IReadOnlyDictionary<string, string> config, string? log)
    {
        if (config.TryGetValue("encoder", out var configured) && configured.Length > 0) return configured == "nvenc";
        var found = Regex.Matches(log ?? "", @"Found H\.264 encoder: \S+ \[(\w+)\]");
        return found.Count > 0 && found[^1].Groups[1].Value == "nvenc";
    }

    public static IReadOnlyList<SettingChange> Plan(string config, string? log = null)
    {
        var current = new Dictionary<string, string>();
        foreach (var line in config.Split('\n'))
            if (Split(line) is { } pair) current[pair.Key] = pair.Value;
        var nvenc = UsesNvenc(current, log);
        return Recommended
            .Where(r => nvenc || !r.Key.StartsWith("nvenc_"))
            .Where(r => current.GetValueOrDefault(r.Key) != r.Value)
            .Select(r => new SettingChange(r.Key, current.GetValueOrDefault(r.Key), r.Value, r.Why))
            .ToList();
    }

    static Dictionary<string, string> Values(string config)
    {
        var values = new Dictionary<string, string>();
        foreach (var line in config.Split('\n'))
            if (Split(line) is { } pair) values[pair.Key] = pair.Value;
        return values;
    }

    /// <summary>Puts back only what applying changed: keys that differed in the backup and still hold the
    /// launcher's value. Anything edited since then stays.</summary>
    public static string Revert(string config, string backup)
    {
        var before = Values(backup);
        var now = Values(config);
        var keys = Recommended
            .Where(r => now.GetValueOrDefault(r.Key) == r.Value && before.GetValueOrDefault(r.Key) != r.Value)
            .Select(r => r.Key).ToHashSet();
        if (keys.Count == 0) return config;
        var lines = new List<string>();
        foreach (var line in config.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
        {
            if (Split(line) is { } pair && keys.Contains(pair.Key))
            {
                if (before.TryGetValue(pair.Key, out var old)) lines.Add($"{pair.Key} = {old}");
            }
            else lines.Add(line);
        }
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>Every other setting is kept as it was.</summary>
    public static string Apply(string config, IReadOnlyList<SettingChange> changes)
    {
        var keys = changes.Select(c => c.Key).ToHashSet();
        var lines = config.Replace("\r\n", "\n").TrimEnd('\n').Split('\n')
            .Where(l => l.Length > 0 && !(Split(l) is { } pair && keys.Contains(pair.Key)))
            .Concat(changes.Select(c => $"{c.Key} = {c.After}"));
        return string.Join("\r\n", lines) + "\r\n";
    }
}

/// <summary>What the administrator part is allowed to touch: one config file, its backups and one service.</summary>
public interface ISunshineSystem
{
    string ReadConfig();
    /// <summary>Sunshine's log, or null. Only used to see which encoder it picked.</summary>
    string? ReadLog();
    void WriteConfig(string text);
    /// <summary>A restore point for "undo".</summary>
    void Backup(string text);
    string? LatestBackup();
    /// <summary>The latest restore point was used up. The file is kept, but not offered again.</summary>
    void RetireBackup();
    /// <summary>A safety copy that "undo" never offers.</summary>
    void KeepCopy(string text);
    Task<bool> RestartAsync(CancellationToken ct);
}

public enum SunshineOutcome { Done, NothingToDo, NoBackup, RolledBack, Failed }

public static class SunshineSetup
{
    public static async Task<SunshineOutcome> ApplyAsync(ISunshineSystem system, CancellationToken ct = default)
    {
        var before = system.ReadConfig();
        // A file that is not UTF-8 would be damaged by writing it again.
        if (before.Contains('\uFFFD')) return SunshineOutcome.Failed;
        var changes = SunshineConfig.Plan(before, system.ReadLog());
        if (changes.Count == 0) return SunshineOutcome.NothingToDo;
        system.Backup(before);
        var outcome = await Replace(system, before, SunshineConfig.Apply(before, changes), ct);
        if (outcome == SunshineOutcome.RolledBack) system.RetireBackup();
        return outcome;
    }

    public static async Task<SunshineOutcome> UndoAsync(ISunshineSystem system, CancellationToken ct = default)
    {
        var backup = system.LatestBackup();
        if (backup is null) return SunshineOutcome.NoBackup;
        var current = system.ReadConfig();
        if (current.Contains('\uFFFD')) return SunshineOutcome.Failed;
        var target = SunshineConfig.Revert(current, backup);
        if (target == current)
        {
            system.RetireBackup();
            return SunshineOutcome.NothingToDo;
        }
        system.KeepCopy(current);
        var outcome = await Replace(system, current, target, ct);
        if (outcome == SunshineOutcome.Done) system.RetireBackup();
        return outcome;
    }

    /// <summary>Writes and restarts; if Sunshine does not come back the old text is restored.</summary>
    static async Task<SunshineOutcome> Replace(ISunshineSystem system, string before, string after, CancellationToken ct)
    {
        system.WriteConfig(after);
        if (await system.RestartAsync(ct)) return SunshineOutcome.Done;
        system.WriteConfig(before);
        return await system.RestartAsync(ct) ? SunshineOutcome.RolledBack : SunshineOutcome.Failed;
    }
}
