using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>The option, the commands and what the two separate programs print.</summary>
public class UsbipTests
{
    const string Exe = @"C:\Program Files\usbipd-win\usbipd.exe";
    const string Host = "100.64.0.1";

    [Fact]
    public void The_commands_are_the_ones_that_were_tried_by_hand()
    {
        Assert.Equal("port", string.Join(' ', UsbipCommand.Port));
        Assert.Equal("list -r 100.64.0.2", string.Join(' ', UsbipCommand.List("100.64.0.2")));
        Assert.Equal("attach -r 100.64.0.2 -b 3-2 --once --receive-mode low-latency --terse", string.Join(' ', UsbipCommand.Attach("100.64.0.2", "3-2")));
        Assert.Equal("detach -p 7", string.Join(' ', UsbipCommand.Detach(7)));
    }

    [Fact]
    public void State_tells_shared_plugged_and_lent_devices_apart()
    {
        var devices = UsbipdState.Parse("""
            {"Devices":[
             {"BusId":"3-2","ClientIPAddress":"100.64.0.1","Description":"Intuos S","InstanceId":"USB\\VID_056A&PID_0374\\1","IsForced":false,"PersistedGuid":"a","StubInstanceId":"USB\\Vid_80EE&Pid_CAFE\\1"},
             {"BusId":null,"ClientIPAddress":null,"Description":"Old","InstanceId":"USB\\VID_1234&PID_0001\\2","IsForced":false,"PersistedGuid":"b","StubInstanceId":null},
             {"BusId":"1-4","ClientIPAddress":null,"Description":"Camera","InstanceId":"USB\\VID_0C45&PID_6A15\\3","IsForced":false,"PersistedGuid":null,"StubInstanceId":null}]}
            """);

        Assert.Equal(new UsbipdDevice("56a/374", "3-2", "a", "100.64.0.1", "Intuos S"), devices[0]);
        Assert.Equal(new UsbipdDevice("1234/1", null, "b", null, "Old"), devices[1]);
        Assert.Null(devices[2].Shared);
        Assert.Empty(UsbipdState.Parse("""{"Devices":[]}"""));
        Assert.Throws<FormatException>(() => UsbipdState.Parse("{}"));
    }

    const string TwoPorts = """
        Imported USB devices
        ====================
        Port 01: device in use at Full Speed(12Mbps)
                 Wacom Co., Ltd : Intuos S (056a:0374)
                   -> usbip://100.64.0.2:3240/3-2
                   -> remote bus/dev: 003/002
                   -> mode: low-latency
        Port 12: device in use at High Speed(480Mbps)
                 unknown vendor : unknown product (1234:0001)
                   -> usbip://nas:3240/1-1.4
        """;

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Port_output_is_read(string line)
    {
        var ports = UsbipOutput.Ports(TwoPorts.ReplaceLineEndings(line));

        Assert.Equal([new(1, "100.64.0.2", "3-2", "56a/374", "Wacom Co., Ltd : Intuos S"), new(12, "nas", "1-1.4", "1234/1", "unknown vendor : unknown product")], ports);
        Assert.Empty(UsbipOutput.Ports(""));
        Assert.Empty(UsbipOutput.Ports("something else entirely\nPort x"));
    }

    [Fact]
    public void List_output_is_read_and_lines_about_interfaces_are_not_devices()
    {
        var offers = UsbipOutput.Offers("""
            Exportable USB devices
            ======================
                3-2    : Wacom Co., Ltd : Intuos S (056a:0374)
                       : USB\VID_056A&PID_0374\1
                       : (Defined at Interface level) (00/00/00)
                       :  0 - Human Interface Device / Boot Interface Subclass / Mouse (03/01/02)

            """);

        Assert.Equal([new("3-2", "56a/374", "Wacom Co., Ltd : Intuos S")], offers);
        Assert.Empty(UsbipOutput.Offers(""));
    }

    [Theory]
    [InlineData("1\r\n", 1)]
    [InlineData("successfully attached to port 1", null)]
    [InlineData("0", null)]
    [InlineData("", null)]
    public void Only_a_bare_number_is_a_port(string output, int? port) => Assert.Equal(port, UsbipOutput.AttachedPort(output));

    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.254", true)]
    [InlineData("fd7a:115c:a1e0::1", true)]
    [InlineData("100.128.0.1", false)]
    [InlineData("192.168.0.5", false)]
    [InlineData("100.64.1", false)]
    [InlineData("100.64.0.1,0.0.0.0/0", false)]
    [InlineData("*", false)]
    [InlineData(null, false)]
    public void Only_one_Tailscale_address_is_taken(string? text, bool ok) => Assert.Equal(ok, Tailnet.IsAddress(text));

