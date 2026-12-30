using System.Text.Json;
using System.Text.Json.Nodes;

namespace RemoteLauncher.Core;

/// <summary>What was set up and what was there before. Kept where only administrators can change it.</summary>
/// <param name="Devices">The products that are lent.</param>
/// <param name="Host">The one address the port is open to.</param>
/// <param name="Users">The accounts (SID) that have the two tasks.</param>
/// <param name="Bound">Sharing entries the launcher made itself.</param>
/// <param name="StartBefore">How the service started before: "auto", "delayed-auto", "demand" or "disabled".</param>
/// <param name="Disabled">Firewall rules the launcher switched off.</param>
/// <param name="Before">Sharing entries that were there already. usbipd makes more by itself for the products
/// above, so everything else of theirs goes when it is undone. Null in a record from before 0.15.</param>
/// <param name="RulesBefore">The same for the rules that share by themselves.</param>
public sealed record UsbipRecord(
    string[] Devices, string Host, string[] Users, string[] Bound, string StartBefore, bool WasRunning, string[] Disabled,
    string[]? Before = null, string[]? RulesBefore = null)
{
    public string Text() => JsonSerializer.Serialize(this);

    public static UsbipRecord? Parse(string? text)
    {
        if (text is null) return null;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject all) return null;
            // Up to 0.14 there was one device.
            if (all["Devices"] is null && all["Device"] is JsonValue one) all["Devices"] = new JsonArray(one.GetValue<string>());
            return all.Deserialize<UsbipRecord>()
                is { Devices: not null, Host: not null, Users: not null, Bound: not null, StartBefore: not null, Disabled: not null } r ? r : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>Lends exactly these.</summary>
    public bool Lends(IEnumerable<string> devices) => Devices.ToHashSet().SetEquals(devices);

    /// <summary>A sharing entry the launcher made, or usbipd because of the launcher's rule.</summary>
    public bool Made(UsbipdDevice d) => d.Shared is { } shared
        && (Bound.Contains(shared) || Before is not null && d.Id is { } id && Devices.Contains(id) && !Before.Contains(shared));

    public bool Made(UsbipPolicy rule) => RulesBefore is not null && !RulesBefore.Contains(rule.Guid) && Devices.Any(rule.Follows);
}

/// <summary>usbipd-win's service and the way to its port. Its installer lets the whole local network in, and starts
/// the service at once and with every start of Windows.</summary>
public interface IUsbipPort
{
    (string Start, bool Running) Service();
    void SetStart(string start);
    void StopService();
    /// <summary>The rules that let more than single addresses in to usbipd, also those that are off.</summary>
    IReadOnlyList<string> Opened();
    void SwitchRule(string key, bool on);
    /// <summary>The launcher's own rule that keeps everybody out. A PC that goes off meanwhile stays closed.</summary>
    void Block();
    void Unblock();
}

public static class UsbipPort
{
    /// <summary>The service only on demand and off, and nobody let in by the installer's own rule.</summary>
    public static void Close(IUsbipPort port)
    {
        var (start, running) = port.Service();
        if (start is not ("demand" or "disabled")) port.SetStart("demand");
        if (running) port.StopService();
        foreach (var rule in port.Opened()) port.SwitchRule(rule, false);
    }
}

/// <summary>The laptop as the administrator side sees it.</summary>
public interface IUsbipSystem : IUsbipPort
{
    /// <summary>The launcher installed usbipd-win itself, so nobody relied on it being open.</summary>
    bool Ours();
    /// <summary>Both usbipd.exe and its service are there.</summary>
    bool Installed();
    /// <summary>Only administrators can change usbipd.exe and the launcher's own record.</summary>
    bool WriteProtected();
    string? ReadRecord();
    void WriteRecord(string text);
    void DeleteRecord();
    IReadOnlyList<UsbipdDevice> State();
    void Bind(string busId);
    void Unbind(string shared);
    /// <summary>This usbipd-win can share a product by itself wherever it is plugged in.</summary>
    bool CanFollow();
    IReadOnlyList<UsbipPolicy> Rules();
    void AddRule(string device);
    void RemoveRule(string guid);
    void StartService();
    /// <summary>Rules that are on now and block the port or open it to others than this address.</summary>
    IReadOnlyList<string> Conflicts(string host);
    void AddOwnRule(string host);
    void RemoveOwnRules();
    void RegisterTasks(string user);
    void DeleteTasks(string user);
}

