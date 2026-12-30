namespace RemoteLauncher.Core;

/// <param name="SetupFixes">Running the setup again would put it right.</param>
/// <param name="Blocks">Nothing can be lent. Otherwise only the devices it names stay behind.</param>
public sealed record UsbipProblem(string Text, bool SetupFixes, bool Blocks = true);

/// <summary>Lends the chosen devices through usbipd-win, a separate program. Its service runs only during a session;
/// the desktop's launcher takes that as the sign to connect.</summary>
public sealed class UsbipTransport(
    ISystemProbe probe, KnownPaths paths, ISessionStore store, IUsbipAdmin admin, TimeSpan? serverTimeout = null) : ITabletTransport
{
    public const int UsbipPort = 3240;
    public const string Service = "usbipd";
    public static string NotInstalled => $"이 노트북에 usbipd-win이 설치되어 있지 않아 USB 장치를 넘길 수 없습니다. {L.Setup.Named("에서", "화면")} 설치하세요.";
    public const string PortTaken = "다른 프로그램이 3240 포트를 쓰고 있어 USB 장치를 넘기지 않았습니다. StarDesk처럼 usbipd를 함께 켜는 원격 프로그램이 있으면 끄고 다시 시작하세요.";

    public const string OtherRule = "usbipd-win에 고르지 않은 장치도 자동으로 공유하는 규칙이 있어 넘기지 않았습니다. 관리자 PowerShell에서 그 규칙을 지우세요(usbipd policy list, usbipd policy remove).";

    readonly TimeSpan _serverTimeout = serverTimeout ?? TimeSpan.FromSeconds(20);
    IRunningProgram? _server;

    public int Port => UsbipPort;
    public string NotYet => $"USB 장치가 아직 연결되지 않았습니다. 화면은 계속 쓸 수 있습니다. 본체에 {L.Brand}가 {L.HostRoleShort.Named("로", "역할")} 켜져 있는지, 그 장치를 받을지 묻는 창이 떠 있지 않은지 확인하세요."
        + (admin.CanFollow() ? "" : " 원격 중에 다른 USB 단자로 옮겼다면 원래 단자에 다시 꽂으세요.");
    public string? StandIn => UsbipdState.StandIn;
    public bool AlreadyOn { get; private set; }

    public void Begin()
    {
        _server = null;
        AlreadyOn = false;
    }

    public bool Ready(IReadOnlyList<UsbPick> picks) => admin.Record()?.Lends(picks.Select(p => p.Id)) == true;

    public async Task<IReadOnlySet<string>?> TakenAsync(string hostIp, CancellationToken ct) =>
        await StateAsync(ct) is { } devices ? devices.Where(d => d.Client == hostIp).Select(d => d.Id).OfType<string>().ToHashSet() : null;

    async Task<IReadOnlyList<UsbipdDevice>?> StateAsync(CancellationToken ct)
    {
        var run = await probe.RunAsync(paths.UsbipdExe, ["state"], ct);
        if (run.ExitCode != 0) return null;
        try { return UsbipdState.Parse(run.Output); }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Null when the chosen devices, and nothing else, would go to this address and nowhere else.</summary>
    public async Task<UsbipProblem?> CheckAsync(IReadOnlyList<UsbPick> picks, string hostIp, CancellationToken ct = default)
    {
        if (!probe.FileExists(paths.UsbipdExe) || probe.GetService(Service) is null) return new(NotInstalled, false);
        // Other remote desktop programs bring a usbipd of their own. The desktop would then reach that one.
        if (probe.IsTcpListening(UsbipPort) && probe.GetService(Service) is not { Running: true }) return new(PortTaken, false);
        if (admin.Record() is not { } record || !Ready(picks)) return new("고른 USB 장치를 넘기는 설정이 아직 저장되지 않았습니다.", true);
        if (record.Host != hostIp) return new("본체의 주소가 설정할 때와 다릅니다. 설정을 다시 저장해야 합니다.", true);

        if (await StateAsync(ct) is not { } devices) return new("usbipd-win의 상태를 읽지 못했습니다.", false);
        bool Chosen(UsbipdDevice d) => picks.Any(p => p.Id == d.Id);
        var others = devices.Where(d => d.Shared is not null && !Chosen(d)).Select(d => d.Name.Length > 0 ? d.Name : d.Id ?? "이름 없는 장치").ToList();
        if (others.Count > 0)
            return new($"usbipd-win에서 다른 장치도 공유되어 있어 넘기지 않았습니다: {string.Join(", ", others)}. 관리자 PowerShell에서 그 장치의 공유를 끄세요(usbipd unbind).", false);
        var rules = admin.Rules() ?? [];
        if (rules.Any(r => r.Lends(picks.Select(p => p.Id)))) return new(OtherRule, false);
        bool Follows(UsbPick p) => admin.CanFollow() && rules.Any(r => r.Follows(p.Id));
        // Without such a rule usbipd shares a device at the place it is plugged into, not every device of that kind.
        var moved = picks.Where(p => !Follows(p) && devices.Any(d => d.Id == p.Id && d.BusId is not null)
            && !devices.Any(d => d.Id == p.Id && d is { BusId: not null, Shared: not null })).ToList();
        var missing = picks.Where(p => !Follows(p) && !devices.Any(d => d.Id == p.Id && (d.BusId ?? d.Shared) is not null)).ToList();

        if (!admin.TasksExist()) return new("usbipd 서비스를 켜는 예약 작업이 없습니다. 설정을 다시 저장해야 합니다.", true);
        var firewall = await Task.Run(() => admin.Firewall(hostIp), ct) switch
        {
            UsbipFirewall.Missing => new("Windows 방화벽에 본체를 허용하는 규칙이 없습니다. 설정을 다시 저장해야 합니다.", true),
            UsbipFirewall.Blocked => new("Windows 방화벽이 usbipd를 차단하고 있습니다. 설정을 다시 저장해야 합니다.", true),
            UsbipFirewall.TooWide => new("Windows 방화벽이 본체가 아닌 곳에도 USB 포트(3240)를 열어 두었습니다. 설정을 다시 저장해야 합니다.", true),
            UsbipFirewall.OpenRange => new("Windows 방화벽의 다른 규칙이 모든 프로그램에 포트 3240을 열어 두어 USB 장치를 넘기지 않았습니다. 3240이 들어 있는 포트 범위 규칙을 확인하세요.", false),
            UsbipFirewall.Off => new("Windows 방화벽이 꺼져 있으면 같은 네트워크의 다른 PC도 USB 장치를 가져갈 수 있어 넘기지 않았습니다. 방화벽을 켜고 다시 시작하세요.", false),
            UsbipFirewall.Unknown => new("Windows 방화벽의 상태를 읽지 못해 USB 장치를 넘기지 않았습니다.", false),
            _ => (UsbipProblem?)null,
        };
        if (firewall is not null) return firewall;
        // One that stays behind does not hold up the others.
        var blocks = moved.Count + missing.Count == picks.Count;
        static string Names(IEnumerable<UsbPick> some) => string.Join(", ", some.Select(p => p.Name));
        return moved.Count > 0 ? new($"{Names(moved)}: 설정할 때와 다른 USB 단자에 꽂혀 있습니다. 원래 단자에 꽂거나 설정을 다시 저장하세요.", true, blocks)
            : missing.Count > 0 ? new($"{Names(missing)}: 공유되어 있지 않습니다. 설정을 다시 저장해야 합니다.", true, blocks) : null;
    }

    public async Task<string?> ShareAsync(ISharing session, IReadOnlyList<UsbPick> picks, string hostIp, IProgress<string> progress, CancellationToken ct)
    {
        AlreadyOn = false;
        // Left on by an earlier run: taken over, so that it is switched off at the end.
        _server = FindLeftover();
        progress.Report(L.TabletSharing);
        if (picks.Count == 0) return "고른 USB 장치가 없습니다.";
        if (await session.Patient(CheckAsync(picks, hostIp, ct), progress, ct) is { Blocks: true } problem) return problem.Text;
        if (_server is not null) return null;
        if (probe.GetService(Service) is { Running: true })
        {
            AlreadyOn = true;
            return null;
        }
        // Written first and kept if the start is unclear: a service that comes up late is then still found.
        store.Save(new ServerMarker(0, DateTime.UtcNow, paths.UsbipdExe));
        _server = await Task.Run(admin.StartService, ct);
        if (_server is null || !await session.Patient(WaitForServer(_server, ct), progress, ct))
            return "usbipd 서비스가 켜지지 않아 USB 장치를 넘기지 못했습니다.";
        return null;
    }

    async Task<bool> WaitForServer(IRunningProgram server, CancellationToken ct)
    {
        var until = DateTime.UtcNow + _serverTimeout;
        while (DateTime.UtcNow < until)
        {
            if (probe.IsTcpListening(UsbipPort)) return true;
            if (server.HasExited) return false;
            await Task.Delay(200, ct);
        }
        return false;
    }

    public IRunningProgram? FindLeftover()
    {
        if (store.Load() is null) return null;
        var running = admin.RunningService();
        if (running is null) store.Clear();
        return running;
    }

    public string Release()
    {
        // One that was asked to start and only came up later is ours too: the marker says so.
        var server = _server ?? (store.Load() is null ? null : admin.RunningService());
        _server = null;
        return Stop(server);
    }

    public string ReleaseLeftover() => Stop(FindLeftover());

    string Stop(IRunningProgram? server)
    {
        if (server is null) return "";
        if (!server.TryStop()) return " usbipd 서비스를 끄지 못했습니다. 작업 관리자의 '서비스' 탭에서 usbipd를 중지하세요.";
        store.Clear();
        return " USB 장치를 노트북으로 돌려놓았습니다.";
    }
}
