namespace RemoteLauncher.Core;

public interface IRunningProgram
{
    Task WaitForExitAsync(CancellationToken ct);
    /// <summary>False when the program could not be stopped (for example it runs as administrator).</summary>
    bool TryStop();
    /// <summary>Why the last <see cref="TryStop"/> said no.</summary>
    string? StopError => null;
    bool HasExited { get; }
    int Id { get; }
    DateTime StartedUtc { get; }
    /// <summary>Only meaningful after the program has ended.</summary>
    int ExitCode { get; }
    /// <summary>Title of the program's visible window, or null.</summary>
    string? WindowTitle => null;
    /// <summary>Asks the window to close, as its own close button would. False when there is no window.</summary>
    bool CloseWindow() => false;
}

public interface IProgramStarter
{
    IRunningProgram Start(string exe, IReadOnlyList<string> args);
    /// <summary>For a helper the launcher asks something ("list", "pair"). It must not outlive the launcher,
    /// and stopping it stops whatever it started. Never for the stream window.</summary>
    IRunningProgram StartHelper(string exe, IReadOnlyList<string> args) => Start(exe, args);
    /// <summary>Programs of that name that are running now, whoever started them.</summary>
    IReadOnlyList<IRunningProgram> RunningNamed(string name) => [];
    /// <summary>One of the launcher's own "list" or "pair" processes. It is not a connection and never stands
    /// in the way of one, even when it cannot be ended.</summary>
    bool IsHelper(int processId) => false;
}

public sealed record SessionResult(bool Success, string Message);

/// <summary>Written while a USB server started by the launcher is running.
/// The start time tells it apart from another process that later got the same number.</summary>
public sealed record ServerMarker(int ProcessId, DateTime StartedUtc, string Exe);

public interface ISessionStore
{
    ServerMarker? Load();
    void Save(ServerMarker marker);
    void Clear();
}