public enum UsbipOutcome
{
    Done, NotInstalled, NotProtected, InUse, OtherShared, NotPlugged, OtherRule, Failed,
    /// <summary>Put back, except that usbipd-win, which the launcher installed, stays closed to the network.</summary>
    DoneClosed,
}

public static class UsbipSetup
{
    /// <summary>The SID of one person's account (local, domain or Microsoft Entra), not of a group like Everyone.</summary>
    public static bool IsUser(string sid) => sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || sid.StartsWith("S-1-12-1-", StringComparison.Ordinal);

    /// <summary>From here on a rule for a product works; before, usbipd-win misread its number.</summary>
    public static readonly Version Follows = new(5, 3, 0);

    /// <summary>Shares these products with one address. What this run changed is taken back if any of it fails. The
    /// port is closed before anything is shared: usbipd writes that down by itself, without its service.</summary>
    public static UsbipOutcome Setup(IUsbipSystem system, IReadOnlyList<string> wanted, string host, string user)
    {
        if (wanted.Count is 0 or > UsbPick.Most || !wanted.All(UsbId.Valid) || !Tailnet.IsAddress(host)) return UsbipOutcome.Failed;
        var made = new Stack<Action>();
        try
        {
            if (!system.Installed()) return UsbipOutcome.NotInstalled;
            if (!system.WriteProtected()) return UsbipOutcome.NotProtected;
            var earlier = UsbipRecord.Parse(system.ReadRecord());
            var devices = system.State();
            if (devices.Any(d => d.Client is not null)) return UsbipOutcome.InUse;
            var known = devices.Select(d => d.Shared).OfType<string>().ToHashSet();
            // The service lends everything that is shared, so nothing else may be.
            var theirs = devices.Where(d => d.Shared is not null && earlier?.Made(d) != true).ToList();
            if (theirs.Any(d => d.Id is null || !wanted.Contains(d.Id))) return UsbipOutcome.OtherShared;
            var rules = system.Rules();
            var theirRules = rules.Where(r => earlier?.Made(r) != true).ToList();
            if (theirRules.Any(r => r.Lends(wanted))) return UsbipOutcome.OtherRule;
            var follow = system.CanFollow();
            if (!follow && wanted.Any(id => !devices.Any(d => d.Id == id && (d.BusId ?? d.Shared) is not null))) return UsbipOutcome.NotPlugged;

            // Left open by 0.14.0. This stays, whatever comes of the rest.
            if (system.Ours()) UsbipPort.Close(system);
            var (start, running) = system.Service();
            var conflicts = system.Conflicts(host);
            // Before the changes it tells of: if the PC goes off half way, they can still be undone.
            made.Push(() =>
            {
                if (earlier is null) system.DeleteRecord();
                else system.WriteRecord(earlier.Text());
            });
            var record = new UsbipRecord([.. wanted], host, [.. (earlier?.Users ?? []).Append(user).Distinct()],
                [.. (earlier?.Bound ?? []).Where(known.Contains)], earlier?.StartBefore ?? start, earlier?.WasRunning ?? running,
                [.. (earlier?.Disabled ?? []).Concat(conflicts).Distinct()],
                [.. theirs.Select(d => d.Shared!)], [.. theirRules.Select(r => r.Guid)]);
            // Also what is taken off the list, until it is no longer shared.
            system.WriteRecord((record with { Devices = [.. wanted.Union(earlier?.Devices ?? [])] }).Text());

            if (start != "demand")
            {
                made.Push(() => system.SetStart(start));
                system.SetStart("demand");
            }
            if (running)
            {
                made.Push(system.StartService);
                system.StopService();
            }

            foreach (var rule in conflicts)
            {
                made.Push(() => system.SwitchRule(rule, true));
                system.SwitchRule(rule, false);
            }

            if (follow)
            {
                var before = rules.Select(r => r.Guid).ToHashSet();
                made.Push(() =>
                {
                    foreach (var rule in system.Rules().Where(r => !before.Contains(r.Guid) && wanted.Any(r.Follows))) system.RemoveRule(rule.Guid);
                });
                foreach (var id in wanted.Where(id => !rules.Any(r => r.Follows(id)))) system.AddRule(id);
                var now = system.Rules();
                if (wanted.Any(id => !now.Any(r => r.Follows(id)))) return Back(made);
            }

            List<string> New() => system.State().Where(d => d.Id is { } id && wanted.Contains(id)).Select(d => d.Shared).OfType<string>()
                .Where(s => !known.Contains(s)).ToList();
            var plugged = devices.Where(d => d is { Shared: null, BusId: not null, Id: { } id } && wanted.Contains(id)).ToList();
            if (plugged.Count > 0)
            {
                made.Push(() => New().ForEach(system.Unbind));
                foreach (var one in plugged) system.Bind(one.BusId!);
                if (New() is var added && added.Count < plugged.Count) return Back(made);
                record = record with { Bound = [.. record.Bound, .. added] };
            }

            made.Push(() =>
            {
                system.RemoveOwnRules();
                if (earlier is not null) system.AddOwnRule(earlier.Host);
            });
            system.RemoveOwnRules();
            system.AddOwnRule(host);

            if (earlier?.Users.Contains(user) != true) made.Push(() => system.DeleteTasks(user));
            system.RegisterTasks(user);
            system.Unblock();   // left by an installation that was cut off

            // Last, as it cannot be taken back as simply: what was taken off the list is no longer shared.
            if (earlier is not null)
            {
                foreach (var old in rules.Where(r => earlier.Made(r) && !wanted.Any(r.Follows))) system.RemoveRule(old.Guid);
                foreach (var old in devices.Where(d => earlier.Made(d) && !wanted.Contains(d.Id!))) system.Unbind(old.Shared!);
            }
            system.WriteRecord(record.Text());
            return UsbipOutcome.Done;
        }
        catch (Exception)
        {
            return Back(made);
        }
    }

