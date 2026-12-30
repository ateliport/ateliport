using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RemoteLauncher.Adapters;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

public sealed record CheckRow(string Title, string Detail, string? Hint, string Badge, Brush Color, Geometry Icon)
{
    public Visibility HintVisibility => Hint is null ? Visibility.Collapsed : Visibility.Visible;

    public static CheckRow From(CheckResult c)
    {
        var (badge, brush, icon) = c.Level switch
        {
            Level.Ok => (L.BadgeOk.Text, "Brush.Ok", "Icon.Ok"),
            Level.Problem => (L.BadgeProblem.Text, "Brush.Warn", "Icon.Warn"),
            _ => (L.BadgeUnknown.Text, "Brush.Neutral", "Icon.Neutral"),
        };
        return new CheckRow(c.Title, c.Detail, c.Hint, badge, Theme.Brush(brush), Theme.Icon(icon));
    }
}

public sealed record StepRow(ISetupStep Step, SetupState State)
{
    public string Title => Step.Title;
    public string Text => State.Text;
    public Visibility ApplyVisibility => (State.Needed && State.CanApply) || State.CanChange ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UndoVisibility => State.CanUndo ? Visibility.Visible : Visibility.Collapsed;
    public string ApplyText => State.Action ?? L.Apply;
    public Visibility LinkVisibility => State.Link is null ? Visibility.Collapsed : Visibility.Visible;
    public StepStatus Kind => State.Label ?? (State.Later ? StepStatus.Later : State.Needed ? (State.CanApply ? StepStatus.ToDo : StepStatus.Blocked)
        : State.CanApply ? StepStatus.Done : StepStatus.Blocked);
    public string Status => Kind switch
    {
        StepStatus.Done => L.StepDone, StepStatus.ToDo => L.StepToDo, StepStatus.Later => L.StepLater,
        StepStatus.NotInstalled => L.StepNotInstalled, StepStatus.Restart => L.StepRestart, _ => L.StepBlocked,
    };
    public Brush StatusColor => Theme.Brush(Kind == StepStatus.Done ? "Brush.Ok" : Kind is StepStatus.ToDo or StepStatus.Restart ? "Brush.Warn" : "Brush.Neutral");
    public Geometry Icon => Theme.Icon(Kind == StepStatus.Done ? "Icon.Ok" : Kind is StepStatus.ToDo or StepStatus.Restart ? "Icon.Warn" : "Icon.Neutral");
    /// <summary>Only the next thing to do on the page stands out.</summary>
    public bool Primary { get; init; }
    /// <summary>Would look the same; the step behind it is made anew at every look.</summary>
    public bool Same(StepRow other) => Title == other.Title && State == other.State && Primary == other.Primary;
    public Style ApplyStyle => (Style)System.Windows.Application.Current.FindResource(Primary ? "Primary" : typeof(Button));
}

/// <summary>The brushes of Theme.xaml, for what code colours.</summary>
static class Theme
{
    public static Brush Brush(string key) => (Brush)System.Windows.Application.Current.FindResource(key);
    public static Geometry Icon(string key) => (Geometry)System.Windows.Application.Current.FindResource(key);
}

/// <summary>Remembers only which PC is the other side, per role.</summary>
public sealed class Settings
{
    public Dictionary<string, string> Peers { get; set; } = [];
    public bool NoticeSeen { get; set; }
    public QualityMode LastMode { get; set; } = QualityMode.Sharp;
    /// <summary>The choice made on each network, under a hash. No network name is kept.</summary>
    public Dictionary<string, QualityMode> NetworkModes { get; set; } = [];
    public CustomQuality? Custom { get; set; }
    public bool MoonlightOwnSettings { get; set; }
    public bool SendSystemKeys { get; set; } = true;
    /// <summary>The screen shown over the switching at connect and disconnect.</summary>
    public bool Transition { get; set; } = true;
    /// <summary>For titles, buttons and statuses. Explanations are Korean in both.</summary>
    public Language Language { get; set; } = Language.English;
    public bool WayBackSeen { get; set; }
    /// <summary>Hosts seen as paired, by name, so that Moonlight is not asked at every check.</summary>
    public HashSet<string> Paired { get; set; } = [];
    /// <summary>The host certificate each pairing was made with, by name, so that a reinstalled host is told apart.</summary>
    public Dictionary<string, string> HostPrints { get; set; } = [];
    /// <summary>The "USB 연결" switch. Null until the user has had the chance to set it.</summary>
    public bool? TabletOn { get; set; }
    /// <summary>The one tablet of up to 0.14. Only read, to take it over.</summary>
    public UsbPick? Tablet { get; set; }
    /// <summary>The devices to lend, by maker and product number. Kept while the switch is off.</summary>
    public List<UsbPick>? UsbDevices { get; set; }
    /// <summary>On the host: the kinds of device the user was asked about, and the answer.</summary>
    public Dictionary<string, bool> UsbipTablets { get; set; } = [];
    /// <summary>The window's close button keeps the launcher by the clock.</summary>
    public bool CloseToTray { get; set; } = true;
    public bool TrayHintShown { get; set; }
    /// <summary>Which side this PC was last used as, for a start that shows no window.</summary>
    public Role? LastRole { get; set; }

    static string FilePath => Path.Combine(DataFolder.Settings, "settings.json");

    static readonly KeptFile<Settings> File_ = new(FilePath);

    public static Settings Load()
    {
        var settings = File_.Load();
        // A hand-edited or half-old file may leave a list out as null.
        settings.Peers ??= [];
        settings.NetworkModes ??= [];
        settings.Paired ??= [];
        settings.HostPrints ??= [];
        settings.UsbipTablets ??= [];
        settings.UsbDevices = UsbPick.TakeOver(settings.UsbDevices is null ? settings.Tablet : null, settings.UsbDevices);
        return settings;
    }

    public static string? Trouble => File_.Trouble;

    public void Save() => File_.Save(this);
}

