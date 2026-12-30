namespace RemoteLauncher.Core;

/// <summary>For the looks nobody asked for. What starts a program or asks over the network is asked at most every
/// half minute and answered from memory in between; while <paramref name="paused"/> says so (a remote session is
/// on) it is not asked again at all. Everything else is read from Windows directly, every time.</summary>
public sealed class PacedProbe(ISystemProbe inner, Func<bool> paused, TimeProvider? clock = null) : ISystemProbe, IHostChanges
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    sealed record Kept(Task Answer, DateTimeOffset At, bool Stale);

    readonly Dictionary<string, Kept> _kept = [];
    int _asked;

    /// <summary>How often a program was started or the network asked, for measuring.</summary>
    public int Asked => _asked;

    DateTimeOffset Time => (clock ?? TimeProvider.System).GetUtcNow();

    /// <summary>The next look asks again, also during a session. For what the user pressed or what has changed.</summary>
    /// <param name="olderThan">Leaves alone what was read more recently than this.</param>
    public void Forget(TimeSpan olderThan = default)
    {
        lock (_kept)
            foreach (var (key, kept) in _kept.ToList())
                if (Time - kept.At >= olderThan) _kept[key] = kept with { Stale = true };
    }

    /// <summary>For a check the user asked for: always asks, and what it hears is remembered here.</summary>
    public Direct Now => new(this);

    Task<T> Ask<T>(string key, Func<Task<T>> ask, bool now, CancellationToken ct)
    {
        lock (_kept)
        {
            // An answer still on its way is waited for by everybody: two of the same never run at once.
            if (_kept.TryGetValue(key, out var kept)
                && (!kept.Answer.IsCompleted || !now && !kept.Stale && (paused() || Time - kept.At < Every)))
                return ((Task<T>)kept.Answer).WaitAsync(ct);
            _asked++;
            // A failure is remembered too, so that a program that hangs is not started again every few seconds.
            var answer = Task.Run(ask, CancellationToken.None);
            _ = answer.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _kept[key] = new(answer, Time, false);
            return answer.WaitAsync(ct);
        }
    }

    Task<CommandResult> Run(string exe, IReadOnlyList<string> args, bool now, CancellationToken ct) =>
        Ask($"{exe}\n{string.Join('\n', args)}", () => inner.RunAsync(exe, args, CancellationToken.None), now, ct);

    Task<string?> Get(string url, bool now, CancellationToken ct) => Ask(url, () => inner.HttpGetAsync(url, CancellationToken.None), now, ct);

    public Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default) => Run(exe, args, false, ct);
    public Task<string?> HttpGetAsync(string url, CancellationToken ct = default) => Get(url, false, ct);

    public string MachineName => inner.MachineName;
    public ServiceInfo? GetService(string name) => inner.GetService(name);
    public IReadOnlyList<ProcessInfo> FindProcesses(string namePrefix) => inner.FindProcesses(namePrefix);
    public bool IsTcpListening(int port) => inner.IsTcpListening(port);
    public IReadOnlyList<TcpRow> TcpConnections() => inner.TcpConnections();
    public IReadOnlyList<string> PresentUsbIds() => inner.PresentUsbIds();
    public IReadOnlyList<UsbDevice> UsbDevices() => inner.UsbDevices();
    public InstalledApp? FindInstalledApp(string namePrefix) => inner.FindInstalledApp(namePrefix);
    public bool FileExists(string path) => inner.FileExists(path);
    public string? ReadTextOrNull(string path) => inner.ReadTextOrNull(path);

    public sealed class Direct(PacedProbe pace) : ISystemProbe, IHostChanges
    {
        public Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default) => pace.Run(exe, args, true, ct);
        public Task<string?> HttpGetAsync(string url, CancellationToken ct = default) => pace.Get(url, true, ct);
        public string MachineName => pace.MachineName;
        public ServiceInfo? GetService(string name) => pace.GetService(name);
        public IReadOnlyList<ProcessInfo> FindProcesses(string namePrefix) => pace.FindProcesses(namePrefix);
        public bool IsTcpListening(int port) => pace.IsTcpListening(port);
        public IReadOnlyList<TcpRow> TcpConnections() => pace.TcpConnections();
        public IReadOnlyList<string> PresentUsbIds() => pace.PresentUsbIds();
        public IReadOnlyList<UsbDevice> UsbDevices() => pace.UsbDevices();
        public InstalledApp? FindInstalledApp(string namePrefix) => pace.FindInstalledApp(namePrefix);
        public bool FileExists(string path) => pace.FileExists(path);
        public string? ReadTextOrNull(string path) => pace.ReadTextOrNull(path);
    }
}
