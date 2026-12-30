using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;
using RemoteLauncher.Core;

namespace RemoteLauncher.Adapters;

/// <summary>Whether something answers on a port, without saying anything to it.</summary>
public static class TcpProbe
{
    public static async Task<bool> AnswersAsync(string host, int port, TimeSpan limit, CancellationToken ct = default)
    {
        using var client = new System.Net.Sockets.TcpClient(
            host.Contains(':') ? System.Net.Sockets.AddressFamily.InterNetworkV6 : System.Net.Sockets.AddressFamily.InterNetwork);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            await client.ConnectAsync(System.Net.IPAddress.Parse(host), port, timeout.Token);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is System.Net.Sockets.SocketException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }
}

/// <summary>Whether a program on this PC has one of these UDP ports open.</summary>
public static class UdpPorts
{
    public static bool AnyOpen(IEnumerable<int> ports) => System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
        .GetActiveUdpListeners().Select(e => e.Port).Intersect(ports).Any();

    /// <summary>Sunshine opens these only while it streams.</summary>
    public static readonly int[] Stream = [47998, 47999, 48000];
}

/// <summary>The marker of a usbipd service switched on by the launcher.</summary>
public sealed class FileUsbipStore : ISessionStore
{
    const string Name = "usbipd-server.json";
    public ServerMarker? Load() => AppData.Read<ServerMarker>(Name);
    public void Save(ServerMarker marker) => AppData.Write(Name, marker);
    public void Clear()
    {
        if (File.Exists(AppData.File(Name))) File.Delete(AppData.File(Name));
    }
}

/// <summary>usbipd-win as the user's own process sees it, and the start of the administrator copy. usbipd-win is
/// run as the separate program it is.</summary>
public sealed class WindowsUsbipAdmin(KnownPaths paths) : IUsbipAdmin
{
    public const string SetupArgument = "--usbip-setup";
    public const string RemoveArgument = "--usbip-remove";
    public const string RuleName = "Ateliport - usbipd (TCP 3240)";
    public const string BlockName = "Ateliport - usbipd setup, closed (TCP 3240)";
    const string RecordName = "setup.json";
    const string Service = UsbipTransport.Service;
    const int ExitBase = 70;
    const char Between = ',';