public partial class MainWindow : Window
{
    readonly WindowsProbe _probe = new();
    /// <summary>For the looks nobody asked for: see <see cref="PacedProbe"/>.</summary>
    readonly PacedProbe _pace;
    readonly KnownPaths _paths = KnownPaths.Default();
    readonly Settings _settings = Settings.Load();
    readonly WindowsProgramStarter _starter = new();
    Role _role;
    StatusReport? _report;
    bool _busy;
    bool _inSession;
    bool _filling;
    readonly SunshineApi _sunshineApi = new();
    readonly FilePinStore _pins = new();
    CancellationTokenSource? _pairing;

    /// <summary>Titles and buttons in the window follow these resources; what code writes is read when written.</summary>
    static void ApplyLanguage(Language language)
    {
        L.Language = language;
        foreach (var (key, word) in L.All) System.Windows.Application.Current.Resources["L." + key] = word.Text;
    }

    /// <summary>A small laptop at 125% has less than 600 units of height: the window starts inside it, and the
    /// status list, which scrolls, gives up the room.</summary>
    void FitTheScreen()
    {
        var area = SystemParameters.WorkArea;
        MinHeight = Math.Min(MinHeight, area.Height);
        Height = Math.Min(Height, area.Height);
        MinWidth = Math.Min(MinWidth, area.Width);
        Width = Math.Min(Width, area.Width);
    }

    public MainWindow()
    {
        _pace = new(_probe, RemoteIsOn);
        ApplyLanguage(_settings.Language);
        InitializeComponent();
        Dialogs.Dress(this);
        ShowLanguage();
        PairText.Text = RepairHint.Never;
        FitTheScreen();
        FileChangeJournal.KeepOnly(UndoAll.Knows);
        WatchForUsbip();
        WatchForQuestions();
        var leftover = _starter.EndLeftoverHelpers(_paths.MoonlightExe);
        Title = $"{L.AppName} {AppVersion}" + (L.TestEdition is null ? "" : $" ({L.TestMark})");
        _log = new ActivityLog(Path.Combine(DataFolder.Settings, "activity.log"), Names, versions: Versions);
        Failure.Log = text => _log.Add(text);
        _checkLog = new CheckLog(text => _log.Add(text));
        if (Settings.Trouble is { } trouble) _log.Add(trouble);
        if (leftover > 0) _log.Add($"이전에 남은 Moonlight 조회 프로세스 {leftover}개를 끝냄");
        NoticeText.Text = Notice;
        NoticePanel.Visibility = _settings.NoticeSeen ? Visibility.Collapsed : Visibility.Visible;
        // Windows shutting down or signing out must not leave anything shared.
        System.Windows.Application.Current.SessionEnding += (_, _) =>
        {
            _windowsEnding = true;
            if (_inSession) NewSession().ReturnTablet();
        };
        SetUpTray();
        WatchThePage();
        // "--role host|client" opens the status screen directly.
        var args = Environment.GetCommandLineArgs();
        var index = Array.IndexOf(args, "--role");
        if (index >= 0 && index + 1 < args.Length && Enum.TryParse<Role>(args[index + 1], true, out var role))
            Loaded += async (_, _) =>
            {
                await ShowStatus(role);
                if (args.Contains("--setup")) await ShowSetup();
            };
        if (args.Contains(Tray.UndoArgument))
        {
            _undoOnly = true;
            Loaded += async (_, _) =>
            {
                if (_settings.LastRole is not { } last) return;
                await ShowStatus(last);
                await ShowSetup();
                UndoAll_Click(this, new RoutedEventArgs());
            };
        }
    }

    static string Notice =>
        "런처가 바꾸는 것 (모두 버튼을 누르고 확인한 뒤에만)\n" +
        "· 프로그램 설치(winget), USB 연결용 프로그램 설치(usbipd-win, usbip-win2)\n" +
        "· Sunshine 설정(NVIDIA 본체는 3개, 그 외 2개)과 첫 계정, 페어링\n" +
        "· 노트북: 고른 USB 장치 공유, 본체만 허용하는 방화벽 규칙, 서비스를 켜고 끄는 예약 작업\n" +
        "· Tailscale unattended, 전원 연결 시 절전 끄기\n" +
        $"{L.Setup.Named("의", "화면")} {L.UndoAllShort.Named("는")} 런처가 바꾼 설정을 되돌립니다. 설치한 프로그램은 지우지 않습니다.\n\n" +
        "처음 설치 순서\n" +
        $"· 본체(호스트)에도 런처를 설치해 {L.HostRoleShort.Named("로", "역할")} 설정하세요. 노트북에서 처음 페어링할 때 본체 화면의 인증서 지문과 비교합니다.\n\n" +
        "알아 둘 조건\n" +
        "· USB 장치는 노트북에서 고른 것만 본체에 넘어갑니다. 타블렛에 맞춰 만들었고, 다른 장치는 안 될 수도 있습니다. 본체에도 그 장치의 드라이버가 필요할 수 있습니다(타블렛 필압은 제조사 드라이버).\n" +
        "· 두 PC는 같은 Tailscale 계정으로 로그인해야 합니다.\n" +
        "· Tailscale 무료 개인 요금제는 비상업 용도 전용입니다. 업무에 쓰려면 유료 요금제를 확인하세요 (tailscale.com/pricing).\n" +
        "· 본체에서는 이 런처가 트레이에라도 켜져 있어야 USB 장치를 받습니다.\n\n" +
        "개인 정보\n" +
        "· 런처는 만든 사람에게 아무것도 보내지 않습니다. 아이디와 비밀번호를 저장하거나 기록하지 않습니다.\n" +
        $"· 문제 확인용 기록은 이 PC에만 남고, {L.ExportLog.Named("를")} 눌러야 파일이 됩니다. 주소·이름·PIN은 가립니다.";

    readonly ActivityLog _log;
    readonly CheckLog _checkLog;
    /// <summary>Every other PC seen since the start, also when Tailscale does not answer just now.</summary>
    volatile string[] _otherNames = [];   // replaced whole: the log is also written from other threads
    readonly WindowsHostChanges _changes = new();