    static UsbipOutcome Back(Stack<Action> made)
    {
        while (made.TryPop(out var undo))
            try { undo(); }
            catch (Exception) { }   // the rest is still taken back
        return UsbipOutcome.Failed;
    }

    /// <summary>Puts back what was there. Also works after usbipd-win itself was removed. One that the launcher
    /// installed is not opened to the network again: it stays there, with nobody looking after it.</summary>
    public static UsbipOutcome Remove(IUsbipSystem system, string user)
    {
        try
        {
            var record = UsbipRecord.Parse(system.ReadRecord());
            var installed = system.Installed();
            var close = installed && system.Ours();
            var devices = installed ? system.State() : [];
            if (devices.Any(d => d.Client is not null)) return UsbipOutcome.InUse;
            foreach (var one in (record?.Users ?? []).Append(user).Distinct()) system.DeleteTasks(one);
            system.RemoveOwnRules();
            // First, so that nothing is to be had when the port opens again.
            if (installed && record is not null)
            {
                foreach (var rule in system.Rules().Where(record.Made)) system.RemoveRule(rule.Guid);
                foreach (var one in devices.Where(record.Made)) system.Unbind(one.Shared!);
            }
            if (close) UsbipPort.Close(system);
            if (record is not null)
            {
                foreach (var rule in record.Disabled.Except(close ? system.Opened() : [])) system.SwitchRule(rule, true);
                if (installed && !close)
                {
                    system.SetStart(record.StartBefore);
                    var running = system.Service().Running;
                    if (record.WasRunning && !running) system.StartService();
                    if (!record.WasRunning && running) system.StopService();
                }
            }
            system.Unblock();
            if (record is not null) system.DeleteRecord();
            return close ? UsbipOutcome.DoneClosed : UsbipOutcome.Done;
        }
        catch (Exception)
        {
            return UsbipOutcome.Failed;   // the record stays, so that it can be tried again
        }
    }
}

/// <summary>What the window needs of usbipd: set up and put back with one approval each, then switched on and
/// off through two scheduled tasks without one.</summary>
public interface IUsbipAdmin
{
    UsbipRecord? Record();
    /// <summary>This account has both tasks, and they do nothing but start and stop the service.</summary>
    bool TasksExist();
    UsbipFirewall Firewall(string host);
    /// <summary>The rules that share by themselves, or null when they cannot be read.</summary>
    IReadOnlyList<UsbipPolicy>? Rules();
    /// <summary>This usbipd-win can share a product by itself wherever it is plugged in.</summary>
    bool CanFollow();
    /// <summary>Null when the service did not begin to start.</summary>
    IRunningProgram? StartService();
    /// <summary>The service, unless it is stopped.</summary>
    IRunningProgram? RunningService();
    Task<SessionResult> SetupAsync(IReadOnlyList<string> devices, string host, CancellationToken ct = default);
    Task<SessionResult> RemoveAsync(CancellationToken ct = default);
}

