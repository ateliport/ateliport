namespace RemoteLauncher.Core;

public enum Role { Host, Client }

public enum Level { Ok, Problem, Unknown }

public sealed record CheckResult(string Id, string Title, Level Level, string Detail, string? Hint = null);

public sealed record ServiceInfo(string Name, bool Running);

public sealed record ProcessInfo(int Id, string Name, string? Path);

public sealed record InstalledApp(string Name, string? Version);

/// <param name="Error">What it wrote as errors, for the log only.</param>
public sealed record CommandResult(int ExitCode, string Output, string Error = "");

/// <summary>Read-only view of the PC. Checks never change anything through this.
/// A method that cannot read its source throws, and the check shows "확인 불가".</summary>
public interface ISystemProbe
{
    string MachineName { get; }
    ServiceInfo? GetService(string name);
    IReadOnlyList<ProcessInfo> FindProcesses(string namePrefix);
    bool IsTcpListening(int port);
    IReadOnlyList<string> PresentUsbIds();
    /// <summary>The TCP connections that are open now, read from Windows without starting a program.</summary>
    IReadOnlyList<TcpRow> TcpConnections() => [];
    /// <summary>The USB devices plugged in, one per product.</summary>
    IReadOnlyList<UsbDevice> UsbDevices() => PresentUsbIds().Select(UsbId.FromInstance).OfType<string>().Distinct()
        .Select(id => new UsbDevice(id, id)).ToList();
    InstalledApp? FindInstalledApp(string namePrefix);
    bool FileExists(string path);
    string? ReadTextOrNull(string path);
    Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default);
    Task<string?> HttpGetAsync(string url, CancellationToken ct = default);
}