    /// <summary>Names that must not appear in the exported log.</summary>
    IEnumerable<string> Names() =>
        new[] { Environment.MachineName, Environment.UserName }
            .Concat(_otherNames)
            .Concat(_settings.Peers.Values);

    /// <summary>Read only when a log is exported.</summary>
    SystemReport DescribeSystem()
    {
        static string? Try(Func<string?> read)
        {
            try { return read(); }
            catch (Exception) { return null; }
        }
        string? Installed(string name) => Try(() => _probe.FindInstalledApp(name)?.Version);
        string? FileVersion(Func<string?> find) => Try(() => find() is { } path ? System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion : null);
        var (width, height) = WindowsMedia.ScreenSize();
        return new(WindowsMedia.Graphics(), width, height, WindowsMedia.RefreshRate(),
        [
            ("Sunshine", Installed("Sunshine")), ("Tailscale", Installed("Tailscale")), ("Moonlight", Installed("Moonlight")),
            ("usbipd-win", FileVersion(() => _paths.UsbipdExe is var a && File.Exists(a) ? a : null)),
            ("usbip-win2", FileVersion(() => _paths.UsbipExe is var b && File.Exists(b) ? b : null)),
        ], _probe.FileExists(WingetInstallStep.WingetPath));
    }

    /// <summary>Asked from the programs themselves, so that the log can tell a version from an address.</summary>
    IEnumerable<string> Versions()
    {
        var own = typeof(MainWindow).Assembly.GetName().Version?.ToString();
        if (own is not null) yield return own;
        foreach (var name in new[] { "Moonlight", "Sunshine", "Wacom", "Tailscale" })
        {
            string? version = null;
            try { version = _probe.FindInstalledApp(name)?.Version; }
            catch (Exception) { }   // unknown versions are simply not kept
            if (version is not null) yield return version;
        }
    }

    static string AppVersion => (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "") + (L.TestEdition is { } test ? $"-test-{test}" : "");

    CancellationTokenSource? _starting;
    bool _startPending;
    string? _startFailure;
    bool _diagnosing;

    /// <summary>Shows one page and marks it in the menu.</summary>
    void ShowPage(FrameworkElement page)
    {
        var moved = page.Visibility != Visibility.Visible;
        foreach (var other in new FrameworkElement[] { RolePanel, StatusPanel, SetupPanel, DiagPanel })
            other.Visibility = other == page ? Visibility.Visible : Visibility.Collapsed;
        _diagnosing = page == DiagPanel;
        NavPages.Visibility = RoleInfo.Visibility = page == RolePanel ? Visibility.Collapsed : Visibility.Visible;
        NavHome.Tag = page == StatusPanel ? "on" : null;
        SetupButton.Tag = page == SetupPanel ? "on" : null;
        DiagnoseButton.Tag = page == DiagPanel ? "on" : null;
        if (moved) Motion.Enter(page);
        _auto.Soon();
    }

    void ShowLanguage()
    {
        EnglishButton.Tag = _settings.Language == Core.Language.English ? "on" : null;
        KoreanButton.Tag = _settings.Language == Core.Language.Korean ? "on" : null;
    }

    async void English_Click(object sender, RoutedEventArgs e) => await ChangeLanguage(Core.Language.English);

    async void Korean_Click(object sender, RoutedEventArgs e) => await ChangeLanguage(Core.Language.Korean);

    async Task ChangeLanguage(Core.Language language)
    {
        if (_busy || _inSession || language == _settings.Language) return;
        _settings.Language = language;
        _settings.Save();
        ApplyLanguage(language);
        ShowLanguage();
        if (RolePanel.Visibility == Visibility.Visible) return;
        ShowRole();
        DiagNote.Text = "";
        if (SetupPanel.Visibility == Visibility.Visible)
        {
            SetBusy(true);
            Steps.ItemsSource = MoreSteps.ItemsSource = null;   // the state words follow the language too
            try
            {
                await RefreshSteps();
                SetupSummary.Text = $"{L.Apply.Named("을")} 누르기 전에는 아무것도 바꾸지 않습니다.";
            }
            finally { SetBusy(false); }
        }
        else await Check();
    }

    /// <summary>The names and pictures that depend on which side this PC is.</summary>
    void ShowRole()
    {
        var client = _role == Role.Client;
        RoleName.Text = client ? L.ClientRoleShort : L.HostRoleShort;
        ThisName.Text = client ? L.ThisLaptop : L.ThisPc;
        ThisIcon.Data = Theme.Icon(client ? "Icon.Laptop" : "Icon.Desktop");
        OtherIcon.Data = Theme.Icon(client ? "Icon.Desktop" : "Icon.Laptop");
        ClientRows.Visibility = client ? Visibility.Visible : Visibility.Collapsed;
        HostHint.Visibility = client ? Visibility.Collapsed : Visibility.Visible;
        HostHint.Text = $"노트북에서 {L.Connect.Named("를")} 누르면 시작됩니다.";
        ShowTabletChoice();
        ShowHero();
    }

    /// <summary>The large line on Home: where things stand, in a few words.</summary>
    void ShowHero()
    {
        var ready = _report is { } report && report.Checks.All(c => c.Level == Level.Ok);
        Heading.Text = _inSession ? (_connected ? L.InRemote : L.Connecting)
            : _report is null ? L.Checking
            : _role == Role.Client && PairPanel.Visibility == Visibility.Visible ? L.PairFirst
            : !ready ? L.CheckNeeded
            : _role == Role.Client ? L.ReadyToConnect : L.ReadyForLaptop;
        ShowTooltip();
    }

