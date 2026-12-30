using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using RemoteLauncher.Core;

namespace RemoteLauncher.Adapters;

static class AppData
{
    public static string File(string name) => Path.Combine(DataFolder.Settings, name);

    public static T? Read<T>(string name) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(System.IO.File.ReadAllText(File(name))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Write<T>(string name, T value)
    {
        SafeFile.Write(File(name), JsonSerializer.Serialize(value));
    }
}

public sealed class FileChangeJournal : IChangeJournal
{
    const string Name = "changes.json";
    static HashSet<string> Load() => AppData.Read<HashSet<string>>(Name) ?? [];
    public bool Contains(string id) => Load().Contains(id);
    public void Add(string id) { var all = Load(); all.Add(id); AppData.Write(Name, all); }
    public void Remove(string id) { var all = Load(); all.Remove(id); AppData.Write(Name, all); }
    public string? Find(string prefix) => Load().FirstOrDefault(e => e.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Drops entries nobody can take back any more.</summary>
    public static void KeepOnly(Func<string, bool> known)
    {
        var all = Load();
        if (all.RemoveWhere(e => !known(e)) > 0) AppData.Write(Name, all);
    }
}

/// <summary>What Windows says about who signed a file.</summary>
public static class Signatures
{
    /// <summary>Windows accepts the signature of the file, and the signer is the expected company.</summary>
    public static bool IsSignedBy(string path, string publisher) => SignerOf(path) == publisher;

    /// <summary>The signer's name, only when Windows accepts the signature.</summary>
    public static string? SignerOf(string path)
    {
        var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = path };
        var filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        try
        {
            Marshal.StructureToPtr(file, filePointer, false);
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(),
                UiChoice = 2,          // no windows
                UnionChoice = 1,       // a file
                File = filePointer,
            };
            var genericVerify = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(new IntPtr(-1), ref genericVerify, ref data) != 0) return null;
        }
        finally
        {
            Marshal.DestroyStructure<TrustFile>(filePointer);
            Marshal.FreeHGlobal(filePointer);
        }
#pragma warning disable SYSLIB0057 // the only API that reads the signer of a signed program
        using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        return NameOf(certificate);
    }

    public static string NameOf(X509Certificate2 certificate) => certificate.GetNameInfo(X509NameType.SimpleName, false);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TrustFile
    {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Path;
        public IntPtr Handle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint Size;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll")]
    static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}

/// <summary>The real Sunshine files. Paths are fixed here and never taken from the command line,
/// because this code runs as administrator.</summary>
public sealed class WindowsSunshineSystem : ISunshineSystem
{
    const string BackupPattern = "sunshine.conf.launcher-bak-*";

    static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sunshine", "config");
    static string Config => Path.Combine(Folder, "sunshine.conf");

    public string ReadConfig() => System.IO.File.Exists(Config) ? System.IO.File.ReadAllText(Config) : "";

    public string? ReadLog() => new WindowsProbe().ReadTextOrNull(Path.Combine(Folder, "sunshine.log"));

    public void WriteConfig(string text) => SafeFile.Write(Config, text);

    public void Backup(string text)
    {
        System.IO.File.WriteAllText(
            Path.Combine(Folder, $"sunshine.conf.launcher-bak-{DateTime.Now:yyyyMMdd-HHmmss-fff}"), text, new UTF8Encoding(false));
        DropOldCopies();
    }

    static void DropOldCopies()
    {
        try
        {
            var names = Directory.GetFiles(Folder, "sunshine.conf.launcher-*").Select(f => Path.GetFileName(f));
            foreach (var name in SunshineBackups.ToRemove(names)) System.IO.File.Delete(Path.Combine(Folder, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the new copy is what matters
    }

    public static string? LatestBackupPath() => Directory.Exists(Folder)
        ? Directory.GetFiles(Folder, BackupPattern).OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault()
        : null;

    public string? LatestBackup() => LatestBackupPath() is { } path ? System.IO.File.ReadAllText(path) : null;

    public void RetireBackup()
    {
        if (LatestBackupPath() is { } path)
            System.IO.File.Move(path, Path.Combine(Folder, "sunshine.conf.launcher-used-" + Path.GetFileName(path).Split("launcher-bak-")[1]));
    }

    public void KeepCopy(string text)
    {
        System.IO.File.WriteAllText(
            Path.Combine(Folder, $"sunshine.conf.launcher-before-undo-{DateTime.Now:yyyyMMdd-HHmmss-fff}"), text, new UTF8Encoding(false));
        DropOldCopies();
    }

    public async Task<bool> RestartAsync(CancellationToken ct)
    {
        try
        {
            using var service = new ServiceController("SunshineService");
            var wait = TimeSpan.FromSeconds(30);
            if (service.Status != ServiceControllerStatus.Stopped)
            {
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, wait);
            }
            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, wait);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or System.ServiceProcess.TimeoutException)
        {
            return false;
        }

        // A running service is not enough: a bad setting can stop Sunshine itself.
        var probe = new WindowsProbe();
        var port = 47989;
        foreach (var line in ReadConfig().Split('\n'))
        {
            var parts = line.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim() == "port" && int.TryParse(parts[1].Trim(), out var value)) port = value;
        }
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(1000, ct);
            if (await probe.HttpGetAsync($"http://127.0.0.1:{port}/serverinfo", ct) is not null) return true;
        }
        return false;
    }
}

/// <summary>Starts this program again as administrator for one fixed job and reads the result from its exit code.</summary>
public sealed class ElevatedSunshine : IElevatedSunshine
{
    public const string Argument = "--sunshine";
    const int ExitBase = 40;

    public bool HasBackup()
    {
        try { return WindowsSunshineSystem.LatestBackupPath() is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public async Task<SunshineOutcome> RunAsync(bool undo, CancellationToken ct = default)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        info.ArgumentList.Add(Argument);
        info.ArgumentList.Add(undo ? "undo" : "apply");
        try
        {
            using var process = Process.Start(info)!;
            await process.WaitForExitAsync(ct);
            var outcome = (SunshineOutcome)(process.ExitCode - ExitBase);
            return Enum.IsDefined(outcome) ? outcome : SunshineOutcome.Failed;
        }
        catch (Win32Exception)   // the approval prompt was declined
        {
            return SunshineOutcome.Failed;
        }
    }

    /// <summary>The administrator side. Returns the process exit code.</summary>
    public static int RunElevated(string action)
    {
        try
        {
            var system = new WindowsSunshineSystem();
            var task = action switch
            {
                "apply" => Task.Run(() => SunshineSetup.ApplyAsync(system)),
                "undo" => Task.Run(() => SunshineSetup.UndoAsync(system)),
                _ => Task.FromResult(SunshineOutcome.Failed),
            };
            return ExitBase + (int)task.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ExitBase + (int)SunshineOutcome.Failed;
        }
    }
}