/// <summary>
/// Stage 2 (laptop side): share the USB devices, run Moonlight, take them back when Moonlight closes.
/// How a device gets to the desktop is the transport's business.
/// Only a USB server started here is stopped here.
/// </summary>
public sealed class ClientSession(
    ISystemProbe probe, IProgramStarter starter, KnownPaths paths, ISessionStore store, ITabletTransport transport,
    TimeSpan? watchEvery = null, TimeSpan? slowAfter = null, Action<string>? tablet = null, TimeSpan? tabletGrace = null,
    Func<CancellationToken, Task<IReadOnlyList<string>>>? stream = null,
    TimeSpan? tabletLimit = null, Func<UsbUse>? use = null, Action<StreamMoment>? moment = null) : ISharing
{
    /// <summary>Whoever listens only dresses the screen: its failing changes nothing here.</summary>
    void Tell(StreamMoment what)
    {
        try { moment?.Invoke(what); }
        catch (Exception ex) { Failure.Say(ex); }
    }

    public static string Connected => L.Connected;
    public static string Reconnecting => L.Reconnecting;
    bool _reconnect;

    /// <summary>Set once a stream window was seen, which is the sign that the host let us in.</summary>
    public bool WasConnected { get; private set; }

    /// <summary>Set once Moonlight was opened for the stream.</summary>
    public bool MoonlightStarted { get; private set; }

    /// <summary>Closes only Moonlight and opens it again with the current settings. The USB devices stay lent and
    /// the programs on the host keep running.</summary>
    public bool Reconnect()
    {
        if (_moonlight is not { HasExited: false } moonlight) return false;
        _reconnect = true;
        if (moonlight.CloseWindow()) return true;
        return _reconnect = false;
    }
    public static string Running => L.MoonlightRunning;
    public static string Ending => L.Ending;
    public static string TabletConnecting => L.TabletConnecting;
    public static string TabletConnected => L.TabletConnected;
    public static string ScreenOnly => L.ScreenOnly;
    public static string UsbUnset => $"USB 전달 설정이 끝나지 않아 화면만 연결합니다. {L.Setup.Named("에서", "화면")} 저장하세요.";
    public const string Linked = "본체에 연결됨.";
    public const string LinkedHint = "안 되면 본체에 그 장치의 드라이버가 필요한지 확인하세요.";
    public const string PenHint = "필압이 안 되면 본체에 타블렛 제조사 드라이버가 있는지 확인하세요.";
    public const string Unplugged = "꽂으면 자동으로 연결합니다.";
    public const string TabletSlow = "조금 더 걸리고 있습니다. 최대 30초쯤 걸릴 수 있습니다.";
    readonly TimeSpan _tabletGrace = tabletGrace ?? TimeSpan.FromSeconds(20);
    // The host looks for the server at its own pace; up to here that is waiting, after it something to check.
    readonly TimeSpan _tabletLimit = tabletLimit ?? TimeSpan.FromSeconds(30);
    public static string Slow => $"시간이 걸리고 있습니다. Windows 확인 창(관리자 승인, 방화벽, 보안 경고)이 떠 있으면 확인해 주세요. 그만두려면 {L.Cancel.Named("를")} 누르세요.";
    readonly TimeSpan _slowAfter = slowAfter ?? TimeSpan.FromSeconds(5);

    /// <summary>Set when a start was cancelled while Windows had not yet returned from it.
    /// It finishes once that start does, after switching off what came up.</summary>
    public Task? Abandoned { get; private set; }

    /// <summary>Set when the last start failed because the USB server could not be switched on.</summary>
    public bool ServerFailed { get; private set; }

    /// <summary>Set when the user chose to see the screen without lending anything.</summary>
    public bool WithoutTablet { get; private set; }
    readonly TimeSpan _watchEvery = watchEvery ?? TimeSpan.FromSeconds(1);
    IRunningProgram? _moonlight;

    public async Task<SessionResult> RunAsync(TailscalePeer? host, IProgress<string> progress, CancellationToken ct = default)
    {
        if (host is null || !host.Online || host.Ip.Length == 0)
            return new(false, $"본체가 온라인이 아닙니다. 본체의 전원과 Tailscale을 확인하세요.");
        if (!probe.FileExists(paths.MoonlightExe))
            return new(false, "Moonlight가 설치되어 있지 않습니다.");
        if (probe.FindProcesses("Moonlight").Any(p => !starter.IsHelper(p.Id)))
            return new(false, "Moonlight가 이미 켜져 있습니다. 닫고 다시 눌러 주세요.");

        transport.Begin();
        _hostIp = host.Ip;
        var released = "";
        try
        {
            _problem = null;
            // Read once: a switch turned from here on differs from what is remembered, and is followed once connected.
            var wanted = Wanted();
            if (wanted)
            {
                if (await ShareOrSay(progress, ct) == Cancelled) return new(false, Cancelled);
            }
            else
            {
                WithoutTablet = use is not null;
                released = transport.ReleaseLeftover();   // a server left on earlier would still lend them
            }
            _shared = wanted;

            progress.Report("Moonlight를 여는 중…");
            do
            {
                _reconnect = false;
                IReadOnlyList<string> extra = stream is null ? [] : await stream(ct);
                Tell(StreamMoment.Opening);
                // Without "optimize game settings" Sunshine does not change the host's resolution to the laptop's.
                var moonlight = await Start(
                    () => starter.Start(paths.MoonlightExe, ["stream", host.Ip, "Desktop", "--game-optimization", "--no-quit-after", .. extra]), progress, ct);
                _moonlight = moonlight;
                MoonlightStarted = true;
                Tell(StreamMoment.Started);
                await Watch(moonlight, host.Ip, progress, ct);
                if (!_reconnect) Tell(StreamMoment.Ended);
                if (_reconnect)
                {
                    _moonlight = null;
                    progress.Report(Reconnecting);
                }
            }
            while (_reconnect);
            released = transport.Release();
            return new(true, L.Ended + (WithoutTablet ? $" USB 장치는 연결하지 않았습니다.{(_problem is null ? "" : " " + _problem)}" : "") + (transport.AlreadyOn && !WithoutTablet ? " 원래 켜져 있던 USB 서버는 그대로 두었습니다." : released));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            released = transport.Release();
            return new(false, L.Cancelled + released);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Before Moonlight is started, what failed is the USB server.
            ServerFailed = _moonlight is null && !transport.AlreadyOn;
            released = transport.Release();
            if (ServerFailed && Failure.Declined(ex))
                return new(false, $"관리자 승인이 취소되어 USB 공유를 켜지 못했습니다. {L.Connect.Named("을")} 다시 눌러 주세요." + released);
            return new(false, $"실행하지 못했습니다. {Failure.Say(ex)}{released}");
        }
        finally
        {
            _moonlight = null;
            // Also covers cancellation: a server started here is never left behind silently.
            transport.Release();
        }
    }

    bool _shared;
    string _hostIp = "";

    bool Wanted() => use is null || use() is { On: true, Picks: { Count: > 0 } picks } && transport.Ready(picks);

    static string Cancelled => L.Cancelled;
    string? _problem;

    /// <summary>Whatever goes wrong with USB, the screen is still to start. The reason is kept and shown.
    /// Only the user's own cancel comes back.</summary>
    async Task<string?> ShareOrSay(IProgress<string> progress, CancellationToken ct)
    {
        string? failed;
        try { failed = await transport.ShareAsync(this, use?.Invoke().Picks ?? [], _hostIp, progress, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failed = Failure.Declined(ex) ? "관리자 승인이 취소되어 USB 공유를 켜지 못했습니다."
                : $"USB 공유를 켜지 못했습니다. {Failure.Say(ex)}";
        }
        if (failed is null) return null;
        if (failed == Cancelled) return failed;
        ServerFailed = true;
        WithoutTablet = true;
        var left = transport.Release();
        _problem = failed + left;
        tablet?.Invoke(_problem);
        return _problem;
    }

    sealed class Forward(Action<string> to) : IProgress<string>
    {
        public void Report(string value) => to(value);
    }

    /// <summary>The switch can be turned while the screen is on; only the USB server starts or stops.</summary>
    async Task FollowSwitch(CancellationToken ct)
    {
        if (use is null) return;
        var wanted = Wanted();
        if (wanted == _shared) return;
        _shared = wanted;
        if (wanted)
        {
            WithoutTablet = false;
            _problem = null;
            await ShareOrSay(new Forward(text => tablet?.Invoke(text)), ct);
        }
        else
        {
            WithoutTablet = true;
            var left = transport.Release();
            if (transport.AlreadyOn) tablet?.Invoke("직접 켠 USB 서버는 끄지 않습니다.");
            else if (left.Length > 0) tablet?.Invoke(left.Trim());
        }
    }

    /// <summary>What was last said of each device, by its number.</summary>
    public IReadOnlyDictionary<string, string> DeviceLines { get; private set; } = new Dictionary<string, string>();

    /// <summary>What is said about the USB devices while connected. With several, one line for each.</summary>
    async Task<string> UsbLines(bool linked, Dictionary<string, DateTime> since, CancellationToken ct)
    {
        if (_problem is not null && use?.Invoke().On != false) return _problem;
        TimeSpan Waited(string id)
        {
            since.TryAdd(id, DateTime.UtcNow);
            return DateTime.UtcNow - since[id];
        }
        string? Late(TimeSpan waited) => waited < _tabletGrace ? TabletConnecting : waited < _tabletLimit ? TabletSlow : transport.NotYet;
        if (use is null) return linked ? TabletConnected : Late(Waited(""))!;
        var now = use();
        if (!now.On) return ScreenOnly;
        if (now.Picks.Count == 0 || !transport.Ready(now.Picks)) return UsbUnset;
        var present = PresentIds();
        // Each device that is lent has one stand-in here. With fewer of those than devices that are away, some are
        // unplugged, and only the server knows which: it is asked when that changes, not at every look.
        var away = now.Picks.Where(p => !present.Contains(p.Id)).Select(p => p.Id).ToList();
        var standIns = transport.StandIn is { } standIn ? present.Count(standIn.Equals) : 0;
        IReadOnlySet<string>? taken = null;
        if (linked && standIns > 0 && away.Count > standIns)
        {
            var key = $"{standIns}:{string.Join(',', away)}";
            if (key != _takenAt) (_taken, _takenAt) = (await transport.TakenAsync(_hostIp, ct), key);
            taken = _taken;
        }
        var lines = new List<string>();
        var each = new Dictionary<string, string>();
        var late = false;
        foreach (var pick in now.Picks)
        {
            var here = present.Contains(pick.Id);
            var given = taken?.Contains(pick.Id) ?? linked && (transport.StandIn is null || !here && standIns > 0);
            string line;
            if (given)
            {
                since.Remove(pick.Id);
                line = now.Picks.Count > 1 ? Linked : $"{Linked} {(pick.Tablet ? PenHint : LinkedHint)}";
            }
            else if (!here)
            {
                since.Remove(pick.Id);   // plugged in again it is new
                line = Unplugged;
            }
            else
            {
                var waited = Waited(pick.Id);
                line = Late(waited)!;
                if (now.Picks.Count > 1)
                {
                    late |= waited >= _tabletLimit;
                    line = waited < _tabletLimit ? "연결하는 중입니다." : "아직 연결되지 않았습니다.";
                }
            }
            each[pick.Id] = given ? Linked : here ? "연결하는 중입니다." : Unplugged;
            lines.Add(now.Picks.Count > 1 ? $"{pick.Name}: {line}" : line);
        }
        DeviceLines = each;
        if (late) lines.Add(transport.NotYet);
        return string.Join('\n', lines);
    }

    IReadOnlySet<string>? _taken;
    string _takenAt = "";

    IReadOnlyList<TcpRow> Connections()
    {
        try { return probe.TcpConnections(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; }
    }

    IReadOnlyList<string> PresentIds()
    {
        try { return probe.PresentUsbIds().Select(UsbId.FromInstance).OfType<string>().ToList(); }
        catch (InvalidOperationException) { return []; }
    }

    /// <summary>Waits without holding up the window, and says what may be going on when it takes long.</summary>
    public async Task<T> Patient<T>(Task<T> work, IProgress<string> progress, CancellationToken ct)
    {
        if (await Task.WhenAny(work, Task.Delay(_slowAfter, ct)) != work && !ct.IsCancellationRequested)
        {
            Tell(StreamMoment.Waiting);
            progress.Report(Slow);
        }
        return await work.WaitAsync(ct);
    }

    /// <summary>Starting a program does not return while Windows is asking about it, so it is done off the
    /// window's thread. If the user gives up first, whatever comes up later is switched off.</summary>
    public async Task<IRunningProgram> Start(Func<IRunningProgram> start, IProgress<string> progress, CancellationToken ct)
    {
        var starting = Task.Run(start, CancellationToken.None);
        try
        {
            return await Patient(starting, progress, ct);
        }
        catch (OperationCanceledException)
        {
            Abandoned = starting.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) t.Result.TryStop();
                else _ = t.Exception;   // the user already gave up on it
            }, TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>The Moonlight of the stream that is on, or null.</summary>
    public int? StreamProcessId => _moonlight?.Id;

    /// <summary>True until Moonlight has been started; giving up is only safe before that.</summary>
    public bool Starting => _moonlight is null;

    /// <summary>Closes the Moonlight this session started. That disconnects only; programs on the host keep running.</summary>
    public bool EndStream() => _moonlight is { HasExited: false } moonlight && moonlight.CloseWindow();

    /// <summary>Waits for Moonlight to end. Moonlight names its stream window "host - Moonlight" and makes it only
    /// after the connection has started, so that title is the one sign of being connected.</summary>
    async Task Watch(IRunningProgram moonlight, string hostIp, IProgress<string> progress, CancellationToken ct)
    {
        var ended = moonlight.WaitForExitAsync(ct);
        var said = "";
        var wasConnected = false;
        var state = "";
        var next = DateTime.MinValue;
        var since = new Dictionary<string, DateTime>();
        var seen = false;
        while (!ended.IsCompleted)
        {
            var now = moonlight.WindowTitle?.EndsWith(" - Moonlight", StringComparison.Ordinal) == true ? Connected : wasConnected ? Ending : Running;
            wasConnected |= now == Connected;
            WasConnected |= wasConnected;
            if (now != said)
            {
                progress.Report(said = now);
                if (now == Connected) Tell(StreamMoment.Shown);
                else if (now == Ending && !_reconnect) Tell(StreamMoment.Closing);
            }
            if (now == Connected)
                try
                {
                    var before = _shared;
                    await FollowSwitch(ct);
                    if (before != _shared) since.Clear();
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { tablet?.Invoke($"USB 연결 상태를 바꾸지 못했습니다. {Failure.Say(ex)}"); }
            // The host keeps a connection to the USB server while it can reach it.
            if (tablet is not null && now == Connected && (use is not null || !WithoutTablet) && DateTime.UtcNow >= next)
            {
                next = DateTime.UtcNow + (_watchEvery > TimeSpan.FromSeconds(2) ? _watchEvery : TimeSpan.FromSeconds(2));
                if (_tabletGrace < TimeSpan.FromSeconds(1)) next = DateTime.UtcNow;
                var before = seen;
                seen = Connections().Any(r => r.LocalPort == transport.Port && r.RemoteAddress == hostIp);
                // With usbip the host also knocks for a moment to see whether the port is open.
                var linked = seen && (before || transport.StandIn is null);
                var line = await UsbLines(linked, since, ct);
                if (line != state) tablet(state = line);
            }
            await Task.WhenAny(ended, Task.Delay(_watchEvery, ct));
        }
        await ended;
    }

    /// <summary>A USB server started by an earlier run that is still on (the launcher was closed or crashed).</summary>
    public IRunningProgram? FindLeftover() => transport.FindLeftover();

    public SessionResult ReturnTablet()
    {
        if (FindLeftover() is null) return new(true, "남아 있는 USB 서버가 없습니다.");
        var message = transport.ReleaseLeftover().Trim();
        return new(store.Load() is null, message);   // the marker is cleared only after a successful stop
    }
}
