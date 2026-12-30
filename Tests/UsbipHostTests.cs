using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>The desktop: connects when the laptop lends, mends a cut line, and touches nothing it did not make.</summary>
public class UsbipHostTests
{
    const string Laptop = "100.64.0.2";

    sealed class Desktop : ISystemProbe
    {
        public bool Installed = true, Answers, AttachFails, Accept = true;
        public string? Address = Laptop;
        public string Offers = "   3-2    : Wacom Co., Ltd : Intuos S (056a:0374)\n";
        public List<(int Port, string Host, string Bus)> Ports = [];
        public List<string> Commands = [];
        public int Asked;
        public readonly HandClock Clock = new();
        public Func<UsbipOffer, Task<bool>>? Answer;
        /// <summary>The place of the one device that does not connect.</summary>
        public string? Broken;
        public int Next = 1;
        public string Says = "";

        public string MachineName => "DESKTOP";
        public ServiceInfo? GetService(string name) => null;
        public IReadOnlyList<ProcessInfo> FindProcesses(string prefix) => [];
        public bool IsTcpListening(int port) => false;
        public IReadOnlyList<string> PresentUsbIds() => [];
        public InstalledApp? FindInstalledApp(string prefix) => null;
        public bool FileExists(string path) => path == "usbip.exe" && Installed;
        public string? ReadTextOrNull(string path) => null;
        public Task<string?> HttpGetAsync(string url, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default)
        {
            Commands.Add(string.Join(' ', args));
            return Task.FromResult(args[0] switch
            {
                "port" => new CommandResult(0, string.Concat(Ports.Select(p =>
                    $"Port {p.Port:00}: device in use at Full Speed(12Mbps)\n         Wacom Co., Ltd : Intuos S (056a:0374)\n           -> usbip://{p.Host}:3240/{p.Bus}\n"))),
                "list" => new(0, Offers),
                "attach" when AttachFails || args[4] == Broken => new(1, "", Says),
                "attach" => Attach(args),
                "detach" => Detach(int.Parse(args[2])),
                _ => throw new InvalidOperationException(args[0]),
            });
        }

        CommandResult Attach(IReadOnlyList<string> args)
        {
            Ports.Add((Next, args[2], args[4]));
            return new(0, $"{Next}\r\n");
        }

        CommandResult Detach(int port)
        {
            Ports.RemoveAll(p => p.Port == port);
            return new(0, "");
        }

        public UsbipHost Host() => new(this, FakeProbe.Paths, _ => Task.FromResult(Address), (_, _) => Task.FromResult(Answers),
            (offer, _) => { Asked++; return Answer?.Invoke(offer) ?? Task.FromResult(Accept); }, clock: Clock);

        public int Count(string command) => Commands.Count(c => c.StartsWith(command, StringComparison.Ordinal));
    }

    static async Task Steps(UsbipHost host, int count)
    {
        for (var i = 0; i < count; i++) await host.StepAsync();
    }

    [Fact]
    public async Task Nothing_runs_until_the_laptop_answers_and_then_it_connects_once()
    {
        var pc = new Desktop();
        var host = pc.Host();
        await Steps(host, 5);
        Assert.Empty(pc.Commands);
        Assert.Equal(UsbipLink.Waiting, host.Status!.Link);

        pc.Answers = true;
        await Steps(host, 5);

        Assert.Equal(1, pc.Count("attach"));
        Assert.Contains("attach -r 100.64.0.2 -b 3-2 --once --receive-mode low-latency --terse", pc.Commands);
        Assert.Equal(UsbipLink.Linked, host.Status!.Link);
        Assert.Contains("Intuos S", host.Status.Devices);
    }

    [Fact]
    public async Task The_end_of_a_session_needs_no_cleaning_and_the_next_one_connects_again()
    {
        var pc = new Desktop { Answers = true };
        var host = pc.Host();
        await Steps(host, 2);
        // The laptop's service stops: usbip lets go by itself.
        pc.Answers = false;
        pc.Ports.Clear();
        await Steps(host, 6);
        Assert.Equal(0, pc.Count("detach"));
        Assert.Equal(UsbipLink.Waiting, host.Status!.Link);

        pc.Answers = true;
        await Steps(host, 2);
        Assert.Equal(2, pc.Count("attach"));
    }