/// <summary>On the setup page only while usbip is chosen, or while there is something left to undo.</summary>
public sealed class UsbipSetupStep(
    ISystemProbe probe, KnownPaths paths, IUsbipAdmin admin, IChangeJournal journal, Func<IReadOnlyList<UsbPick>> picks, Func<string?> host) : ISetupStep
{
    public const string Entry = "usbip-setup";
    public const string What =
        "usbipd-win이 고른 장치만 공유하게 하고, 어느 USB 단자에 꽂아도 되도록 그 제품의 자동 공유 규칙을 만듭니다. 서비스는 원격 중에만 켜지도록 바꿉니다(자동 시작 → 수동). "
        + "Windows 방화벽은 짝지은 본체의 주소에서 오는 TCP 3240만 허용하고, 더 넓게 열어 둔 usbipd 규칙은 꺼 둡니다. "
        + "서비스를 켜고 끄는 예약 작업 2개를 등록해 다음부터는 승인 창이 뜨지 않습니다. 관리자 승인은 한 번이고, 모두 되돌릴 수 있습니다.";

    public string Id => Entry;
    public string Title => L.UsbipSetup;

    public Task<SetupState> DetectAsync(CancellationToken ct = default) => Task.FromResult(Detect());

    /// <summary>The chosen devices go to the chosen host.</summary>
    public bool Done => Detect() is { Needed: false, CanApply: true };

    SetupState Detect()
    {
        var record = admin.Record();
        var undo = record is not null;
        if (!probe.FileExists(paths.UsbipdExe)) return new(false, UsbipTransport.NotInstalled, CanApply: false, CanUndo: undo, Label: StepStatus.NotInstalled);
        var chosen = picks();
        if (chosen.Count == 0) return new(false, $"먼저 {L.FindTablet.Named("로")} 장치를 고르세요.", CanApply: false, CanUndo: undo);
        if (host() is not { Length: > 0 } address) return new(false, $"상태 화면에서 {L.OtherPc.Named("를", "항목")} 먼저 고르세요.", CanApply: false, CanUndo: undo);
        var names = string.Join(", ", chosen.Select(p => p.Name));
        if (record?.Lends(chosen.Select(p => p.Id)) != true || record.Host != address || !admin.TasksExist())
            return new(true, $"{names}: {What}", CanUndo: undo);
        if (!admin.CanFollow())
            return new(false, $"{names}: 짝지은 본체에만 넘깁니다. 이 usbipd-win은 설정할 때 꽂혀 있던 USB 단자에서만 됩니다. {UsbipSetup.Follows} 이상으로 업데이트하면 다른 단자에서도 됩니다.",
                CanUndo: undo, CanChange: true);
        return admin.Rules() is { } rules && chosen.Any(p => !rules.Any(r => r.Follows(p.Id)))
            ? new(true, $"{names}: 지금 설정은 처음 꽂은 USB 단자에서만 됩니다. 한 번 더 저장하면 어느 단자에 꽂아도 자동으로 연결합니다.", CanUndo: undo)
            : new(false, $"{names}: 짝지은 본체에만 넘깁니다. 어느 USB 단자에 꽂아도 승인 창 없이 연결합니다.", CanUndo: undo, CanChange: true);
    }

    public async Task<SessionResult> ApplyAsync(CancellationToken ct = default)
    {
        var chosen = picks();
        if (chosen.Count == 0 || host() is not { Length: > 0 } address) return new(false, "USB 장치와 상대 PC를 먼저 고르세요.");
        var result = await admin.SetupAsync([.. chosen.Select(p => p.Id)], address, ct);
        if (result.Success) journal.Add(Entry);
        return result;
    }

    public async Task<SessionResult> UndoAsync(CancellationToken ct = default)
    {
        var result = await admin.RemoveAsync(ct);
        if (result.Success) journal.Remove(Entry);
        return result;
    }
}
