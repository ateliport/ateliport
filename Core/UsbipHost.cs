namespace RemoteLauncher.Core;

public enum UsbipLink { NotInstalled, NoLaptop, Waiting, Refused, Linked, Lost, Retrying }

/// <param name="Text">What is going on, with a line for each device that is not connected.</param>
/// <param name="Devices">The names of the devices that are connected, one on each line.</param>
public sealed record UsbipHostStatus(UsbipLink Link, string Text, string Devices = "");

/// <summary>Desktop side: takes the USB devices the laptop lends. The laptop's service is on only during a session,
/// so an open port is the sign to connect. Every device is connected by itself: one that fails holds up no other.
/// Only a connection made here is ever undone here, and it is remembered only while the launcher runs: after a
/// restart it counts as somebody else's.</summary>
/// <param name="laptop">The address of the paired laptop, or null when none was chosen.</param>
/// <param name="reachable">Whether something answers there on the port.</param>
/// <param name="accept">Whether the user wants this kind of device here. May ask, once for each kind.</param>
public sealed class UsbipHost(
    ISystemProbe probe, KnownPaths paths, Func<CancellationToken, Task<string?>> laptop,
    Func<string, CancellationToken, Task<bool>> reachable, Func<UsbipOffer, CancellationToken, Task<bool>> accept,
    Action<UsbipHostStatus>? changed = null, TimeProvider? clock = null)
{
    public const string NotInstalled = "이 본체에 usbip-win2가 설치되어 있지 않아 USB 장치를 받을 수 없습니다.";
    const string Connected = "USB 장치가 연결되어 있습니다.";

    static readonly TimeSpan Look = TimeSpan.FromSeconds(3), Watch = TimeSpan.FromSeconds(5), Rarely = TimeSpan.FromSeconds(15), Again = TimeSpan.FromSeconds(1);
    /// <summary>With something connected, the laptop is asked this often whether there is more. At once when a
    /// connection has gone, as when a device was unplugged.</summary>
    public static readonly TimeSpan More = TimeSpan.FromSeconds(10);
    /// <summary>This many looks in a row without an answer: one lost packet does not cut a pen stroke.</summary>
    const int GoneAfter = 3;

    sealed record Trouble(int Times, DateTimeOffset Until, string Line);

    readonly List<UsbipImport> _own = [];
    /// <summary>Devices that did not connect, by the place they are offered at.</summary>
    readonly Dictionary<string, Trouble> _trouble = [];
    readonly Dictionary<string, Task<bool>> _asking = [];
    string[] _behind = [];
    DateTimeOffset _listed = DateTimeOffset.MinValue;
    int _links, _missed, _failures;

    public UsbipHostStatus? Status { get; private set; }

    /// <summary>Something of the laptop's is connected here.</summary>
    public bool Linked => _links > 0;

    DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    public static TimeSpan Backoff(int failures) => TimeSpan.FromSeconds(failures switch { <= 1 => 2, 2 => 4, 3 => 8, _ => 15 });

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (true) await Task.Delay(await StepAsync(ct), ct);
        }
        // The connections are left as they are: usbip ends them when the laptop does, and it does not connect again.
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>One look. Returns how long to wait before the next.</summary>
    public async Task<TimeSpan> StepAsync(CancellationToken ct = default)
    {
        try { return await Step(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Say(new(UsbipLink.Retrying, $"USB 장치를 연결하지 못해 다시 시도합니다. {Failure.Say(ex)}"), Backoff(++_failures));
        }
    }

    async Task<TimeSpan> Step(CancellationToken ct)
    {
        if (!probe.FileExists(paths.UsbipExe)) return Say(new(UsbipLink.NotInstalled, NotInstalled), Rarely);
        if (await laptop(ct) is not { Length: > 0 } address)
            return Say(new(UsbipLink.NoLaptop, "짝지은 노트북을 알 수 없어 USB 장치를 기다리지 않습니다."), Rarely);

        var answers = await reachable(address, ct);
        // Nothing on, and nothing was: usbip is not even asked.
        if (!answers && !Linked) return Wait();

        var ports = UsbipOutput.Ports(await Run(UsbipCommand.Port, ct));
        _own.RemoveAll(o => !ports.Any(p => p.Is(o)));
        var links = ports.Where(p => p.Host == address).ToList();
        var fewer = links.Count < _links;
        _links = links.Count;
        if (!answers) return links.Count == 0 ? Wait() : await Gone(links, ct);

        _missed = 0;
        if (links.Count > 0) _failures = 0;
        foreach (var link in links) _trouble.Remove(link.BusId);   // seen to stay
        var before = links.Count;
        if (before == 0 || fewer || Now - _listed >= More)
        {
            try { await Connect(address, links, ct); }
            // What is connected is not doubted because the rest cannot be read.
            catch (Exception ex) when (before > 0 && (ex is not OperationCanceledException || !ct.IsCancellationRequested)) { Failure.Say(ex); }
        }
        _links = links.Count;
        var lines = _behind.Concat(_trouble.Values.Select(t => t.Line)).ToList();
        if (links.Count > 0)
            return Say(new(UsbipLink.Linked, string.Join('\n', lines.Prepend(Connected)), string.Join('\n', links.Select(l => l.Name))),
                links.Count > before || lines.Count > 0 ? Look : Watch);
        if (_trouble.Count > 0)
            return Say(new(UsbipLink.Retrying, string.Join('\n', lines.Prepend("USB 장치를 연결하지 못해 다시 시도합니다."))), Backoff(_trouble.Values.Max(t => t.Times)));
        return Say(lines.Count == 0
            ? new(UsbipLink.Waiting, "노트북은 켜져 있지만 넘어온 USB 장치가 없습니다.")
            : new(UsbipLink.Refused, string.Join('\n', lines)), Look);
    }

    TimeSpan Wait()
    {
        _failures = _missed = 0;
        _trouble.Clear();
        _behind = [];
        return Say(new(UsbipLink.Waiting, "노트북이 원격을 시작하면 USB 장치를 자동으로 연결합니다."), Look);
    }

    /// <summary>The laptop does not answer any more. usbip goes on for about two minutes as if the line were there.</summary>
    async Task<TimeSpan> Gone(List<UsbipImport> links, CancellationToken ct)
    {
        if (++_missed < GoneAfter) return Again;
        var lost = new UsbipHostStatus(UsbipLink.Lost, "노트북과 연결이 끊겼습니다. 다시 닿으면 USB 장치를 자동으로 연결합니다.");
        // Somebody else's connection is left to it.
        var mine = links.Where(l => _own.Any(l.Is)).ToList();
        if (mine.Count == 0) return Say(lost, Look);
        foreach (var link in mine)
        {
            try
            {
                await Run(UsbipCommand.Detach(link.Port), ct);
                _own.RemoveAll(link.Is);
                _links--;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { Failure.Say(ex); }   // the next look tries again
        }
        if (_links == 0) _missed = 0;
        return Say(lost, Backoff(++_failures));
    }

    /// <summary>Takes what is offered and not here yet. What was connected is added to the links.</summary>
    async Task Connect(string address, List<UsbipImport> links, CancellationToken ct)
    {
        var offers = UsbipOutput.Offers(await Run(UsbipCommand.List(address), ct))
            .Where(o => !links.Any(l => l.BusId == o.BusId)).DistinctBy(o => o.BusId).ToList();
        _listed = Now;
        foreach (var gone in _trouble.Keys.Except(offers.Select(o => o.BusId)).ToList()) _trouble.Remove(gone);
        var behind = new List<string>();
        // Those that failed before come last, and wait while something else is in use.
        foreach (var offer in offers.OrderBy(o => _trouble.ContainsKey(o.BusId)))
        {
            var earlier = _trouble.GetValueOrDefault(offer.BusId);
            if (links.Count > 0 && earlier is not null && Now < earlier.Until) continue;
            try
            {
                switch (await Accepted(offer, ct))
                {
                    case null: behind.Add($"{offer.Name}: 이 본체에서 받을지 묻고 있습니다."); continue;
                    case false: behind.Add($"{offer.Name}: 이 본체에서 받지 않기로 한 장치입니다."); continue;
                }
                var port = UsbipOutput.AttachedPort(await Run(UsbipCommand.Attach(address, offer.BusId), ct));
                var link = new UsbipImport(port ?? 0, address, offer.BusId, offer.Id, offer.Name);
                links.Add(link);
                // Without a number it is not known which one is ours, and then none is.
                if (port is not null) _own.Add(link);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var times = (earlier?.Times ?? 0) + 1;
                _trouble[offer.BusId] = new(times, Now + Backoff(times), $"{offer.Name}: 연결하지 못했습니다. {Failure.Say(ex)}");
            }
        }
        _behind = [.. behind];
    }

    /// <summary>Null while the question is still open. The other devices are looked after meanwhile.</summary>
    async Task<bool?> Accepted(UsbipOffer offer, CancellationToken ct)
    {
        if (!_asking.TryGetValue(offer.Id, out var answer)) _asking[offer.Id] = answer = accept(offer, ct);
        if (!answer.IsCompleted) await Task.WhenAny(answer, Task.Delay(TimeSpan.FromSeconds(1), ct));
        if (!answer.IsCompleted) return null;
        _asking.Remove(offer.Id);   // asked again each time, as the answer may be changed
        return await answer;
    }

    async Task<string> Run(string[] command, CancellationToken ct)
    {
        var run = await probe.RunAsync(paths.UsbipExe, command, ct);
        if (run.ExitCode == 0) return run.Output;
        // Its own words go to the log, which takes addresses and names out. Not again for each further try.
        var said = $"usbip {command[0]} 답({run.ExitCode}): {$"{run.Error} {run.Output}".Trim()}";
        if (said.Length > 300) said = said[..300];
        if (said != _lastError) Failure.Log?.Invoke(_lastError = said);
        throw new InvalidOperationException($"usbip {command[0]} 명령이 실패했습니다.");
    }

    string? _lastError;

    TimeSpan Say(UsbipHostStatus status, TimeSpan next)
    {
        if (status == Status) return next;
        Status = status;
        changed?.Invoke(status);
        return next;
    }
}

/// <summary>The address of the laptop saved as the other PC. It stays known while the laptop is offline, as a
/// connection that was cut has to be told from one that never was.</summary>
public sealed class PairedLaptop(ISystemProbe probe, KnownPaths paths, Func<string?> name, TimeProvider? clock = null)
{
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    string? _name, _address;
    DateTimeOffset _read;

    public async Task<string?> AddressAsync(CancellationToken ct)
    {
        var wanted = name();
        if (wanted != _name) (_name, _address) = (wanted, null);
        if (string.IsNullOrEmpty(wanted)) return null;
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (_address is not null && now - _read < Fresh) return _address;
        _read = now;
        try
        {
            var run = await probe.RunAsync(paths.TailscaleExe, ["status", "--json"], ct);
            var found = run.ExitCode != 0 ? null : TailscaleStatus.Parse(run.Output).Peers
                .FirstOrDefault(p => p.HostName.Equals(wanted, StringComparison.OrdinalIgnoreCase))?.Ip;
            if (Tailnet.IsAddress(found)) _address = found;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { }   // the last one stays
        return _address;
    }
}
