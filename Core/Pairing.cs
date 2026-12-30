using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemoteLauncher.Core;

/// <summary>The Sunshine web login. It is only passed along: never saved, never written to a log or message.</summary>
public sealed class SunshineLogin(string user, string password)
{
    public string User { get; } = user;
    public string Password { get; } = password;
    public override string ToString() => "SunshineLogin";

    /// <summary>Null when Sunshine can take the pair. It reads "user:password", so the name cannot hold ':'.</summary>
    public string? Problem =>
        User.Length == 0 || Password.Length == 0 ? "Sunshine 아이디와 비밀번호를 입력하세요."
        : User.Contains(':') ? "아이디에는 ':' 를 쓸 수 없습니다."
        : null;
}

public enum SunshineApiError { Unreachable, CertificateMismatch, Unauthorized, NoAccount, Forbidden, Unexpected }

public sealed class SunshineApiException(SunshineApiError error) : Exception(error.ToString())
{
    public SunshineApiError Error { get; } = error;
}

/// <summary>The part of Sunshine's web API the launcher uses. Every call except the first one accepts only
/// the certificate with the given fingerprint. Failures are thrown as <see cref="SunshineApiException"/>.</summary>
public interface ISunshineApi
{
    /// <summary>Looks at the server's certificate. Nothing is sent.</summary>
    Task<string> ReadFingerprintAsync(string host, CancellationToken ct = default);
    Task<bool> HasAccountAsync(string host, string fingerprint, CancellationToken ct = default);
    Task<string> VersionAsync(string host, string fingerprint, SunshineLogin login, CancellationToken ct = default);
    /// <summary>False while no pairing request is waiting on the server.</summary>
    Task<bool> SubmitPinAsync(string host, string fingerprint, SunshineLogin login, string pin, string name, CancellationToken ct = default);
    Task<bool> CreateAccountAsync(string host, string fingerprint, SunshineLogin login, CancellationToken ct = default);
}

/// <summary>The certificate fingerprint accepted for each host on first contact.</summary>
public interface IPinStore
{
    string? Get(string host);
    void Save(string host, string fingerprint);
    void Remove(string host);
}

public static class Fingerprint
{
    public static string Of(X509Certificate2 certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);

    /// <summary>Groups of four, for comparing two screens by eye.</summary>
    public static string Readable(string fingerprint) =>
        string.Join(" ", fingerprint.Chunk(4).Select(c => new string(c)));
}

public static class Supported
{
    /// <summary>Sunshine versions whose pairing API was checked against the source code.</summary>
    public static readonly IReadOnlyList<string> Sunshine = ["2026.516.143833"];

    public static bool IsSunshine(string? version) => version is not null && Sunshine.Contains(version.TrimStart('v'));

    /// <summary>Moonlight versions whose "pair" and "list" commands were read. Others are only warned about.</summary>
    public static bool IsCheckedMoonlight(string? version) =>
        version is not null && (version.StartsWith("6.1.") || version.StartsWith("6.2."));

    /// <summary>The documented command is written for Linux, so only the page is pointed to.</summary>
    public const string ForgotLogin =
        "잊었다면 Sunshine 공식 문서의 'Forgotten Credentials'를 보세요: https://github.com/LizardByte/Sunshine/blob/master/docs/troubleshooting.md";

    public const string ManualGuide =
        "직접 연결하세요: Moonlight에서 본체를 추가하면 PIN이 뜹니다. 본체에서 https://localhost:47990 의 PIN 메뉴에 입력합니다.";
}

public sealed record PairingTimes(TimeSpan Retry, TimeSpan SubmitLimit, TimeSpan ConfirmLimit, TimeSpan ListLimit)
{
    public static readonly PairingTimes Default = new(
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60),
        // "moonlight list" normally ends within seconds. Nothing waits for it, so a slow one is ended after this
        // and asked once more.
        TimeSpan.FromSeconds(10));
}

