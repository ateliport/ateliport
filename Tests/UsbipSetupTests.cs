using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>The one administrator approval on the laptop, and the way back.</summary>
public class UsbipSetupTests
{
    const string Host = "100.64.0.1", Tablet = "56a/374", User = "S-1-5-21-1";

    sealed class Laptop : IUsbipSystem
    {
        public bool Has = true, Protected = true, Running = true;
        public string Start = "auto";
        public string? Record, FailAt;
        public List<UsbipdDevice> Devices = [new(Tablet, "3-2", null, null, "Intuos S"), new("c45/6a15", "1-4", null, null, "Camera")];
        public Dictionary<string, bool> Walls = new() { ["usbipd|allow|3240|LocalSubnet"] = true };
        public string? OwnRule;
        public bool Mine, Blocked;
        public List<string> Did = [];
        public HashSet<string> Tasks = [];
        int _next;
        /// <summary>An usbipd-win that can share a product wherever it is plugged in.</summary>
        public bool Follows = true;
        public List<UsbipPolicy> Policies = [];
        public bool CanFollow() => Follows;
        public IReadOnlyList<UsbipPolicy> Rules() => [.. Policies];
        public void AddRule(string device) { Step("policy"); Policies.Add(new($"rule{++_next}", true, device, null)); }
        public void RemoveRule(string guid) { Step("undo"); Assert.Equal(1, Policies.RemoveAll(p => p.Guid == guid)); }
        /// <summary>What usbipd does by itself when the desktop asks for a product with a rule.</summary>
        public void AutoBind(string device, string bus) => Devices.Add(new(device, bus, $"auto{++_next}", null, "moved"));

        /// <summary>From the failure on nothing works any more, as when the PC goes off.</summary>
        public bool Dies;
        bool _dead;
        void Step(string name)
        {
            Assert.False(Open && (Policies.Count > 0 || Devices[0].Shared is { } && Devices[0].Shared != "own"), "the tablet can be had before " + name);
            Did.Add(name);
            _dead |= Dies && FailAt == name;
            if (FailAt == name || Dies && _dead) throw new InvalidOperationException(name);
        }
        /// <summary>Somebody else in the network reaches usbipd.</summary>
        public bool Open => Running && !Blocked && Walls.Any(r => r.Value && r.Key.Contains("|allow|"));
        public bool Installed() => Has;
        public bool Ours() => Mine;
        public IReadOnlyList<string> Opened() => Walls.Keys.Where(k => k.StartsWith("usbipd|allow|")).ToList();
        public void Block() { Step("block"); Blocked = true; }
        public void Unblock() { Step("unblock"); Blocked = false; }
        public bool WriteProtected() => Protected;
        public string? ReadRecord() => Record;
        public void WriteRecord(string text) { Step("record"); Record = text; }
        public void DeleteRecord() { Step("undo"); Record = null; }
        public IReadOnlyList<UsbipdDevice> State() => [.. Devices];
        void Change(Predicate<UsbipdDevice> which, string? shared)
        {
            var i = Devices.FindIndex(which);
            Devices[i] = Devices[i] with { Shared = shared };
        }
        public void Bind(string busId) { Step("bind"); Change(d => d.BusId == busId, $"guid{++_next}"); }
        public void Unbind(string shared) { Step("undo"); Change(d => d.Shared == shared, null); }
        public (string, bool) Service() => (Start, Running);
        public void SetStart(string start) { Step("start"); Start = start; }
        public void StartService() { Step("undo"); Running = true; }
        public void StopService() { Step("stop"); Running = false; }
        public IReadOnlyList<string> Conflicts(string host) => Walls.Where(r => r.Value).Select(r => r.Key).ToList();
        public void SwitchRule(string key, bool on) { Step(on ? "undo" : "rule"); Walls[key] = on; }
        public void AddOwnRule(string host) { Step("own-rule"); OwnRule = host; }
        public void RemoveOwnRules() { Step("undo"); OwnRule = null; }
        public void RegisterTasks(string user) { Step("tasks"); Tasks.Add(user); }
        public void DeleteTasks(string user) { Step("undo"); Tasks.Remove(user); }

        public string Picture() => string.Join(';', Start, Running, Record, OwnRule, string.Join(',', Tasks), Blocked,
            string.Join(',', Walls), string.Join(',', Policies), string.Join(',', Devices.Select(d => d.Shared is null ? "-" : "shared")));
    }

    [Fact]
    public void One_run_shares_only_the_tablet_with_only_the_desktop_and_undo_puts_everything_back()
    {
        var laptop = new Laptop();
        var before = laptop.Picture();

        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Setup(laptop, [Tablet], Host, User));

