using System.Text.Json;

namespace RemoteLauncher.Core;

public enum ComponentKind { Msi, Inno }

public sealed record ComponentFile(Uri Url, string Sha256, long Size);

/// <summary>One of the two separate programs that carry the tablet, in the one version that was tried.</summary>
/// <param name="Key">Its name in Windows' list of installed programs.</param>
/// <param name="Signer">The common name in the certificate the installer is signed with, exactly.</param>
/// <param name="Restarts">It puts a driver under every USB port, which is only in order after a restart.</param>
public sealed record UsbComponent(
    string Id, string Name, string Version, string Signer, ComponentKind Kind, string Key, ComponentFile X64, ComponentFile Arm64, bool Restarts)
{
    public ComponentFile File(bool arm) => arm ? Arm64 : X64;
}

/// <summary>Only from the projects' own GitHub releases. The SHA-256 values are those in the winget-pkgs
/// repository, and GitHub's own digests of the files are the same (compared again on 2026-12-30). Neither the address
/// nor the value is ever taken from anywhere else.</summary>
public static class UsbComponents
{
    static ComponentFile File(string url, string sha256, long size) => new(new(url), sha256, size);

    public static readonly UsbComponent Usbipd = new("usbipd", "usbipd-win", "5.3.0", "Open Source Developer, Frans van Dorsselaer", ComponentKind.Msi, "{EA1D5623-E6A7-4E4A-9259-E39722050300}",
        File("https://github.com/dorssel/usbipd-win/releases/download/v5.3.0/usbipd-win_5.3.0_x64.msi",
            "1C984914AEC944DE19B64EFF232421439629699F8138E3DDC29301175BC6D938", 4501504),
        File("https://github.com/dorssel/usbipd-win/releases/download/v5.3.0/usbipd-win_5.3.0_arm64.msi",
            "EFD7C4EB99B144C1623E616064A7B262F83D0994B0D7FDE16C95D4B07528B24D", 4448256), Restarts: false);

    public static readonly UsbComponent UsbipWin2 = new("usbip-win2", "usbip-win2", "0.9.8.1", "Cloudyne Systems (Scheibling Consulting AB)", ComponentKind.Inno, "{199505b0-b93d-4521-a8c7-897818e0205a}_is1",
        File("https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/USBip-0.9.8.1-x64.exe",
            "38CAD6D4432B52D5BB9409D9AD03B72FDFFC4ADA4CD3A48FBECA1A2752A8518A", 26083632),
        File("https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/USBip-0.9.8.1-arm64.exe",
            "CAB7FF97F79275EEB5C5B8BB2EB3111FF6B6C4EEAD07D9BEC9BE5BD1E3A35800", 19060408), Restarts: true);

    public static UsbComponent? Find(string id) => new[] { Usbipd, UsbipWin2 }.FirstOrDefault(c => c.Id == id);
    public static UsbComponent For(Role role) => role == Role.Host ? UsbipWin2 : Usbipd;

    /// <summary>What Windows Installer and Inno Setup answer when all is well but Windows has to be restarted.</summary>
    static readonly int[] RestartCodes = [3010, 1641];

    /// <summary>The program and its arguments. Inno Setup says 0 even when a restart is needed, unless it is asked to say more.</summary>
    public static (string? Exe, string[] Arguments) Installer(UsbComponent c, string file) => c.Kind == ComponentKind.Msi
        ? (null, ["/i", file, "/qn", "/norestart"])
        : (file, ["/SP-", "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/RESTARTEXITCODE=3010"]);

