using System.Windows;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

public sealed record DeviceRow(string Id, string Name, string State);

/// <summary>Laptop side: which USB devices are lent, and whether they are lent at all.</summary>
public partial class MainWindow
{
    /// <summary>Set for one session when the user chose to start without devices that are not ready.</summary>
    bool _skipTablet;

    IReadOnlyList<UsbPick> Picks => _settings.UsbDevices!;

    UsbUse CurrentTablet() => new(_settings.TabletOn == true && !_skipTablet, [.. Picks]);

    void ShowTabletChoice()
    {
        var on = _settings.TabletOn == true;
        TabletBox.IsChecked = on;
        TabletNote.Text = !on ? "꺼져 있습니다. 화면과 소리만 연결합니다." + (Picks.Count > 0 ? " 고른 장치는 그대로 기억합니다." : "")
            : Picks.Count == 0 ? L.NoTablet
            : "원격을 시작하면 아래 장치를 자동으로 연결합니다. 최대 30초쯤 걸릴 수 있습니다.";
        if (_role != Role.Client) return;
        var here = new HashSet<string?>();
        try { here = _probe.PresentUsbIds().Select(UsbId.FromInstance).ToHashSet(); }
        catch (InvalidOperationException ex) { Failure.Say(ex); }
        var lines = _connected && on ? _session?.DeviceLines : null;
        Fill(DeviceRows, Picks.Select(p => new DeviceRow(p.Id, p.Name, lines?.GetValueOrDefault(p.Id)
            ?? (here.Contains(p.Id) ? "꽂혀 있습니다." : $"꽂혀 있지 않습니다.{(on ? " 꽂으면 자동으로 연결합니다." : "")}"))), (a, b) => a == b);
    }

    bool Written(IReadOnlyList<UsbPick> picks) => picks.Count > 0 && NewUsbip().Ready(picks);

