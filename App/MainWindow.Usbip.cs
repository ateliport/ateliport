using System.Windows;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>The USB link: lent by the laptop, taken by the host.</summary>
public partial class MainWindow
{
    readonly FileUsbipStore _usbipStore = new();
    readonly CancellationTokenSource _usbipLife = new();
    UsbipHost? _usbipHost;

    WindowsUsbipAdmin NewUsbipAdmin() => new(_paths);
    UsbipTransport NewUsbip() => new(_probe, _paths, _usbipStore, NewUsbipAdmin());

    UsbipSetupStep NewUsbipStep() => new(_probe, _paths, NewUsbipAdmin(), new FileChangeJournal(), () => _settings.UsbDevices!, () => _report?.Peer?.Ip);

    TabletLaptopStep LaptopStep() => new(ChosenLaptop, ChooseLaptop);

    UsbComponentStep ComponentStep() => new(UsbComponents.For(_role), new WindowsComponentAdmin(_paths), RemoteIsOn);

    /// <summary>Laptop, before a start with what is needed already written: whether it still holds.</summary>
    async Task<bool> PrepareUsbip(IReadOnlyList<UsbPick> picks)
    {
        if (_report?.Peer is not { Ip.Length: > 0 } peer) return true;   // the start itself says what is wrong
        UsbipProblem? problem;
        try { problem = await Task.Run(() => NewUsbip().CheckAsync(picks, peer.Ip)); }
        catch (Exception ex) { Failure.Say(ex); return true; }
        // What the setup cannot put right is said during the session; the screen starts all the same.
        if (problem is not { SetupFixes: true }) return true;
        var choice = 0;
        Ask(L.TabletNotReadyTitle, problem.Text,
            [(L.SaveNow.Text, 1), ((problem.Blocks ? L.WithoutTabletOnce : L.Connect).Text, 2), (L.Cancel.Text, 0)], value => choice = value);
        if (choice == 0) return false;
        // When only some of them cannot be lent, the others are.
        _skipTablet = (choice == 2 || !await WriteUsbip(picks)) && problem.Blocks;
        return true;
    }

    async Task<bool> WriteUsbip(IReadOnlyList<UsbPick> picks, bool asked = false)
    {
        var state = await Task.Run(() => NewUsbipStep().DetectAsync());
        if (!state.CanApply)
        {
            Dialogs.Show(this, state.Text, L.AppName);
            return false;
        }
        if (!asked && Dialogs.Show(this, $"{string.Join(", ", picks.Select(p => p.Name))}\n\n{UsbipSetupStep.What}\n\n진행할까요?", L.AppName, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return false;
        return await ChangeUsbip(step => step.ApplyAsync());
    }

    async Task<bool> ChangeUsbip(Func<UsbipSetupStep, Task<SessionResult>> change)
    {
        SetBusy(true);
        await StopLookingUpPairing();
        try
        {
            NewSession().ReturnTablet();
            var result = await change(NewUsbipStep());
            _log.Add($"USB 전달 설정: {result.Message}");
            Summary.Text = result.Success ? result.Message : $"{result.Message} 화면은 USB 장치 없이 연결할 수 있습니다.";
            return result.Success;
        }
        catch (Exception ex)
        {
            Summary.Text = $"USB 전달 설정을 저장하지 못했습니다. {Failure.Say(ex)}";
            return false;
        }
        finally { SetBusy(false); }
    }

    string? ChosenLaptop() => _settings.Peers.GetValueOrDefault(Role.Host.ToString());

    /// <summary>The laptop knows its own session. The host only sees the devices, or that Sunshine is streaming.</summary>
    bool RemoteIsOn() => _inSession || _preparing || _role == Role.Host
        && (_usbipHost?.Linked == true || UdpPorts.AnyOpen(UdpPorts.Stream));

    /// <summary>On the host. The list on Home already shows the only other PC as chosen, though nobody chose it.</summary>
    Task<string?> ChooseLaptop() => Dispatcher.InvokeAsync(() =>
    {
        var peers = _report?.Peers.Where(p => p.Os == "windows").Select(p => p.HostName).Distinct().ToList() ?? [];
        if (peers.Count == 0)
        {
            Dialogs.Show(this, "Tailscale에서 다른 Windows PC를 찾지 못했습니다. 노트북에서 Tailscale에 로그인한 뒤 홈에서 다시 검사하세요.", L.AppName);
            return null;
        }
        string? chosen = null;
        Ask<string?>(L.ChoosePeer, "USB 장치를 꽂아 쓰는 노트북을 고르세요. 이 노트북이 넘기는 장치만 받습니다.",
            [.. peers.Select(p => (p, (string?)p)), (L.Cancel.Text, null)], value => chosen = value);
        if (chosen is null) return null;
        _settings.Peers[Role.Host.ToString()] = chosen;
        // The way to change one's mind: what was turned away is asked about once more.
        foreach (var (id, _) in _settings.UsbipTablets.Where(t => !t.Value).ToList()) _settings.UsbipTablets.Remove(id);
        _settings.Save();
        return chosen;
    }).Task;

    /// <summary>Host: waits for the laptop as long as the launcher runs, also by the clock.</summary>
    void WatchForUsbip()
    {
        var laptop = new PairedLaptop(_pace, _paths, () => _settings.LastRole == Role.Host
            ? _settings.Peers.GetValueOrDefault(Role.Host.ToString()) : null);
        _usbipHost = new(_probe, _paths, laptop.AddressAsync,
            (host, ct) => TcpProbe.AnswersAsync(host, UsbipTransport.UsbipPort, TimeSpan.FromSeconds(2), ct),
            AcceptDevice, status => Dispatcher.BeginInvoke(() =>
            {
                if (_settings.LastRole == Role.Host) _log.AddIfChanged("usbip", $"USB(usbip): {status.Text}{(status.Devices.Length > 0 ? $" {status.Devices}" : "")}".Replace('\n', ' '));
                _auto.Soon();
            }));
        var (host, life) = (_usbipHost, _usbipLife.Token);
        _ = Task.Run(() => host.RunAsync(life));
    }

    readonly SemaphoreSlim _question = new(1);

    /// <summary>Each kind of device is asked about once, one at a time.</summary>
    async Task<bool> AcceptDevice(UsbipOffer offer, CancellationToken ct)
    {
        bool? Known() => _settings.UsbipTablets.TryGetValue(offer.Id, out var known) ? known : null;
        if (await Dispatcher.InvokeAsync(Known) is { } before) return before;
        await _question.WaitAsync(ct);
        try
        {
            return await Dispatcher.InvokeAsync(() =>
            {
                if (Known() is { } meanwhile) return meanwhile;
                ShowFromTray();   // the question is to be seen
                var yes = Dialogs.Show(this, $"노트북에서 넘어온 USB 장치입니다: {offer.Name} ({offer.Id})\n\n이 장치를 원격 중에 이 본체에 자동으로 연결할까요? 나중에 바꾸려면 {L.Setup.Named("에서", "화면")} 노트북을 다시 고르세요.",
                    L.AppName, MessageBoxButton.YesNo) == MessageBoxResult.Yes;
                _settings.UsbipTablets[offer.Id] = yes;
                _settings.Save();
                return yes;
            });
        }
        finally { _question.Release(); }
    }
}
