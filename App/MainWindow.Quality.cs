using System.Windows;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>The picture setting, the advice about the network, and whether the laptop is paired yet.</summary>
public partial class MainWindow
{
    const int SunshineHttpPort = 47989;
    StreamPlan? _quality;
    bool _connected;
    QualityMode _runningMode;
    string? _networkKey;
    bool? _laptopAv1;

    CustomQuality _runningCustom = new();
    bool _showingCustom;

    QualityMode Mode => CustomRadio.IsChecked == true ? QualityMode.Custom
        : SmoothRadio.IsChecked == true ? QualityMode.Smooth : QualityMode.Sharp;

    CustomQuality Custom => _settings.Custom ?? new();

    DisplayMode Display => WindowsMedia.DisplayOf(new System.Windows.Interop.WindowInteropHelper(this).Handle);

    /// <param name="era">An action that begins meanwhile makes this stop: it needs Moonlight for itself.</param>
    async Task CheckQualityAndPairing(long era)
    {
        _networkKey = await Task.Run(WindowsMedia.NetworkKey);
        if (era != _era) return;
        var mode = _networkKey is not null && _settings.NetworkModes.TryGetValue(_networkKey, out var saved) ? saved : _settings.LastMode;
        (mode == QualityMode.Custom ? CustomRadio : mode == QualityMode.Smooth ? SmoothRadio : SharpRadio).IsChecked = true;
        ShowQuality();
        await StopLookingUpPairing();   // one from an earlier check would count as an open Moonlight
        if (era != _era) return;
        _askedFor = PeerNow;
        var peer = _report?.Peer;
        if (peer is not { Online: true } || !_probe.FileExists(_paths.MoonlightExe))
        {
            ShowPaired(true);   // the start button then says what is missing
            return;
        }
        _ = Advise(peer.Ip);
        _ = ShowColorSupport(peer.Ip);
        if (_probe.FindProcesses("Moonlight").Any(p => !_starter.IsHelper(p.Id)))
        {
            ShowPaired(true);   // Moonlight is not asked while it is open
            return;
        }
        // The saved list is not taken on trust: the pairing may have been removed on the host since. It is asked
        // beside everything else, so that no button or message waits for a host that does not answer.
        ShowPaired(Known(peer));
        PairText.Text = L.CheckingPairing;
        StartLookUp(peer);
    }

    /// <summary>Which other PC, and whether it was there, when the pairing was last looked at.</summary>
    string? _askedFor;
    DateTime _askedAt;
    string? PeerNow => _report?.Peer is { } peer ? $"{peer.HostName}|{peer.Ip}|{peer.Online}" : null;

    void StartLookUp(TailscalePeer peer, bool again = false)
    {
        _askedAt = DateTime.UtcNow;
        _lookup = new CancellationTokenSource();
        _looking = LookUpPairing(peer, _lookup.Token, again);
    }

    /// <summary>Part of each look: the pairing is asked for when the other PC came, went or is another one, and
    /// once a minute while it is not paired, because it may be paired in Moonlight itself.</summary>
    async Task FollowPairing(long era)
    {
        if (_role != Role.Client || _inSession) return;
        if (_askedFor != PeerNow) await CheckQualityAndPairing(era);
        else if (PairPanel.Visibility == Visibility.Visible && _looking.IsCompleted && _report?.Peer is { Online: true } peer
            && DateTime.UtcNow - _askedAt > TimeSpan.FromMinutes(1) && _probe.FileExists(_paths.MoonlightExe) && _probe.FindProcesses("Moonlight").Count == 0)
            StartLookUp(peer, again: true);
    }

    CancellationTokenSource? _lookup;
    Task _looking = Task.CompletedTask;

    bool Known(TailscalePeer peer) => _settings.Paired.Contains(peer.HostName) || _settings.HostPrints.ContainsKey(peer.HostName);

    /// <summary>Before anything that needs Moonlight for itself. The helper it runs is ended.</summary>
    async Task StopLookingUpPairing()
    {
        if (!_looking.IsCompleted) _askedFor = null;   // the next look asks again
        _lookup?.Cancel();
        _lookup = null;
        await _looking;   // it ends the helper on its way out
    }

