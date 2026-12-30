using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>The laptop's usbipd: a real listener on a free port of this PC that speaks USB/IP as the kernel
/// documentation lays it out (docs.kernel.org/usb/usbip_protocol.html). Never on 3240.</summary>
sealed class UsbServer : IDisposable
{
    public enum Mood { Works, Silent, Garbage }
    public sealed record Device(string Bus, ushort Vendor, ushort Product);

    readonly object _lock = new();
    readonly List<TcpClient> _open = [];
    TcpListener? _listener;
    readonly Dictionary<string, TcpClient> _users = [];

    public volatile Mood Manner = Mood.Works;
    /// <summary>What is shared and plugged in.</summary>
    public List<Device> Devices = [new("3-2", 0x056a, 0x0374)];
    public int Port { get; private set; }
    public int Imports, Knocks;
    public bool On { get { lock (_lock) return _listener is not null; } }
    public bool Lent { get { lock (_lock) return _users.Count > 0; } }
    public bool HasLent(string bus) { lock (_lock) return _users.ContainsKey(bus); }

    public void Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        lock (_lock)
        {
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            if (Port == UsbipTransport.UsbipPort) throw new InvalidOperationException("the real port");
            _listener = listener;
        }
        _ = Accept(listener);
    }

    /// <summary>The service ends: every connection ends with it.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _listener?.Stop();
            _listener = null;
            foreach (var one in _open) one.Dispose();
            _open.Clear();
            _users.Clear();
        }
    }

    /// <summary>The line is gone and neither side was told: nothing answers, and what was open stays so.</summary>
    public void Cut()
    {
        lock (_lock)
        {
            _listener?.Stop();
            _listener = null;
        }
    }

    /// <summary>usbipd notices after a while that nobody is there any more.</summary>
    public void GiveUpOnUser() { lock (_lock) _users.Clear(); }

    async Task Accept(TcpListener listener)
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync();
                lock (_lock) _open.Add(client);
                _ = Serve(client);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    async Task Serve(TcpClient client)
    {
        try
        {
            var line = client.GetStream();
            if (Manner == Mood.Garbage) await line.WriteAsync("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray());
            var head = new byte[8];
            if (await line.ReadAtLeastAsync(head, 8, throwOnEndOfStream: false) < 8)
            {
                Interlocked.Increment(ref Knocks);
                client.Dispose();
                return;
            }
            if (Manner != Mood.Works) return;   // it took the question and says nothing
            var command = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2));
            if (command == 0x8005)
            {
                Device[] devices;
                lock (_lock) devices = [.. Devices];
                var reply = new MemoryStream();
                Head(reply, 0x0005, 0);
                Number(reply, 4, devices.Length);
                foreach (var d in devices)
                {
                    Describe(reply, d);
                    reply.Write([3, 1, 2, 0]);   // one interface: a pen
                }
                await line.WriteAsync(reply.ToArray());
                client.Dispose();
            }
            else if (command == 0x8003)
            {
                var bus = new byte[32];
                await line.ReadExactlyAsync(bus);
                Device? device;
                lock (_lock)
                {
                    var wanted = Encoding.ASCII.GetString(bus).TrimEnd('\0');
                    device = _users.ContainsKey(wanted) ? null : Devices.FirstOrDefault(d => d.Bus == wanted);
                    if (device is not null) _users[wanted] = client;
                }
                var reply = new MemoryStream();
                Head(reply, 0x0003, device is null ? 1 : 0);
                if (device is not null) Describe(reply, device);
                await line.WriteAsync(reply.ToArray());
                if (device is null)
                {
                    client.Dispose();
                    return;
                }
                Interlocked.Increment(ref Imports);
                await line.ReadAtLeastAsync(head, 1, throwOnEndOfStream: false);   // until the desktop lets go
                Return(client);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Return(client);
        }
    }

    void Return(TcpClient client)
    {
        lock (_lock) foreach (var bus in _users.Where(u => u.Value == client).Select(u => u.Key).ToList()) _users.Remove(bus);
    }

    public static void Number(Stream to, int size, long value)
    {
        for (var i = size - 1; i >= 0; i--) to.WriteByte((byte)(value >> (8 * i)));
    }

    public static void Text(Stream to, string text, int size)
    {
        var bytes = new byte[size];
        Encoding.ASCII.GetBytes(text, bytes);
        to.Write(bytes);
    }

    public static void Head(Stream to, int code, int status)
    {
        Number(to, 2, 0x0111);
        Number(to, 2, code);
        Number(to, 4, status);
    }

    static void Describe(Stream to, Device d)
    {
        Text(to, "/sys/devices/fake/" + d.Bus, 256);
        Text(to, d.Bus, 32);
        Number(to, 4, 3);
        Number(to, 4, 2);
        Number(to, 4, 2);      // full speed
        Number(to, 2, d.Vendor);
        Number(to, 2, d.Product);
        Number(to, 2, 0x0100);
        to.Write([0, 0, 0, 1, 1, 1]);
    }

    public void Dispose() => Stop();
}