/// <summary>
/// Laptop side: pairs Moonlight with the host without anyone typing the PIN.
/// The launcher makes the PIN, hands it to Moonlight and to Sunshine, then asks Moonlight whether it worked,
/// because the "pair" command's exit code does not say. Only programs started here are stopped here.
/// </summary>
public sealed class Pairing(
    ISystemProbe probe, IProgramStarter starter, KnownPaths paths, ISunshineApi api, IPinStore pins,
    PairingTimes? times = null, Action<string>? log = null)
{
    readonly PairingTimes _times = times ?? PairingTimes.Default;

    /// <param name="confirm">Asked once, with the readable fingerprint, the first time this host is contacted.</param>
    /// <summary>The steps and the outcome go to the log. No login, PIN, fingerprint or address is in them.</summary>
    public async Task<SessionResult> RunAsync(
        string? host, SunshineLogin login, Func<string, Task<bool>> confirm,
        IProgress<string> progress, CancellationToken ct = default)
    {
        log?.Invoke("페어링 시작");
        var result = await Steps(host, login, confirm, progress, ct);
        log?.Invoke($"페어링 {(result.Success ? "성공" : "실패")}: {result.Message}");
        return result;
    }

    async Task<SessionResult> Steps(
        string? host, SunshineLogin login, Func<string, Task<bool>> confirm,
        IProgress<string> progress, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(host)) return new(false, "본체가 온라인이 아닙니다. 상태 화면에서 확인하세요.");
        if (!probe.FileExists(paths.MoonlightExe)) return new(false, "Moonlight가 설치되어 있지 않습니다.");
        if (probe.FindProcesses("Moonlight").Any(p => !starter.IsHelper(p.Id))) return new(false, "Moonlight가 켜져 있습니다. 닫고 다시 눌러 주세요.");

        IRunningProgram? window = null;
        try
        {
            progress.Report(L.AlreadyConnected);
            if (await IsPairedAsync(host, ct)) return new(true, "이미 페어링되어 있습니다. 바꾼 것은 없습니다.");
            log?.Invoke("아직 페어링되어 있지 않음");
            if (login.Problem is { } problem) return new(false, problem);

            var pinned = pins.Get(host);
            var fingerprint = await api.ReadFingerprintAsync(host, ct);
            if (pinned is not null && pinned != fingerprint) return Failure(SunshineApiError.CertificateMismatch);
            if (pinned is null && !await confirm(Fingerprint.Readable(fingerprint)))
                return new(false, "인증서를 확인하지 않아 중단했습니다. 로그인 정보는 보내지 않았습니다.");

            log?.Invoke("본체 인증서 확인됨, 로그인 시도");
            var version = await api.VersionAsync(host, fingerprint, login, ct);
            log?.Invoke("로그인 성공");
            pins.Save(host, fingerprint);
            if (!Supported.IsSunshine(version))
                return new(false, $"본체의 Sunshine {version} 은(는) 확인한 버전이 아니어서 자동 페어링을 하지 않습니다. {Supported.ManualGuide}");

            var moonlight = probe.FindInstalledApp("Moonlight")?.Version;
            progress.Report(Supported.IsCheckedMoonlight(moonlight)
                ? L.SendingPairRequest
                : $"{L.SendingPairRequest} (Moonlight {moonlight ?? "버전 확인 불가"}: 확인한 버전이 아닙니다)");

            var pin = RandomNumberGenerator.GetInt32(10000).ToString("D4");
            window = starter.StartHelper(paths.MoonlightExe, ["pair", host, "--pin", pin]);
            log?.Invoke("Moonlight 페어링 요청 실행");

            if (!await SubmitAsync(window, host, fingerprint, login, pin, ct))
                return new(false, $"본체가 페어링 요청을 받지 못했습니다. 본체와 Tailscale 연결을 확인하고 다시 해 보세요. {Supported.ManualGuide}");

            log?.Invoke("본체가 PIN을 받음");
            progress.Report(L.ConfirmingPair);
            // Moonlight saves the pairing while its window is open, so the window is closed only afterwards.
            if (!await ConfirmAsync(window, host, ct))
                return new(false, "PIN은 전달했지만 연결을 확인하지 못했습니다. 본체를 다시 시작한 뒤 다시 해 보세요. " + Supported.ManualGuide);
            return new(true, $"페어링했습니다. 이제 {L.Connect.Named("을")} 누르면 됩니다.");
        }
        catch (SunshineApiException ex) { return Failure(ex.Error); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new(false, "페어링을 취소했습니다."); }
        catch (Exception ex) { return new(false, $"페어링하지 못했습니다: {RemoteLauncher.Core.Failure.Say(ex)}"); }
        finally
        {
            if (window is { HasExited: false } && !window.TryStop())
                progress.Report("Moonlight 페어링 창을 닫지 못했습니다. 직접 닫아 주세요.");
        }
    }

    async Task<bool> SubmitAsync(
        IRunningProgram window, string host, string fingerprint, SunshineLogin login, string pin, CancellationToken ct)
    {
        var until = DateTime.UtcNow + _times.SubmitLimit;
        while (DateTime.UtcNow < until && !window.HasExited)
        {
            // Sunshine says no until Moonlight's request has arrived.
            if (await api.SubmitPinAsync(host, fingerprint, login, pin, probe.MachineName, ct)) return true;
            await Task.Delay(_times.Retry, ct);
        }
        return false;
    }

    async Task<bool> ConfirmAsync(IRunningProgram window, string host, CancellationToken ct)
    {
        var until = DateTime.UtcNow + _times.ConfirmLimit;
        do
        {
            await Task.Delay(_times.Retry, ct);
            var closed = window.HasExited;
            if (await IsPairedAsync(host, ct)) return true;
            if (closed) return false;   // the user closed the window and one last check said no
        }
        while (DateTime.UtcNow < until);
        return false;
    }

    /// <summary>"Moonlight list" ends with 0 only for a host that is paired and answering.</summary>
    public async Task<bool> IsPairedAsync(string host, CancellationToken ct = default) =>
        (await ListOnce(host, note: false, ct)).Answer == true;

    /// <summary>Null when Moonlight did not finish in time, so that nothing can be said.</summary>
    public async Task<bool?> ListAsync(string host, CancellationToken ct = default)
    {
        var (answer, ended) = await ListOnce(host, note: true, ct);
        // Asked once more only when the first one is really gone, so that they never pile up.
        if (answer is null && ended) (answer, _) = await ListOnce(host, note: true, ct);
        return answer;
    }

    async Task<(bool? Answer, bool Ended)> ListOnce(string host, bool note, CancellationToken ct)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var list = starter.StartHelper(paths.MoonlightExe, ["list", host]);
        if (note) log?.Invoke("페어링 조회 시작");
        bool? answer = null;
        var outcome = "취소";
        var ended = false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(_times.ListLimit);
            try
            {
                await list.WaitForExitAsync(limit.Token);
                answer = list.ExitCode == 0;
                outcome = $"종료 코드 {list.ExitCode}";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { outcome = "시간 초과"; }
        }
        finally
        {
            ended = list.HasExited;
            var forced = "";
            if (!ended)
            {
                ended = list.TryStop();
                forced = ended ? ", 강제 종료함" : $", 강제 종료 실패 ({list.StopError ?? "이유 알 수 없음"})";
                if (!ended) _ = EndLaterAsync(list, log);
            }
            if (note || forced.Length > 0) log?.Invoke($"페어링 조회 끝: {outcome}{forced}, {watch.Elapsed.TotalSeconds:0.0}초");
        }
        return (answer, ended);
    }

    /// <summary>Keeps trying, beside everything else, to end a helper that did not end.</summary>
    public static async Task EndLaterAsync(IRunningProgram program, Action<string>? log, TimeSpan? every = null, int tries = 60)
    {
        for (var i = 0; i < tries && !program.HasExited; i++)
        {
            await Task.Delay(every ?? TimeSpan.FromSeconds(5));
            if (!program.HasExited) program.TryStop();
        }
        log?.Invoke(program.HasExited ? "남아 있던 조회 프로세스가 끝났습니다"
            : $"조회 프로세스가 남아 있습니다 ({program.StopError ?? "이유 알 수 없음"}). 원격 시작은 막지 않습니다");
    }

    static SessionResult Failure(SunshineApiError error) => new(false, Describe(error));

    public static string Describe(SunshineApiError error) => error switch
    {
        SunshineApiError.Unreachable => "본체의 Sunshine에 연결하지 못했습니다. 본체 전원, Tailscale, Sunshine 실행을 확인하세요.",
        SunshineApiError.CertificateMismatch =>
            $"본체 인증서가 처음 확인한 것과 다릅니다. 아무것도 보내지 않았습니다. Sunshine을 다시 설치한 것이 맞으면 {L.ForgetCertificate.Named("를")} 누르세요.",
        SunshineApiError.Unauthorized => "Sunshine 아이디나 비밀번호가 맞지 않습니다. " + Supported.ForgotLogin,
        SunshineApiError.NoAccount => $"본체 Sunshine에 아직 계정이 없습니다. 본체 런처의 {L.Setup.Named("에서", "화면")} 먼저 만드세요.",
        SunshineApiError.Forbidden => "본체 Sunshine이 이 PC의 접속을 막고 있습니다 (origin_web_ui_allowed 설정).",
        _ => "본체 Sunshine이 예상과 다르게 응답했습니다. " + Supported.ManualGuide,
    };
}

