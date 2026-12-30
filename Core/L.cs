using System.Reflection;

namespace RemoteLauncher.Core;

public enum Language { English, Korean }

/// <summary>A title, button or status in both languages. It reads as the language chosen at that moment.
/// Explanations are not here: they are Korean in both.</summary>
public sealed class Word(string english, string korean)
{
    public string English => english;
    public string Korean => korean;
    public string Text => L.Language == Language.English ? english : korean;
    public override string ToString() => Text;
    public static implicit operator string(Word word) => word.Text;

    /// <summary>For naming a button inside a Korean sentence: '원격 시작'을, or 'Connect' 버튼을.</summary>
    /// <param name="particle">The particle that follows the Korean name.</param>
    public string Named(string particle = "", string noun = "버튼")
    {
        if (L.Language == Language.Korean) return $"'{korean}'{particle}";
        var after = particle switch { "를" => "을", "가" => "이", "는" => "은", "로" => "으로", "와" => "과", _ => particle };
        return $"'{english}' {noun}{after}";
    }
}

/// <summary>Every title, button and status. Korean until the app says otherwise, which is also what the log uses.</summary>
public static class L
{
    public static Language Language { get; set; } = Language.Korean;

    /// <summary>From Directory.Build.props, the same in both languages.</summary>
    public static readonly string Brand = typeof(L).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "AppName").Value!;
    /// <summary>Null in an ordinary build; see Directory.Build.props.</summary>
    public static readonly string? TestEdition = typeof(L).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(a => a.Key == "TestEdition")?.Value;
    public static readonly Word AppName = new(Brand, Brand);
    public static readonly Word WhenClose = new("When I close the window", "창을 닫을 때");
    public static readonly Word KeepInTray = new("Keep in tray", "트레이에 남기기");
    public static readonly Word Quit = new("Quit", "종료하기");
    public static readonly Word Open = new("Open", "열기");
    public static readonly Word StartWithWindows = new("Start with Windows", "Windows와 함께 켜기");
    public static readonly Word TurnTabletOn = new("Turn USB devices on", "USB 연결 켜기");
    public static readonly Word TurnTabletOff = new("Turn USB devices off", "USB 연결 끄기");
    public static readonly Word RoleQuestion = new("Which PC is this?", "이 PC는 어떤 PC인가요?");
    public static readonly Word HostRole = new("Host PC", "호스트 (본체)");
    public static readonly Word ClientRole = new("Client PC", "클라이언트 (노트북)");
    public static readonly Word HostRoleShort = new("Host", "호스트");
    public static readonly Word OtherPc = new("Other PC", "상대 PC");
    public static readonly Word Setup = new("Setup", "설치·설정");
    public static readonly Word Home = new("Home", "홈");
    public static readonly Word ThisPc = new("This PC", "이 PC");
    public static readonly Word ThisLaptop = new("This laptop", "이 노트북");
    public static readonly Word ClientRoleShort = new("Client", "클라이언트");
    public static readonly Word ChangeRole = new("Change role", "역할 바꾸기");
    public static readonly Word ReadyToConnect = new("Ready to connect", "연결할 수 있습니다");
    public static readonly Word ReadyForLaptop = new("Ready for your laptop", "노트북을 기다립니다");
    public static readonly Word Connecting = new("Connecting", "연결 중");
    public static readonly Word InRemote = new("Connected", "원격 중");
    public static readonly Word CheckNeeded = new("Check needed", "확인이 필요합니다");
    public static readonly Word PairFirst = new("Pair first", "페어링이 필요합니다");
    public static readonly Word Transition = new("Transition", "전환 화면");
    public static readonly Word Disconnecting = new("Disconnecting", "연결 해제 중");
    public static readonly Word BackToLaptop = new("Back to laptop", "노트북으로 돌아왔습니다");
    public static readonly Word Yes = new("Yes", "예");
    public static readonly Word No = new("No", "아니요");
    public static readonly Word Ok = new("OK", "확인");
    public static readonly Word FirstRead = new("Before you start", "처음 쓰기 전에");
    public static readonly Word Understood = new("OK, got it", "확인했습니다");
    public static readonly Word Guide = new("Guide", "안내 보기");
    public static readonly Word Diagnose = new("Diagnostics", "연결 진단");
    public static readonly Word ExportLog = new("Export log", "로그 내보내기");
    public static readonly Word Licenses = new("Licenses", "라이선스 고지");
    public static readonly Word Refresh = new("Check again", "다시 검사");
    public static readonly Word Connect = new("Connect", "원격 시작");
    public static readonly Word Disconnect = new("Disconnect", "원격 종료");
    public static readonly Word Cancel = new("Cancel", "취소");
    public static readonly Word ReconnectQuality = new("Reconnect with this quality", "이 화질로 다시 연결 (USB 연결과 본체 작업은 그대로)");
    public static readonly Word GoPair = new("Go to pairing", "페어링하러 가기");
    public static readonly Word Pair = new("Pair", "페어링");
    public static readonly Word PairTitle = new("Pair with host", "본체와 페어링");
    public static readonly Word SunshineAccountTitle = new("Sunshine account", "Sunshine 계정");
    public static readonly Word CreateAccount = new("Create account", "계정 만들기");
    public static readonly Word ForgetCertificate = new("Forget certificate", "저장한 인증서 지우기");
    public static readonly Word UserName = new("Sunshine user name", "Sunshine 아이디");
    public static readonly Word Password = new("Sunshine password", "Sunshine 비밀번호");
    public static readonly Word PasswordAgain = new("Password again", "비밀번호 한 번 더");
    public static readonly Word Tablet = new("USB devices", "USB 연결");
    public static readonly Word UseTablet = new("Use USB devices", "USB 연결 사용");
    public static readonly Word FindTablet = new("Add device", "장치 추가");
    public static readonly Word NoTablet = new("No device chosen", "고른 장치 없음");
    public static readonly Word RemoveDevice = new("Remove", "빼기");
    public static readonly Word ReturnTablet = new("Take devices back (stop USB server)", "USB 장치 돌려받기 (켜져 있는 USB 서버 끄기)");
    public static readonly Word Quality = new("Quality", "화질");
    public static readonly Word Sharp = new("Sharp", "선명하게");
    public static readonly Word Stable = new("Stable", "끊김 줄이기");
    public static readonly Word Custom = new("Custom", "직접 설정");
    public static readonly Word Resolution = new("Resolution", "해상도");
    public static readonly Word FrameRate = new("Frame rate", "프레임");
    public static readonly Word Bitrate = new("Bitrate", "비트레이트");
    public static readonly Word Color444 = new("4:4:4 color", "색 정밀도 4:4:4");
    public static readonly Word ThisDisplay = new("This display", "이 화면");
    public static readonly Word CustomFailedTitle = new("Could not connect", "연결하지 못했습니다");
    public static readonly Word RetrySharp = new("Reconnect with Sharp", "선명하게로 다시 연결");
    public static readonly Word UseRecommended = new("Use recommended", "권장값으로");
    public static readonly Word OwnSettings = new("Use Moonlight's own quality settings", "화질: Moonlight에 저장한 설정 그대로 쓰기");
    public static readonly Word SystemKeys = new("Send shortcuts to host (Alt+Tab, Windows key)", "단축키를 본체로 보내기 (전체 화면에서 Alt+Tab, Windows 키)");
    public static readonly Word Shortcuts = new("Shortcuts", "단축키");
    public static readonly Word Apply = new("Apply", "적용");
    public static readonly Word Undo = new("Undo", "되돌리기");
    public static readonly Word UndoEverything = new("Undo all launcher changes", "런처가 바꾼 것 모두 되돌리기");
    public static readonly Word DownloadPage = new("Official download page", "공식 다운로드 페이지");
    public static readonly Word ChooseTablet = new("Choose device", "장치 고르기");
    public static readonly Word FindByPlugging = new("Unplug and replug", "뽑았다 꽂아서 찾기");
    public static readonly Word PickFromList = new("Pick from list", "목록에서 고르기");
    public static readonly Word Unplugged = new("Unplugged", "뽑았습니다");
    public static readonly Word Plugged = new("Plugged in", "꽂았습니다");
    public static readonly Word ShowAll = new("Show all", "모두 보기");
    public static readonly Word CloseAndConnect = new("Close Moonlight and connect", "Moonlight를 닫고 시작");
    public static readonly Word SaveNow = new("Save now (1 admin approval)", "지금 저장 (관리자 승인 1번)");
    public static readonly Word WithoutTabletOnce = new("Connect without USB devices", "이번에는 USB 장치 없이 시작");
    public static readonly Word MoonlightOpenTitle = new("Moonlight is open", "Moonlight가 열려 있습니다");
    public static readonly Word TabletNotReadyTitle = new("USB devices not ready", "USB 연결 준비가 끝나지 않았습니다");
    public static readonly Word UnplugTitle = new("1/2 Unplug", "1/2 뽑기");
    public static readonly Word PlugTitle = new("2/2 Plug in", "2/2 꽂기");
    public static readonly Word BadgeOk = new("OK", "정상");
    public static readonly Word BadgeProblem = new("Check", "확인 필요");
    public static readonly Word BadgeUnknown = new("Unknown", "확인 불가");
    public static readonly Word StepDone = new("Done", "완료");
    public static readonly Word StepToDo = new("To do", "해야 함");
    public static readonly Word StepLater = new("Later (connected)", "나중에 (원격 중)");
    public static readonly Word StepRestart = new("Restart needed", "재부팅 필요");
    public static readonly Word StepBlocked = new("Earlier step first", "앞 단계 먼저");
    public static readonly Word StepNotInstalled = new("Not installed", "설치 안 함");
    public static readonly Word Checking = new("Checking…", "검사 중…");
    public static readonly Word AllGood = new("All good.", "모두 정상입니다.");
    public static readonly Word Loading = new("Checking…", "확인 중…");
    public static readonly Word CheckingPairing = new("Checking pairing…", "본체와 페어링됐는지 확인하는 중…");
    public static readonly Word ClosingMoonlight = new("Closing Moonlight…", "Moonlight를 닫는 중…");
    public static readonly Word OpeningMoonlight = new("Opening Moonlight…", "Moonlight를 여는 중…");
    public static readonly Word MoonlightRunning = new("Moonlight running (not connected yet)", "Moonlight 실행 중 (접속 확인 전)");
    public static readonly Word Connected = new("Connected.", "원격 중입니다.");
    public static readonly Word Reconnecting = new("Reconnecting with new quality…", "새 화질로 다시 연결하는 중…");
    public static readonly Word Ending = new("Disconnecting…", "종료하는 중…");
    public static readonly Word Ended = new("Disconnected.", "원격을 끝냈습니다.");
    public static readonly Word Cancelled = new("Cancelled.", "취소했습니다.");
    public static readonly Word ScreenOnlyMark = new("screen only", "화면만");
    public static readonly Word TabletSharing = new("Turning on USB sharing…", "USB 공유를 켜는 중…");
    public static readonly Word TabletConnecting = new("Connecting USB devices", "USB 장치 연결 중");
    public static readonly Word TabletConnected = new("USB devices connected", "USB 장치 연결됨");
    public static readonly Word ScreenOnly = new("Screen only (USB devices off)", "화면만 (USB 연결 꺼짐)");
    public static readonly Word AlreadyConnected = new("Checking existing pairing…", "이미 연결돼 있는지 확인하는 중…");
    public static readonly Word SendingPairRequest = new("Sending pairing request…", "페어링 요청을 보내는 중…");
    public static readonly Word ConfirmingPair = new("Confirming pairing…", "연결됐는지 확인하는 중…");
    public static readonly Word CreatingAccount = new("Creating account…", "계정을 만드는 중…");
    public static readonly Word UndoingAll = new("Undoing…", "되돌리는 중…");
    public static readonly Word CheckTailscale = new("Tailscale", "Tailscale");
    public static readonly Word CheckLaptop = new("Client link", "노트북 연결");
    public static readonly Word CheckHost = new("Host link", "본체 연결");
    public static readonly Word CheckUsbipReceiving = new("USB link (receiving)", "USB 전달 (받는 쪽)");
    public static readonly Word CheckUsbipSending = new("USB link (sending)", "USB 전달 (보내는 쪽)");
    public static readonly Word UsbipSetup = new("USB link setup (usbipd: share, firewall, task)", "USB 전달 설정 (usbipd: 공유·방화벽·예약 작업)");
    public static readonly Word ChoosePeer = new("Choose other PC", "상대 PC 고르기");
    public static readonly Word TestMark = new("test build", "시험판");
    public static readonly Word KeptUsbip = new("usbipd sharing, firewall, tasks", "usbipd 공유·방화벽·예약 작업");
    public static readonly Word FindHost = new("Find host", "본체 찾기");
    public static readonly Word FindClient = new("Find client", "노트북 찾기");
    public static readonly Word Connection = new("Connection", "접속");
    public static readonly Word Speed = new("Speed", "연결 속도");
    public static readonly Word Screen = new("Screen", "화면");
    public static readonly Word Install = new("Install", "설치");
    public static readonly Word InstallAgain = new("Install again", "다시 설치");
    public static readonly Word InstallUsbipd = new("Install usbipd-win (lends USB devices)", "usbipd-win 설치 (USB 장치 보내기)");
    public static readonly Word InstallUsbipWin2 = new("Install usbip-win2 (receives USB devices)", "usbip-win2 설치 (USB 장치 받기)");
    public static readonly Word InstallTailscale = new("Install Tailscale", "Tailscale 설치");
    public static readonly Word InstallMoonlight = new("Install Moonlight", "Moonlight 설치");
    public static readonly Word InstallSunshine = new("Install Sunshine", "Sunshine 설치");
    public static readonly Word SunshineSettings = new("Sunshine settings", "Sunshine 설정");
    public static readonly Word Unattended = new("Tailscale unattended (stays connected)", "Tailscale unattended (로그아웃해도 연결 유지)");
    public static readonly Word NoSleep = new("No sleep while plugged in", "전원 연결 시 절전 끄기");
    public static readonly Word KeptSleep = new("Sleep timers", "절전 시간");
    public static readonly Word UndoAllShort = new("Undo all", "모두 되돌리기");
    public static readonly Word SystemKeysShort = new("Send shortcuts to host", "단축키를 본체로 보내기");
    public static readonly Word KeptUnattended = new("Tailscale unattended", "Tailscale unattended");

    public static string ToCheck(int count) =>
        Language == Language.English ? $"{count} to check" : $"확인이 필요한 항목 {count}개";
    public static string CheckedAt(DateTime at) =>
        Language == Language.English ? $"(checked {at:HH:mm:ss})" : $"(검사 {at:HH:mm:ss})";
    public static string InProgress(string step) =>
        Language == Language.English ? $"{step}: working…" : $"{step} 진행 중…";

    /// <summary>Name and both texts of every word, for the window's resources.</summary>
    public static IReadOnlyList<(string Key, Word Word)> All { get; } = typeof(L)
        .GetFields().Where(f => f.FieldType == typeof(Word))
        .Select(f => (f.Name, (Word)f.GetValue(null)!)).ToList();

    /// <summary>The Korean of a title or status that is shown, for the log. A status sentence is also found
    /// inside a longer message. Anything else is kept as it is.</summary>
    public static string ForLog(string shown) => ForLog(shown, Language);

    public static string ForLog(string shown, Language shownIn)
    {
        if (shownIn == Language.Korean) return shown;
        foreach (var (_, word) in All)
            if (word.English == shown) return word.Korean;
        foreach (var (_, word) in All)
            if (word.English.EndsWith('.') || word.English.EndsWith('…')) shown = shown.Replace(word.English, word.Korean);
        return shown.Replace($"({ScreenOnlyMark.English})", $"({ScreenOnlyMark.Korean})");
    }
}