    /// <summary>On the laptop what is fine is one short line; what is not keeps its whole explanation.</summary>
    void ShowChecks(IReadOnlyList<CheckResult> checks)
    {
        var brief = _role == Role.Client;
        Fill(Checks, checks.Where(c => !brief || c.Level != Level.Ok).Select(CheckRow.From), (a, b) => a == b);
        Fill(OkChecks, checks.Where(c => brief && c.Level == Level.Ok).Select(CheckRow.From), (a, b) => a == b);
    }

    /// <param name="quiet">For a look nobody asked for, which starts programs and asks the network only now and then.</param>
    StatusChecker NewChecker(bool quiet) => new(quiet ? _pace : _pace.Now, _paths, use: CurrentTablet(), usbip: _usbipHost?.Status);

    void Notice_Click(object sender, RoutedEventArgs e)
    {
        _settings.NoticeSeen = true;
        _settings.TabletOn ??= false;
        _settings.Save();
        NoticePanel.Visibility = Visibility.Collapsed;
    }

    void NavHome_Click(object sender, RoutedEventArgs e)
    {
        if (StatusPanel.Visibility == Visibility.Visible || (_busy && SetupPanel.Visibility == Visibility.Visible)) return;
        var fromSetup = SetupPanel.Visibility == Visibility.Visible;
        ShowPage(StatusPanel);
        if (fromSetup) _ = Check();
        else _ = RefreshList();
    }

    void ShowNotice_Click(object sender, RoutedEventArgs e) => NoticePanel.Visibility = Visibility.Visible;