/// <summary>Host side: makes the first Sunshine login on a fresh install. An existing login is never changed.</summary>
public sealed class SunshineAccount(ISystemProbe probe, ISunshineApi api)
{
    const string Local = "127.0.0.1";

    public async Task<SetupState> DetectAsync(CancellationToken ct = default)
    {
        if (probe.GetService("SunshineService") is not { Running: true })
            return new(false, "Sunshine이 실행 중이어야 합니다.", CanApply: false);
        // The certificate file is readable by administrators only, so it is taken from Sunshine on this PC itself.
        string fingerprint, shown;
        try
        {
            fingerprint = await api.ReadFingerprintAsync(Local, ct);
        }
        catch (SunshineApiException ex) { return new(false, Pairing.Describe(ex.Error), CanApply: false); }
        shown = $"\n노트북에서 처음 연결할 때 이 인증서 지문과 같은지 확인하세요:\n{Fingerprint.Readable(fingerprint)}";
        try
        {
            if (await api.HasAccountAsync(Local, fingerprint, ct))
                return new(false, $"계정이 이미 있습니다. 건드리지 않습니다. {Supported.ForgotLogin}{shown}");
        }
        catch (SunshineApiException ex) { return new(false, Pairing.Describe(ex.Error), CanApply: false); }

        var version = probe.FindInstalledApp("Sunshine")?.Version;
        return Supported.IsSunshine(version)
            ? new(true, "계정이 없습니다. 아이디와 비밀번호를 정해 만듭니다. 런처는 저장하지 않으니 기억해 두세요." + shown)
            : new(false, $"Sunshine {version ?? "(버전 확인 불가)"}: 확인한 버전이 아닙니다. https://localhost:47990 에서 직접 만드세요." + shown,
                CanApply: false);
    }

    public async Task<SessionResult> CreateAsync(SunshineLogin login, CancellationToken ct = default)
    {
        if (login.Problem is { } problem) return new(false, problem);
        if (!Supported.IsSunshine(probe.FindInstalledApp("Sunshine")?.Version))
            return new(false, "확인한 Sunshine 버전이 아닙니다. https://localhost:47990 에서 직접 만드세요.");
        if (probe.GetService("SunshineService") is not { Running: true }) return new(false, "Sunshine이 실행 중이어야 합니다.");
        try
        {
            var fingerprint = await api.ReadFingerprintAsync(Local, ct);
            // Checked again right before writing: an existing login must stay as it is.
            if (await api.HasAccountAsync(Local, fingerprint, ct)) return new(false, "계정이 이미 있어 바꾸지 않았습니다.");
            if (!await api.CreateAccountAsync(Local, fingerprint, login, ct)) return new(false, "계정을 만들지 못했습니다.");
            await api.VersionAsync(Local, fingerprint, login, ct);   // proves the new login works
            return new(true, "계정을 만들었고 로그인되는 것을 확인했습니다.");
        }
        catch (SunshineApiException ex) { return new(false, Pairing.Describe(ex.Error)); }
    }
}
