using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

sealed class FakeApi : ISunshineApi
{
    public string Seen { get; set; } = "AAAA1111";
    public string Version { get; set; } = "2026.516.143833";
    public SunshineApiError? Error { get; set; }
    public bool Account { get; set; }
    /// <summary>How many times Sunshine says "nothing is waiting" before it takes the PIN.</summary>
    public int NotYet { get; set; }
    public bool Accepts { get; set; } = true;
    public Action? OnAccepted { get; set; }
    public List<string> Calls { get; } = [];
    public string? SentPin { get; private set; }

    void Check(string call)
    {
        Calls.Add(call);
        if (Error is { } error) throw new SunshineApiException(error);
    }

    public Task<string> ReadFingerprintAsync(string host, CancellationToken ct = default) { Calls.Add("fingerprint"); return Task.FromResult(Seen); }
    public Task<bool> HasAccountAsync(string host, string fp, CancellationToken ct = default) { Check("has"); return Task.FromResult(Account); }
    public Task<string> VersionAsync(string host, string fp, SunshineLogin login, CancellationToken ct = default) { Check("version"); return Task.FromResult(Version); }

    public Task<bool> SubmitPinAsync(string host, string fp, SunshineLogin login, string pin, string name, CancellationToken ct = default)
    {
        Check("pin");
        if (NotYet-- > 0 || !Accepts) return Task.FromResult(false);
        SentPin = pin;
        OnAccepted?.Invoke();
        return Task.FromResult(true);
    }

    public Task<bool> CreateAccountAsync(string host, string fp, SunshineLogin login, CancellationToken ct = default)
    {
        Check("create");
        Account = true;
        return Task.FromResult(true);
    }
}

sealed class MemoryPins : IPinStore
{
    public Dictionary<string, string> All { get; } = [];
    public string? Get(string host) => All.GetValueOrDefault(host);
    public void Save(string host, string fingerprint) => All[host] = fingerprint;
    public void Remove(string host) => All.Remove(host);
}

/// <summary>A pretend Moonlight: "list" ends at once, "pair" stays open like its window does.</summary>
sealed class FakeMoonlight : IProgramStarter
{
    public bool Paired { get; set; }
    public List<IReadOnlyList<string>> Started { get; } = [];
    public Window? PairWindow { get; private set; }

    public IRunningProgram Start(string exe, IReadOnlyList<string> args)
    {
        Started.Add(args);
        if (args[0] == "list") return new Window { HasExited = true, ExitCode = Paired ? 0 : -1 };
        return PairWindow = new Window();
    }


    public sealed class Window : IRunningProgram
    {
        public bool HasExited { get; set; }
        public bool Stopped { get; private set; }
        public int Id => 7;
        public DateTime StartedUtc => DateTime.UnixEpoch;
        public int ExitCode { get; set; }
        public Task WaitForExitAsync(CancellationToken ct) => Task.CompletedTask;
        public bool TryStop() { Stopped = true; HasExited = true; return true; }
    }
}

public class PairingTests
{
    [Fact]
    public async Task The_log_has_the_steps_and_no_login_address_or_PIN()
    {
        var lines = new List<string>();
        await new Pairing(_probe, _moonlight, FakeProbe.Paths, _api, _pins, Fast, lines.Add)
            .RunAsync("100.0.0.1", Login, _ => Task.FromResult(false), new Collect(_progress), default);

        var text = string.Join("\n", lines);
        Assert.StartsWith("페어링 시작", text);
        Assert.Contains("페어링 실패", text);
        foreach (var secret in new[] { "admin", "s3cret-word", "100.0.0.1" }) Assert.DoesNotContain(secret, text);
    }