    static UsbipRule Rule(string remote, bool allow = true, string? program = Exe, string ports = "3240", bool enabled = true, bool inbound = true) =>
        new("r", program, inbound, allow, enabled, 6, ports, remote, 7);

    [Fact]
    public void The_port_may_be_open_to_the_paired_desktop_only()
    {
        UsbipFirewall State(params UsbipRule[] rules) => UsbipRules.State(rules, Exe, Host, 2);

        Assert.Equal(UsbipFirewall.Allowed, State(Rule(Host + "/255.255.255.255")));
        Assert.Equal(UsbipFirewall.Allowed, State(Rule(Host)));
        Assert.Equal(UsbipFirewall.Missing, State());
        Assert.Equal(UsbipFirewall.Missing, State(Rule(Host, enabled: false), Rule(Host, inbound: false)));
        // What usbipd-win's own installer leaves, and a rule made by hand for the port alone.
        Assert.Equal(UsbipFirewall.TooWide, State(Rule(Host), Rule("LocalSubnet")));
        Assert.Equal(UsbipFirewall.TooWide, State(Rule(Host), Rule("*", program: null)));
        Assert.Equal(UsbipFirewall.TooWide, State(Rule(Host + ",100.64.0.9")));
        Assert.Equal(UsbipFirewall.Blocked, State(Rule(Host), Rule("*", allow: false)));
    }

    [Fact]
    public void Rules_of_other_programs_and_ports_are_left_alone()
    {
        Assert.False(UsbipRules.Conflicts(Rule("*", program: @"C:\other.exe"), Exe, Host));
        Assert.False(UsbipRules.Conflicts(Rule("*", program: null, ports: "*"), Exe, Host));
        Assert.False(UsbipRules.Conflicts(Rule("*", ports: "80"), Exe, Host));
        // A range for every program lets others in too, yet it is not the launcher's to switch off.
        Assert.False(UsbipRules.Conflicts(Rule("*", program: null, ports: "3000-4000"), Exe, Host));
        Assert.Equal(UsbipFirewall.OpenRange, UsbipRules.State([Rule(Host), Rule("*", program: null, ports: "80, 3000-4000")], Exe, Host, 2));
        Assert.Equal(UsbipFirewall.Allowed, UsbipRules.State([Rule(Host), Rule("*", program: null, ports: "*"), Rule("*", program: null, ports: "80-90")], Exe, Host, 2));
        Assert.True(UsbipRules.Conflicts(Rule("*", ports: "3000-4000"), Exe, Host));
        Assert.True(UsbipRules.Conflicts(Rule("LocalSubnet"), Exe, Host));
        Assert.False(UsbipRules.Conflicts(Rule(Host), Exe, Host));
    }

    [Fact]
    public async Task The_laptop_stays_known_while_it_is_offline_and_nothing_is_guessed()
    {
        var probe = new FakeProbe { Tailscale = FakeProbe.TailscaleJson(online: false).Replace("100.0.0.2", "100.64.0.2") };
        string? name = null;
        var laptop = new PairedLaptop(probe, FakeProbe.Paths, () => name);

        Assert.Null(await laptop.AddressAsync(default));   // none was chosen, though there is only one
        name = "laptop";
        Assert.Equal("100.64.0.2", await laptop.AddressAsync(default));
        name = "another";
        Assert.Null(await laptop.AddressAsync(default));
    }

    [Fact]
    public async Task The_status_page_speaks_of_the_tablet_link()
    {
        var probe = new FakeProbe();
        var host = await new StatusChecker(probe, FakeProbe.Paths, usbip: new(UsbipLink.Linked, "연결", "Intuos S")).RunAsync(Role.Host, null);
        var laptop = await new StatusChecker(probe, FakeProbe.Paths, use: new(true, [new("56a/374", "Intuos S")])).RunAsync(Role.Client, null);

        Assert.Contains("Intuos S", host.Checks.Single(c => c.Id == "tablet").Detail);
        Assert.Contains("usbipd-win", laptop.Checks.Single(c => c.Id == "usb").Detail);
        Assert.Equal(Level.Problem, laptop.Checks.Single(c => c.Id == "usb").Level);
    }
}