    async Task LookUpPairing(TailscalePeer peer, CancellationToken ct, bool again)
    {
        try
        {
            var known = _settings.HostPrints.GetValueOrDefault(peer.HostName) ?? _pins.Get(peer.Ip);
            var pairing = new Pairing(_probe, _starter, _paths, _sunshineApi, _pins, log: again ? null : text => _log.Add(text));
            // Moonlight is only asked when the pairing is not known good: the first time, or after a start that
            // did not get in. A new certificate on the host is noticed without it.
            var trusted = _settings.Paired.Contains(peer.HostName);
            var (paired, hint) = await Task.Run(() => RepairHint.LookAsync(
                _sunshineApi, async token =>
                {
                    if (trusted) return true;
                    await Quiet.WaitAsync(() => $"{Interlocked.Read(ref _devicesChanged)}|{_probe.IsTcpListening(UsbipTransport.UsbipPort)}",
                        TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(30), token);
                    return await pairing.ListAsync(peer.Ip, token);
                }, peer.Ip, known, ct), ct);
            if (ct.IsCancellationRequested) return;
            PairText.Text = hint;
            if (paired == true)
            {
                _settings.Paired.Add(peer.HostName);
                Remember(peer);
            }
            else if (paired == false && _settings.Paired.Remove(peer.HostName)) _settings.Save();
            _log.AddIfChanged("pairing", paired switch { true => trusted ? "페어링 확인: 저장된 상태를 씀" : "페어링 확인: 되어 있음", false => "페어링 확인: 되어 있지 않음", null => "페어링 확인: 지금은 알 수 없음" });
            if (hint == RepairHint.NewInstall) _log.AddIfChanged("certificate", "본체 인증서가 바뀜");
            // When it cannot be told, what was known before stands.
            if (!_inSession) ShowPaired(paired ?? Known(peer));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Failure.Say(ex); }   // looked for again at the next check
    }

    /// <summary>Keeps which certificate this pairing belongs to.</summary>
    void Remember(TailscalePeer peer)
    {
        if (_pins.Get(peer.Ip) is { } print) _settings.HostPrints[peer.HostName] = print;
        _settings.Save();
    }

    string CertificateChanged(string readable) =>
        _report?.Peer is { } peer && _settings.HostPrints.TryGetValue(peer.HostName, out var known) && Fingerprint.Readable(known) != readable
            ? $"※ 이전에 페어링한 본체와 인증서가 다릅니다. 본체를 새로 설치하지 않았다면 {L.No.Named("를")} 누르세요.\n\n" : "";

    void ShowPaired(bool paired)
    {
        PairPanel.Visibility = paired || _role != Role.Client ? Visibility.Collapsed : Visibility.Visible;
        StartButton.Visibility = paired && _role == Role.Client && !_inSession ? Visibility.Visible : Visibility.Collapsed;
        ShowHero();
    }

    bool SendsKeys => !_settings.MoonlightOwnSettings && _settings.SendSystemKeys;

    void SystemKeys_Click(object sender, RoutedEventArgs e)
    {
        _settings.SendSystemKeys = SystemKeysBox.IsChecked == true;
        _settings.Save();
        ShowQuality();
    }

    /// <summary>Before the first start only: once inside, Alt+Tab no longer leads back.</summary>
    void TellTheWayBackOnce()
    {
        if (!SendsKeys || _settings.WayBackSeen) return;
        Dialogs.Show(this,
            "원격 화면이 전체 화면일 때 Alt+Tab, Windows 키 같은 단축키는 본체로 갑니다.\n\n" + Quality.WayBack
            + $"\n\n단축키를 노트북에 남기려면 {L.Home.Named("의", "화면")} {L.Shortcuts.Named("를", "스위치")} 끄세요.", L.AppName);
        _settings.WayBackSeen = true;
        _settings.Save();
    }

    void ShowQuality()
    {
        var own = _settings.MoonlightOwnSettings;
        WayBackText.Visibility = SendsKeys ? Visibility.Visible : Visibility.Collapsed;
        SystemKeysBox.IsChecked = _settings.SendSystemKeys;
        SystemKeysBox.IsEnabled = !own;
        ShortcutText.Text = own ? "Moonlight에 저장한 설정을 따릅니다."
            : SendsKeys ? "Alt+Tab과 Windows 키를 본체에서 씁니다. Ctrl+Alt+Del은 본체로 가지 않습니다."
            : "Alt+Tab과 Windows 키는 노트북에 남습니다.";
        SharpRadio.IsEnabled = SmoothRadio.IsEnabled = CustomRadio.IsEnabled = !own;
        QualityText.Text = own ? $"Moonlight에 저장한 설정을 그대로 씁니다 ({L.Setup.Named("에서", "화면")} 바꿉니다)." : Quality.Describe(Mode, Custom, Display)
            + (Mode == QualityMode.Sharp && Display.LargerThanFullHd
                ? $"\n이 화면은 1920x1080보다 큽니다. {L.Custom.Named("에서", "설정")} 해상도를 맞추면 더 선명합니다." : "");
        ShowCustom(!own && Mode == QualityMode.Custom);
    }