    [Fact]
    public async Task A_cut_line_is_let_go_after_a_few_looks_and_mended()
    {
        var pc = new Desktop { Answers = true };
        pc.Ports.Add((9, "nas", "1-1"));
        var host = pc.Host();
        await Steps(host, 2);

        pc.Answers = false;   // usbip still shows it as connected
        await Steps(host, 2);
        Assert.Equal(0, pc.Count("detach"));
        pc.Answers = true;    // a hiccup changes nothing, and the count begins anew
        await Steps(host, 1);
        pc.Answers = false;
        await Steps(host, 2);
        Assert.Equal(0, pc.Count("detach"));
        await Steps(host, 1);

        Assert.Equal(["detach -p 1"], pc.Commands.Where(c => c.StartsWith("detach", StringComparison.Ordinal)));
        Assert.Contains((9, "nas", "1-1"), pc.Ports);
        pc.Answers = true;
        await Steps(host, 2);
        Assert.Equal(2, pc.Count("attach"));
        Assert.Equal(UsbipLink.Linked, host.Status!.Link);
    }

    [Fact]
    public async Task A_connection_made_by_somebody_else_is_neither_doubled_nor_touched()
    {
        var pc = new Desktop { Answers = true };
        pc.Ports.Add((1, Laptop, "3-2"));
        var host = pc.Host();
        await Steps(host, 3);
        pc.Answers = false;
        await Steps(host, 10);

        Assert.Equal(0, pc.Count("attach"));
        Assert.Equal(0, pc.Count("detach"));
        Assert.Equal(UsbipLink.Lost, host.Status!.Link);
    }

    [Fact]
    public async Task A_port_number_used_again_by_somebody_else_is_not_ours()
    {
        var pc = new Desktop { Answers = true };
        var host = pc.Host();
        await Steps(host, 2);
        pc.Ports.Clear();
        pc.Ports.Add((1, Laptop, "3-7"));   // the same port, another device
        pc.Answers = false;
        await Steps(host, 10);
        Assert.Equal(0, pc.Count("detach"));
    }

    [Fact]
    public async Task It_tries_again_ever_more_slowly_and_starts_over_after_a_success()
    {
        Assert.Equal([2, 2, 4, 8, 15, 15], new[] { 0, 1, 2, 3, 4, 50 }.Select(n => UsbipHost.Backoff(n).TotalSeconds));
        var pc = new Desktop { Answers = true, AttachFails = true };
        var host = pc.Host();
        var waits = new List<double>();
        for (var i = 0; i < 5; i++) waits.Add((await host.StepAsync()).TotalSeconds);
        Assert.Equal([2, 4, 8, 15, 15], waits);
        Assert.Equal(UsbipLink.Retrying, host.Status!.Link);

        pc.AttachFails = false;
        await Steps(host, 2);
        pc.Ports.Clear();
        pc.AttachFails = true;
        Assert.Equal(2, (await host.StepAsync()).TotalSeconds);
    }

    [Fact]
    public async Task What_usbip_says_of_a_failure_goes_to_the_log_once_and_not_to_the_window()
    {
        var pc = new Desktop { Answers = true, AttachFails = true, Says = "error: device busy at 100.64.0.2\r\n" };
        var host = pc.Host();
        var log = new List<string>();
        Failure.Log = text => { lock (log) log.Add(text); };
        try { await Steps(host, 3); }
        finally { Failure.Log = null; }
        lock (log) Assert.Single(log, l => l == "usbip attach 답(1): error: device busy at 100.64.0.2");
        Assert.DoesNotContain("busy", host.Status!.Text);
        Assert.DoesNotContain("100.64", Redactor.Clean(log[0], []));
    }

    [Fact]
    public async Task A_device_the_user_does_not_want_is_not_connected()
    {
        var pc = new Desktop { Answers = true, Accept = false };
        var host = pc.Host();
        await Steps(host, 3);
        Assert.Equal(0, pc.Count("attach"));
        Assert.Equal(UsbipLink.Refused, host.Status!.Link);
        pc.Offers = "";
        await Steps(host, 1);
        Assert.Equal(UsbipLink.Waiting, host.Status!.Link);
    }