    public static (string? Exe, string[] Arguments) Uninstaller(UsbComponent c, string folder) => c.Kind == ComponentKind.Msi
        ? (null, ["/x", c.Key, "/qn", "/norestart"])
        : (Path.Combine(folder, "unins000.exe"), ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"]);

    /// <summary>The administrator side. The file may come from anywhere: a copy nobody else can change is made,
    /// and only when that copy is the known file is it run.</summary>
    public static ComponentOutcome Install(IComponentSystem system, UsbComponent c, string source)
    {
        string? copy = null;
        try
        {
            var record = ComponentRecord.Parse(system.ReadRecord());
            var begun = record.Find(c.Id);
            var there = system.InstalledVersion(c);
            if (there == c.Version && begun is not { Finished: false }) return ComponentOutcome.Done;
            if (system.Present(c) && begun is null) return ComponentOutcome.OtherVersion;
            if (!system.WriteProtected()) return ComponentOutcome.NotProtected;
            var code = 0;
            var opens = c == Usbipd;
            if (there != c.Version)
            {
                copy = system.TakeCopy(source, c);
                if (!system.Matches(copy, c)) return ComponentOutcome.WrongFile;
                if (system.Signer(copy) is not { } signer) return ComponentOutcome.NotSigned;
                if (!string.Equals(signer, c.Signer, StringComparison.Ordinal)) return ComponentOutcome.OtherSigner;
                // Before it runs: if the PC goes off half way it is still known who began it.
                system.WriteRecord(record.With(new(c.Id, c.Version, false, null)).Text());
                if (opens) system.Port.Block();
                code = system.RunInstaller(c, copy);
                if (code != 0 && !RestartCodes.Contains(code) || system.InstalledVersion(c) != c.Version)
                {
                    // Half there it stays blocked, as it cannot be told what of it runs.
                    if (opens && !system.Present(c)) system.Port.Unblock();
                    // What is half there stays on record, so that it can be tried again or removed.
                    if (!system.Present(c)) system.WriteRecord(record.Without(c.Id).Text());
                    return ComponentOutcome.Failed;
                }
            }
            if (opens)
            {
                system.Port.Block();   // also when only this part is left to do
                UsbipPort.Close(system.Port);
                system.Port.Unblock();
            }
            var restart = c.Restarts || RestartCodes.Contains(code);
            system.WriteRecord(record.With(new(c.Id, c.Version, true, restart ? system.StartedAt() : null)).Text());
            return restart ? ComponentOutcome.DoneRestart : ComponentOutcome.Done;
        }
        catch (Exception)
        {
            return ComponentOutcome.Failed;
        }
        finally
        {
            if (copy is not null)
                try { system.Delete(copy); }
                catch (Exception) { }   // it is in a folder only administrators can change
        }
    }

    /// <summary>Removes only what the launcher installed.</summary>
    public static ComponentOutcome Remove(IComponentSystem system, UsbComponent c)
    {
        try
        {
            var record = ComponentRecord.Parse(system.ReadRecord());
            if (record.Find(c.Id) is null) return ComponentOutcome.NotOurs;
            if (system.Present(c))
            {
                if (system.StillSetUp(c)) return ComponentOutcome.StillSetUp;
                if (system.InUse(c)) return ComponentOutcome.InUse;
                var code = system.RunUninstaller(c);
                if (code != 0 && !RestartCodes.Contains(code) || system.Present(c)) return ComponentOutcome.Failed;
                if (c == Usbipd) system.Port.Unblock();
                system.WriteRecord(record.Without(c.Id).Text());
                return c.Restarts || RestartCodes.Contains(code) ? ComponentOutcome.DoneRestart : ComponentOutcome.Done;
            }
            if (c == Usbipd) system.Port.Unblock();
            system.WriteRecord(record.Without(c.Id).Text());
            return ComponentOutcome.Done;
        }
        catch (Exception)
        {
            return ComponentOutcome.Failed;
        }
    }
}

public enum ComponentOutcome
{
    Done, DoneRestart, OtherVersion, NotProtected, WrongFile, NotSigned, OtherSigner, InUse, StillSetUp, NotOurs, Failed,
}

/// <param name="Finished">False while the installer runs, and afterwards when it was cut off.</param>
/// <param name="RestartSince">When Windows had been started as it was installed: a later start means it is ready.</param>
public sealed record ComponentEntry(string Id, string Version, bool Finished, DateTime? RestartSince);

/// <summary>Which of the two programs the launcher installed itself. Kept where only administrators can change it.</summary>
public sealed record ComponentRecord(ComponentEntry[] Entries)
{
    public ComponentEntry? Find(string id) => Entries.FirstOrDefault(e => e.Id == id);
    public ComponentRecord Without(string id) => new([.. Entries.Where(e => e.Id != id)]);
    public ComponentRecord With(ComponentEntry entry) => new([.. Without(entry.Id).Entries, entry]);
    public string Text() => JsonSerializer.Serialize(this);