    /// <summary>The custom rows open under the choice and are otherwise not there.</summary>
    void ShowCustom(bool show)
    {
        var was = CustomPanel.Visibility == Visibility.Visible;
        CustomPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var display = Display;
        var (width, height, fps, mbps, color) = Quality.Resolve(Custom, display);
        _showingCustom = true;   // setting the controls is not a change by the user
        (Custom.Size switch { StreamSize.FullHd => FullHdRadio, StreamSize.Qhd => QhdRadio, StreamSize.Uhd => UhdRadio, _ => ScreenRadio }).IsChecked = true;
        (fps == 120 ? Fps120Radio : Fps60Radio).IsChecked = true;
        Fps120Radio.IsEnabled = display.Does120;
        Color444Box.IsChecked = color;
        BitrateSlider.Value = mbps;
        _showingCustom = false;
        BitrateText.Text = $"{mbps} Mbps";
        var recommended = Quality.Recommended(width, height, fps, color);
        RecommendedText.Text = $"권장 {recommended} Mbps" + (Custom.Mbps is null ? " (따라가는 중)" : "");
        RecommendedButton.Visibility = Custom.Mbps is null ? Visibility.Collapsed : Visibility.Visible;
        FpsNote.Visibility = display.Does120 ? Visibility.Collapsed : Visibility.Visible;
        if (!was) Motion.Unfold(CustomPanel);
    }

    void Change(CustomQuality custom)
    {
        _settings.Custom = custom;
        _settings.Save();
        ShowQuality();
        ShowReconnect();
    }

    void Size_Click(object sender, RoutedEventArgs e) => Change(Custom with
    {
        Size = FullHdRadio.IsChecked == true ? StreamSize.FullHd : QhdRadio.IsChecked == true ? StreamSize.Qhd
            : UhdRadio.IsChecked == true ? StreamSize.Uhd : StreamSize.Screen,
    });

    void Fps_Click(object sender, RoutedEventArgs e) => Change(Custom with { Fps = Fps120Radio.IsChecked == true ? 120 : 60 });

    void Color444_Click(object sender, RoutedEventArgs e) => Change(Custom with { Color444 = Color444Box.IsChecked == true });

    void Recommended_Click(object sender, RoutedEventArgs e) => Change(Custom with { Mbps = null });

