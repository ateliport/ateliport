using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;
using RemoteLauncher.Core;

namespace RemoteLauncher.Adapters;

/// <param name="commandTimeout">How long a helper command may take; 8 seconds when not given.</param>
public sealed class WindowsProbe(TimeSpan? commandTimeout = null) : ISystemProbe
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };
    readonly TimeSpan _commandTimeout = commandTimeout ?? TimeSpan.FromSeconds(8);

    public string MachineName => Environment.MachineName;

    public ServiceInfo? GetService(string name)
    {
        var all = ServiceController.GetServices();
        try
        {
            var service = all.FirstOrDefault(s => s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase));
            return service is null ? null : new ServiceInfo(service.ServiceName, service.Status == ServiceControllerStatus.Running);
        }
        finally { foreach (var one in all) one.Dispose(); }   // asked every few seconds: nothing is left to be collected
    }

    public IReadOnlyList<ProcessInfo> FindProcesses(string namePrefix)
    {
        var found = new List<ProcessInfo>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (!process.ProcessName.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                string? path = null;
                // Reading the path of a program that runs as administrator is refused; the name is still useful.
                try { path = process.MainModule?.FileName; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                found.Add(new ProcessInfo(process.Id, process.ProcessName, path));
            }
        }
        return found;
    }

    public bool IsTcpListening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    public IReadOnlyList<TcpRow> TcpConnections() => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
        .Where(c => c.State == TcpState.Established).Select(c => new TcpRow(c.LocalEndPoint.Port, c.RemoteEndPoint.Address.ToString())).ToList();

    public IReadOnlyList<string> PresentUsbIds() => Present("USB");

    static IReadOnlyList<string> Present(string enumerator)
    {
        const uint ByEnumerator = 0x1, PresentOnly = 0x100;
        var error = CM_Get_Device_ID_List_Size(out var length, enumerator, ByEnumerator | PresentOnly);
        if (error != 0) throw new InvalidOperationException($"USB 장치 목록을 읽지 못했습니다 (코드 {error}).");
        var buffer = new char[length];
        error = CM_Get_Device_ID_List(enumerator, buffer, length, ByEnumerator | PresentOnly);
        if (error != 0) throw new InvalidOperationException($"USB 장치 목록을 읽지 못했습니다 (코드 {error}).");
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The plugged-in devices with the name each one gives itself, and whether it can be lent.</summary>
    public IReadOnlyList<UsbDevice> UsbDevices()
    {
        IReadOnlyList<string> hid;
        try { hid = Present("HID"); }
        catch (InvalidOperationException) { hid = []; }   // then less is known of each, and it says so
        return PresentUsbIds()
            .Select(instance => (Instance: instance, Id: UsbId.FromInstance(instance))).Where(x => x.Id is not null and not UsbipdState.StandIn)
            .GroupBy(x => x.Id!).Select(group => Describe(group.Key, group.Select(x => x.Instance).ToList(), hid)).ToList();
    }

    static UsbDevice Describe(string id, IReadOnlyList<string> instances, IReadOnlyList<string> hid)
    {
        var classes = new List<string>();
        var kinds = new List<string>();
        var parts = new List<string>();
        string? name = null;
        foreach (var instance in instances)
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instance}");
            classes.AddRange(key?.GetValue("CompatibleIDs") as string[] ?? []);
            if (key?.GetValue("Class") is string kind) kinds.Add(kind);
            if (key?.GetValue("Service") is string service) kinds.Add(service);
            // The part for the whole device carries the product's own name; its pieces do not.
            if (!instance.Contains("&MI_", StringComparison.OrdinalIgnoreCase))
                name = ReportedName(instance) ?? (key?.GetValue("FriendlyName") ?? key?.GetValue("DeviceDesc"))?.ToString()?.Split(';')[^1];
        }
        foreach (var part in hid.Where(h => UsbId.FromInstance(h) == id))
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{part}");
            parts.AddRange(key?.GetValue("HardwareID") as string[] ?? []);
        }
        var (fit, keyboard, mouse, tablet) = UsbKinds.Judge(id, classes, kinds, parts);
        return new(id, string.IsNullOrWhiteSpace(name) ? $"이름 없는 장치 ({id})" : name.Trim(), fit, keyboard, mouse, tablet);
    }

    static string? ReportedName(string instance)
    {
        var description = new DevPropKey { Id = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Number = 4 };
        if (CM_Locate_DevNodeW(out var node, instance, 0) != 0) return null;
        var buffer = new byte[512];
        var size = buffer.Length;
        return CM_Get_DevNode_PropertyW(node, ref description, out _, buffer, ref size, 0) == 0 && size > 2
            ? Encoding.Unicode.GetString(buffer, 0, size - 2) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DevPropKey
    {
        public Guid Id;
        public int Number;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out int node, string instance, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_DevNode_PropertyW(int node, ref DevPropKey key, out int type, byte[] buffer, ref int size, int flags);

    /// <summary>Whether a keyboard or mouse other than this device is left on this PC.</summary>
    public (bool Keyboard, bool Mouse) OtherInput(string id)
    {
        var parts = id.Split('/');
        var own = $"VID_{Convert.ToInt32(parts[0], 16):X4}&PID_{Convert.ToInt32(parts[1], 16):X4}";
        var count = 0u;
        var size = (uint)Marshal.SizeOf<RawDevice>();
        if (GetRawInputDeviceList(null, ref count, size) != 0 || count == 0) return (false, false);
        var list = new RawDevice[count];
        if (GetRawInputDeviceList(list, ref count, size) == uint.MaxValue) return (false, false);
        bool keyboard = false, mouse = false;
        foreach (var device in list)
        {
            var length = 512u;
            var name = new StringBuilder((int)length);
            if (GetRawInputDeviceInfoW(device.Handle, 0x20000007, name, ref length) == uint.MaxValue) continue;
            var path = name.ToString();
            // Remote desktop's stand-in devices are not something to type on.
            if (path.Contains(own, StringComparison.OrdinalIgnoreCase) || path.Contains("RDP_", StringComparison.OrdinalIgnoreCase)) continue;
            keyboard |= device.Type == 1;
            mouse |= device.Type == 0;
        }
        return (keyboard, mouse);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RawDevice
    {
        public IntPtr Handle;
        public uint Type;
    }

    [DllImport("user32.dll")]
    static extern uint GetRawInputDeviceList([Out] RawDevice[]? list, ref uint count, uint size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetRawInputDeviceInfoW(IntPtr device, uint command, StringBuilder data, ref uint size);

    public InstalledApp? FindInstalledApp(string namePrefix)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var uninstall = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninstall is null) continue;
            foreach (var name in uninstall.GetSubKeyNames())
            {
                using var key = uninstall.OpenSubKey(name);
                if (key?.GetValue("DisplayName") is string display && display.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                    return new InstalledApp(display, key.GetValue("DisplayVersion") as string);
            }
        }
        return null;
    }

    public bool FileExists(string path) => File.Exists(path);

    public string? ReadTextOrNull(string path)
    {
        try
        {
            // Sunshine keeps its log open for writing, so others' writing has to be allowed while reading.
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public async Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("프로그램을 시작하지 못했습니다.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_commandTimeout);
        try
        {
            // Both at once: a program stops when nobody empties one of them.
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = await error;
            await process.WaitForExitAsync(timeout.Token);
            return new CommandResult(process.ExitCode, output, errors);
        }
        catch (OperationCanceledException)
        {
            // Only the helper command started above. Also when nobody waits for it any more, or it would stay.
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }   // it has just ended
            ct.ThrowIfCancellationRequested();
            throw new System.TimeoutException("명령이 시간 안에 끝나지 않았습니다.");
        }
    }

    public async Task<string?> HttpGetAsync(string url, CancellationToken ct = default)
    {
        try { return await Http.GetStringAsync(url, ct); }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_List_SizeW")]
    static extern int CM_Get_Device_ID_List_Size(out int length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_ListW")]
    static extern int CM_Get_Device_ID_List(string filter, [Out] char[] buffer, int length, uint flags);
}

public sealed class WindowsProgramStarter : IProgramStarter
{
    public IRunningProgram StartHelper(string exe, IReadOnlyList<string> args)
    {
        // Not through the shell, so that the process handle is ours from the start.
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new InvalidOperationException("프로그램을 시작하지 못했습니다.");
        KillOnClose.Add(process);
        Helpers[process.Id] = process;
        return new Running(process, tree: true);
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Process> Helpers = new();

    public bool IsHelper(int processId)
    {
        try
        {
            // Started here: known without asking Windows, which a stuck process may not answer.
            if (Helpers.TryGetValue(processId, out var own) && !own.HasExited) return true;
            using var process = Process.GetProcessById(processId);
            return CommandLine(process) is { } line && OpenMoonlight.IsLeftoverHelper(line, process.MainWindowTitle);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Ends helpers an earlier launcher left without a window. Returns how many.</summary>
    public int EndLeftoverHelpers(string moonlightExe)
    {
        var ended = 0;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(moonlightExe)))
            using (process)
            {
                try
                {
                    if (!string.Equals(process.MainModule?.FileName, moonlightExe, StringComparison.OrdinalIgnoreCase)) continue;
                    if (CommandLine(process) is not { } line || !OpenMoonlight.IsLeftoverHelper(line, process.MainWindowTitle)) continue;
                    process.Kill(entireProcessTree: true);
                    if (process.WaitForExit(3000)) ended++;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or AggregateException) { }
            }
        return ended;
    }

    static string? CommandLine(Process process)
    {
        const int ProcessCommandLineInformation = 60;
        _ = NtQueryInformationProcess(process.Handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out var size);
        if (size <= 0) return null;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            // The answer is a UNICODE_STRING: length, then a pointer into the same buffer.
            return NtQueryInformationProcess(process.Handle, ProcessCommandLineInformation, buffer, size, out _) == 0
                ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, IntPtr.Size), Marshal.ReadInt16(buffer) / 2) : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int kind, IntPtr data, int size, out int needed);

    public IRunningProgram Start(string exe, IReadOnlyList<string> args)
    {
        // ShellExecute lets Windows show its own approval prompt when a program needs one.
        var info = new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return new Running(Process.Start(info) ?? throw new InvalidOperationException("프로그램을 시작하지 못했습니다."));
    }

    public IReadOnlyList<IRunningProgram> RunningNamed(string name) =>
        System.Diagnostics.Process.GetProcessesByName(name).Select(p => (IRunningProgram)new Running(p)).ToList();

    sealed class Running(Process process, bool tree = false) : IRunningProgram
    {
        public bool HasExited => process.HasExited;
        public int Id => process.Id;
        public DateTime StartedUtc => process.StartTime.ToUniversalTime();
        public int ExitCode => process.ExitCode;

        public Task WaitForExitAsync(CancellationToken ct) => process.WaitForExitAsync(ct);

        public string? WindowTitle
        {
            get
            {
                try
                {
                    process.Refresh();
                    return process.HasExited ? null : process.MainWindowTitle;
                }
                catch (InvalidOperationException) { return null; }
            }
        }

        public bool CloseWindow()
        {
            try
            {
                process.Refresh();
                return !process.HasExited && process.CloseMainWindow();
            }
            catch (InvalidOperationException) { return false; }
        }

        public string? StopError { get; private set; }

        public bool TryStop()
        {
            try
            {
                StopError = null;
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: tree);
                    if (!process.WaitForExit(3000)) StopError = "3초 안에 끝나지 않음";
                }
                return process.HasExited;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or AggregateException)
            {
                var cause = (ex as AggregateException)?.InnerExceptions.FirstOrDefault() ?? ex;
                StopError = cause is System.ComponentModel.Win32Exception win
                    ? $"Win32 오류 {win.NativeErrorCode}" : cause.GetType().Name;
                return false;
            }
        }
    }
}
