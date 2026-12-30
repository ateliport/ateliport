namespace RemoteLauncher.Core;

public sealed record StatusReport(IReadOnlyList<CheckResult> Checks, IReadOnlyList<TailscalePeer> Peers, TailscalePeer? Peer);

public sealed class StatusChecker(
    ISystemProbe probe, KnownPaths paths, TimeProvider? clock = null, UsbUse? use = null, UsbipHostStatus? usbip = null)
{
    /// <summary>Remote access stops when a Tailscale key runs out, so it is flagged this long before.</summary>
    static readonly TimeSpan KeyWarning = TimeSpan.FromDays(14);

    public const string SignIn = "작업 표시줄 오른쪽 아래 Tailscale 아이콘을 눌러 로그인('Log in')하거나 연결하세요.";
    const int SunshineDefaultPort = 47989;

    public async Task<StatusReport> RunAsync(Role role, string? peerName, CancellationToken ct = default)
    {
        var checks = new List<CheckResult>();
        TailscaleStatus? tailscale = null;
        TailscalePeer? peer = null;

        checks.Add(await Guard("tailscale", "Tailscale", async () =>
        {
            if (!probe.FileExists(paths.TailscaleExe))
                return Problem("설치되어 있지 않습니다.", "tailscale.com 에서 설치하고 로그인하세요.");
            var run = await probe.RunAsync(paths.TailscaleExe, ["status", "--json"], ct);
            if (run.ExitCode != 0) return Problem("상태를 읽지 못했습니다.", "Tailscale이 실행 중인지 확인하세요.");
            tailscale = TailscaleStatus.Parse(run.Output);
            if (tailscale.BackendState != "Running")
                return Problem($"연결되어 있지 않습니다 ({tailscale.BackendState}).", SignIn);
            return WithExpiry("로그인되어 실행 중입니다.", tailscale.KeyExpiry, "이 PC");
        }));

        var peerTitle = role == Role.Host ? L.CheckLaptop : L.CheckHost;
        checks.Add(await Guard("peer", peerTitle, () =>
        {
            if (tailscale is not { BackendState: "Running" })
                return Task.FromResult(Unknown("Tailscale이 먼저 정상이어야 확인할 수 있습니다."));
            var computers = tailscale.Peers.Where(p => p.Os is "windows" or "linux" or "macOS").ToList();
            peer = computers.FirstOrDefault(p => p.HostName.Equals(peerName, StringComparison.OrdinalIgnoreCase));
            // Without a saved choice, only pick automatically when there is no doubt.
            if (peer is null && peerName is null)
            {
                var online = computers.Where(p => p.Online).ToList();
                if (online.Count == 1) peer = online[0];
            }
            if (peer is null)
                return Task.FromResult(Problem("상대 PC를 찾지 못했습니다.", $"위의 {L.OtherPc.Named("에서", "항목")} 고르고, 그 PC의 Tailscale을 켜세요. 두 PC가 같은 Tailscale 계정으로 로그인했는지 확인하세요."));
            if (!peer.Online)
                return Task.FromResult(Problem($"{peer.HostName}: 오프라인", "상대 PC의 전원과 Tailscale을 확인하세요."));
            var route = !peer.Active ? "대기 중"
                : peer.CurAddr.Length > 0 ? "직접 연결" : $"중계(relay {peer.Relay}) - 지연이 클 수 있음";
            return Task.FromResult(WithExpiry($"{peer.HostName}: 온라인, {route}", peer.KeyExpiry, "상대 PC"));
        }));

        if (role == Role.Host)
        {
            checks.Add(await Guard("sunshine", "Sunshine", () => CheckSunshine(ct)));
            checks.Add(await Guard("usb", L.CheckUsbipReceiving, () => Task.FromResult(UsbipReceiving())));
            checks.Add(await Guard("tablet", L.Tablet, () => Task.FromResult(usbip switch
            {
                { Link: UsbipLink.Linked } => Ok(string.Join('\n', usbip.Devices.Split('\n').Select(name => $"{name}: 이 본체에서 사용 중"))),
                { Link: UsbipLink.Waiting } => Ok($"지금 넘어온 장치가 없습니다. 노트북에서 {L.Tablet.Named("을", "항목")} 켜고 원격을 시작하면 연결합니다."),
                _ => Unknown($"넘어온 장치가 없습니다. {L.CheckUsbipReceiving.Named("을", "항목")} 확인하세요."),
            })));
        }
        else
        {
            checks.Add(await Guard("moonlight", "Moonlight", () =>
            {
                if (!probe.FileExists(paths.MoonlightExe))
                    return Task.FromResult(Problem("기본 설치 위치에 없습니다.", "moonlight-stream.org 에서 설치하세요."));
                var version = probe.FindInstalledApp("Moonlight")?.Version;
                var state = probe.FindProcesses("Moonlight").Count > 0 ? "설치됨, 실행 중" : "설치됨";
                return Task.FromResult(Ok($"{state} (버전 {version ?? "확인 불가"})"));
            }));
            checks.Add(await Guard("usb", L.CheckUsbipSending, () => Task.FromResult(UsbipSending())));
            checks.Add(await Guard("tablet", L.Tablet, () => Task.FromResult(LaptopDevices())));
        }

        return new StatusReport(checks, tailscale?.Peers ?? [], peer);
    }

    CheckResult UsbipSending() =>
        !probe.FileExists(paths.UsbipdExe) || probe.GetService(UsbipTransport.Service) is null
            ? use is { On: false } ? Ok("USB 연결이 꺼져 있어 필요 없습니다.") : Problem("usbipd-win이 설치되어 있지 않습니다.", $"{L.Setup.Named("에서", "화면")} 설치하세요.")
        : probe.IsTcpListening(UsbipTransport.UsbipPort) ? Ok("USB 서버가 켜져 있습니다.")
        : Ok($"USB 서버는 {L.Connect.Named("을")} 누르면 켜지고 끝나면 꺼집니다.");

    CheckResult UsbipReceiving() => usbip switch
    {
        null => Unknown("아직 확인하지 않았습니다."),
        { Link: UsbipLink.NotInstalled } => Problem(usbip.Text, $"{L.Setup.Named("에서", "화면")} 설치하세요."),
        { Link: UsbipLink.NoLaptop or UsbipLink.Retrying or UsbipLink.Lost or UsbipLink.Refused } => Problem(usbip.Text, $"노트북이 켜져 있는지와 {L.OtherPc.Named("를", "항목")} 확인하세요."),
        _ => Ok(usbip.Text),
    };

    CheckResult WithExpiry(string detail, DateTimeOffset? expiry, string whose)
    {
        if (expiry is not { } end) return Ok(detail);
        var date = end.ToLocalTime().ToString("yyyy-MM-dd");
        return end - (clock ?? TimeProvider.System).GetUtcNow() > KeyWarning
            ? Ok($"{detail} (키 만료 {date})")
            : Problem($"{detail} 키가 {date}에 만료됩니다.",
                $"만료되면 원격이 끊깁니다. {whose}에서 다시 로그인하거나 Tailscale 관리 화면에서 만료를 끄세요.");
    }

    CheckResult LaptopDevices()
    {
        if (use is { On: false }) return Ok("꺼져 있습니다(화면만).");
        if (use is not { Picks.Count: > 0 }) return Problem("고른 장치가 없습니다.", $"{L.FindTablet.Named("로")} 고르세요.");
        var here = probe.PresentUsbIds().Select(UsbId.FromInstance).ToHashSet();
        // While it is lent, Windows shows usbipd's own device in its place.
        var lent = here.Contains(UsbipdState.StandIn);
        return Ok(string.Join('\n', use.Picks.Select(p => $"{p.Name}: {(here.Contains(p.Id) ? "꽂혀 있습니다."
            : lent ? "본체로 넘어갔거나 꽂혀 있지 않습니다." : "꽂혀 있지 않습니다. 꽂으면 자동으로 연결합니다.")}")));
    }

    async Task<CheckResult> CheckSunshine(CancellationToken ct)
    {
        var service = probe.GetService("SunshineService");
        if (probe.GetService(OtherHost.ApolloService) is not null || service is null && OtherHost.Why(probe) is not null)
            return Problem(OtherHost.Why(probe)!, "이 런처는 Sunshine만 지원합니다.");
        if (service is null) return Problem("설치되어 있지 않습니다.", "Sunshine을 설치하세요.");
        if (!service.Running) return Problem("서비스가 멈춰 있습니다.", "PC를 다시 시작하거나 서비스에서 SunshineService를 시작하세요.");
        var body = await probe.HttpGetAsync($"http://127.0.0.1:{SunshinePort()}/serverinfo", ct);
        if (body is null) return Problem("서비스는 켜져 있지만 응답이 없습니다.", "sunshine.log를 확인하세요.");
        return Ok(SunshineInfo.Parse(body).Busy ? "응답함, 원격 앱 실행 중(접속 중 또는 일시 중지)" : "응답함, 접속 대기 중");
    }

    int SunshinePort()
    {
        var lines = probe.ReadTextOrNull(paths.SunshineConfig)?.Split('\n') ?? [];
        foreach (var line in lines)
        {
            var parts = line.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim() == "port" && int.TryParse(parts[1].Trim(), out var port)) return port;
        }
        return SunshineDefaultPort;
    }

    static CheckResult Ok(string detail) => new("", "", Level.Ok, detail);
    static CheckResult Problem(string detail, string hint) => new("", "", Level.Problem, detail, hint);
    static CheckResult Unknown(string detail) => new("", "", Level.Unknown, detail);

    /// <summary>One failing check must not hide the others, and a read failure is never shown as "정상".</summary>
    static async Task<CheckResult> Guard(string id, string title, Func<Task<CheckResult>> check)
    {
        try
        {
            return await check() with { Id = id, Title = title };
        }
        catch (Exception ex) when (ex is not OperationCanceledException { CancellationToken.IsCancellationRequested: true })
        {
            return new CheckResult(id, title, Level.Unknown, $"확인하지 못했습니다: {Failure.Say(ex)}");
        }
    }
}