/// <summary>Copies of the fake program in a folder of their own, under the names of the real ones. What they
/// answer is decided here.</summary>
sealed class FakePrograms : IDisposable
{
    readonly TcpListener _calls = new(IPAddress.Loopback, 0);
    readonly string _folder = Directory.CreateTempSubdirectory("ateliport-usb-").FullName;
    readonly Func<string, string[], Task<(int Code, byte[] Output)?>> _answer;

    public System.Collections.Concurrent.ConcurrentQueue<int> Started { get; } = new();

    /// <param name="answer">Null leaves the program running without an end.</param>
    public FakePrograms(Func<string, string[], Task<(int Code, byte[] Output)?>> answer, params string[] names)
    {
        _answer = answer;
        _calls.Start();
        var from = AppContext.BaseDirectory;
        foreach (var file in new[] { "FakeUsb.dll", "FakeUsb.runtimeconfig.json" }) File.Copy(Path.Combine(from, file), Path.Combine(_folder, file));
        foreach (var name in names)
        {
            File.Copy(Path.Combine(from, "FakeUsb.exe"), Exe(name));
            File.WriteAllText(Exe(name) + ".port", ((IPEndPoint)_calls.LocalEndpoint).Port.ToString());
        }
        _ = Listen();
    }

    public string Exe(string name) => Path.Combine(_folder, name + ".exe");

