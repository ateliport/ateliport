namespace RemoteLauncher.Core;

/// <param name="Needed">Something would change if applied.</param>
/// <param name="Text">What is there now, and what applying would do.</param>
/// <param name="Later">Can only be done at another time, such as during a remote session.</param>
/// <param name="Action">What the button says instead of "적용".</param>
/// <param name="Link">An official download page offered beside the step.</param>
/// <param name="Label">Said instead of the usual state word.</param>
/// <summary>How a step stands, when that does not follow from the flags alone.</summary>
public enum StepStatus { Done, ToDo, Later, Blocked, NotInstalled, Restart }

public sealed record SetupState(
    bool Needed, string Text, bool CanApply = true, bool CanUndo = false, bool CanChange = false,
    bool Later = false, string? Action = null, Uri? Link = null, StepStatus? Label = null);

/// <summary>감지 → 적용 → 확인 → 되돌리기. Detect only reads; Apply and Undo run when the user presses a button.</summary>
public interface ISetupStep
{
    string Id { get; }
    string Title { get; }
    Task<SetupState> DetectAsync(CancellationToken ct = default);
    Task<SessionResult> ApplyAsync(CancellationToken ct = default);
    Task<SessionResult> UndoAsync(CancellationToken ct = default);
}

/// <summary>Remembers which changes the launcher made itself, so that only those are offered for undo.</summary>
public interface IChangeJournal
{
    bool Contains(string id);
    void Add(string id);
    void Remove(string id);
    /// <summary>The first entry that starts with the prefix, used to keep an original value.</summary>
    string? Find(string prefix);
}

/// <param name="blocked">Why this must not be installed here, or null.</param>
/// <param name="note">Added to what is said about a program that is already there.</param>
public sealed class WingetInstallStep(
    string id, string title, string packageId, Func<bool> installed, IProgramStarter starter, string? version = null,
    string? after = null, Uri? page = null, Func<bool>? winget = null, Func<string?>? blocked = null,
    Func<string?>? note = null) : ISetupStep
{
    /// <summary>A full path, so that a file called winget.exe next to the launcher is never picked up.</summary>
    public static readonly string WingetPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");

    public const string NoWinget = "이 PC에는 winget(Windows의 '앱 설치 관리자')이 없어 런처가 설치할 수 없습니다.";

    public string Id => id;
    public string Title => title;

    string ByHand => $"{L.DownloadPage.Named("에서")} " + (version is null ? "" : $"{version} 버전을 ")
        + "받아 직접 설치한 뒤 이 화면을 다시 여세요.";

    public Task<SetupState> DetectAsync(CancellationToken ct = default) => Task.FromResult(Detect());

    SetupState Detect()
    {
        if (installed()) return new(false, "설치되어 있습니다." + (note?.Invoke() is { } more ? $"\n{more}" : ""));
        if (blocked?.Invoke() is { } reason) return new(false, reason, CanApply: false, Label: StepStatus.NotInstalled);
        if (winget?.Invoke() == false)
            return new(true, $"{NoWinget} {ByHand}", CanApply: false, Link: page, Label: StepStatus.ToDo);
        return new(true, $"winget으로 공식 패키지 {packageId} 를 설치합니다. 새 창에서 진행되며, 약관과 관리자 승인 창은 직접 확인하세요."
            + (version is null ? "" : $"\n자동 페어링을 시험한 {version} 버전을 설치합니다. 더 새 버전은 아직 확인하지 않아 자동 페어링이 되지 않습니다."),
            Link: page);
    }

    public async Task<SessionResult> ApplyAsync(CancellationToken ct = default)
    {
        if (installed()) return new(true, "이미 설치되어 있습니다.");
        if (blocked?.Invoke() is { } reason) return new(false, reason);
        string[] pin = version is null ? [] : ["--version", version];
        IRunningProgram run;
        try { run = starter.Start(WingetPath, ["install", "--id", packageId, "--exact", "--source", "winget", .. pin]); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode != 1223)
        {
            return new(false, $"{NoWinget} {ByHand}");
        }
        await run.WaitForExitAsync(ct);
        return installed()
            ? new(true, "설치를 확인했습니다." + (after is null ? "" : $" {after}"))
            : new(false, $"설치가 확인되지 않았습니다 (winget 종료 코드 {run.ExitCode})."
                + (version is null ? "" : $" winget에 {version} 버전이 더 이상 없을 수 있습니다. 최신판은 자동 페어링이 되지 않아 대신 설치하지 않았습니다.")
                + (page is null ? "" : $" {ByHand}"));
    }

    public Task<SessionResult> UndoAsync(CancellationToken ct = default) =>
        Task.FromResult(new SessionResult(false, "설치한 프로그램은 Windows 설정 > 앱에서 제거하세요."));
}

/// <summary>Programs that stand where Sunshine would: nothing is installed over them, and they are left alone.</summary>
public static class OtherHost
{
    /// <summary>From Apollo's own install script (src_assets/windows/misc/service/install-service.bat).</summary>
    public const string ApolloService = "ApolloService";

    public static string? Why(ISystemProbe probe)
    {
        if (probe.GetService(ApolloService) is not null)
            return "Apollo가 설치되어 있습니다. Sunshine과 같은 포트를 써서 함께 쓸 수 없고, 런처는 Sunshine만 지원합니다. 런처는 Apollo를 지우거나 바꾸지 않습니다.";
        if (probe.GetService("SunshineService") is null && (probe.IsTcpListening(47989) || probe.IsTcpListening(47990)))
            return "다른 프로그램이 Sunshine이 쓰는 포트(47989/47990)를 쓰고 있어 설치하지 않습니다. 그 프로그램은 건드리지 않습니다.";
        return null;
    }