    static string Sid => WindowsIdentity.GetCurrent().User!.Value;
    static string ServiceTool => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe");
    static string TaskName(bool on, string sid) => $"RemoteLauncher Usbip {(on ? "Start" : "Stop")} {sid}";
    static string TaskArguments(bool on) => $"{(on ? "start" : "stop")} {Service}";
    static dynamic Create(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, throwOnError: true)!)!;

    static dynamic Scheduler()
    {
        dynamic service = Create("Schedule.Service");
        service.Connect();
        return service;
    }

    static string RecordPath(KnownPaths paths) => Path.Combine(paths.UsbipFolder, RecordName);

    public UsbipRecord? Record()
    {
        try { return File.Exists(RecordPath(paths)) ? UsbipRecord.Parse(File.ReadAllText(RecordPath(paths))) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    IReadOnlyList<UsbipPolicy>? IUsbipAdmin.Rules()
    {
        try { return ReadRules(); }
        catch (Exception ex)
        {
            Failure.Log?.Invoke($"usbipd-win의 자동 공유 규칙을 읽지 못했습니다: {ex.Message}");
            return null;
        }
    }

    public bool CanFollow() => Version(paths) >= UsbipSetup.Follows;

    static Version Version(KnownPaths paths)
    {
        if (!File.Exists(paths.UsbipdExe)) return new();
        var info = FileVersionInfo.GetVersionInfo(paths.UsbipdExe);
        return new(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }

    /// <summary>Where usbipd-win keeps the rules that `usbipd policy` makes. Only read here.</summary>
    static IReadOnlyList<UsbipPolicy> ReadRules()
    {
        using var all = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\usbipd-win\Policy");
        var rules = new List<UsbipPolicy>();
        foreach (var name in all?.GetSubKeyNames() ?? [])
        {
            using var key = all!.OpenSubKey(name);
            if (!Guid.TryParse(name, out var guid) || key?.GetValue("Operation") as string != "AutoBind") continue;
            // One that is not understood counts as one that lends anything.
            rules.Add(new(guid.ToString(), key.GetValue("Effect") as string != "Deny",
                UsbId.FromHardware(key.GetValue("HardwareId") as string), key.GetValue("BusId") as string is { Length: > 0 } bus ? bus : null));
        }
        return rules;
    }

    /// <summary>The task, only when it does the one thing it was made for.</summary>
    static dynamic? Find(bool on)
    {
        try
        {
            dynamic task = Scheduler().GetFolder("\\").GetTask(TaskName(on, Sid));
            dynamic actions = task.Definition.Actions;
            if ((int)actions.Count != 1) return null;
            string path = actions[1].Path, arguments = actions[1].Arguments;
            return string.Equals(path, ServiceTool, StringComparison.OrdinalIgnoreCase) && arguments == TaskArguments(on) ? task : null;
        }
        catch (Exception) { return null; }   // there is none
    }

    public bool TasksExist() => Find(true) is not null && Find(false) is not null;

    static ServiceControllerStatus Status()
    {
        using var service = new ServiceController(Service);
        return service.Status;
    }

    static bool RunTask(bool on)
    {
        try
        {
            if (Find(on) is not { } task) return false;
            task.Run(null);
            return true;
        }
        catch (Exception ex)
        {
            Failure.Log?.Invoke($"usbipd 예약 작업을 실행하지 못했습니다: {ex.Message}");
            return false;
        }
    }

    public IRunningProgram? StartService()
    {
        if (!RunTask(true)) return null;
        // The task only passes the request on, and can report success when nothing came of it.
        for (var i = 0; i < 25; i++)
        {
            if (RunningService() is { } running) return running;
            Thread.Sleep(200);
        }
        return null;
    }

    public IRunningProgram? RunningService()
    {
        var service = new RunningUsbipd();
        return service.HasExited ? null : service;
    }

    /// <summary>The service, switched off through its task.</summary>
    sealed class RunningUsbipd : IRunningProgram
    {
        public bool HasExited
        {
            get
            {
                try { return Status() == ServiceControllerStatus.Stopped; }
                catch (InvalidOperationException) { return true; }   // it was removed
            }
        }
        public int Id => 0;
        public DateTime StartedUtc { get; } = DateTime.UtcNow;
        public int ExitCode => 0;

        public async Task WaitForExitAsync(CancellationToken ct)
        {
            while (!HasExited) await Task.Delay(500, ct);
        }

        public bool TryStop()
        {
            // A service that is still starting refuses to stop, so it is asked again.
            for (var i = 0; i < 6; i++)
            {
                if (HasExited) return true;
                if (!RunTask(false)) return false;
                if (StopCheck.StopAndWait(() => { }, () => !HasExited, TimeSpan.FromSeconds(2.5))) return true;
            }
            return false;
        }
    }

    public UsbipFirewall Firewall(string host)
    {
        try
        {
            dynamic policy = Create("HNetCfg.FwPolicy2");
            int active = policy.CurrentProfileTypes;
            if (new[] { 1, 2, 4 }.Any(p => (active & p) != 0 && !(bool)policy.FirewallEnabled[p])) return UsbipFirewall.Off;
            return UsbipRules.State(FirewallRules((object)policy).Select(r => r.Rule), paths.UsbipdExe, host, active);
        }
        catch (Exception ex)
        {
            Failure.Log?.Invoke($"방화벽 규칙을 읽지 못했습니다: {ex.Message}");
            return UsbipFirewall.Unknown;
        }
    }

    static List<(object Com, UsbipRule Rule)> FirewallRules(object policy)
    {
        var found = new List<(object, UsbipRule)>();
        foreach (dynamic r in ((dynamic)policy).Rules)
        {
            // Only these have ports; asking the others for them fails.
            if ((int)r.Direction != 1 || (int)r.Protocol is not (6 or 256)) continue;
            string? program = r.ApplicationName;
            found.Add(((object)r, new UsbipRule((string?)r.Name ?? "",
                string.IsNullOrEmpty(program) ? null : Environment.ExpandEnvironmentVariables(program), true, (int)r.Action == 1, (bool)r.Enabled,
                (int)r.Protocol, (string?)r.LocalPorts ?? "", (string?)r.RemoteAddresses ?? "", (int)r.Profiles)));
        }
        return found;
    }

    public Task<SessionResult> SetupAsync(IReadOnlyList<string> devices, string host, CancellationToken ct = default) =>
        devices.Count is > 0 and <= UsbPick.Most && devices.All(UsbId.Valid) && Tailnet.IsAddress(host)
            ? Elevate([SetupArgument, string.Join(Between, devices), host, Sid], "고른 USB 장치만 본체에 넘기도록 설정했습니다. 이제 승인 창 없이 켜집니다.", ct)
            : Task.FromResult(new SessionResult(false, "장치 번호나 본체 주소의 형식이 맞지 않습니다."));

    public Task<SessionResult> RemoveAsync(CancellationToken ct = default) =>
        Elevate([RemoveArgument, Sid], "usbipd의 공유, 서비스 시작 방식, 방화벽, 예약 작업을 이전으로 되돌렸습니다.", ct);

    static async Task<SessionResult> Elevate(string[] arguments, string done, CancellationToken ct)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = await Task.Run(() => Process.Start(info)!, ct);
            await process.WaitForExitAsync(ct);
            return (UsbipOutcome)(process.ExitCode - ExitBase) switch
            {
                UsbipOutcome.Done => new(true, done),
                UsbipOutcome.DoneClosed => new(true, "공유, 예약 작업, 런처가 만든 방화벽 규칙을 되돌렸습니다. usbipd-win은 런처가 설치한 것이라 네트워크에 다시 열지 않았습니다. "
                    + "usbipd의 넓은 방화벽 규칙은 꺼진 채, 서비스는 수동 시작으로 두었습니다."),
                UsbipOutcome.NotInstalled => new(false, UsbipTransport.NotInstalled),
                UsbipOutcome.NotProtected => new(false, "usbipd-win의 폴더를 다른 계정도 바꿀 수 있어 진행하지 않았습니다."),
                UsbipOutcome.InUse => new(false, "다른 PC가 USB 장치를 쓰고 있어 바꾸지 않았습니다. 원격을 끝내고 다시 하세요."),
                UsbipOutcome.OtherShared => new(false, "usbipd-win에서 다른 장치도 공유되어 있어 바꾸지 않았습니다. 관리자 PowerShell에서 그 장치의 공유를 끄고(usbipd unbind) 다시 하세요."),
                UsbipOutcome.NotPlugged => new(false, "고른 장치 가운데 꽂혀 있지 않은 것이 있어 바꾸지 않았습니다. 모두 꽂고 다시 하세요. usbipd-win을 업데이트하면 꽂지 않아도 됩니다."),
                UsbipOutcome.OtherRule => new(false, UsbipTransport.OtherRule),
                _ => new(false, "설정하지 못했습니다. 이번에 바꾼 것은 되돌렸습니다."),
            };
        }
        catch (Win32Exception ex) when (Failure.Declined(ex))
        {
            return new(false, "관리자 승인이 취소되어 바꾸지 않았습니다. 다시 시도할 수 있습니다.");
        }
    }

    /// <summary>The administrator side. It takes device numbers, a Tailscale address and a user's SID, never a
    /// path or a command. Without a SID it is the uninstaller, and every account's tasks go.</summary>
    public static int RunElevated(string verb, string devices = "", string host = "", string? sid = null)
    {
        try
        {
            var user = sid is null ? Sid : new SecurityIdentifier(sid).Value;
            if (sid is not null && !UsbipSetup.IsUser(user)) return ExitBase + (int)UsbipOutcome.Failed;
            var system = new ElevatedSystem(KnownPaths.Default());
            var outcome = verb == SetupArgument ? UsbipSetup.Setup(system, devices.Split(Between), host, user) : UsbipSetup.Remove(system, user);
            if (outcome is not (UsbipOutcome.Done or UsbipOutcome.DoneClosed)) system.RemoveEmptyFolder();   // made only to look at its rights
            return ExitBase + (int)outcome;
        }
        catch (Exception)
        {
            return ExitBase + (int)UsbipOutcome.Failed;
        }
    }

    /// <summary>The administrator side of usbipd-win's port and service.</summary>
    internal class ElevatedPort(KnownPaths paths) : IUsbipPort
    {
        protected static string Run(string exe, params string[] arguments)
        {
            // Off this thread: it is the window thread of the short-lived administrator copy.
            var run = Task.Run(() => new WindowsProbe().RunAsync(exe, arguments)).GetAwaiter().GetResult();
            return run.ExitCode == 0 ? run.Output : throw new InvalidOperationException($"{Path.GetFileName(exe)}: {run.ExitCode}");
        }

        public (string Start, bool Running) Service()
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{WindowsUsbipAdmin.Service}")
                ?? throw new InvalidOperationException("no service");
            var start = (key.GetValue("Start") as int?) switch
            {
                2 => key.GetValue("DelayedAutostart") as int? == 1 ? "delayed-auto" : "auto",
                3 => "demand",
                4 => "disabled",
                _ => throw new InvalidOperationException("start type"),
            };
            return (start, Status() != ServiceControllerStatus.Stopped);
        }

        public void SetStart(string start)
        {
            if (start is not ("auto" or "delayed-auto" or "demand" or "disabled")) throw new FormatException("start type");
            Run(ServiceTool, "config", WindowsUsbipAdmin.Service, "start=", start);
        }

        public void StopService() => Change(ServiceControllerStatus.Stopped, s =>
        {
            // One that is still starting refuses to stop, as right after its installation.
            if (s.Status == ServiceControllerStatus.StartPending) s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
            s.Stop();
        });

        protected static void Change(ServiceControllerStatus wanted, Action<ServiceController> change)
        {
            using var service = new ServiceController(WindowsUsbipAdmin.Service);
            if (service.Status == wanted) return;
            change(service);
            service.WaitForStatus(wanted, TimeSpan.FromSeconds(15));
        }

        public IReadOnlyList<string> Opened() => FirewallRules((object)Create("HNetCfg.FwPolicy2"))
            .Where(r => r.Rule.Name != RuleName && UsbipRules.Opened(r.Rule, paths.UsbipdExe)).Select(r => r.Rule.Key).Distinct().ToList();

        public void SwitchRule(string key, bool on)
        {
            foreach (var (com, rule) in FirewallRules((object)Create("HNetCfg.FwPolicy2")))
                if (rule.Key == key && rule.Enabled != on) ((dynamic)com).Enabled = on;
        }

        /// <summary>For the port and not for a program, as usbipd.exe is not there yet. Windows puts it before every rule that allows.</summary>
        public void Block()
        {
            var policy = Create("HNetCfg.FwPolicy2");
            if (FirewallRules((object)policy).Any(r => r.Rule is { Name: BlockName, Allow: false, Enabled: true })) return;
            dynamic rule = Create("HNetCfg.FWRule");
            rule.Name = BlockName;
            rule.Description = $"{L.Brand}가 usbipd-win을 설치하는 동안만 둡니다. 설치가 끝나면 지웁니다.";
            rule.Protocol = 6;
            rule.LocalPorts = UsbipTransport.UsbipPort.ToString();
            rule.Direction = 1;
            rule.Action = 0;
            rule.Profiles = 0x7FFFFFFF;
            rule.Enabled = true;
            policy.Rules.Add(rule);
        }

        public void Unblock() => RemoveRules(r => r.Name == BlockName);

        protected static void RemoveRules(Func<UsbipRule, bool> which)
        {
            var policy = Create("HNetCfg.FwPolicy2");
            foreach ((object com, UsbipRule rule) in FirewallRules((object)policy))
            {
                if (!which(rule)) continue;
                // Rules are removed by name, so this one is given a name of its own first.
                var unique = Guid.NewGuid().ToString();
                ((dynamic)com).Name = unique;
                policy.Rules.Remove(unique);
            }
        }
    }

    sealed class ElevatedSystem(KnownPaths paths) : ElevatedPort(paths), IUsbipSystem
    {
        public bool Ours() => WindowsComponentAdmin.Installed(UsbComponents.Usbipd, paths);

        public void StartService() => Change(ServiceControllerStatus.Running, s => s.Start());

        public bool Installed() => File.Exists(paths.UsbipdExe)
            && ServiceController.GetServices().Any(s => s.ServiceName.Equals(WindowsUsbipAdmin.Service, StringComparison.OrdinalIgnoreCase));

        public bool WriteProtected()
        {
            Directory.CreateDirectory(paths.UsbipFolder);
            return FolderGuard.IsWriteProtected(paths.UsbipFolder) && FolderGuard.IsWriteProtected(Path.GetDirectoryName(paths.UsbipdExe)!);
        }

        public string? ReadRecord() => File.Exists(RecordPath(paths)) ? File.ReadAllText(RecordPath(paths)) : null;
        public void WriteRecord(string text) => File.WriteAllText(RecordPath(paths), text);

        public void DeleteRecord()
        {
            if (File.Exists(RecordPath(paths))) File.Delete(RecordPath(paths));
            RemoveEmptyFolder();
        }

        public void RemoveEmptyFolder()
        {
            if (Directory.Exists(paths.UsbipFolder) && !Directory.EnumerateFileSystemEntries(paths.UsbipFolder).Any())
                Directory.Delete(paths.UsbipFolder);
        }

        public IReadOnlyList<UsbipdDevice> State() => UsbipdState.Parse(Run(paths.UsbipdExe, "state"));

        public void Bind(string busId)
        {
            if (!UsbipOutput.IsBusId(busId)) throw new FormatException("bus id");
            Run(paths.UsbipdExe, "bind", "--busid", busId);
        }

        public void Unbind(string shared) => Run(paths.UsbipdExe, "unbind", "--guid", Guid.Parse(shared).ToString());

        public bool CanFollow() => Version(paths) >= UsbipSetup.Follows;

        public IReadOnlyList<UsbipPolicy> Rules() => ReadRules();

        public void AddRule(string device) => Run(paths.UsbipdExe,
            "policy", "add", "--effect", "Allow", "--operation", "AutoBind", "--hardware-id", UsbId.ToHardware(device));

        public void RemoveRule(string guid) => Run(paths.UsbipdExe, "policy", "remove", "--guid", Guid.Parse(guid).ToString());

        public IReadOnlyList<string> Conflicts(string host) => FirewallRules((object)Create("HNetCfg.FwPolicy2"))
            .Where(r => r.Rule.Name is not (RuleName or BlockName) && UsbipRules.Conflicts(r.Rule, paths.UsbipdExe, host)).Select(r => r.Rule.Key).Distinct().ToList();

        public void AddOwnRule(string host)
        {
            if (!Tailnet.IsAddress(host)) throw new FormatException("address");
            dynamic rule = Create("HNetCfg.FWRule");
            rule.Name = RuleName;
            rule.Description = $"{L.Brand}가 등록했습니다. 짝지은 본체만 USB 장치에 연결할 수 있습니다.";
            rule.ApplicationName = paths.UsbipdExe;
            rule.Protocol = 6;
            rule.LocalPorts = UsbipTransport.UsbipPort.ToString();
            rule.RemoteAddresses = host;
            rule.Direction = 1;
            rule.Action = 1;
            rule.Profiles = 0x7FFFFFFF;
            rule.Enabled = true;
            ((dynamic)Create("HNetCfg.FwPolicy2")).Rules.Add(rule);
        }

        public void RemoveOwnRules() =>
            RemoveRules(r => r.Name == RuleName && string.Equals(r.Program, paths.UsbipdExe, StringComparison.OrdinalIgnoreCase));

        public void RegisterTasks(string user)
        {
            // Any user may have made a task of this name before. Written over, it could keep that user's rights to it.
            DeleteTasks(user);
            foreach (var on in new[] { true, false })
            {
                var service = Scheduler();
                dynamic folder = service.GetFolder("\\");
                dynamic task = service.NewTask(0);
                task.RegistrationInfo.Description = $"{L.Brand}가 등록했습니다. 런처가 실행할 때만 usbipd 서비스를 {(on ? "켭니다" : "끕니다")}.";
                // Windows' own account, in the background: no window comes up over the stream, and nothing of the
                // user's own surroundings reaches a program with these rights.
                task.Principal.UserId = "S-1-5-18";
                task.Principal.LogonType = 5;
                task.Principal.RunLevel = 1;
                dynamic settings = task.Settings;
                settings.AllowDemandStart = true;
                settings.ExecutionTimeLimit = "PT1M";
                settings.MultipleInstances = 2;
                settings.DisallowStartIfOnBatteries = false;
                settings.StopIfGoingOnBatteries = false;
                settings.Priority = 5;
                dynamic action = task.Actions.Create(0);   // no trigger is ever added
                action.Path = ServiceTool;
                action.Arguments = TaskArguments(on);
                // This user may read and run the task, not change it.
                folder.RegisterTaskDefinition(TaskName(on, user), task, 6 | 0x10, null, null, 5,
                    $"D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;{user})");
            }
        }

        public void DeleteTasks(string user)
        {
            dynamic folder = Scheduler().GetFolder("\\");
            foreach (var on in new[] { true, false })
            {
                try { folder.GetTask(TaskName(on, user)); }
                catch (Exception) { continue; }   // there is none
                folder.DeleteTask(TaskName(on, user), 0);
            }
        }
    }
}