    /// <summary>The diagnosis only reads, so its page works during a session.</summary>
    async void Diagnose_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _report is null) return;
        ShowPage(DiagPanel);
        DiagList.ItemsSource = null;
        DiagNote.Text = L.Checking;
        while (_refreshing) await Task.Delay(50);
        _pace.Forget(JustNow);
        await RefreshList();
        DiagNote.Text = "";
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{L.Brand.ToLowerInvariant()}-log-{DateTime.Now:yyyyMMdd-HHmm}.txt", Filter = "텍스트 파일|*.txt",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var checks = string.Join("\n", _report?.Checks.Select(c => $"{L.ForLog(c.Title)}: {c.Level} {c.Detail}") ?? []);
            var system = DescribeSystem();
            File.WriteAllText(dialog.FileName, _log.Export(
                $"{L.Brand} {AppVersion} / {_role} / {Environment.OSVersion.Version}\n{system.Text()}\n{TabletForLog()}\n{checks}", system.VersionNumbers));
            DiagNote.Text = "저장했습니다. 주소·이름·PIN은 가렸습니다. 보내기 전에 한 번 열어 확인하세요.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DiagNote.Text = $"저장하지 못했습니다: {Failure.Say(ex)}";
        }
    }

    void Licenses_Click(object sender, RoutedEventArgs e)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
        try
        {
            if (!File.Exists(file)) DiagNote.Text = "라이선스 고지 파일이 없습니다. 설치 파일로 설치한 런처에 들어 있습니다.";
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex) { DiagNote.Text = $"열지 못했습니다: {Failure.Say(ex)}"; }
    }

    async void UndoAll_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            var steps = NewSteps();
            var candidates = await Task.Run(() => UndoAll.CandidatesAsync(steps));
            var question = candidates.Count == 0
                ? "지금 되돌릴 수 있는 항목이 없습니다. 남은 항목과 직접 지울 것을 볼까요?"
                : $"런처가 바꾼 다음 항목을 되돌립니다.\n\n{string.Join("\n", candidates.Select(s => "· " + s.Title))}\n\nSunshine 설정이나 USB 전달 설정이 있으면 관리자 승인을 묻습니다. Sunshine을 되돌리면 접속 중인 원격은 끊깁니다. 진행할까요?";
            if (Dialogs.Show(this, question, L.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            SetupSummary.Text = L.UndoingAll;
            var report = await UndoAll.RunAsync(candidates, new FileChangeJournal());
            _log.Add($"모두 되돌리기: {report}");
            await RefreshSteps();
            SetupSummary.Text = report;
        }
        catch (Exception ex)
        {
            SetupSummary.Text = $"실패했습니다. {Failure.Say(ex)}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    async void Host_Click(object sender, RoutedEventArgs e) => await ShowStatus(Role.Host);

    async void Client_Click(object sender, RoutedEventArgs e) => await ShowStatus(Role.Client);

    void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _inSession) return;
        ShowPage(RolePanel);
    }

    async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        DiagNote.Text = "";
        await Check();
    }

    async Task ShowStatus(Role role)
    {
        _role = role;
        if (_settings.LastRole != role)
        {
            _settings.LastRole = role;
            _settings.Save();
        }
        _report = null;
        _askedFor = null;
        StartButton.Visibility = role == Role.Client ? Visibility.Visible : Visibility.Collapsed;
        PairPanel.Visibility = ReconnectButton.Visibility = Visibility.Collapsed;
        AdviceText.Text = Summary.Text = "";
        Checks.ItemsSource = OkChecks.ItemsSource = null;
        ReturnButton.Visibility = Visibility.Collapsed;
        ShowRole();
        ShowPage(StatusPanel);
        await Check();
    }

    async Task Check()
    {
        if (_busy) return;
        SetBusy(true);
        Summary.Text = L.Checking;
        try
        {
            var role = _role;
            var peer = _settings.Peers.GetValueOrDefault(role.ToString());
            var checker = NewChecker(quiet: false);
            Take(await Task.Run(() => checker.RunAsync(role, peer)));
            ShowChecks(_report!.Checks);
            ShowTabletChoice();
            if (role == Role.Client) await CheckQualityAndPairing(_era);
            ShowLeftover();
            Summary.Text = _said = InShort(_report.Checks);
        }
        catch (Exception ex)
        {
            Summary.Text = _said = $"검사하지 못했습니다: {Failure.Say(ex)}";
        }
        finally
        {
            SetBusy(false);
        }
        if (_diagnosing) await RefreshList();
    }

    void FillPeers(StatusReport report)
    {
        // Not under the user's hand, and not emptied because Tailscale did not answer once.
        if (PeerBox.IsDropDownOpen || report.Peers.Count == 0 && PeerBox.HasItems) return;
        _filling = true;
        Fill(PeerBox, report.Peers.Where(p => p.Os is "windows" or "linux" or "macOS").Select(p => p.HostName), (a, b) => a == b);
        PeerBox.SelectedItem = report.Peer?.HostName;
        _filling = false;
    }

    async void PeerBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || PeerBox.SelectedItem is not string name) return;
        _settings.Peers[_role.ToString()] = name;
        _settings.Save();
        await Check();
    }

    ClientSession NewSession() => new(_probe, _starter, _paths, _usbipStore, NewUsbip(),
        tablet: text => Dispatcher.Invoke(() => ShowTablet(text)), stream: StreamOptions, use: CurrentTablet,
        moment: what => Dispatcher.Invoke(() => OnStreamMoment(what)));

    string _status = "", _tabletState = "";

    void ShowTablet(string text)
    {
        _tabletState = text;
        _log.Add(L.ForLog(text));
        if (_inSession) Summary.Text = $"{_status}\n{text}"
            + (text == ClientSession.TabletConnecting ? "\nUSB 장치는 최대 30초쯤 걸릴 수 있습니다." : "");
        ShowTabletChoice();
    }

    ClientSession? _session;
    bool _refreshing;

    /// <summary>Reads the open page again without blocking any button. Nobody asked for it, so whatever an action
    /// begun meanwhile shows is left alone.</summary>
    async Task RefreshList()
    {
        if (_refreshing) return;
        _refreshing = true;
        var era = _era;
        try
        {
            var role = _role;
            var peer = _settings.Peers.GetValueOrDefault(role.ToString());
            var checker = NewChecker(quiet: true);
            var report = await Task.Run(() => checker.RunAsync(role, peer));
            if (era != _era || role != _role) return;
            // A stream goes on with the PC it began with, also when Tailscale does not answer once.
            if (!_inSession || report.Peer is not null) Take(report);
            if (_diagnosing)
            {
                var inSession = _inSession;
                var starting = inSession && _session?.Starting != false;
                var (failure, without) = (_startFailure, _session?.WithoutTablet == true);
                var shown = await Task.Run(() => new Diagnosis(_pace, _paths).RunAsync(role, report, inSession, default, starting, failure, without));
                if (era != _era || !_diagnosing) return;
                _checkLog.Note("진단", shown);
                if (role == Role.Client && _quality is { } plan)
                    shown = [.. shown, new CheckResult("quality", L.Quality, Level.Ok, plan.Reason is null ? plan.Summary : $"{plan.Summary}. {plan.Reason}")];
                Fill(DiagList, shown.Select(CheckRow.From), (a, b) => a == b);
            }
            else if (SetupPanel.Visibility == Visibility.Visible) await RefreshSteps(era);
            ShowChecks(report.Checks);
            ShowTabletChoice();
            // What an action said last stays; only the word of an earlier look is replaced.
            if (!_inSession && Summary.Text == _said) Summary.Text = _said = InShort(report.Checks);
            ShowHero();
            await FollowPairing(era);
            if (era == _era) ShowLeftover();
            Heading.ToolTip = L.CheckedAt(DateTime.Now);
        }
        catch (Exception ex) { Heading.ToolTip = $"읽지 못했습니다: {Failure.Say(ex)}"; }   // the next round tries again
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>What the last look put into the summary line.</summary>
    string _said = "";

    static string InShort(IReadOnlyList<CheckResult> checks)
    {
        if (checks.Any(c => c.Id == "tailscale" && c.Hint == StatusChecker.SignIn)) return StatusChecker.SignIn;
        var problems = checks.Count(c => c.Level != Level.Ok);
        return problems == 0 ? L.AllGood.Text : L.ToCheck(problems);
    }

    void Take(StatusReport report)
    {
        _report = report;
        _otherNames = [.. _otherNames.Union(report.Peers.SelectMany(p => new[] { p.HostName, p.Name }))];
        FillPeers(report);
        _checkLog.Note("검사", report.Checks);
    }

    bool _ending;

    async void End_Click(object sender, RoutedEventArgs e)
    {
        if (_ending) return;
        if (_session is { Starting: false, WasConnected: true } going)
        {
            _ending = true;
            try { await CoverBeforeLeaving(); }
            finally { _ending = false; }
            if (_session != going) return;   // it ended by itself while the panels closed
        }
        if (_session?.EndStream() == true)
        {
            _ = SayIfStillOpen(_session);
            return;
        }
        _screen?.Lift();
        // Nothing to close yet. Once Moonlight runs, giving up here would take the devices back under it.
        if (_session?.Starting == true) _starting?.Cancel();
        else Summary.Text = "Moonlight 창을 찾지 못했습니다. Moonlight에서 Ctrl+Alt+Shift+Q 를 누르거나 창을 닫으세요.";
    }

    /// <summary>A Moonlight that does not answer stays open: the user is told what to do, it is not ended for them.</summary>
    async Task SayIfStillOpen(ClientSession session)
    {
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (_session != session) return;
        Summary.Text = "Moonlight가 아직 끝나지 않았습니다. Moonlight 창의 안내를 확인하거나, 작업 관리자에서 Moonlight를 끝내세요.";
    }

    void ShowLeftover()
    {
        var leftover = _role == Role.Client && !_inSession && NewSession().FindLeftover() is not null;
        ReturnButton.Visibility = leftover ? Visibility.Visible : Visibility.Collapsed;
    }

    async void Return_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _inSession) return;
        string message;
        try { message = NewSession().ReturnTablet().Message; }
        catch (Exception ex) { message = $"돌려받지 못했습니다: {Failure.Say(ex)}"; }
        await Check();
        Summary.Text = message;
    }

    /// <summary>From the press until the session is on: questions and closing an open Moonlight come first, and a
    /// second press in that time, from the window or the tray, starts nothing.</summary>
    bool _preparing;

    async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _inSession || _preparing) return;
        _preparing = true;
        _era++;
        try
        {
            if (!await PrepareTablet()) return;
            if (!await ClearOpenMoonlight()) return;
        }
        finally { _preparing = false; }
        TellTheWayBackOnce();
        _inSession = true;
        _startFailure = null;
        _status = _tabletState = "";
        Summary.Text = "";
        ReturnButton.Visibility = StartButton.Visibility = Visibility.Collapsed;
        EndButton.Visibility = EndHint.Visibility = Visibility.Visible;
        SetBusy(false);
        if (Covers) Screen.Prepare();
        string message;
        var refusedByHost = false;
        Task? abandoned = null;
        _starting = new CancellationTokenSource();
        EndButton.Content = L.Cancel.Text;
        try
        {
            // Every step of the session changes what the list should say.
            var progress = new Progress<string>(async text =>
            {
                if (!_inSession) return;
                _connected = text == ClientSession.Connected;
                ShowHero();
                ShowReconnect();
                _status = _session?.WithoutTablet == true ? $"{text} ({L.ScreenOnlyMark})" : text;
                Summary.Text = text == ClientSession.Connected && _tabletState.Length > 0 ? $"{_status}\n{_tabletState}" : _status;
                // Until there is a stream to disconnect, the same button gives up on starting.
                EndButton.Content = (_session?.Starting == false ? L.Disconnect : L.Cancel).Text;
                _log.Add(L.ForLog(text));
                await RefreshList();
            });
            _session = NewSession();
            message = (await _session.RunAsync(_report?.Peer, progress, _starting.Token)).Message;
            abandoned = _session.Abandoned;
            refusedByHost = _session.MoonlightStarted && !_session.WasConnected && !_starting.IsCancellationRequested;
            // A start that never got in is looked at again: the pairing may be gone.
            if (refusedByHost && _report?.Peer is { } tried && _settings.Paired.Remove(tried.HostName)) _settings.Save();
            _startFailure = _session.ServerFailed ? message : null;
        }
        catch (Exception ex)
        {
            message = $"실행하지 못했습니다: {Failure.Say(ex)}";
        }
        finally
        {
            _starting.Dispose();
            _starting = null;
            _session = null;
            _inSession = false;
            _connected = false;
            ReleaseTransition();
            ReconnectButton.Visibility = Visibility.Collapsed;
            EndButton.Visibility = EndHint.Visibility = Visibility.Collapsed;
            StartButton.Visibility = Visibility.Visible;
            SetBusy(false);
        }
        // A round started during the session may still hold the old state.
        while (_refreshing) await Task.Delay(100);
        await Check();
        Summary.Text = message;
        _log.Add($"원격: {L.ForLog(message)}");
        var offerSharp = refusedByHost && _runningMode == QualityMode.Custom && !_settings.MoonlightOwnSettings;
        if (abandoned is { IsCompleted: false })
        {
            // Starting again now could leave a second program behind.
            _startPending = true;
            StartButton.IsEnabled = false;
            Summary.Text = message + " Windows 확인 창이 남아 있으면 닫아 주세요. 닫히면 다시 시작할 수 있습니다.";
            await abandoned;
            _startPending = false;
            await Check();
            Summary.Text = message;
        }
        if (offerSharp) OfferSharp();
    }

    /// <summary>Asked, never done on its own: the custom figures may be more than the host or the line can do.</summary>
    void OfferSharp()
    {
        ShowFromTray();
        var again = false;
        Ask(L.CustomFailedTitle,
            "직접 설정한 화질로 연결하지 못했습니다. 본체 모니터가 지원하지 않는 해상도이거나 회선보다 높은 설정일 수 있습니다.\n\n"
            + "선명하게(1920x1080, 20Mbps)로 다시 연결할까요? 직접 설정한 값은 그대로 남습니다.",
            [(L.RetrySharp, true), (L.Cancel, false)], value => again = value);
        if (!again || _busy || _inSession) return;
        SharpRadio.IsChecked = true;
        Quality_Click(this, new RoutedEventArgs());
        Start_Click(this, new RoutedEventArgs());
    }

    /// <summary>Answers with their own names, which a message box cannot show. Closing it picks nothing.</summary>
    void Ask<T>(string title, string text, IReadOnlyList<(string Label, T Value)> answers, Action<T> chosen)
    {
        var buttons = new System.Windows.Controls.WrapPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0),
        };
        var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(Dialogs.Sentence(text));
        panel.Children.Add(buttons);
        var window = Dialogs.Window(this, title, panel);
        foreach (var (label, value) in answers)
        {
            var button = new System.Windows.Controls.Button
            {
                Content = label, Margin = new Thickness(8, 4, 0, 0), IsCancel = label == L.Cancel.Text,
            };
            if (buttons.Children.Count == 0 && !button.IsCancel) button.SetResourceReference(StyleProperty, "Primary");
            button.Click += (_, _) => { chosen(value); window.Close(); };
            buttons.Children.Add(button);
        }
        window.ShowDialog();
    }

    async void Setup_Click(object sender, RoutedEventArgs e) => await ShowSetup();

    async void PairGo_Click(object sender, RoutedEventArgs e)
    {
        await ShowSetup();
        if (LoginCard.Visibility != Visibility.Visible) return;
        SetupScroll.UpdateLayout();
        SetupScroll.ScrollToVerticalOffset(LoginCard.TranslatePoint(new System.Windows.Point(), SetupContent).Y);
    }

    async Task ShowSetup()
    {
        if (_busy || _inSession) return;
        ShowPage(SetupPanel);
        Steps.ItemsSource = MoreSteps.ItemsSource = null;
        LoginCard.Visibility = Visibility.Collapsed;
        ClearLogin();
        SetupSummary.Text = L.Loading;
        LoginResult.Visibility = Visibility.Collapsed;
        OwnSettingsBox.Visibility = _role == Role.Client ? Visibility.Visible : Visibility.Collapsed;
        OwnSettingsBox.IsChecked = _settings.MoonlightOwnSettings;
        TransitionPanel.Visibility = OwnSettingsBox.Visibility;
        TransitionBox.IsChecked = _settings.Transition;
        ShowTraySettings();
        await RefreshSteps();
        SetupSummary.Text = $"{L.Apply.Named("을")} 누르기 전에는 아무것도 바꾸지 않습니다.";
    }

    IReadOnlyList<ISetupStep> NewSteps() => NewSteps(_probe, _changes);

    /// <param name="changes">What the steps read their state with, and change it with when they are applied.</param>
    IReadOnlyList<ISetupStep> NewSteps(ISystemProbe probe, IHostChanges changes) => SetupCatalog.For(_role, probe, _paths, _starter, new FileChangeJournal(),
        new ElevatedSunshine(), changes, ComponentStep(), _role == Role.Client ? NewUsbipStep() : LaptopStep());

    /// <param name="era">Given by a look nobody asked for: thrown away when an action began meanwhile.</param>
    async Task RefreshSteps(long? era = null)
    {
        // Read through what remembers, but a button on the page works on the PC itself.
        var steps = NewSteps();
        var reading = era is null ? NewSteps(_pace.Now, _pace.Now) : NewSteps(_pace, _pace);
        var all = await Task.Run(async () =>
        {
            var rows = new List<StepRow>();
            foreach (var (step, read) in steps.Zip(reading))
            {
                try { rows.Add(new StepRow(step, await read.DetectAsync())); }
                catch (Exception ex) { rows.Add(new StepRow(step, new SetupState(false, $"확인하지 못했습니다: {Failure.Say(ex)}", CanApply: false))); }
            }
            return rows;
        });
        if (era is { } then && then != _era) return;
        // On the host the account is made between installing Sunshine and changing its settings.
        var split = _role == Role.Host ? all.FindIndex(r => r.Step.Id == "sunshine") + 1 : all.Count;
        var next = all.FindIndex(r => r.Kind == StepStatus.ToDo && r.ApplyVisibility == Visibility.Visible);
        if (next >= 0) all[next] = all[next] with { Primary = true };
        _stepToDo = next >= 0;
        Fill(Steps, all.Take(split), (a, b) => a.Same(b));
        Fill(MoreSteps, all.Skip(split), (a, b) => a.Same(b));
        await ShowLoginCard(era);
    }

    bool _stepToDo;

    SunshineAccount NewAccount() => new(_probe, _sunshineApi);

    bool? _accountOf;
    DateTime _accountAsked;

    /// <summary>Laptop: pair with the host. Host: make the first Sunshine account.</summary>
    async Task ShowLoginCard(long? era = null)
    {
        if (_role == Role.Client)
        {
            LoginTitle.Text = L.PairTitle;
            var peer = _report?.Peer;
            LoginText.Text = peer is null
                ? $"상태 화면에서 {L.OtherPc.Named("를", "항목")} 먼저 고르세요."
                : $"{peer.HostName}와(과) Moonlight를 연결합니다. PIN은 런처가 처리합니다. 아이디와 비밀번호는 저장하지 않습니다.\n먼저 본체에도 런처를 설치해 {L.HostRoleShort.Named("로", "역할")} 설정해 두면 인증서 지문을 비교하기 쉽습니다.";
            LoginFields.Visibility = Visibility.Visible;
            RepeatFields.Visibility = Visibility.Collapsed;
            LoginButton.Content = L.Pair.Text;
            LoginButton.Visibility = Visibility.Visible;
            LoginButton.IsEnabled = peer is { Online: true };
            ForgetButton.Visibility = peer is not null && _pins.Get(peer.Ip) is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            // Sunshine writes a line for every unasked look at its account, so the quiet looks ask once a minute,
            // or when the service came or went.
            var running = _probe.GetService("SunshineService")?.Running;
            if (era is not null && LoginCard.Visibility == Visibility.Visible && RemoteIsOn()) return;
            if (era is not null && LoginCard.Visibility == Visibility.Visible && running == _accountOf && DateTime.UtcNow - _accountAsked < TimeSpan.FromMinutes(1)) return;
            (_accountOf, _accountAsked) = (running, DateTime.UtcNow);
            var state = await Task.Run(() => NewAccount().DetectAsync());
            if (era is { } then && then != _era) return;
            var create = state is { Needed: true, CanApply: true };
            LoginTitle.Text = L.SunshineAccountTitle;
            LoginText.Text = state.Text;
            LoginFields.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
            RepeatFields.Visibility = LoginFields.Visibility;
            LoginButton.Content = L.CreateAccount.Text;
            LoginButton.Visibility = LoginFields.Visibility;
            LoginButton.IsEnabled = true;
            ForgetButton.Visibility = Visibility.Collapsed;
        }
        if (_stepToDo) LoginButton.ClearValue(StyleProperty);
        else LoginButton.SetResourceReference(StyleProperty, "Primary");
        LoginCard.Visibility = Visibility.Visible;
    }

    void ClearLogin()
    {
        UserBox.Clear();
        PasswordBox.Clear();
        RepeatBox.Clear();
    }

    async void Forget_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _report?.Peer is not { } peer) return;
        if (Dialogs.Show(this, "저장한 본체 인증서를 지울까요? 다음 페어링 때 지문을 다시 확인합니다.", L.AppName, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _pins.Remove(peer.Ip);
        if (_settings.Paired.Remove(peer.HostName)) _settings.Save();
        await ShowLoginCard();
    }

    void CancelPair_Click(object sender, RoutedEventArgs e) => _pairing?.Cancel();

    async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var login = new SunshineLogin(UserBox.Text.Trim(), PasswordBox.Password);
        if (_role == Role.Host && PasswordBox.Password != RepeatBox.Password)
        {
            SetupSummary.Text = "비밀번호 두 칸이 다릅니다.";
            return;
        }
        LoginResult.Visibility = Visibility.Collapsed;
        SetBusy(true);
        try
        {
            SessionResult result;
            if (_role == Role.Host)
            {
                SetupSummary.Text = L.CreatingAccount;
                result = await Task.Run(() => NewAccount().CreateAsync(login));
            }
            else
            {
                await StopLookingUpPairing();
                _pairing = new CancellationTokenSource();
                CancelPairButton.Visibility = Visibility.Visible;
                CancelPairButton.IsEnabled = true;
                var progress = new Progress<string>(text => SetupSummary.Text = text);
                result = await new Pairing(_probe, _starter, _paths, _sunshineApi, _pins, log: text => _log.Add(text))
                    .RunAsync(_report?.Peer is { Online: true } peer ? peer.Ip : null, login, ConfirmFingerprint, progress, _pairing.Token);
            }
            if (result.Success && _role == Role.Client && _report?.Peer is { } paired)
            {
                _settings.Paired.Add(paired.HostName);
                Remember(paired);
                ShowPaired(true);
            }
            // After a failure the name stays, so that only the password is typed again.
            if (result.Success) ClearLogin();
            else
            {
                PasswordBox.Clear();
                RepeatBox.Clear();
            }
            await RefreshSteps();
            SetupSummary.Text = result.Message;
            ShowLoginResult(result);
        }
        catch (Exception ex)
        {
            SetupSummary.Text = $"실패했습니다. {Failure.Say(ex)}";
            ShowLoginResult(new(false, SetupSummary.Text));
        }
        finally
        {
            _pairing?.Dispose();
            _pairing = null;
            CancelPairButton.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }
    }

    Task<bool> ConfirmFingerprint(string fingerprint) => Task.FromResult(Dialogs.Show(this,
        CertificateChanged(fingerprint) + $"본체에 처음 연결합니다. 아래 인증서 지문이 본체의 것과 같나요?\n\n{fingerprint}\n\n"
        + $"본체에서 확인하는 곳:\n· {L.Brand} > {L.HostRoleShort.Named("", "역할")} > {L.Setup.Named("", "화면")} > 맨 아래 {L.SunshineAccountTitle.Named("", "항목")}\n"
        + $"· 본체에 런처가 없으면 본체 브라우저로 https://localhost:47990 을 열고 인증서 보기의 SHA-256 지문\n\n같을 때만 {L.Yes.Named("를")} 누르세요.",
        L.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);

    void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StepRow { State.Link: { } link } }) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Failure.Say(ex);
            SetupSummary.Text = $"브라우저를 열지 못했습니다: {link}";
        }
    }

    async void Apply_Click(object sender, RoutedEventArgs e) => await RunStep(sender, undo: false);

    async void Undo_Click(object sender, RoutedEventArgs e) => await RunStep(sender, undo: true);

    async Task RunStep(object sender, bool undo)
    {
        if (_busy || sender is not FrameworkElement { DataContext: StepRow row }) return;
        var question = undo ? $"{row.Title}: 이전 상태로 되돌릴까요?" : $"{row.Title}\n\n{row.Text}\n\n진행할까요?";
        if (Dialogs.Show(this, question, L.AppName, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        if (_busy) return;
        SetBusy(true);
        await StopLookingUpPairing();   // nothing of Moonlight's runs while a server or driver changes
        SetupSummary.Text = L.InProgress(row.Title);
        try
        {
            var result = undo ? await row.Step.UndoAsync() : await row.Step.ApplyAsync();
            _log.Add($"{L.ForLog(row.Title)} {(undo ? "되돌리기" : "적용")}: {result.Message}");
            await RefreshSteps();
            SetupSummary.Text = $"{row.Title}: {result.Message}";
        }
        catch (Exception ex)
        {
            SetupSummary.Text = $"{row.Title}: 실패했습니다. {Failure.Say(ex)}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        if (busy) _era++;
        else Changed();   // what the action changed shows by itself
        RefreshButton.IsEnabled = !busy && !_inSession;
        NavHome.IsEnabled = !busy || SetupPanel.Visibility != Visibility.Visible;
        ChangeRoleButton.IsEnabled = EnglishButton.IsEnabled = KoreanButton.IsEnabled = !busy && !_inSession;
        StartButton.IsEnabled = !busy && !_inSession && !_startPending;
        PeerBox.IsEnabled = !busy && !_inSession;
        SetupButton.IsEnabled = !busy && !_inSession;
        PickButton.IsEnabled = !busy && !_inSession;
        TabletBox.IsEnabled = !busy;
        DiagnoseButton.IsEnabled = !busy;
        UndoAllButton.IsEnabled = !busy;
        Steps.IsEnabled = MoreSteps.IsEnabled = !busy;
        LoginFields.IsEnabled = !busy;
        ForgetButton.IsEnabled = !busy;
        LoginButton.IsEnabled = !busy && (_role == Role.Host || _report?.Peer is { Online: true });
        ShowHero();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Windows is shutting down: nothing is asked and nothing is held up.
        if (_windowsEnding)
        {
            _pairing?.Cancel();
            base.OnClosing(e);
            return;
        }
        if (PutAway())
        {
            e.Cancel = true;
            return;
        }
        // Closing now would leave the tablet shared, so ask the user to end the stream first.
        if (_inSession)
        {
            Dialogs.Show(this, $"원격 중입니다. {L.Disconnect.Named("를")} 눌러 주세요. 그러면 USB 장치가 노트북으로 돌아갑니다.\n(Moonlight 창이 보이지 않으면 작업 관리자에서 Moonlight를 끝내세요.)", L.AppName);
            e.Cancel = true;
        }
        if (_busy && SetupPanel.Visibility == Visibility.Visible)   // a change is half done
        {
            e.Cancel = true;
            SetupSummary.Text = "작업 중입니다. 끝난 뒤(설치 창이 열려 있으면 닫은 뒤) 다시 닫아 주세요.";
        }
        _pairing?.Cancel();   // closes the pairing window; press close again once it has finished
        base.OnClosing(e);
    }
}