        Assert.NotNull(laptop.Devices[0].Shared);
        Assert.Null(laptop.Devices[1].Shared);
        Assert.Equal("demand", laptop.Start);
        Assert.False(laptop.Running);
        Assert.Equal(Host, laptop.OwnRule);
        Assert.DoesNotContain(true, laptop.Walls.Values);
        Assert.Contains(User, laptop.Tasks);

        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Remove(laptop, User));
        Assert.Equal(before, laptop.Picture());
    }

    [Theory]
    [InlineData("bind")]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("rule")]
    [InlineData("policy")]
    [InlineData("own-rule")]
    [InlineData("tasks")]
    [InlineData("record")]
    [InlineData("unblock")]
    public void A_failure_takes_back_what_that_run_changed(string at)
    {
        var laptop = new Laptop { FailAt = at };
        var before = laptop.Picture();
        Assert.Equal(UsbipOutcome.Failed, UsbipSetup.Setup(laptop, [Tablet], Host, User));
        Assert.Equal(before, laptop.Picture());
    }

    /// <summary>The PC goes off half way: nothing is taken back, and a later run has to do it.</summary>
    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("rule")]
    [InlineData("bind")]
    [InlineData("policy")]
    [InlineData("own-rule")]
    [InlineData("tasks")]
    public void What_a_power_cut_left_half_done_can_still_be_undone(string at)
    {
        var laptop = new Laptop { FailAt = at, Dies = true };
        var before = laptop.Picture();
        UsbipSetup.Setup(laptop, [Tablet], Host, User);
        Assert.NotEqual(before, laptop.Picture());

        laptop.FailAt = null;
        laptop.Dies = false;
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Remove(laptop, User));
        Assert.Equal(before, laptop.Picture());
    }

    /// <summary>Set up by 0.14.0, whose record tells of the open state usbipd-win was installed with.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_the_launcher_installed_is_never_opened_again(bool recorded)
    {
        var laptop = new Laptop();
        laptop.Walls["mine|block|3240|*"] = true;
        if (recorded) UsbipSetup.Setup(laptop, [Tablet], Host, User);
        laptop.Mine = true;
        laptop.Running = true;

        Assert.Equal(UsbipOutcome.DoneClosed, UsbipSetup.Remove(laptop, User));

        Assert.False(laptop.Running);
        Assert.Equal("demand", laptop.Start);
        Assert.False(laptop.Walls["usbipd|allow|3240|LocalSubnet"]);
        Assert.True(laptop.Walls["mine|block|3240|*"]);   // the user's own
        Assert.Null(laptop.Devices[0].Shared);
        Assert.Null(laptop.Record);
        Assert.Null(laptop.OwnRule);
    }

    [Fact]
    public void A_failed_setup_does_not_open_it_again_either()
    {
        var laptop = new Laptop { Mine = true, Blocked = true, FailAt = "tasks" };
        Assert.Equal(UsbipOutcome.Failed, UsbipSetup.Setup(laptop, [Tablet], Host, User));
        Assert.False(laptop.Running);
        Assert.DoesNotContain(true, laptop.Walls.Values);

        laptop.FailAt = null;
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Setup(laptop, [Tablet], Host, User));
        Assert.False(laptop.Blocked);
        Assert.Equal(Host, laptop.OwnRule);
    }

    [Theory]
    [InlineData("LocalSubnet", true)]
    [InlineData("*", true)]
    [InlineData("", true)]
    [InlineData("100.64.0.0/255.192.0.0", true)]
    [InlineData("100.64.0.9,LocalSubnet", true)]
    [InlineData("100.64.0.9/255.255.255.255", false)]
    [InlineData("100.64.0.9", false)]
    public void The_installer_s_rule_is_told_from_one_for_a_single_PC(string remote, bool opened)
    {
        UsbipRule Rule(string? program, bool allow = true) => new("usbipd", program, true, allow, true, 6, "3240", remote, 7);
        Assert.Equal(opened, UsbipRules.Opened(Rule(@"C:\p\usbipd.exe"), @"C:\p\usbipd.exe"));
        Assert.Equal(opened, UsbipRules.Opened(Rule(@"C:\p\usbipd.exe") with { Enabled = false }, @"C:\p\usbipd.exe"));
        Assert.False(UsbipRules.Opened(Rule(@"C:\p\usbipd.exe", allow: false), @"C:\p\usbipd.exe"));
        Assert.False(UsbipRules.Opened(Rule(null), @"C:\p\usbipd.exe"));
        Assert.False(UsbipRules.Opened(Rule(@"C:\other\usbipd.exe"), @"C:\p\usbipd.exe"));
    }

    [Theory]
    [InlineData("S-1-5-21-1-2-3-1001", true)]
    [InlineData("S-1-12-1-1-2-3-4", true)]
    [InlineData("S-1-1-0", false)]
    [InlineData("S-1-5-32-545", false)]
    [InlineData("S-1-5-11", false)]
    public void The_tasks_are_for_one_person_and_never_for_a_group(string sid, bool one) => Assert.Equal(one, UsbipSetup.IsUser(sid));

    [Fact]
    public void Nothing_is_changed_when_it_would_lend_more_or_cannot_tell_what()
    {
        void Refused(UsbipOutcome why, Laptop laptop, string device = Tablet, string host = Host)
        {
            var before = laptop.Picture();
            Assert.Equal(why, UsbipSetup.Setup(laptop, [device], host, User));
            Assert.Equal(before, laptop.Picture());
        }

        var other = new Laptop();
        other.Devices[1] = other.Devices[1] with { Shared = "x" };
        Refused(UsbipOutcome.OtherShared, other);
        // Also one that is not plugged in now: it would be lent as soon as it is.
        other.Devices[1] = other.Devices[1] with { BusId = null };
        Refused(UsbipOutcome.OtherShared, other);
        var used = new Laptop();
        used.Devices[0] = used.Devices[0] with { Shared = "x", Client = "100.64.0.9" };
        Refused(UsbipOutcome.InUse, used);
        foreach (var rule in new UsbipPolicy[] { new("a", true, null, "1-1"), new("b", true, "c45/6a15", null) })
            Refused(UsbipOutcome.OtherRule, new Laptop { Policies = { rule } });
        var unplugged = new Laptop { Follows = false };
        unplugged.Devices.RemoveAt(0);
        Refused(UsbipOutcome.NotPlugged, unplugged);
        Refused(UsbipOutcome.NotInstalled, new Laptop { Has = false });
        Refused(UsbipOutcome.NotProtected, new Laptop { Protected = false });
        Refused(UsbipOutcome.Failed, new Laptop(), device: "56a/374 --all");
        Refused(UsbipOutcome.Failed, new Laptop(), host: "0.0.0.0/0");
    }

    [Fact]
    public void Another_tablet_later_replaces_the_first_and_undo_still_knows_the_beginning()
    {
        var laptop = new Laptop();
        laptop.Devices.Add(new("256c/6d", "3-4", null, null, "Other tablet"));
        var before = laptop.Picture();
        UsbipSetup.Setup(laptop, [Tablet], Host, User);

        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Setup(laptop, ["256c/6d"], "100.64.0.7", "S-1-5-21-2"));

        Assert.Equal([false, false, true], laptop.Devices.Select(d => d.Shared is not null));
        Assert.Equal("100.64.0.7", laptop.OwnRule);
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Remove(laptop, User));
        Assert.Equal(before, laptop.Picture());
    }

    const string Pad = "54c/ce6";

    [Fact]
    public void Several_are_shared_wherever_they_are_and_undo_takes_back_what_usbipd_added_itself()
    {
        var laptop = new Laptop();
        laptop.Devices.Add(laptop.Devices[0] with { BusId = "3-3" });   // a second one of the same kind
        var before = laptop.Picture();

        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Setup(laptop, [Tablet, Pad], Host, User));   // the pad is not plugged in

        Assert.Equal([true, false, true], laptop.Devices.Select(d => d.Shared is not null));
        Assert.Equal([Tablet, Pad], laptop.Policies.Select(p => p.Id));
        laptop.AutoBind(Pad, "2-1");
        laptop.AutoBind(Tablet, "2-2");
        // Saved again, that is still the launcher's.
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Setup(laptop, [Tablet, Pad], Host, User));
        Assert.Equal(2, laptop.Policies.Count);

        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Remove(laptop, User));
        laptop.Devices.RemoveRange(3, 2);
        Assert.Equal(before, laptop.Picture());
    }

    [Fact]
    public void One_taken_off_the_list_is_no_longer_shared_in_any_place()
    {
        var laptop = new Laptop();
        UsbipSetup.Setup(laptop, [Tablet, Pad], Host, User);
        laptop.AutoBind(Pad, "2-1");

        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Setup(laptop, [Tablet], Host, User));

        Assert.Equal([Tablet], laptop.Policies.Select(p => p.Id));
        Assert.Equal([Tablet], laptop.Devices.Where(d => d.Shared is not null).Select(d => d.Id));
        Assert.True(UsbipRecord.Parse(laptop.Record)!.Lends([Tablet]));
    }

    [Fact]
    public void Rules_and_entries_of_the_user_for_the_same_product_stay()
    {
        var laptop = new Laptop { Policies = { new("mine", true, Tablet, null), new("deny", false, null, "9-9") } };
        laptop.Devices.Add(new(Tablet, null, "own", null, "elsewhere"));
        UsbipSetup.Setup(laptop, [Tablet], Host, User);
        Assert.Equal(2, laptop.Policies.Count);
        UsbipSetup.Setup(laptop, [Tablet, Pad], Host, User);
        UsbipSetup.Remove(laptop, User);
        Assert.Equal(["mine", "deny"], laptop.Policies.Select(p => p.Guid));
        Assert.Equal(["own"], laptop.Devices.Select(d => d.Shared).OfType<string>());
    }

    /// <summary>Set up by 0.14, for one device at one place.</summary>
    [Fact]
    public void The_setup_of_the_version_before_is_taken_over_and_can_be_undone()
    {
        const string old = """{"Device":"56a/374","Host":"100.64.0.1","Users":["S-1-5-21-1"],"Bound":["g1"],"StartBefore":"auto","WasRunning":true,"Disabled":["usbipd|allow|3240|LocalSubnet"]}""";
        Laptop After014()
        {
            var laptop = new Laptop { Record = old, Running = false, Start = "demand", OwnRule = Host, Tasks = { User } };
            laptop.Walls["usbipd|allow|3240|LocalSubnet"] = false;
            laptop.Devices[0] = laptop.Devices[0] with { Shared = "g1" };
            return laptop;
        }
        Assert.True(UsbipRecord.Parse(old)!.Lends([Tablet]));
        var asIs = After014();
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Remove(asIs, User));
        Assert.Equal(new Laptop().Picture(), asIs.Picture());

        var again = After014();
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Setup(again, [Tablet, Pad], Host, User));
        Assert.Equal(2, again.Policies.Count);
        Assert.Equal("g1", again.Devices[0].Shared);
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Remove(again, User));
        Assert.Equal(new Laptop().Picture(), again.Picture());
    }

    [Fact]
    public void An_older_usbipd_shares_the_place_only()
    {
        var laptop = new Laptop { Follows = false };
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Setup(laptop, [Tablet], Host, User));
        Assert.Empty(laptop.Policies);
        Assert.NotNull(laptop.Devices[0].Shared);
    }

    [Fact]
    public void Sharing_the_user_did_before_is_not_undone()
    {
        var laptop = new Laptop { Running = false, Start = "demand" };
        laptop.Devices[0] = laptop.Devices[0] with { Shared = "own" };

        UsbipSetup.Setup(laptop, [Tablet], Host, User);
        UsbipSetup.Remove(laptop, User);

        Assert.Equal("own", laptop.Devices[0].Shared);
    }

    [Fact]
    public void Undo_works_after_usbipd_was_removed_and_waits_while_the_tablet_is_used()
    {
        var laptop = new Laptop();
        UsbipSetup.Setup(laptop, [Tablet], Host, User);
        laptop.Devices[0] = laptop.Devices[0] with { Client = Host };
        Assert.Equal(UsbipOutcome.InUse, UsbipSetup.Remove(laptop, User));
        Assert.NotNull(laptop.Record);

        laptop.Has = false;
        Assert.Equal(UsbipOutcome.Done, UsbipSetup.Remove(laptop, User));
        Assert.Null(laptop.Record);
        Assert.Null(laptop.OwnRule);
        Assert.Empty(laptop.Tasks);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    public void A_record_that_cannot_be_read_is_none(string? text) => Assert.Null(UsbipRecord.Parse(text));

    [Fact]
    public void The_uninstaller_asks_the_launcher_to_undo_by_the_same_names()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "RemoteLauncher.slnx"))) folder = folder.Parent;
        var script = File.ReadAllText(Path.Combine(folder.FullName, "installer", "RemoteLauncher.iss"));
        var adapter = File.ReadAllText(Path.Combine(folder.FullName, "Adapters", "UsbipAdmin.cs"));

        Assert.Contains($"'{RemoteLauncher.Adapters.WindowsUsbipAdmin.RemoveArgument}'", script);
        Assert.Contains(@"\RemoteLauncher\Usbip\setup.json", script);
        Assert.EndsWith(@"\RemoteLauncher\Usbip", KnownPaths.Default().UsbipFolder);
        Assert.Contains("RecordName = \"setup.json\"", adapter);
        Assert.Contains("ExitBase = 70", adapter);
        Assert.Contains("else if Code <> 70 then", script);
        Assert.Contains($"if Code = {70 + (int)UsbipOutcome.DoneClosed} then", script);
        Assert.Contains(@"\RemoteLauncher\Usbip\components.json", script);
        Assert.Contains(RemoteLauncher.Adapters.WindowsUsbipAdmin.BlockName, script);
        Assert.Contains(RemoteLauncher.Adapters.WindowsUsbipAdmin.RuleName, script);
    }
}