    [Fact]
    public async Task Without_the_program_or_a_paired_laptop_it_says_so_and_does_nothing()
    {
        var pc = new Desktop { Answers = true, Installed = false };
        var host = pc.Host();
        await Steps(host, 2);
        Assert.Equal(new UsbipHostStatus(UsbipLink.NotInstalled, UsbipHost.NotInstalled), host.Status);
        pc.Installed = true;
        pc.Address = null;
        await Steps(host, 2);
        Assert.Equal(UsbipLink.NoLaptop, host.Status!.Link);
        Assert.Empty(pc.Commands);
        Assert.Equal(0, pc.Asked);
    }

    [Fact]
    public async Task Ending_the_launcher_ends_the_watch_and_leaves_the_tablet_in_use()
    {
        var pc = new Desktop { Answers = true };
        using var life = new CancellationTokenSource();
        var watch = pc.Host().RunAsync(life.Token);
        life.Cancel();
        await watch.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, pc.Count("detach"));
    }

    const string Two = "   3-2    : Wacom Co., Ltd : Intuos S (056a:0374)\n   1-1    : Sony Corp. : Pad (054c:0ce6)\n";

    [Fact]
    public async Task One_that_fails_holds_up_no_other_and_is_tried_ever_more_slowly()
    {
        var pc = new Desktop { Answers = true, Offers = Two, Broken = "3-2" };
        var host = pc.Host();
        await Steps(host, 1);
        Assert.Equal(UsbipLink.Linked, host.Status!.Link);
        Assert.Contains("Pad", host.Status.Devices);
        Assert.DoesNotContain("Intuos", host.Status.Devices);
        Assert.Contains("Intuos S: 연결하지 못했습니다", host.Status.Text);

        await Steps(host, 5);   // no time has passed
        Assert.Equal(1, pc.Commands.Count(c => c.StartsWith("attach") && c.Contains("3-2")));
        pc.Clock.Now += UsbipHost.More;
        await Steps(host, 1);
        Assert.Equal(2, pc.Commands.Count(c => c.StartsWith("attach") && c.Contains("3-2")));

        pc.Broken = null;
        pc.Clock.Now += UsbipHost.More;
        await Steps(host, 2);
        Assert.Equal(2, pc.Ports.Count);
        Assert.Equal(1, pc.Commands.Count(c => c.StartsWith("attach") && c.Contains("1-1")));
        Assert.Equal(0, pc.Count("detach"));
        Assert.DoesNotContain("못했습니다", host.Status.Text);
    }

    [Fact]
    public async Task While_the_user_is_asked_about_one_the_others_go_on()
    {
        var answer = new TaskCompletionSource<bool>();
        var pc = new Desktop { Answers = true, Offers = Two };
        pc.Answer = offer => offer.Id == "54c/ce6" ? answer.Task : Task.FromResult(true);
        var host = pc.Host();
        await Steps(host, 1);
        Assert.Equal(["3-2"], pc.Ports.Select(p => p.Bus));
        Assert.Contains("Pad: 이 본체에서 받을지 묻고", host.Status!.Text);

        pc.Clock.Now += UsbipHost.More;
        await Steps(host, 1);
        Assert.Equal(2, pc.Asked);   // the same question, not a second one
        answer.SetResult(false);
        pc.Clock.Now += UsbipHost.More;
        await Steps(host, 1);
        Assert.Contains("Pad: 이 본체에서 받지 않기로", host.Status.Text);
        Assert.Equal(UsbipLink.Linked, host.Status.Link);
        Assert.Single(pc.Ports);
    }

    [Fact]
    public async Task A_cut_line_lets_go_of_all_that_was_made_here_and_of_nothing_else()
    {
        var pc = new Desktop { Answers = true, Offers = Two };
        pc.Ports.Add((9, Laptop, "7-7"));
        var host = pc.Host();
        await Steps(host, 1);
        Assert.Equal(3, pc.Ports.Count);
        pc.Answers = false;
        await Steps(host, 3);
        Assert.Equal([(9, Laptop, "7-7")], pc.Ports);
        Assert.Equal(UsbipLink.Lost, host.Status!.Link);
    }

    [Fact]
    public async Task With_something_connected_the_laptop_is_asked_for_more_only_now_and_then()
    {
        var pc = new Desktop { Answers = true };
        var host = pc.Host();
        await Steps(host, 10);
        Assert.Equal(1, pc.Count("list"));
        pc.Clock.Now += UsbipHost.More;
        await Steps(host, 10);
        Assert.Equal(2, pc.Count("list"));
    }
}