    async void Pick_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _inSession) return;
        await AddDevice();
    }

    async void RemoveDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _inSession || sender is not FrameworkElement { DataContext: DeviceRow row }) return;
        if (Dialogs.Show(this, $"{row.Name}을(를) 목록에서 뺄까요? 이 장치는 더 이상 본체에 넘기지 않습니다. 공유 설정을 지우는 데 관리자 승인이 한 번 필요합니다.",
                L.AppName, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        await ChangePicks([.. Picks.Where(p => p.Id != row.Id)], asked: true);
        if (Picks.Count == 0) _settings.TabletOn = false;
        _settings.Save();
        await Check();
        ShowTabletChoice();
    }

    async void Tablet_Click(object sender, RoutedEventArgs e)
    {
        var on = TabletBox.IsChecked == true;
        _settings.TabletOn = on;
        _skipTablet = false;
        _settings.Save();
        if (on && Picks.Count == 0) await AddDevice();
        else if (on && !Written(Picks)) await WriteUsbip(Picks);
        if (Picks.Count == 0) _settings.TabletOn = false;
        _settings.Save();
        ShowTabletChoice();
        if (!_inSession) await Check();
    }

    /// <summary>Keeps the new list and has only that shared. When that is refused or fails, a list that worked
    /// stays as it was, so that adding one device never costs the others.</summary>
    async Task<bool> ChangePicks(List<UsbPick> next, bool asked = false)
    {
        var before = _settings.UsbDevices!;
        var worked = Written(before);
        _settings.UsbDevices = next;
        _settings.Save();
        bool done;
        if (next.Count > 0) done = Written(next) || await WriteUsbip(next, asked);
        else done = NewUsbipAdmin().Record() is null || await ChangeUsbip(step => step.UndoAsync());
        if (!done && worked)
        {
            _settings.UsbDevices = before;
            _settings.Save();
        }
        return done;
    }

    /// <summary>Before a start. Devices that are not ready never stop the screen: the user says whether to
    /// finish them first. False only when the start itself is given up.</summary>
    async Task<bool> PrepareTablet()
    {
        _skipTablet = false;
        if (_settings.TabletOn != true) return true;
        if (Written(Picks)) return await PrepareUsbip(Picks);
        var choice = 0;
        Ask(L.TabletNotReadyTitle,
            Picks.Count == 0 ? "아직 USB 장치를 고르지 않았습니다." : "고른 장치만 넘기도록 하는 설정이 아직 저장되지 않았습니다.",
            [((Picks.Count == 0 ? L.FindTablet : L.SaveNow).Text, 1), (L.WithoutTabletOnce.Text, 2), (L.Cancel.Text, 0)],
            value => choice = value);
        if (choice == 0) return false;
        if (choice == 1)
        {
            if (Picks.Count > 0) await WriteUsbip(Picks);
            else await AddDevice();
        }
        _skipTablet = !Written(Picks);
        return true;
    }

    async Task AddDevice()
    {
        try
        {
            if (Picks.Count >= UsbPick.Most)
            {
                Dialogs.Show(this, $"장치는 {UsbPick.Most}개까지 고를 수 있습니다. 쓰지 않는 것을 먼저 빼세요.", L.AppName);
                return;
            }
            var how = 0;
            Ask(L.FindTablet, "뽑았다가 다시 꽂으면 어느 것이 그 장치인지 가장 확실하게 알 수 있습니다.",
                [(L.FindByPlugging.Text, 1), (L.PickFromList.Text, 2), (L.Cancel.Text, 0)], value => how = value);
            var picked = how switch { 1 => await FindByPlugging(), 2 => await ChooseFromList(), _ => null };
            if (picked is null || !ConfirmKind(picked) || !ConfirmInput(picked)) return;
            _log.Add($"USB 장치 선택: {picked.Name} ({picked.Id}, {picked.Fit})");
            _settings.TabletOn = true;
            _skipTablet = false;
            await ChangePicks([.. Picks, new(picked.Id, picked.Name, picked.Tablet)]);
            ShowTabletChoice();
            if (!_inSession) await Check();
        }
        catch (Exception ex) { Summary.Text = $"USB 장치를 고르지 못했습니다. {Failure.Say(ex)}"; }
    }

    Task<List<UsbDevice>> PluggedIn() => Task.Run(() => _probe.UsbDevices().ToList());

    bool Chosen(UsbDevice d) => Picks.Any(p => p.Id == d.Id);

    async Task<UsbDevice?> FindByPlugging()
    {
        var go = false;
        Ask(L.UnplugTitle, $"장치의 USB를 뽑은 다음 {L.Unplugged.Named("를")} 누르세요.", [(L.Unplugged.Text, true), (L.Cancel.Text, false)], value => go = value);
        if (!go) return null;
        var without = (await PluggedIn()).Select(d => d.Id).ToHashSet();
        go = false;
        Ask(L.PlugTitle, $"장치를 다시 꽂고 몇 초 기다린 다음 {L.Plugged.Named("를")} 누르세요.", [(L.Plugged.Text, true), (L.Cancel.Text, false)], value => go = value);
        if (!go) return null;
        var added = (await PluggedIn()).Where(d => !without.Contains(d.Id)).ToList();
        var free = added.Where(d => !d.Blocked && !Chosen(d)).ToList();
        if (free.Count > 0) return Choose("새로 꽂힌 것입니다. 이 장치가 맞나요?" + Unavailable(added), free);
        Dialogs.Show(this, added.Count == 0 ? "새로 나타난 장치가 없습니다. 케이블을 확인하고 다시 해 보세요. USB 케이블로 연결한 장치만 넘길 수 있습니다(블루투스는 안 됩니다)."
            : added.Any(Chosen) ? "이미 고른 장치입니다." : Unavailable(added).Trim(), L.AppName);
        return null;
    }

    /// <summary>What may not work is left out unless asked for.</summary>
    async Task<UsbDevice?> ChooseFromList()
    {
        var all = (await PluggedIn()).Where(d => !Chosen(d)).ToList();
        var more = false;
        var picked = Choose($"장치를 고르세요. 안 보이면 {L.ShowAll.Named("를")} 누르거나 {L.FindByPlugging.Named("를")} 쓰세요.",
            all.Where(d => d.Fit == UsbFit.Fine).ToList(), () => more = true);
        return more ? Choose("⚠ 표시는 안 될 수도 있습니다. 고른 장치는 원격 중에 이 노트북에서 쓸 수 없습니다." + Unavailable(all), all.Where(d => !d.Blocked).ToList()) : picked;
    }

    /// <summary>Why the others cannot be chosen.</summary>
    static string Unavailable(IEnumerable<UsbDevice> devices) =>
        string.Concat(devices.Where(d => d.Blocked).GroupBy(d => d.Warning).Select(g => $"\n\n{string.Join(", ", g.Select(d => d.Name).Distinct())}\n{g.Key}"));

    UsbDevice? Choose(string text, IReadOnlyList<UsbDevice> devices, Action? showAll = null)
    {
        UsbDevice? choice = null;
        var answers = devices.Select(d => ((d.Warning is null ? "" : "⚠ ") + d.Name, (object?)d)).ToList();
        if (showAll is not null) answers.Add((L.ShowAll, showAll));
        answers.Add((L.Cancel, null));
        Ask<object?>(L.ChooseTablet, text, answers, value => { if (value is Action more) more(); else choice = value as UsbDevice; });
        return choice;
    }

    /// <summary>What is known to be delicate is said before, and storage is asked about twice.</summary>
    bool ConfirmKind(UsbDevice device)
    {
        if (device.Warning is not { } warning) return true;
        bool Sure(string question) => Dialogs.Show(this, $"{device.Name}\n\n{question}", L.AppName,
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!Sure($"{warning}\n\n그래도 고를까요?")) return false;
        return device.Fit != UsbFit.Storage
            || Sure("한 번 더 확인합니다. 원격을 끝내기 전마다 본체에서 '하드웨어 안전하게 제거'를 하지 않으면 저장한 파일이 사라지거나 드라이브를 읽지 못하게 될 수 있습니다. 중요한 파일은 먼저 백업하세요.\n\n정말 고를까요?");
    }

    /// <summary>Many tablets and pads also act as a keyboard or mouse. That is only worth a warning when the laptop
    /// may be left without one.</summary>
    bool ConfirmInput(UsbDevice device)
    {
        if (!device.Keyboard && !device.Mouse) return true;
        var (keyboard, mouse) = _probe.OtherInput(device.Id);
        if ((!device.Keyboard || keyboard) && (!device.Mouse || mouse)) return true;
        return Dialogs.Show(this,
            $"{device.Name}은(는) 키보드나 마우스로도 동작하고, 이 노트북에 다른 것이 보이지 않습니다. 원격 중에는 본체로 넘어가 노트북에서 쓸 수 없게 됩니다.\n\n그래도 고를까요?",
            L.AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    /// <summary>Maker and product numbers and the names; never a serial number.</summary>
    string TabletForLog() => _role != Role.Client ? ""
        : $"USB 연결: {(_settings.TabletOn == true ? "켬" : "끔")}, {(Picks.Count == 0 ? "고른 장치 없음" : string.Join(", ", Picks.Select(p => $"{p.Name} ({p.Id})")))}";
}