    public static ComponentRecord Parse(string? text)
    {
        try
        {
            if (text is not null && JsonSerializer.Deserialize<ComponentRecord>(text) is { Entries: { } entries } r
                && entries.All(e => e is { Id: not null, Version: not null })) return r;
        }
        catch (JsonException) { }
        return new([]);
    }

    /// <summary>The clock may be set a little in between, so a start counts as later only by more than that.</summary>
    public static bool Restarted(DateTime since, DateTime startedAt) => startedAt - since > TimeSpan.FromMinutes(1);
}

/// <summary>The PC as the administrator side sees it.</summary>
public interface IComponentSystem
{
    /// <summary>The port usbipd-win opens as it is installed.</summary>
    IUsbipPort Port { get; }
    /// <summary>The version of exactly this product, or null.</summary>
    string? InstalledVersion(UsbComponent c);
    /// <summary>Any version of the program is there, also one Windows does not list.</summary>
    bool Present(UsbComponent c);
    bool WriteProtected();
    string TakeCopy(string source, UsbComponent c);
    bool Matches(string file, UsbComponent c);
    /// <summary>The signer's name, and only when Windows accepts the signature.</summary>
    string? Signer(string file);
    int RunInstaller(UsbComponent c, string file);
    int RunUninstaller(UsbComponent c);
    void Delete(string file);
    string? ReadRecord();
    void WriteRecord(string text);
    DateTime StartedAt();
    bool InUse(UsbComponent c);
    /// <summary>What the launcher set up with it has not been put back yet.</summary>
    bool StillSetUp(UsbComponent c);
}

/// <summary>What the window needs: a look without rights, the download, and one approval each to install and remove.</summary>
public interface IComponentAdmin
{
    bool Present(UsbComponent c);
    ComponentEntry? Entry(UsbComponent c);
    DateTime StartedAt();
    /// <summary>The path of the checked file, or why there is none.</summary>
    Task<(string? File, string Problem)> DownloadAsync(UsbComponent c, CancellationToken ct = default);
    /// <summary>Null when the approval was declined.</summary>
    Task<ComponentOutcome?> InstallAsync(UsbComponent c, string file, CancellationToken ct = default);
    Task<ComponentOutcome?> RemoveAsync(UsbComponent c, CancellationToken ct = default);
}

/// <param name="remoteOn">Installing breaks off USB and the picture, so it is not done during a session.</param>
public sealed class UsbComponentStep(UsbComponent c, IComponentAdmin admin, Func<bool> remoteOn) : ISetupStep
{
    public const string RemoteOn = "원격 중에는 설치하거나 제거할 수 없습니다. 원격을 끝낸 뒤 이 PC에서 직접 누르세요.";
    public const string Restart = "Windows를 다시 시작해야 쓸 수 있습니다. 저장할 것을 저장하고 직접 다시 시작하세요. 런처는 재부팅하지 않습니다.";

    public string Id => "usb-component-" + c.Id;
    public string Title => c.Restarts ? L.InstallUsbipWin2 : L.InstallUsbipd;

    string Warning => c.Restarts
        ? "설치하는 동안 이 PC의 키보드와 마우스를 포함한 USB 장치가 잠깐 끊길 수 있고, 끝나면 재부팅해야 합니다. 먼저 작업을 저장하세요. "
            + "테스트 서명 모드를 켜라는 안내가 나오면 켜지 말고 멈추세요."
        : "설치하는 동안 USB 장치가 잠깐 끊길 수 있습니다. 설치가 끝날 때까지 Windows 방화벽에서 TCP 3240을 막고, "
            + "usbipd-win이 같은 네트워크 전체에 여는 방화벽 규칙은 끄고, 서비스는 자동으로 켜지지 않게 바꿉니다.";

    string Done => c.Restarts ? $"{c.Name}를 설치했습니다."
        : $"{c.Name}를 설치했습니다. 네트워크에는 닫아 두었습니다. 이어서 {L.UsbipSetup.Named("을", "항목")} 적용하세요.";

    public Task<SetupState> DetectAsync(CancellationToken ct = default) => Task.FromResult(Detect());

    /// <summary>Installed by the launcher, and Windows has not been restarted since.</summary>
    public bool AwaitsRestart => admin.Entry(c) is { Finished: true, RestartSince: { } since } && !ComponentRecord.Restarted(since, admin.StartedAt());

