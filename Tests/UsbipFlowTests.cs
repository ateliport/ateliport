using System.Text;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>Goes on only when it is told to.</summary>
sealed class HandClock : TimeProvider
{
    public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>The desktop's side from the port check to the end, with a server that speaks USB/IP and a separate
/// program in the place of usbip.exe.</summary>
public abstract class UsbipFlow : IDisposable
{
    protected const string Address = "127.0.0.1";
    private protected readonly UsbServer _server = new();
    private protected readonly UsbipDriver _driver;
    private protected readonly FakePrograms _programs;
    protected readonly UsbipHost _host;
    protected bool _accept = true;
    private protected readonly HandClock _clock = new();

    protected UsbipFlow(double commandSeconds = 20)
    {
        _driver = new(() => _server.Port);
        _programs = new(_driver.Answer, "usbip");
        _host = new(new RigProbe(commandSeconds), FakeProbe.Paths with { UsbipExe = _programs.Exe("usbip") }, _ => Task.FromResult<string?>(Address),
            (host, ct) => TcpProbe.AnswersAsync(host, _server.Port, TimeSpan.FromMilliseconds(400), ct), (_, _) => Task.FromResult(_accept), clock: _clock);
    }

    public void Dispose()
    {
        _server.Dispose();
        _driver.Dispose();
        _programs.Dispose();
    }

    protected async Task<UsbipLink> Look(int times = 1)
    {
        for (var i = 0; i < times; i++) await _host.StepAsync();
        return _host.Status!.Link;
    }

    protected static async Task Until(Func<bool> condition)
    {
        for (var end = DateTime.UtcNow.AddSeconds(20); DateTime.UtcNow < end && !condition();) await Task.Delay(5);
        Assert.True(condition());
    }

    protected int Ran(string command) { lock (_driver.Commands) return _driver.Commands.Count(c => c.StartsWith(command, StringComparison.Ordinal)); }
}

public sealed class UsbipFlowTests : UsbipFlow
{
    [Fact]
    public async Task From_the_check_to_the_end_and_once_more()
    {
        _server.Start();
        _server.Stop();
        Assert.Equal(UsbipLink.Waiting, await Look(2));
        Assert.Empty(_programs.Started);

        for (var session = 1; session <= 2; session++)
        {
            _server.Start();
            Assert.Equal(UsbipLink.Linked, await Look(2));
            Assert.Equal("Wacom Co., Ltd : Intuos S", _host.Status!.Devices);
            Assert.True(_server.Lent);
            Assert.Equal(session, _server.Imports);
            Assert.True(_server.Knocks > 0);   // the check of the port alone is harmless

            _server.Stop();
            await Until(() => _driver.Count == 0);
            Assert.Equal(UsbipLink.Waiting, await Look());
        }
        Assert.Equal(0, Ran("detach"));
    }

    [Fact]
    public async Task A_cut_line_is_mended_even_while_the_laptop_still_thinks_it_is_in_use()
    {
        _server.Start();
        await Look();
        _server.Cut();
        Assert.Equal(UsbipLink.Linked, await Look(2));
        // The driver did not notice and neither did the laptop.
        Assert.Equal(1, _driver.Count);
        Assert.Equal(UsbipLink.Lost, await Look());
        Assert.Equal(1, Ran("detach"));
        Assert.Equal(0, _driver.Count);

        _server.Start();
        var other = new UsbipDriver(() => _server.Port);
        await other.Answer("usbip", ["attach", "-r", Address, "-b", "3-2"]);
        Assert.Equal(UsbipLink.Retrying, await Look(2));
        other.Dispose();
        await Until(() => !_server.Lent);
        Assert.Equal(UsbipLink.Linked, await Look());
        Assert.Equal(1, _driver.Count);
    }

    [Fact]
    public async Task The_launcher_ends_at_once_while_it_connects()
    {
        var reached = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        _driver.Meanwhile = () => { reached.TrySetResult(); return go.Task; };
        _server.Start();
        using var life = new CancellationTokenSource();
        var run = _host.RunAsync(life.Token);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        life.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, Ran("detach"));

        // The launcher that is started next finds the connection and leaves it alone.
        go.SetResult();
        Assert.Equal(UsbipLink.Linked, await Look());
        Assert.Equal(1, Ran("attach"));
    }

    [Fact]
    public async Task Off_and_on_in_quick_succession_never_makes_two_connections()
    {
        for (var i = 0; i < 6; i++)
        {
            _server.Start();
            if (i % 3 != 1) await Look();
            _server.Stop();
            if (i % 2 == 0) await Look();
        }
        _server.Start();
        await Until(() => _driver.Count == 0);
        Assert.Equal(UsbipLink.Linked, await Look(3));
        Assert.Equal(1, _driver.Count);
        _server.Stop();
        await Until(() => _driver.Count == 0);
        Assert.Equal(UsbipLink.Waiting, await Look(2));
    }