    async Task Listen()
    {
        try
        {
            while (true) _ = Answer(await _calls.AcceptTcpClientAsync());
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    async Task Answer(TcpClient call)
    {
        try
        {
            using var _ = call;
            var line = call.GetStream();
            using var ask = new BinaryReader(line, Encoding.UTF8, leaveOpen: true);
            await Task.Yield();
            Started.Enqueue(ask.ReadInt32());
            var name = ask.ReadString();
            var args = ask.ReadString().Split('\n');
            if (await _answer(name, args) is { } answer)
            {
                await line.WriteAsync(BitConverter.GetBytes(answer.Code));
                await line.WriteAsync(answer.Output);
            }
            else await line.ReadAsync(new byte[1]);   // until the program is killed
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    public static bool Alive(int process)
    {
        try
        {
            using var one = System.Diagnostics.Process.GetProcessById(process);
            return !one.HasExited;
        }
        catch (ArgumentException) { return false; }
    }

    public void Dispose()
    {
        _calls.Stop();
        foreach (var id in Started.Where(Alive))
            try { System.Diagnostics.Process.GetProcessById(id).Kill(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        for (var i = 0; i < 20; i++)
            try { Directory.Delete(_folder, recursive: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }   // a killed program lets go of its file a little later
    }
}

/// <summary>The desktop's usbip-win2: the driver that holds the connections, and what usbip.exe prints of it.</summary>
sealed class UsbipDriver(Func<int> server) : IDisposable
{
    sealed record Held(int Port, string Host, string Bus, string Id, TcpClient Line);
    readonly List<Held> _held = [];

    /// <summary>Commands that never come to an end, after doing their work.</summary>
    public HashSet<string> Stuck { get; } = [];
    public Func<string, byte[]> Write { get; set; } = Encoding.UTF8.GetBytes;
    public string Before { get; set; } = "";
    public Func<Task> Meanwhile { get; set; } = () => Task.CompletedTask;
    public List<string> Commands { get; } = [];
    public string Name { get; set; } = "Wacom Co., Ltd : Intuos S";
    public int Count { get { lock (_held) return _held.Count; } }
    public string[] Buses { get { lock (_held) return [.. _held.Select(h => h.Bus)]; } }

    public async Task<(int, byte[])?> Answer(string program, string[] args)
    {
        if (program != "usbip") throw new InvalidOperationException(program);
        lock (Commands) Commands.Add(string.Join(' ', args));
        (int Code, string Text) reply;
        try
        {
            reply = args[0] switch
            {
                "port" => (0, Ports()),
                "list" => (0, await List(args[2])),
                "attach" => (0, await Attach(args[2], args[4])),
                "detach" => (0, Detach(int.Parse(args[2]))),
                _ => (2, ""),
            };
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException) { reply = (1, "error: " + ex.Message + "\r\n"); }
        return Stuck.Contains(args[0]) ? null : (reply.Code, Write(reply.Text.Length > 0 ? Before + reply.Text : ""));
    }

    string Ports()
    {
        lock (_held) return "Imported USB devices\r\n====================\r\n" + string.Concat(_held.Select(h =>
            $"Port {h.Port:00}: device in use at Full Speed(12Mbps)\r\n         {Name} ({h.Id})\r\n           -> usbip://{h.Host}:3240/{h.Bus}\r\n           -> remote bus/dev: 003/002\r\n"));
    }

    async Task<TcpClient> Ask(int command, string? bus)
    {
        var line = new TcpClient();
        await line.ConnectAsync(IPAddress.Loopback, server());
        var question = new MemoryStream();
        UsbServer.Head(question, command, 0);
        if (bus is not null) UsbServer.Text(question, bus, 32);
        await line.GetStream().WriteAsync(question.ToArray());
        return line;
    }

    static async Task<byte[]> Read(TcpClient line, int count)
    {
        var bytes = new byte[count];
        await line.GetStream().ReadExactlyAsync(bytes);
        return bytes;
    }

    static async Task Expect(TcpClient line, int code)
    {
        var head = await Read(line, 8);
        if (BinaryPrimitives.ReadUInt16BigEndian(head) != 0x0111 || BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2)) != code) throw new InvalidDataException("protocol");
        if (BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(4)) != 0) throw new InvalidDataException("refused");
    }

    static string Id(byte[] device) => $"{device[300]:x2}{device[301]:x2}:{device[302]:x2}{device[303]:x2}";

    async Task<string> List(string host)
    {
        using var line = await Ask(0x8005, null);
        await Expect(line, 0x0005);
        var count = BinaryPrimitives.ReadInt32BigEndian(await Read(line, 4));
        var text = new StringBuilder($"Exportable USB devices\r\n======================\r\n - {host}\r\n");
        for (var i = 0; i < count; i++)
        {
            var device = await Read(line, 312);
            await Read(line, 4 * device[311]);
            text.Append($"   {Encoding.ASCII.GetString(device, 256, 32).TrimEnd('\0'),6}    : {Name} ({Id(device)})\r\n           : /sys/devices/fake\r\n           : (Defined at Interface level) (00/00/00)\r\n");
        }
        return text.ToString();
    }

    async Task<string> Attach(string host, string bus)
    {
        var line = await Ask(0x8003, bus);
        string id;
        try
        {
            await Expect(line, 0x0003);
            id = Id(await Read(line, 312));
        }
        catch
        {
            line.Dispose();
            throw;
        }
        Held held;
        lock (_held)
        {
            held = new(Enumerable.Range(1, 255).First(p => _held.All(h => h.Port != p)), host, bus, id, line);
            _held.Add(held);
        }
        _ = Follow(held);
        await Meanwhile();
        return $"{held.Port}\r\n";
    }

    async Task Follow(Held held)
    {
        try { while (await held.Line.GetStream().ReadAsync(new byte[64]) > 0) { } }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        lock (_held) _held.Remove(held);
    }

    string Detach(int port)
    {
        lock (_held)
        {
            var held = _held.FirstOrDefault(h => h.Port == port) ?? throw new InvalidDataException("no such port");
            held.Line.Dispose();
            _held.Remove(held);
        }
        return "";
    }

    public void Dispose()
    {
        lock (_held) foreach (var one in _held) one.Line.Dispose();
    }
}

/// <summary>Starts the fake programs as Windows starts the real ones; everything else is made up.</summary>
class RigProbe(double commandSeconds = 20) : ISystemProbe
{
    readonly WindowsProbe _windows = new(TimeSpan.FromSeconds(commandSeconds));
    public virtual string MachineName => "PC";
    public virtual ServiceInfo? GetService(string name) => null;
    public virtual IReadOnlyList<ProcessInfo> FindProcesses(string prefix) => [];
    public virtual bool IsTcpListening(int port) => false;
    public virtual IReadOnlyList<string> PresentUsbIds() => [];
    public virtual IReadOnlyList<TcpRow> TcpConnections() => [];
    public InstalledApp? FindInstalledApp(string prefix) => null;
    public virtual bool FileExists(string path) => File.Exists(path);
    public string? ReadTextOrNull(string path) => null;
    public Task<string?> HttpGetAsync(string url, CancellationToken ct = default) => Task.FromResult<string?>(null);
    public virtual Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default) =>
        exe.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) ? _windows.RunAsync(exe, args, ct)
            : throw new InvalidOperationException("a test must not run " + exe);
}
