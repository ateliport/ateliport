using System.Net;
using System.Security.Cryptography;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>Installing and removing the two separate programs. No installer is ever run here.</summary>
public class UsbComponentTests
{
    static readonly UsbComponent Laptop = UsbComponents.Usbipd, Host = UsbComponents.UsbipWin2;
    static readonly DateTime Boot = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    sealed class Pc : IComponentSystem, IComponentAdmin, IUsbipPort
    {
        public string Start = "none";
        public bool Running, Blocked, Rule;
        public bool Open => Running && Rule && !Blocked;
        public IUsbipPort Port => this;
        public (string, bool) Service() => Start == "none" ? throw new InvalidOperationException("no service") : (Start, Running);
        public void SetStart(string start) { Step("start"); Start = start; }
        public void StopService() { Step("stop"); Running = false; }
        public IReadOnlyList<string> Opened() => ["usbipd"];
        public void SwitchRule(string key, bool on) { Step("rule"); Rule = on; }
        public void Block() { Step("block"); Blocked = true; }
        public void Unblock() { Step("unblock"); Blocked = false; }

        public string? Version, Record, Dies;
        public bool There, Protected = true, Known = true, Used, SetUp, Works = true;
        public string? SignedBy, OtherName;
        public bool Signed = true;
        public int Code;
        public DateTime Started = Boot;
        public List<string> Did = [];
        public string Problem = "";

        void Step(string what)
        {
            Assert.False(Open, "open to the network before " + what);
            Did.Add(what);
            if (Dies == what) throw new InvalidOperationException(what);
        }

        public string? InstalledVersion(UsbComponent c) => Version;
        public bool Present(UsbComponent c) => There || Version is not null;
        public bool WriteProtected() => Protected;
        public string TakeCopy(string source, UsbComponent c) { Step("copy"); return "copy of " + source; }
        public bool Matches(string file, UsbComponent c)
        {
            SignedBy = c.Signer;   // as the real file is
            return Known && file == "copy of got";
        }
        public string? Signer(string file) => !Signed ? null : OtherName ?? SignedBy;
        public int RunInstaller(UsbComponent c, string file)
        {
            Assert.Equal("copy of got", file);
            Step("run");
            if (Works) Version = c.Version;
            if (Works && c == Laptop) (Start, Running, Rule) = ("auto", true, true);
            return Code;
        }
        public int RunUninstaller(UsbComponent c)
        {
            Step("remove");
            if (Works) (Version, There, Running, Rule) = (null, false, false, false);
            return Code;
        }
        public void Delete(string file) => Step("delete");
        public string? ReadRecord() => Record;
        public void WriteRecord(string text) => Record = text;
        public DateTime StartedAt() => Started;
        public bool InUse(UsbComponent c) => Used;
        public bool StillSetUp(UsbComponent c) => SetUp;

        public ComponentEntry? Entry(UsbComponent c) => ComponentRecord.Parse(Record).Find(c.Id);
        public Task<(string? File, string Problem)> DownloadAsync(UsbComponent c, CancellationToken ct = default) =>
            Task.FromResult<(string?, string)>(Problem.Length > 0 ? (null, Problem) : ("got", ""));
        public Task<ComponentOutcome?> InstallAsync(UsbComponent c, string file, CancellationToken ct = default) =>
            Task.FromResult<ComponentOutcome?>(UsbComponents.Install(this, c, file));
        public Task<ComponentOutcome?> RemoveAsync(UsbComponent c, CancellationToken ct = default) => Task.FromResult<ComponentOutcome?>(UsbComponents.Remove(this, c));
    }

    [Fact]
    public void Only_two_known_files_from_the_projects_own_releases()
    {
        foreach (var c in new[] { Laptop, Host })
        {
            Assert.Same(c, UsbComponents.Find(c.Id));
            foreach (var file in new[] { c.X64, c.Arm64 })
            {
                Assert.Matches("^https://github\\.com/(dorssel/usbipd-win|vadimgrn/usbip-win2)/releases/download/", file.Url.AbsoluteUri);
                Assert.Contains(c.Version, file.Url.AbsoluteUri);
                Assert.Matches("^[0-9A-F]{64}$", file.Sha256);
            }
        }
        Assert.Null(UsbComponents.Find("anything"));
        Assert.Same(Host, UsbComponents.For(Role.Host));
        Assert.Same(Laptop, UsbComponents.For(Role.Client));
    }