    /// <summary>Installed, whole, and ready to be used.</summary>
    public bool Ready => admin.Present(c) && admin.Entry(c) is not { Finished: false } && !AwaitsRestart;

    SetupState Detect()
    {
        var entry = admin.Entry(c);
        var ours = entry is not null;
        if (entry is { Finished: false })
            return remoteOn() ? new(true, RemoteOn, CanApply: false, Later: true)
                : new(true, $"{c.Name} 설치가 도중에 끊겼습니다. 이어서 다시 설치합니다. {Warning}", CanUndo: true, Action: L.InstallAgain);
        if (admin.Present(c))
            return AwaitsRestart ? new(true, $"{c.Name}를 설치했습니다. {Restart}", CanApply: false, CanUndo: true, Label: StepStatus.Restart)
                : new(false, "설치되어 있습니다.", CanUndo: ours);
        if (remoteOn()) return new(true, RemoteOn, CanApply: false, Later: true);
        return new(true, $"{c.Name} {c.Version}을 공식 GitHub 배포처에서 받아 설치합니다. 미리 정해 둔 파일과 똑같고(SHA-256) 서명이 유효할 때만 실행하며, 관리자 승인 창이 한 번 뜹니다.\n{Warning}",
            Action: L.Install);
    }

    public async Task<SessionResult> ApplyAsync(CancellationToken ct = default)
    {
        if (admin.Present(c) && admin.Entry(c) is not { Finished: false }) return new(true, AwaitsRestart ? Restart : "이미 설치되어 있습니다.");
        if (remoteOn()) return new(false, RemoteOn);
        var (file, problem) = await admin.DownloadAsync(c, ct);
        if (file is null) return new(false, problem);
        if (remoteOn()) return new(false, RemoteOn);   // it may have begun during the download
        return Say(await admin.InstallAsync(c, file, ct), Done);
    }

    public async Task<SessionResult> UndoAsync(CancellationToken ct = default) =>
        remoteOn() ? new(false, RemoteOn) : Say(await admin.RemoveAsync(c, ct), $"{c.Name}를 제거했습니다.");

    SessionResult Say(ComponentOutcome? outcome, string done) => outcome switch
    {
        null => new(false, "관리자 승인이 취소되어 바꾸지 않았습니다. 다시 시도할 수 있습니다."),
        ComponentOutcome.Done => new(true, done),
        ComponentOutcome.DoneRestart => new(true, $"{done} {Restart}"),
        ComponentOutcome.OtherVersion => new(false, $"{c.Name}의 다른 버전이 이미 있어 바꾸지 않았습니다. 확인한 버전은 {c.Version}입니다. 쓰지 않는다면 Windows 설정 > 앱에서 제거한 뒤 다시 누르세요."),
        ComponentOutcome.NotProtected => new(false, "설치 파일을 둘 폴더를 다른 계정도 바꿀 수 있어 진행하지 않았습니다."),
        ComponentOutcome.WrongFile => new(false, "받은 파일이 정해 둔 파일과 달라 실행하지 않았습니다. 다시 눌러 새로 받으세요."),
        ComponentOutcome.NotSigned => new(false, "받은 파일에 Windows가 인정하는 서명이 없어 실행하지 않았습니다."),
        ComponentOutcome.OtherSigner => new(false, $"받은 파일의 서명자가 정해 둔 이름({c.Signer})과 달라 실행하지 않았습니다."),
        ComponentOutcome.InUse => new(false, "USB 장치가 지금 연결되어 있어 제거하지 않았습니다. 원격을 끝내고 다시 하세요."),
        ComponentOutcome.StillSetUp => new(false, $"먼저 {L.UsbipSetup.Named("을", "항목")} 되돌리세요. 그 뒤에 제거할 수 있습니다."),
        ComponentOutcome.NotOurs => new(false, "런처가 설치한 것이 아니라 제거하지 않았습니다. Windows 설정 > 앱에서 직접 제거할 수 있습니다."),
        _ => new(false, $"{c.Name} 작업이 끝나지 않았습니다. 이 화면을 새로 고쳐 상태를 확인하고 다시 누르세요."),
    };
}
