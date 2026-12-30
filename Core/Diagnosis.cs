namespace RemoteLauncher.Core;

/// <summary>For each symptom, the first point on the way that is not right. Only reads.</summary>
public sealed class Diagnosis(ISystemProbe probe, KnownPaths paths)
{
    const string Fine = "확인한 범위에서는 이상이 없습니다.";

    static CheckResult Ok(string detail = Fine, string? hint = null) => new("", "", Level.Ok, detail, hint);
    static CheckResult Bad(string detail, string? hint) => new("", "", Level.Problem, detail, hint);
    static CheckResult Unknown(string detail, string? hint = null) => new("", "", Level.Unknown, detail, hint);

    public async Task<IReadOnlyList<CheckResult>> RunAsync(
        Role role, StatusReport report, bool inSession = false, CancellationToken ct = default,
        bool starting = false, string? startFailure = null, bool withoutTablet = false)
    {
        CheckResult? Failed(params string[] ids) =>
            ids.Select(id => report.Checks.FirstOrDefault(c => c.Id == id))
               .Where(c => c is not null && c.Level != Level.Ok)
               .Select(c => new CheckResult("", "", c!.Level, $"{c.Title}에서 막혔습니다. {c.Detail}", c.Hint))
               .FirstOrDefault();

        var client = role == Role.Client;
        var subject = client ? "본체가" : "노트북이";
        var peer = report.Peer;
        var list = new List<CheckResult>();
        // The titles name what was looked at; the symptom and what to do appear only when something is wrong.
        void Add(string id, string title, string symptom, CheckResult result) => list.Add(result with
        {
            Id = id, Title = title,
            Detail = result.Level == Level.Problem ? $"증상: {symptom}. {result.Detail}" : result.Detail,
            Hint = result.Level == Level.Ok ? null : result.Hint,
        });

        Add("unseen", client ? L.FindHost : L.FindClient, $"{subject} 안 보임", Failed("tailscale", "peer") ?? Ok($"Tailscale에서 {subject} 온라인입니다."));

        CheckResult connect;
        if (client)
        {
            connect = Failed("tailscale", "peer", "moonlight") ?? Ok();
            if (connect.Level == Level.Ok)
            {
                // The default port; a host that changed it cannot be asked from here.
                var answer = await probe.HttpGetAsync($"http://{peer!.Ip}:47989/serverinfo", ct);
                connect = answer is null
                    ? Bad("본체의 Sunshine이 응답하지 않습니다.", "본체가 켜져 있고 절전이 아닌지, Sunshine이 실행 중인지 확인하세요.")
                    : Ok("본체의 Sunshine이 응답합니다. 페어링이 됐는지는 확인할 수 없습니다.", $"접속이 안 되면 {L.Setup.Named("에서", "화면")} 페어링하세요.");
            }
        }
        else connect = Failed("tailscale", "peer", "sunshine") ?? Ok("Sunshine이 응답합니다. 페어링이 됐는지는 확인할 수 없습니다.");
        Add("connect", L.Connection, "접속이 안 됨", connect);

        Add("slow", L.Speed, "느리거나 끊김", Failed("tailscale", "peer") ?? (
            !peer!.Active ? Unknown("지금 주고받는 것이 없어 경로를 알 수 없습니다.", "원격 중에 다시 진단하세요.")
            : peer.CurAddr.Length == 0 ? Bad($"직접 연결이 아니라 중계(relay {peer.Relay})를 지나고 있습니다.", "다른 인터넷(휴대폰 핫스팟 등)에서 비교해 보세요. 공유기나 회사 방화벽이 직접 연결을 막을 수 있습니다.")
            : Ok("직접 연결입니다. 회선 속도 자체는 확인할 수 없습니다.", "Moonlight의 비트레이트를 낮춰 비교해 보세요.")));

        CheckResult black;
        if (client)
            black = Failed("tailscale", "peer") ?? Unknown("본체 화면 상태는 노트북에서 확인할 수 없습니다.", $"본체의 런처에서 {L.Diagnose.Named("을")} 열어 보세요.");
        else
        {
            var config = probe.ReadTextOrNull(paths.SunshineConfig);
            black = Failed("sunshine") ?? (
                config is not null && SunshineConfig.Plan(config, probe.ReadTextOrNull(paths.SunshineLog)).Any(c => c.Key == "dd_configuration_option")
                    ? Bad("Sunshine이 접속할 때 모니터를 깨우도록 설정돼 있지 않습니다.", $"{L.Setup.Named("의", "화면")} Sunshine 설정을 적용하세요.")
                    : Unknown("화면 자체는 런처가 볼 수 없습니다.", "본체 모니터가 켜져 있는지, 절전이 아닌지, sunshine.log의 Error 줄을 확인하세요."));
        }
        Add("black", L.Screen, "검은 화면", black);

        CheckResult tablet;
        if (client && inSession && withoutTablet)
            tablet = Unknown("USB 장치 없이 화면만 시작했습니다.");
        else if (client && inSession)
        {
            // While it is lent out, what this laptop sees on its own USB does not say much.
            tablet = probe.IsTcpListening(UsbipTransport.UsbipPort)
                ? Unknown("USB 서버는 켜져 있습니다. 본체가 USB 장치를 쓰고 있는지는 노트북에서 확인할 수 없습니다.", $"본체의 런처 {L.Tablet.Named("", "항목")} 항목에서 확인하세요.")
                : starting ? Unknown("원격을 켜는 중입니다. 켜진 뒤에 판정합니다.")
                : Bad("원격 중인데 USB 서버가 꺼져 있습니다.", $"{L.Disconnect.Named()} 후 {L.Connect.Named("을")} 다시 누르세요.");
        }
        else if (client && startFailure is not null)
        {
            tablet = Bad($"지난 {L.Connect.Named("에서")} USB 서버를 켜지 못했습니다. {startFailure}", $"안내를 확인하고 {L.Connect.Named("을")} 다시 누르세요.");
        }
        else if (client)
        {
            tablet = Failed("tablet", "tailscale", "peer") ?? (
                probe.IsTcpListening(UsbipTransport.UsbipPort) ? Ok("USB 서버가 켜져 있습니다.", "그래도 안 되면 본체의 런처에서 진단하세요.")
                : !probe.FileExists(paths.UsbipdExe) ? Failed("usb") ?? Ok()
                : Ok($"USB 서버는 {L.Connect.Named("을")} 누르기 전에는 꺼져 있는 것이 정상입니다."));
        }
        else tablet = Failed("usb", "tablet") ?? Ok(report.Checks.FirstOrDefault(c => c.Id == "tablet")?.Detail ?? Fine);
        Add("tablet-off", L.Tablet, "USB 장치가 안 됨", tablet);

        return list;
    }
}