    [Fact]
    public void Neither_installer_restarts_Windows_by_itself()
    {
        Assert.Equal((null, "/i f /qn /norestart"), Line(UsbComponents.Installer(Laptop, "f")));
        Assert.Equal((null, "/x {EA1D5623-E6A7-4E4A-9259-E39722050300} /qn /norestart"), Line(UsbComponents.Uninstaller(Laptop, "folder")));
        Assert.Equal(("f", "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTEXITCODE=3010"), Line(UsbComponents.Installer(Host, "f")));
        Assert.Equal((@"folder\unins000.exe", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"), Line(UsbComponents.Uninstaller(Host, "folder")));
        static (string?, string) Line((string? Exe, string[] Arguments) c) => (c.Exe, string.Join(' ', c.Arguments));
    }

    [Fact]
    public async Task Installed_then_restarted_then_removed()
    {
        var pc = new Pc { Code = 3010 };
        var step = new UsbComponentStep(Host, pc, () => false);
        var before = await step.DetectAsync();
        Assert.True(before.Needed);
        Assert.Contains("키보드와 마우스", before.Text);
        Assert.Contains("재부팅해야", before.Text);
        Assert.False(step.Ready);

        var done = await step.ApplyAsync();
        Assert.True(done.Success);
        Assert.Contains(UsbComponentStep.Restart, done.Message);
        Assert.Equal(["copy", "run", "delete"], pc.Did);
        Assert.True(step.AwaitsRestart);
        Assert.False(step.Ready);
        Assert.False((await step.DetectAsync()).CanApply);
        Assert.Equal(StepStatus.Restart, (await step.DetectAsync()).Label);
        Assert.Equal(("Restart needed", "재부팅 필요"), (L.StepRestart.English, L.StepRestart.Korean));

        pc.Started = Boot.AddSeconds(5);   // the clock was set, nothing more
        Assert.True(step.AwaitsRestart);
        pc.Started = Boot.AddHours(1);
        Assert.True(step.Ready);
        Assert.False((await step.DetectAsync()).Needed);
        Assert.True((await step.DetectAsync()).CanUndo);

        Assert.True((await step.UndoAsync()).Success);
        Assert.Null(pc.Version);
        Assert.Null(pc.Entry(Host));
    }

    [Theory]
    [InlineData(ComponentOutcome.WrongFile)]
    [InlineData(ComponentOutcome.NotSigned)]
    [InlineData(ComponentOutcome.NotProtected)]
    [InlineData(ComponentOutcome.OtherVersion)]
    public void Nothing_is_run_when_the_file_or_the_place_is_not_as_expected(ComponentOutcome why)
    {
        var pc = new Pc();
        switch (why)
        {
            case ComponentOutcome.WrongFile: pc.Known = false; break;
            case ComponentOutcome.NotSigned: pc.Signed = false; break;
            case ComponentOutcome.NotProtected: pc.Protected = false; break;
            case ComponentOutcome.OtherVersion: pc.There = true; break;
        }
        Assert.Equal(why, UsbComponents.Install(pc, Laptop, "got"));
        Assert.DoesNotContain("run", pc.Did);
        Assert.Equal(pc.Did.Contains("copy"), pc.Did.Contains("delete"));
        Assert.Null(pc.Record);
    }

    /// <summary>The known file with a signature Windows accepts, but of somebody else: also of the other of the two.</summary>
    [Theory]
    [InlineData("Somebody")]
    [InlineData("")]
    [InlineData("open source developer, frans van dorsselaer")]
    [InlineData("Open Source Developer, Frans van Dorsselaer ")]
    [InlineData("Open Source Developer")]
    [InlineData("Cloudyne Systems (Scheibling Consulting AB)")]
    public async Task Another_signer_s_file_is_not_run(string name)
    {
        var pc = new Pc { OtherName = name };
        Assert.Equal(ComponentOutcome.OtherSigner, UsbComponents.Install(pc, Laptop, "got"));
        Assert.DoesNotContain("run", pc.Did);
        Assert.Contains("delete", pc.Did);
        Assert.Null(pc.Record);
        var said = await new UsbComponentStep(Laptop, pc, () => false).ApplyAsync();
        Assert.False(said.Success);
        Assert.Contains(Laptop.Signer, said.Message);
    }

    /// <summary>The names hold a comma and brackets: what is read from a certificate has to be the whole name.</summary>
    [Fact]
    public void The_signer_s_name_is_read_whole()
    {
        foreach (var c in new[] { Laptop, Host })
        {
            var name = new System.Security.Cryptography.X509Certificates.X500DistinguishedNameBuilder();
            name.AddCountryOrRegion("SE");
            name.AddOrganizationName("Another name");
            name.AddCommonName(c.Signer);
            using var key = RSA.Create(2048);
            using var certificate = new System.Security.Cryptography.X509Certificates.CertificateRequest(name.Build(), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
            Assert.Equal(c.Signer, Signatures.NameOf(certificate));
        }
    }

    [Fact]
    public async Task Usbipd_is_never_open_to_the_network_while_it_is_installed()
    {
        var pc = new Pc();
        var step = new UsbComponentStep(Laptop, pc, () => false);
        Assert.Contains("3240", (await step.DetectAsync()).Text);
        Assert.Contains(L.UsbipSetup.Text, (await step.ApplyAsync()).Message);
        Assert.Equal(["copy", "block", "run", "block", "start", "stop", "rule", "unblock", "delete"], pc.Did);
        Assert.True(pc is { Start: "demand", Running: false, Rule: false, Blocked: false });
        Assert.True(step.Ready);
    }

    /// <summary>The PC goes off in the middle: blocked until the same button, or the one that removes it, is pressed.</summary>
    [Theory]
    [InlineData("start", true)]
    [InlineData("stop", true)]
    [InlineData("rule", true)]
    [InlineData("unblock", true)]
    [InlineData("stop", false)]
    public void Cut_off_half_way_it_stays_blocked_until_it_is_finished_or_removed(string at, bool again)
    {
        var pc = new Pc { Dies = at };
        Assert.Equal(ComponentOutcome.Failed, UsbComponents.Install(pc, Laptop, "got"));
        Assert.True(pc.Blocked);
        Assert.False(pc.Entry(Laptop)!.Finished);

        pc.Dies = null;
        Assert.Equal(ComponentOutcome.Done, again ? UsbComponents.Install(pc, Laptop, "got") : UsbComponents.Remove(pc, Laptop));
        Assert.True(pc is { Blocked: false, Running: false, Rule: false });
        Assert.Equal(1, pc.Did.Count(d => d == "run"));
    }

    [Fact]
    public void Without_the_block_nothing_is_installed_and_the_other_program_needs_none()
    {
        var pc = new Pc { Dies = "block" };
        Assert.Equal(ComponentOutcome.Failed, UsbComponents.Install(pc, Laptop, "got"));
        Assert.DoesNotContain("run", pc.Did);
        var host = new Pc();
        UsbComponents.Install(host, Host, "got");
        Assert.DoesNotContain("block", host.Did);
    }

    [Theory]
    [InlineData(1603)]
    [InlineData(0)]
    public void An_installer_that_failed_leaves_no_claim(int code)
    {
        var pc = new Pc { Code = code, Works = false };
        Assert.Equal(ComponentOutcome.Failed, UsbComponents.Install(pc, Laptop, "got"));
        Assert.Null(pc.Entry(Laptop));
        Assert.False(pc.Blocked);
        Assert.Contains("delete", pc.Did);
    }

    /// <summary>The PC goes off while the installer runs, with the program half there or wholly there.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("0.9.8.1")]
    public async Task After_a_break_the_step_goes_on_where_it_was(string? version)
    {
        var pc = new Pc { Dies = "run" };
        UsbComponents.Install(pc, Host, "got");
        Assert.False(pc.Entry(Host)!.Finished);
        (pc.There, pc.Version, pc.Dies) = (true, version, null);

        var step = new UsbComponentStep(Host, pc, () => false);
        Assert.False(step.Ready);
        var state = await step.DetectAsync();
        Assert.True(state is { Needed: true, CanApply: true, CanUndo: true });
        Assert.Contains("도중에 끊겼습니다", state.Text);

        Assert.True((await step.ApplyAsync()).Success);
        Assert.Equal(version is null ? 2 : 1, pc.Did.Count(d => d == "run"));
        Assert.True(pc.Entry(Host)!.Finished);
        Assert.True(step.AwaitsRestart);
    }

    [Fact]
    public async Task What_the_user_installed_is_used_as_it_is_and_never_removed()
    {
        var pc = new Pc { Version = Laptop.Version };
        var step = new UsbComponentStep(Laptop, pc, () => false);
        Assert.True(step.Ready);
        Assert.False((await step.DetectAsync()).CanUndo);
        Assert.Equal(ComponentOutcome.Done, UsbComponents.Install(pc, Laptop, "got"));
        Assert.Equal(ComponentOutcome.NotOurs, UsbComponents.Remove(pc, Laptop));
        Assert.Empty(pc.Did);
    }

    [Fact]
    public void Removal_waits_for_the_tablet_and_for_the_setup_to_be_put_back()
    {
        var pc = new Pc();
        UsbComponents.Install(pc, Laptop, "got");
        pc.SetUp = true;
        Assert.Equal(ComponentOutcome.StillSetUp, UsbComponents.Remove(pc, Laptop));
        (pc.SetUp, pc.Used) = (false, true);
        Assert.Equal(ComponentOutcome.InUse, UsbComponents.Remove(pc, Laptop));
        pc.Used = false;
        pc.Works = false;
        Assert.Equal(ComponentOutcome.Failed, UsbComponents.Remove(pc, Laptop));
        Assert.NotNull(pc.Entry(Laptop));   // can be tried again
        pc.Works = true;
        Assert.Equal(ComponentOutcome.Done, UsbComponents.Remove(pc, Laptop));
        Assert.Null(pc.Entry(Laptop));
    }

    [Fact]
    public async Task Never_during_a_session_and_a_declined_approval_changes_nothing()
    {
        var on = true;
        var pc = new Pc();
        var step = new UsbComponentStep(Host, pc, () => on);
        Assert.False((await step.DetectAsync()).CanApply);
        Assert.Equal(UsbComponentStep.RemoteOn, (await step.ApplyAsync()).Message);
        Assert.Equal(UsbComponentStep.RemoteOn, (await step.UndoAsync()).Message);

        var looks = 0;   // it begins during the download
        Assert.False((await new UsbComponentStep(Host, pc, () => ++looks > 1).ApplyAsync()).Success);
        on = false;
        pc.Problem = "no net";
        Assert.Equal("no net", (await step.ApplyAsync()).Message);
        Assert.Empty(pc.Did);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("""{"Entries":[null]}""")]
    [InlineData("""{"Entries":[{"Id":null}]}""")]
    public void A_record_that_cannot_be_read_claims_nothing(string? text) => Assert.Empty(ComponentRecord.Parse(text).Entries);

    sealed class Web(byte[] body, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new ByteArrayContent(body) });
        }
    }