    [Fact]
    public async Task Several_devices_come_and_go_each_by_itself()
    {
        _server.Devices = [new("3-2", 0x056a, 0x0374), new("1-1", 0x054c, 0x0ce6)];
        _server.Start();
        Assert.Equal(UsbipLink.Linked, await Look());
        Assert.Equal(["1-1", "3-2"], _driver.Buses.Order());
        Assert.Equal(2, _host.Status!.Devices.Split('\n').Length);

        // One is unplugged: the other is not touched, and it comes back when it is plugged in again.
        await _driver.Answer("usbip", ["detach", "-p", "2"]);
        _server.Devices = [_server.Devices[0]];
        await Until(() => !_server.HasLent("1-1"));
        Assert.Equal(UsbipLink.Linked, await Look());
        Assert.Equal(["3-2"], _driver.Buses);
        _server.Devices = [_server.Devices[0], new("2-3", 0x054c, 0x0ce6)];
        _clock.Now += UsbipHost.More;
        await Look();
        Assert.Equal(["2-3", "3-2"], _driver.Buses.Order());
        Assert.Equal(3, _server.Imports);
    }

    [Fact]
    public async Task Another_USB_socket_gives_another_number_and_it_is_found_again()
    {
        _server.Start();
        await Look();
        Assert.Equal(["3-2"], _driver.Buses);

        // Moved during the session: usbipd ends the connection and offers it under the new number.
        _server.Stop();
        _server.Devices = [new("1-4.2", 0x056a, 0x0374)];
        _server.Start();
        await Until(() => _driver.Count == 0);
        Assert.Equal(UsbipLink.Linked, await Look());
        Assert.Equal(["1-4.2"], _driver.Buses);

        // Moved to where it is not shared.
        _server.Stop();
        _server.Devices = [];
        _server.Start();
        await Until(() => _driver.Count == 0);
        Assert.Equal(UsbipLink.Waiting, await Look());
        Assert.Contains("넘어온 USB 장치가 없습니다", _host.Status!.Text);
    }

    [Fact]
    public async Task Some_other_program_on_the_port_is_not_taken_for_the_tablet()
    {
        _server.Manner = UsbServer.Mood.Garbage;
        _server.Start();
        Assert.Equal(UsbipLink.Retrying, await Look(2));

        // Another remote desktop program's own usbipd, with something else in it.
        _server.Stop();
        _server.Manner = UsbServer.Mood.Works;
        _server.Devices = [new("1-1", 0x1234, 0x0001)];
        _accept = false;
        _server.Start();
        Assert.Equal(UsbipLink.Refused, await Look(2));
        Assert.Equal(0, Ran("attach"));
        Assert.Equal(0, _server.Imports);
    }

    [Theory]
    [InlineData("ワコム株式会社 : インテュオス", 65001)]
    [InlineData("Wacom Co., Ltd : Größe (groß)", 1252)]
    [InlineData("와콤 : 인튜어스 S", 949)]
    public async Task Names_and_notes_in_any_language_change_nothing(string name, int codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _driver.Name = name;
        _driver.Before = "Warnung: neue Version verfügbar\r\n경고: 새 버전\r\n\r\n";
        _driver.Write = Encoding.GetEncoding(codePage).GetBytes;
        _server.Start();
        // The number is no longer alone on its line then, so the connection counts as not made here.
        Assert.Equal(UsbipLink.Linked, await Look(3));
        Assert.Equal(1, Ran("attach"));
        Assert.Equal(1, _driver.Count);
        if (codePage == 65001) Assert.Equal(name, _host.Status!.Devices);
    }

    [Fact]
    public void Neither_the_real_port_nor_the_real_folder_is_used()
    {
        _server.Start();
        Assert.NotEqual(UsbipTransport.UsbipPort, _server.Port);
        Assert.StartsWith(Path.GetTempPath(), _programs.Exe("usbip"), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetTempPath(), DataFolder.Settings, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>These wait for a time limit, so they run beside the others.</summary>
public sealed class UsbipStuckTests() : UsbipFlow(3)
{
    [Fact]
    public async Task A_server_that_takes_the_question_and_never_answers_holds_nothing_up()
    {
        _server.Manner = UsbServer.Mood.Silent;
        _server.Start();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(UsbipLink.Retrying, await Look());
        Assert.InRange(clock.Elapsed.TotalSeconds, 2, 10);
        await Until(() => !_programs.Started.Any(FakePrograms.Alive));

        _server.Manner = UsbServer.Mood.Works;
        Assert.Equal(UsbipLink.Linked, await Look());
    }

    [Fact]
    public async Task A_command_that_never_ends_is_stopped_and_what_it_did_is_not_done_twice()
    {
        _driver.Stuck.Add("attach");
        _server.Start();
        Assert.Equal(UsbipLink.Retrying, await Look());
        await Until(() => !_programs.Started.Any(FakePrograms.Alive));

        Assert.Equal(UsbipLink.Linked, await Look(2));
        Assert.Equal(1, Ran("attach"));
        Assert.Equal(1, _driver.Count);
    }
}
