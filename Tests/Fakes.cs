using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>A pretend PC, so that "off" and "broken" states are tested without turning anything off.</summary>
sealed class FakeProbe : ISystemProbe
{
    public static readonly KnownPaths Paths = new("tailscale.exe", "Moonlight.exe", "sunshine.conf");

    public string MachineName { get; set; } = "DESKTOP";
    public HashSet<string> Files { get; } = ["tailscale.exe", "Moonlight.exe"];
    public Dictionary<string, ServiceInfo> Services { get; } = new()
    {
        ["SunshineService"] = new("SunshineService", true),
        ["WTabletServicePro"] = new("WTabletServicePro", true),
    };
    public List<ProcessInfo> Processes { get; } = [];
    public HashSet<int> Ports { get; } = [];
    public List<string> Usb { get; } = [];
    public string Tailscale { get; set; } = TailscaleJson(online: true);
    public string? ServerInfo { get; set; } = "<root status_code=\"200\"><hostname>pc</hostname><state>SUNSHINE_SERVER_FREE</state></root>";
    public bool ThrowOnUsb { get; set; }

    public ServiceInfo? GetService(string name) => Services.GetValueOrDefault(name);
    public IReadOnlyList<ProcessInfo> FindProcesses(string prefix) =>
        Processes.Where(p => p.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
    public bool IsTcpListening(int port) => Ports.Contains(port);
    public IReadOnlyList<string> PresentUsbIds() => ThrowOnUsb ? throw new InvalidOperationException("broken") : Usb;
    public Dictionary<string, string> Versions { get; } = new()
    {
        ["Wacom"] = "6.4", ["Moonlight"] = "6.1.0", ["Sunshine"] = "2026.516.143833",
    };
    public InstalledApp? FindInstalledApp(string prefix) =>
        Versions.TryGetValue(prefix, out var version) ? new(prefix, version) : null;
    public bool FileExists(string path) => Files.Contains(path);
    public Dictionary<string, string> Texts { get; } = [];
    public string? ReadTextOrNull(string path) => Texts.GetValueOrDefault(path);
    public Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default) =>
        Task.FromResult(new CommandResult(0, Tailscale));
    public Task<string?> HttpGetAsync(string url, CancellationToken ct = default) => Task.FromResult(ServerInfo);
    public static string TailscaleJson(bool online, string state = "Running") => $$"""
        {"BackendState":"{{state}}","Peer":{"k1":{"HostName":"LAPTOP","OS":"windows","Online":{{(online ? "true" : "false")}},
        "Active":true,"CurAddr":"192.168.0.5:41641","Relay":"tok","TailscaleIPs":["100.0.0.2"]},
        "k2":{"HostName":"phone","OS":"android","Online":true,"TailscaleIPs":["100.0.0.3"] } } }
        """;
}

/// <summary>Lends devices without any program, so that a session can be tried by itself.</summary>
sealed class FakeTransport : ITabletTransport
{
    /// <summary>Why it cannot be lent, or null.</summary>
    public Func<string?> Share = () => null;
    public bool Set = true;
    public int Shares, Releases;
    public bool On { get; private set; }
    public int Port => UsbipTransport.UsbipPort;
    public string NotYet => "아직 연결되지 않음";
    public bool AlreadyOn { get; set; }
    public void Begin() { }
    public bool Ready(IReadOnlyList<UsbPick> picks) => Set;
    public Task<string?> ShareAsync(ISharing session, IReadOnlyList<UsbPick> picks, string hostIp, IProgress<string> progress, CancellationToken ct)
    {
        Shares++;
        var problem = Share();
        On = problem is null;
        return Task.FromResult(problem);
    }
    public string Release()
    {
        if (!On || AlreadyOn) return "";
        On = false;
        Releases++;
        return " 장치를 돌려놓음";
    }
    public IRunningProgram? FindLeftover() => null;
    public string ReleaseLeftover() => "";
}