    public static string? VersionNote(ISystemProbe probe)
    {
        var version = probe.FindInstalledApp("Sunshine")?.Version;
        return Supported.IsSunshine(version) ? null
            : $"Sunshine {version ?? "(버전 확인 불가)"}: 런처가 확인한 버전({Supported.Sunshine[^1]})이 아니라 자동 계정 만들기와 페어링이 안 됩니다. 런처는 업데이트하거나 지우지 않습니다.";
    }
}

/// <summary>Runs the fixed Sunshine change with administrator rights.</summary>
public interface IElevatedSunshine
{
    Task<SunshineOutcome> RunAsync(bool undo, CancellationToken ct = default);
    bool HasBackup();
}

public sealed class SunshineSettingsStep(ISystemProbe probe, KnownPaths paths, IElevatedSunshine elevated) : ISetupStep
{
    public string Id => "sunshine-config";
    public string Title => L.SunshineSettings;

    public Task<SetupState> DetectAsync(CancellationToken ct = default)
    {
        if (probe.GetService("SunshineService") is null)
            return Task.FromResult(new SetupState(false, "Sunshine을 먼저 설치하세요.", CanApply: false));
        var config = probe.ReadTextOrNull(paths.SunshineConfig);
        if (config is null && probe.FileExists(paths.SunshineConfig))
            return Task.FromResult(new SetupState(false, "설정 파일을 읽지 못했습니다.", CanApply: false));
        var changes = SunshineConfig.Plan(config ?? "", probe.ReadTextOrNull(paths.SunshineLog));
        var text = changes.Count == 0
            ? "권장 설정이 이미 적용되어 있습니다."
            : string.Join("\n", changes.Select(c => $"{c.Key}: {c.Before ?? "(기본값)"} → {c.After}  · {c.Why}"))
              + "\n기존 설정은 백업합니다. Sunshine이 다시 시작되어 접속 중인 원격은 끊깁니다.";
        return Task.FromResult(new SetupState(changes.Count > 0, text, CanUndo: elevated.HasBackup()));
    }

    public async Task<SessionResult> ApplyAsync(CancellationToken ct = default) => Describe(await elevated.RunAsync(false, ct));

    public async Task<SessionResult> UndoAsync(CancellationToken ct = default) => Describe(await elevated.RunAsync(true, ct));

    static SessionResult Describe(SunshineOutcome outcome) => outcome switch
    {
        SunshineOutcome.Done => new(true, "적용했고 Sunshine이 다시 켜진 것을 확인했습니다."),
        SunshineOutcome.NothingToDo => new(true, "바꿀 것이 없습니다."),
        SunshineOutcome.NoBackup => new(false, "되돌릴 백업이 없습니다."),
        SunshineOutcome.RolledBack => new(false, "Sunshine이 다시 켜지지 않아 이전 설정으로 되돌렸습니다."),
        _ => new(false, "실패했습니다. 관리자 승인을 취소했거나 Sunshine이 켜지지 않았습니다. sunshine.log를 확인하세요."),
    };
}

/// <summary>Where each program is downloaded by hand. Checked against the makers' own sites.</summary>
public static class OfficialPages
{
    public static readonly Uri Tailscale = new("https://tailscale.com/download/windows");
    public static readonly Uri Sunshine = new("https://github.com/LizardByte/Sunshine/releases/tag/v2026.516.143833");
    public static readonly Uri Moonlight = new("https://github.com/moonlight-stream/moonlight-qt/releases");
    public static readonly Uri Wacom = new("https://www.wacom.com/support/product-support/drivers");
}

public static class SetupCatalog
{
    /// <param name="component">The program that carries the USB devices on this PC.</param>
    /// <param name="tablet">On the laptop what is shared with the host, on the host whose devices are taken.</param>
    public static IReadOnlyList<ISetupStep> For(
        Role role, ISystemProbe probe, KnownPaths paths, IProgramStarter starter,
        IChangeJournal journal, IElevatedSunshine sunshine, IHostChanges changes, ISetupStep component, ISetupStep tablet)
    {
        Func<bool> winget = () => probe.FileExists(WingetInstallStep.WingetPath);
        var tailscale = new WingetInstallStep("tailscale", L.InstallTailscale, "Tailscale.Tailscale",
            () => probe.FileExists(paths.TailscaleExe), starter,
            after: "이제 작업 표시줄 오른쪽 아래 Tailscale 아이콘에서 로그인하세요. 런처가 대신할 수 없습니다.",
            page: OfficialPages.Tailscale, winget: winget);
        if (role == Role.Client)
            return
            [
                tailscale,
                new WingetInstallStep("moonlight", L.InstallMoonlight, "MoonlightGameStreamingProject.Moonlight",
                    () => probe.FileExists(paths.MoonlightExe), starter, page: OfficialPages.Moonlight, winget: winget),
                component, tablet,
            ];
        return
        [
            tailscale,
            new WingetInstallStep("sunshine", L.InstallSunshine, "LizardByte.Sunshine",
                () => probe.GetService("SunshineService") is not null, starter, Supported.Sunshine[^1],
                page: OfficialPages.Sunshine, winget: winget, blocked: () => OtherHost.Why(probe), note: () => OtherHost.VersionNote(probe)),
            new SunshineSettingsStep(probe, paths, sunshine),
            new TailscaleUnattendedStep(probe, paths, journal, changes),
            new SleepStep(journal, changes),
            component, tablet,
        ];
    }
}
