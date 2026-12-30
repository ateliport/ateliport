using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RemoteLauncher.Core;

/// <summary>What the "after a restart" steps need from Windows.</summary>
public interface IHostChanges
{
    Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default);
}

public sealed class TailscaleUnattendedStep(
    ISystemProbe probe, KnownPaths paths, IChangeJournal journal, IHostChanges changes) : ISetupStep
{
    public string Id => "unattended";
    public string Title => L.Unattended;

    /// <summary>Only this one value is read; the rest of the output is never shown or kept.</summary>
    async Task<bool?> IsOn(CancellationToken ct)
    {
        var run = await changes.RunAsync(paths.TailscaleExe, ["debug", "prefs"], ct);
        if (run.ExitCode != 0) return null;
        try
        {
            using var document = JsonDocument.Parse(run.Output);
            return document.RootElement.TryGetProperty("ForceDaemon", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return null; }
    }

    async Task<bool> Set(bool on, CancellationToken ct)
    {
        var run = await changes.RunAsync(paths.TailscaleExe, ["set", on ? "--unattended=true" : "--unattended=false"], ct);
        return run.ExitCode == 0 && await IsOn(ct) == on;
    }

    public async Task<SetupState> DetectAsync(CancellationToken ct = default)
    {
        if (!probe.FileExists(paths.TailscaleExe)) return new(false, "Tailscale을 먼저 설치하세요.", CanApply: false);
        return await IsOn(ct) switch
        {
            true => new(false, "켜져 있습니다.", CanUndo: journal.Contains(Id)),
            false => new(true, "꺼짐 → 켭니다. 재부팅 뒤 로그인하기 전에도 Tailscale 연결이 유지됩니다."),
            null => new(false, "현재 값을 읽지 못했습니다.", CanApply: false),
        };
    }

    public async Task<SessionResult> ApplyAsync(CancellationToken ct = default)
    {
        if (await IsOn(ct) != false) return new(true, "바꿀 것이 없습니다.");
        if (!await Set(true, ct)) return new(false, "켜지 못했습니다. Tailscale 아이콘 > Preferences > Run unattended 에서 켜세요.");
        journal.Add(Id);
        return new(true, "켰습니다.");
    }

    public async Task<SessionResult> UndoAsync(CancellationToken ct = default)
    {
        if (!journal.Contains(Id)) return new(false, "런처가 켠 것이 아닙니다.");
        if (!await Set(false, ct)) return new(false, "끄지 못했습니다.");
        journal.Remove(Id);
        return new(true, "껐습니다.");
    }
}

/// <summary>Sleep and hibernate timers while plugged in. The original seconds are kept for undo.</summary>
public sealed partial class SleepStep(IChangeJournal journal, IHostChanges changes) : ISetupStep
{
    static readonly (string Alias, string Name)[] Timers = [("STANDBYIDLE", "절전"), ("HIBERNATEIDLE", "최대 절전")];
    static readonly string PowerCfg = Path.Combine(Environment.SystemDirectory, "powercfg.exe");

    public string Id => "sleep";
    public string Title => L.NoSleep;

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex Guids();

    [GeneratedRegex(@"0x([0-9a-fA-F]{8})")]
    private static partial Regex Numbers();

    /// <summary>The words are translated by Windows, so only the numbers are used: the last two are the
    /// current values plugged in and on battery.</summary>
    async Task<(string Scheme, uint Seconds)?> Read(string alias, CancellationToken ct)
    {
        var run = await changes.RunAsync(PowerCfg, ["/query", "SCHEME_CURRENT", "SUB_SLEEP", alias], ct);
        var scheme = Guids().Match(run.Output);
        var numbers = Numbers().Matches(run.Output);
        if (run.ExitCode != 0 || !scheme.Success || numbers.Count < 2) return null;
        return (scheme.Value, uint.Parse(numbers[^2].Groups[1].Value, NumberStyles.HexNumber));
    }

    async Task<bool> Write(string scheme, string alias, uint seconds, CancellationToken ct) =>
        (await changes.RunAsync(PowerCfg, ["/setacvalueindex", scheme, "SUB_SLEEP", alias, seconds.ToString(CultureInfo.InvariantCulture)], ct)).ExitCode == 0;

    string Key(string alias) => $"{Id}-ac:{alias}:";

    public async Task<SetupState> DetectAsync(CancellationToken ct = default)
    {
        var on = new List<string>();
        var read = 0;
        foreach (var (alias, name) in Timers)
        {
            if (await Read(alias, ct) is not { } value) continue;
            read++;
            if (value.Seconds > 0) on.Add($"{name} {value.Seconds / 60}분");
        }
        var undo = Timers.Any(t => journal.Find(Key(t.Alias)) is not null);
        if (read == 0) return new(false, "전원 설정을 읽지 못했습니다.", CanApply: false);
        return on.Count == 0
            ? new(false, "전원 연결 시 자동 절전이 꺼져 있습니다.", CanUndo: undo)
            : new(true, $"{string.Join(", ", on)} → 사용 안 함. 배터리 설정은 그대로 둡니다. 원래 값은 저장합니다.", CanUndo: undo);
    }

    public async Task<SessionResult> ApplyAsync(CancellationToken ct = default)
    {
        foreach (var (alias, name) in Timers)
        {
            if (await Read(alias, ct) is not { Seconds: > 0 } value) continue;
            // Saved before the change, so that a failure half way can still be undone.
            if (journal.Find(Key(alias)) is { } old) journal.Remove(old);
            journal.Add($"{Key(alias)}{value.Scheme}:{value.Seconds}");
            if (!await Write(value.Scheme, alias, 0, ct)) return new(false, $"{name} 설정을 바꾸지 못했습니다.");
            await changes.RunAsync(PowerCfg, ["/setactive", value.Scheme], ct);
            if (await Read(alias, ct) is not { Seconds: 0 }) return new(false, $"{name}이 꺼진 것을 확인하지 못했습니다.");
        }
        return new(true, "전원 연결 시 절전을 껐습니다.");
    }

    public async Task<SessionResult> UndoAsync(CancellationToken ct = default)
    {
        foreach (var (alias, name) in Timers)
        {
            if (journal.Find(Key(alias)) is not { } entry) continue;
            var parts = entry[Key(alias).Length..].Split(':');
            if (parts.Length != 2 || !uint.TryParse(parts[1], out var seconds) || !await Write(parts[0], alias, seconds, ct))
                return new(false, $"{name} 설정을 되돌리지 못했습니다.");
            // Only re-read the plan if it is still the one in use; another plan must not be switched to.
            if ((await Read(alias, ct))?.Scheme == parts[0]) await changes.RunAsync(PowerCfg, ["/setactive", parts[0]], ct);
            journal.Remove(entry);
        }
        return new(true, "원래 절전 시간으로 되돌렸습니다.");
    }
}