    void Bitrate_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_showingCustom || !IsInitialized || RecommendedButton is null) return;
        Change(Custom with { Mbps = (int)e.NewValue });
    }

    /// <summary>Whether each end can do 4:4:4, said only as far as it is known.</summary>
    async Task ShowColorSupport(string ip)
    {
        var host = Quality.Host444(Quality.HostCodecs(await _probe.HttpGetAsync($"http://{ip}:{SunshineHttpPort}/serverinfo", CancellationToken.None)));
        ColorSupportText.Text = (host switch { true => "본체: 지원함.", false => "본체: 지원하지 않음.", null => "본체: 지원 여부를 모릅니다." })
            + " 노트북: 지원 여부를 모릅니다.";
    }

    /// <summary>Runs beside everything else: a start never waits for it.</summary>
    async Task Advise(string ip)
    {
        AdviceText.Text = "";
        try
        {
            var run = await Task.Run(() => _probe.RunAsync(_paths.TailscaleExe,
                ["ping", $"--c={NetworkAdvice.Pings}", "--until-direct=false", "--timeout=1s", ip]));
            var sample = NetworkAdvice.Parse(run.Output);
            if (sample.Sent == 0) return;
            _log.Add(NetworkAdvice.ForLog(sample));
            if (_report?.Peer?.Ip == ip) AdviceText.Text = NetworkAdvice.Advise(sample) ?? "";
        }
        catch (Exception ex) { Failure.Say(ex); }   // without a measurement there is simply no advice
    }

    void Quality_Click(object sender, RoutedEventArgs e)
    {
        _settings.LastMode = Mode;
        if (_networkKey is not null) _settings.NetworkModes[_networkKey] = Mode;
        _settings.Save();
        ShowQuality();
        ShowReconnect();
    }

    void OwnSettings_Click(object sender, RoutedEventArgs e)
    {
        _settings.MoonlightOwnSettings = OwnSettingsBox.IsChecked == true;
        _settings.Save();
        ShowQuality();
    }

    void ShowReconnect() => ReconnectButton.Visibility =
        _inSession && _connected && !_settings.MoonlightOwnSettings && (Mode != _runningMode || Mode == QualityMode.Custom && Custom != _runningCustom) ? Visibility.Visible : Visibility.Collapsed;

    void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        ReconnectButton.Visibility = Visibility.Collapsed;
        _screen?.Expect();   // the old window goes on purpose
        _ = CoverFor(TransitionKind.Connect);
        if (_session?.Reconnect() != true)
        {
            _screen?.Lift();
            Summary.Text = "Moonlight 창을 찾지 못해 다시 연결하지 못했습니다.";
        }
    }

    /// <summary>Asked by the session each time it is about to open Moonlight.</summary>
    async Task<IReadOnlyList<string>> StreamOptions(CancellationToken ct)
    {
        var (own, mode, ip, keys) = Dispatcher.Invoke(() => (_settings.MoonlightOwnSettings, Mode, _report?.Peer?.Ip, SendsKeys));
        _runningMode = mode;
        var (custom, display) = Dispatcher.Invoke(() => (Custom, Display));
        _runningCustom = custom;
        if (own)
        {
            _quality = null;
            _log.Add("화질: Moonlight 설정 그대로");
            return [];
        }
        int? host = null;
        if (mode == QualityMode.Custom && custom.Color444 && ip is not null)
            host = Quality.HostCodecs(await _probe.HttpGetAsync($"http://{ip}:{SunshineHttpPort}/serverinfo", ct));
        if (mode == QualityMode.Smooth)
        {
            _laptopAv1 ??= await Task.Run(WindowsMedia.CanDecodeAv1, ct);
            if (ip is not null) host = Quality.HostCodecs(await _probe.HttpGetAsync($"http://{ip}:{SunshineHttpPort}/serverinfo", ct));
        }
        var plan = _quality = Quality.Plan(mode, WindowsMedia.ScreenSize(), _laptopAv1, host, keys, custom, display);
        _log.Add($"화질 {plan.Summary.Replace(Quality.Name(mode), Quality.Word(mode).Korean)}{(plan.Reason is null ? "" : $" ({plan.Reason})")}");
        Dispatcher.Invoke(() =>
        {
            if (plan.Reason is not null) QualityText.Text = $"{Quality.Describe(mode, custom, display)}\n{plan.Reason}";
        });
        return plan.Args;
    }

    /// <summary>True when the start can go on: no Moonlight was open, or the user had it closed.</summary>
    async Task<bool> ClearOpenMoonlight()
    {
        await StopLookingUpPairing();
        // The launcher's own leftovers are not a connection. They are ended beside the start, never waited for.
        List<IRunningProgram> Others()
        {
            var all = _starter.RunningNamed("Moonlight");
            foreach (var helper in all.Where(p => _starter.IsHelper(p.Id)))
                _ = Task.Run(() => Pairing.EndLaterAsync(helper, text => _log.Add(text), TimeSpan.FromSeconds(1)));
            return all.Where(p => !_starter.IsHelper(p.Id)).ToList();
        }
        var open = Others();
        var window = OpenMoonlight.Look(open);
        if (window == MoonlightWindow.None) return true;
        if (window == MoonlightWindow.Streaming)
        {
            Summary.Text = "Moonlight가 이미 접속 중입니다. 그 화면에서 계속하거나, Ctrl+Alt+Shift+Q로 끝낸 뒤 다시 시작하세요.";
            return false;
        }
        var close = false;
        Ask(L.MoonlightOpenTitle,
            window == MoonlightWindow.Idle
                ? "원격을 시작하려면 열려 있는 Moonlight를 닫아야 합니다."
                : "Moonlight가 켜져 있는데 접속 중인지 알 수 없습니다. 접속 중이라면 닫을 때 연결이 끊깁니다. 본체의 프로그램은 계속 켜져 있습니다.",
            [(L.CloseAndConnect, true), (L.Cancel, false)], value => close = value);
        if (!close) return false;
        SetBusy(true);
        Summary.Text = L.ClosingMoonlight;
        var closed = await OpenMoonlight.CloseAsync(open, TimeSpan.FromSeconds(3));
        // Looked for again: "closed" is only said when no Moonlight is left.
        var left = Others().Count;
        SetBusy(false);
        closed &= left == 0;
        var why = string.Join(", ", open.Select(p => p.StopError).OfType<string>().Distinct());
        _log.Add(closed ? "열려 있던 Moonlight를 닫음"
            : $"열려 있던 Moonlight가 닫히지 않음 (남은 프로세스 {left}개{(why.Length > 0 ? ", " + why : "")})");
        if (!closed)
            Summary.Text = $"Moonlight를 끝내지 못했습니다(다른 계정이나 관리자 권한으로 실행 중일 수 있습니다). 작업 관리자에서 Moonlight를 끝낸 뒤 {L.Connect.Named("을")} 눌러 주세요.";
        return closed && !_inSession;
    }

    void ShowLoginResult(SessionResult result)
    {
        LoginResult.BorderBrush = LoginResultText.Foreground = Theme.Brush(result.Success ? "Brush.Ok" : "Brush.Problem");
        LoginResultText.Text = (result.Success ? "✔ " : "✖ 실패: ") + result.Message;
        LoginResult.Visibility = Visibility.Visible;
        LoginResult.BringIntoView();
    }
}