    [Fact]
    public async Task Only_the_very_file_is_kept_and_it_is_not_fetched_twice()
    {
        var folder = Directory.CreateTempSubdirectory("ateliport-get-").FullName;
        try
        {
            var body = RandomNumberGenerator.GetBytes(200_000);
            var wanted = new ComponentFile(new("https://example.invalid/a/setup.msi"), Convert.ToHexString(SHA256.HashData(body)), body.Length);
            foreach (var bad in new[] { new Web([1, 2, 3]), new Web([.. body, 1]), new Web([.. body[..^1], (byte)(body[^1] ^ 1)]), new Web([], HttpStatusCode.NotFound) })
            {
                var (none, problem) = await PinnedDownload.GetAsync(wanted, folder, new HttpClient(bad));
                Assert.Null(none);
                Assert.NotEmpty(problem);
                Assert.Empty(Directory.GetFiles(folder));
            }

            File.WriteAllText(Path.Combine(folder, "setup.msi"), "something else of that name");
            var web = new Web(body);
            for (var i = 0; i < 2; i++)
            {
                var (file, _) = await PinnedDownload.GetAsync(wanted, folder, new HttpClient(web));
                Assert.Equal(body, File.ReadAllBytes(file!));
            }
            Assert.Equal(1, web.Asked);
            Assert.Single(Directory.GetFiles(folder));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