    static readonly PairingTimes Fast = new(
        TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1));
    static readonly SunshineLogin Login = new("admin", "s3cret-word");

    readonly FakeProbe _probe = new();
    readonly FakeApi _api = new();
    readonly FakeMoonlight _moonlight = new();
    readonly MemoryPins _pins = new();
    readonly List<string> _progress = [];
    int _asked;

    sealed class Collect(List<string> into) : IProgress<string>
    {
        public void Report(string value) => into.Add(value);
    }

    Task<SessionResult> Run(bool confirm = true, SunshineLogin? login = null, CancellationToken ct = default) =>
        new Pairing(_probe, _moonlight, FakeProbe.Paths, _api, _pins, Fast).RunAsync(
            "100.0.0.2", login ?? Login, _ => { _asked++; return Task.FromResult(confirm); }, new Collect(_progress), ct);

    [Fact]
    public async Task Pairs_with_the_same_pin_on_both_sides_and_closes_its_window()
    {
        _api.NotYet = 2;
        _api.OnAccepted = () => _moonlight.Paired = true;

        var result = await Run();

        Assert.True(result.Success, result.Message);
        var pair = _moonlight.Started.Single(a => a[0] == "pair");
        Assert.Equal(["pair", "100.0.0.2", "--pin", _api.SentPin!], pair);
        Assert.Matches("^[0-9]{4}$", _api.SentPin);
        Assert.True(_moonlight.PairWindow!.Stopped);
        Assert.Equal("AAAA1111", _pins.Get("100.0.0.2"));
        Assert.Equal(1, _asked);
        Assert.DoesNotContain(_progress.Append(result.Message), m => m.Contains(Login.Password));
    }

    [Fact]
    public async Task Already_paired_changes_nothing_and_needs_no_login()
    {
        _moonlight.Paired = true;

        var result = await Run(login: new("", ""));

        Assert.True(result.Success);
        Assert.Empty(_api.Calls);
        Assert.DoesNotContain(_moonlight.Started, a => a[0] == "pair");
    }

    [Fact]
    public async Task A_refused_fingerprint_sends_nothing()
    {
        var result = await Run(confirm: false);

        Assert.False(result.Success);
        Assert.Equal(["fingerprint"], _api.Calls);
        Assert.Empty(_pins.All);
    }

    [Fact]
    public async Task A_changed_certificate_is_refused_without_asking()
    {
        _pins.Save("100.0.0.2", "BBBB2222");

        var result = await Run();

        Assert.False(result.Success);
        Assert.Equal(["fingerprint"], _api.Calls);
        Assert.Equal(0, _asked);
        Assert.Equal("BBBB2222", _pins.Get("100.0.0.2"));
    }

    [Fact]
    public async Task An_unchecked_sunshine_version_is_left_to_the_user()
    {
        _api.Version = "2027.1.1";

        var result = await Run();

        Assert.False(result.Success);
        Assert.Contains("직접 연결", result.Message);
        Assert.DoesNotContain("pin", _api.Calls);
        Assert.DoesNotContain(_moonlight.Started, a => a[0] == "pair");
    }

    [Fact]
    public async Task A_wrong_password_starts_no_pairing()
    {
        _api.Error = SunshineApiError.Unauthorized;

        var result = await Run();

        Assert.False(result.Success);
        Assert.Empty(_pins.All);
        Assert.DoesNotContain(_moonlight.Started, a => a[0] == "pair");
    }

    [Fact]
    public async Task A_pin_that_is_never_taken_fails_and_closes_the_window()
    {
        _api.Accepts = false;

        var result = await Run();

        Assert.False(result.Success);
        Assert.True(_moonlight.PairWindow!.Stopped);
    }

    [Fact]
    public async Task A_taken_pin_without_a_pairing_is_not_called_success()
    {
        var result = await Run();

        Assert.False(result.Success);
        Assert.True(_moonlight.PairWindow!.Stopped);
    }

    [Fact]
    public async Task Cancelling_closes_the_window()
    {
        using var cancel = new CancellationTokenSource();
        _api.OnAccepted = cancel.Cancel;

        var result = await Run(ct: cancel.Token);

        Assert.False(result.Success);
        Assert.Contains("취소", result.Message);
        Assert.True(_moonlight.PairWindow!.Stopped);
    }

    [Fact]
    public async Task A_running_moonlight_is_left_alone()
    {
        _probe.Processes.Add(new(9, "Moonlight", null));

        var result = await Run();

        Assert.False(result.Success);
        Assert.Empty(_moonlight.Started);
    }

    [Fact]
    public void The_login_does_not_print_itself() => Assert.DoesNotContain("s3cret", $"{Login}");

    SunshineAccount Account() => new(_probe, _api);

    [Fact]
    public async Task A_fresh_sunshine_gets_an_account()
    {
        var account = Account();

        Assert.True((await account.DetectAsync()).Needed);
        var result = await account.CreateAsync(Login);

        Assert.True(result.Success, result.Message);
        Assert.Equal(["fingerprint", "has", "fingerprint", "has", "create", "version"], _api.Calls);
    }

    [Fact]
    public async Task A_stopped_sunshine_is_not_contacted()
    {
        _probe.Services["SunshineService"] = new("SunshineService", false);

        Assert.False((await Account().DetectAsync()).CanApply);
        Assert.False((await Account().CreateAsync(Login)).Success);
        Assert.Empty(_api.Calls);
    }

    [Fact]
    public async Task An_existing_account_is_never_changed()
    {
        _api.Account = true;
        var account = Account();

        Assert.False((await account.DetectAsync()).Needed);
        Assert.False((await account.CreateAsync(Login)).Success);
        Assert.DoesNotContain("create", _api.Calls);
    }

    [Fact]
    public async Task No_account_is_made_on_an_unchecked_version()
    {
        _probe.Versions["Sunshine"] = "2027.1.1";
        var account = Account();

        Assert.False((await account.DetectAsync()).CanApply);
        Assert.False((await account.CreateAsync(Login)).Success);
        Assert.DoesNotContain("create", _api.Calls);
    }
}
