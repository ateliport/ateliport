using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ServiceProcess;
using Microsoft.Win32;
using RemoteLauncher.Core;

namespace RemoteLauncher.Adapters;

/// <summary>Gets one known file: kept only when its size and SHA-256 are the expected ones.</summary>
public static class PinnedDownload
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    public static bool Matches(string file, ComponentFile wanted)
    {
        using var stream = File.OpenRead(file);
        return stream.Length == wanted.Size && Convert.ToHexString(SHA256.HashData(stream)) == wanted.Sha256;
    }

    public static async Task<(string? File, string Problem)> GetAsync(ComponentFile wanted, string folder, HttpClient? http = null, CancellationToken ct = default)
    {
        var target = Path.Combine(folder, Path.GetFileName(wanted.Url.LocalPath));
        var partial = $"{target}.{Guid.NewGuid():N}.partial";
        try
        {
            Directory.CreateDirectory(folder);
            if (File.Exists(target) && Matches(target, wanted)) return (target, "");
            using (var reply = await (http ?? Http).GetAsync(wanted.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                reply.EnsureSuccessStatusCode();
                await using var from = await reply.Content.ReadAsStreamAsync(ct);
                await using var to = File.Create(partial);
                var buffer = new byte[81920];
                long all = 0;
                int read;
                while ((read = await from.ReadAsync(buffer, ct)) > 0)
                {
                    if ((all += read) > wanted.Size) break;   // not the file, and no reason to fill the disk
                    await to.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            if (!Matches(partial, wanted)) return (null, "받은 파일이 정해 둔 파일과 달라 버렸습니다. 잠시 뒤 다시 시도하세요.");
            File.Move(partial, target, overwrite: true);
            return (target, "");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (null, $"받지 못했습니다. 인터넷 연결을 확인하고 다시 누르세요. {Failure.Say(ex)}");
        }
        finally
        {
            if (File.Exists(partial)) File.Delete(partial);
        }
    }
}

/// <summary>usbipd-win and usbip-win2 as separate programs with installers of their own.</summary>
public sealed class WindowsComponentAdmin(KnownPaths paths) : IComponentAdmin
{
    public const string InstallArgument = "--usb-install";
    public const string RemoveArgument = "--usb-uninstall";
    const string RecordName = "components.json";
    const int ExitBase = 90;

    static bool Arm => RuntimeInformation.OSArchitecture == Architecture.Arm64;
    static string RecordPath(KnownPaths paths) => Path.Combine(paths.UsbipFolder, RecordName);

    /// <summary>Sleep and a shutdown with fast startup do not count: the drivers are not started anew by them.</summary>
    static DateTime Started() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    static bool IsPresent(UsbComponent c, KnownPaths paths) =>
        File.Exists(c.Kind == ComponentKind.Msi ? paths.UsbipdExe : paths.UsbipExe) || Version(c) is not null;

    static string? Version(UsbComponent c)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{c.Key}");
        return key?.GetValue("DisplayVersion") as string;
    }

    static string? Read(KnownPaths paths) => File.Exists(RecordPath(paths)) ? File.ReadAllText(RecordPath(paths)) : null;

    /// <summary>The launcher installed it, or began to.</summary>
    internal static bool Installed(UsbComponent c, KnownPaths paths) => ComponentRecord.Parse(Read(paths)).Find(c.Id) is not null;

    public bool Present(UsbComponent c) => IsPresent(c, paths);
    public DateTime StartedAt() => Started();

    public ComponentEntry? Entry(UsbComponent c)
    {
        try { return ComponentRecord.Parse(Read(paths)).Find(c.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public Task<(string? File, string Problem)> DownloadAsync(UsbComponent c, CancellationToken ct = default) =>
        PinnedDownload.GetAsync(c.File(Arm), Path.Combine(DataFolder.Local, "setup"), ct: ct);

    public async Task<ComponentOutcome?> InstallAsync(UsbComponent c, string file, CancellationToken ct = default)
    {
        var outcome = await Elevate([InstallArgument, c.Id, file], ct);
        if (outcome is ComponentOutcome.Done or ComponentOutcome.DoneRestart or ComponentOutcome.WrongFile)
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return outcome;
    }

    public Task<ComponentOutcome?> RemoveAsync(UsbComponent c, CancellationToken ct = default) => Elevate([RemoveArgument, c.Id], ct);

    static async Task<ComponentOutcome?> Elevate(string[] arguments, CancellationToken ct)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = await Task.Run(() => Process.Start(info)!, ct);
            await process.WaitForExitAsync(ct);
            var outcome = (ComponentOutcome)(process.ExitCode - ExitBase);
            return Enum.IsDefined(outcome) ? outcome : ComponentOutcome.Failed;
        }
        catch (Win32Exception ex) when (Failure.Declined(ex)) { return null; }
    }

    /// <summary>The administrator side. The path is only where the file is copied from: what runs is decided by the
    /// hash in the program itself.</summary>
    public static int RunElevated(string verb, string id, string source = "")
    {
        try
        {
            if (UsbComponents.Find(id) is not { } c) return ExitBase + (int)ComponentOutcome.Failed;
            var system = new ElevatedSystem(KnownPaths.Default());
            return ExitBase + (int)(verb == InstallArgument ? UsbComponents.Install(system, c, source) : UsbComponents.Remove(system, c));
        }
        catch (Exception) { return ExitBase + (int)ComponentOutcome.Failed; }
    }

    sealed class ElevatedSystem(KnownPaths paths) : IComponentSystem
    {
        static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

        public IUsbipPort Port { get; } = new WindowsUsbipAdmin.ElevatedPort(paths);
        public string? InstalledVersion(UsbComponent c) => Version(c);
        public bool Present(UsbComponent c) => IsPresent(c, paths);

        public bool WriteProtected()
        {
            Directory.CreateDirectory(paths.UsbipFolder);
            return FolderGuard.IsWriteProtected(paths.UsbipFolder);
        }

        public string TakeCopy(string source, UsbComponent c)
        {
            // Left when an installer took too long and still had it open.
            foreach (var old in Directory.GetFiles(paths.UsbipFolder, "setup-*.*").Where(f => Path.GetFileName(f).Length > 40))
                try { File.Delete(old); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var copy = Path.Combine(paths.UsbipFolder, $"setup-{Guid.NewGuid():N}{(c.Kind == ComponentKind.Msi ? ".msi" : ".exe")}");
            File.Copy(source, copy);
            return copy;
        }

        public bool Matches(string file, UsbComponent c) => PinnedDownload.Matches(file, c.File(Arm));
        public string? Signer(string file) => Signatures.SignerOf(file);
        public void Delete(string file) => File.Delete(file);
        public string? ReadRecord() => Read(paths);
        public void WriteRecord(string text) => File.WriteAllText(RecordPath(paths), text);
        public DateTime StartedAt() => Started();

        public int RunInstaller(UsbComponent c, string file) => Run(UsbComponents.Installer(c, file));

        public int RunUninstaller(UsbComponent c)
        {
            var folder = Path.GetDirectoryName(paths.UsbipExe)!;
            if (c.Kind == ComponentKind.Inno && !FolderGuard.IsWriteProtected(folder)) throw new InvalidOperationException("folder");
            var code = Run(UsbComponents.Uninstaller(c, folder));
            // Inno Setup's uninstaller goes on in a copy of itself after the first one has ended.
            for (var i = 0; i < 120 && IsPresent(c, paths); i++) Thread.Sleep(500);
            return code;
        }

        static int Run((string? Exe, string[] Arguments) command)
        {
            var info = new ProcessStartInfo(command.Exe ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe"))
            {
                UseShellExecute = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
            };
            foreach (var argument in command.Arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info)!;
            // A driver being installed is not broken off: when it takes too long it is only no longer waited for.
            return process.WaitForExit(Limit) ? process.ExitCode : throw new System.TimeoutException();
        }

        public bool StillSetUp(UsbComponent c) => c.Kind == ComponentKind.Msi && File.Exists(Path.Combine(paths.UsbipFolder, "setup.json"));

        public bool InUse(UsbComponent c)
        {
            string Ask(string exe, string argument)
            {
                var run = Task.Run(() => new WindowsProbe().RunAsync(exe, [argument])).GetAwaiter().GetResult();
                return run.ExitCode == 0 ? run.Output : throw new InvalidOperationException(argument);
            }
            if (c.Kind == ComponentKind.Msi) return File.Exists(paths.UsbipdExe) && UsbipdState.Parse(Ask(paths.UsbipdExe, "state")).Any(d => d.Client is not null);
            return File.Exists(paths.UsbipExe) && UsbipOutput.Ports(Ask(paths.UsbipExe, "port")).Count > 0;
        }
    }
}
