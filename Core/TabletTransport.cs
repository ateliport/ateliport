namespace RemoteLauncher.Core;

/// <summary>What a transport needs of the session that is starting.</summary>
public interface ISharing
{
    /// <summary>Waits without holding up the window, and says what may be going on when it takes long.</summary>
    Task<T> Patient<T>(Task<T> work, IProgress<string> progress, CancellationToken ct);
}

/// <summary>The laptop's side of lending the USB devices: switched on with a session and off with it.</summary>
public interface ITabletTransport
{
    /// <summary>The port the desktop is connected to while it has a device.</summary>
    int Port { get; }
    /// <summary>Said when the desktop has not taken a device after the usual time.</summary>
    string NotYet { get; }
    /// <summary>What the laptop sees in place of a device while the desktop has it, or null when nothing changes.</summary>
    string? StandIn => null;
    /// <summary>Which of the devices that address has now, or null when it cannot be told.</summary>
    Task<IReadOnlySet<string>?> TakenAsync(string hostIp, CancellationToken ct) => Task.FromResult<IReadOnlySet<string>?>(null);
    /// <summary>Somebody else had the server on, so it is not switched off at the end.</summary>
    bool AlreadyOn { get; }
    /// <summary>Forgets what an earlier start left in memory.</summary>
    void Begin();
    /// <summary>Set up to lend these devices and nothing else. Asked every second, so it is a quick look.</summary>
    bool Ready(IReadOnlyList<UsbPick> picks);
    /// <summary>Null when done, or when the user chose to go on without it. Otherwise why not.</summary>
    Task<string?> ShareAsync(ISharing session, IReadOnlyList<UsbPick> picks, string hostIp, IProgress<string> progress, CancellationToken ct);
    /// <summary>Switches off what <see cref="ShareAsync"/> switched on. Returns what to add to the message.</summary>
    string Release();
    IRunningProgram? FindLeftover();
    string ReleaseLeftover();
}
