using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RemoteLauncher.Core;

public enum QualityMode { Sharp, Smooth, Custom }

/// <summary>The picture size asked of the host. Screen is the real pixels of the monitor the launcher is on.</summary>
public enum StreamSize { Screen, FullHd, Qhd, Uhd }

/// <summary>What the user filled in. Mbps is null as long as the recommended figure is followed.</summary>
public sealed record CustomQuality(StreamSize Size = StreamSize.Screen, int Fps = 60, int? Mbps = null, bool Color444 = false);

/// <summary>The monitor the launcher is on, in real pixels; zeros when it could not be read.</summary>
public readonly record struct DisplayMode(int Width, int Height, int Hertz)
{
    public bool Does120 => Hertz >= 119;
    public bool LargerThanFullHd => Width > Quality.MaxWidth || Height > Quality.MaxHeight;
}

/// <summary>What is added to Moonlight's "stream" command. Reason says why AV1 was not asked for.</summary>
public sealed record StreamPlan(IReadOnlyList<string> Args, string Codec, string? Reason, string Summary);

/// <summary>The picture settings: two ready ones and one the user fills in. They go on the command line only: what Moonlight has saved stays as it is.</summary>
public static class Quality
{
    public const int SharpKbps = 20000;
    public const int SmoothKbps = 5000;
    public const int Fps = 60;
    public const int MaxWidth = 1920;
    public const int MaxHeight = 1080;
    public const int LeastMbps = 5;
    /// <summary>The most Moonlight offers in its own settings.</summary>
    public const int MostMbps = 150;
    public const int MbpsStep = 5;
    /// <summary>The SCM_*_444 flags of moonlight-common-c's Limelight.h.</summary>
    public const int HostAny444 = 0x007C0000;
    /// <summary>SCM_AV1_MAIN8 in moonlight-common-c's Limelight.h, as Sunshine reports it in ServerCodecModeSupport.</summary>
    public const int HostAv1Main8 = 0x00010000;

    /// <summary>Said wherever shortcuts go to the host, because Alt+Tab then no longer leads back.</summary>
    public const string WayBack =
        "원격 화면에서 노트북으로 돌아오기: Ctrl+Alt+Shift+D (최소화), Ctrl+Alt+Shift+Q (원격 끝내기). Ctrl+Alt+Del은 본체로 가지 않습니다.";

    public static Word Word(QualityMode mode) =>
        mode == QualityMode.Sharp ? L.Sharp : mode == QualityMode.Custom ? L.Custom : L.Stable;

    public static string Name(QualityMode mode) => Word(mode);

    /// <summary>The bitrate Moonlight itself would pick: by the number of pixels, then by the frame rate, twice that
    /// for 4:4:4. Rounded to the slider's step and kept on the slider.</summary>
    public static int Recommended(int width, int height, int fps, bool color444)
    {
        (double Pixels, double Base)[] table = [(1280 * 720, 5), (1920 * 1080, 10), (2560 * 1440, 20), (3840 * 2160, 40)];
        double pixels = (double)width * height;
        var upper = Array.FindIndex(table, t => pixels <= t.Pixels);
        var at = upper == 0 ? table[0].Base
            : upper < 0 ? table[^1].Base
            : table[upper - 1].Base + (pixels - table[upper - 1].Pixels) / (table[upper].Pixels - table[upper - 1].Pixels)
                * (table[upper].Base - table[upper - 1].Base);
        var mbps = at * (fps <= 60 ? fps / 30.0 : Math.Sqrt(fps / 60.0) * 2) * (color444 ? 2 : 1);
        return OnSlider(mbps);
    }

    static int OnSlider(double mbps) => Math.Clamp((int)Math.Round(mbps / MbpsStep) * MbpsStep, LeastMbps, MostMbps);

    public static (int Width, int Height) SizeOf(StreamSize size, DisplayMode display) => size switch
    {
        StreamSize.FullHd => (1920, 1080),
        StreamSize.Qhd => (2560, 1440),
        StreamSize.Uhd => (3840, 2160),
        _ => display is { Width: > 0, Height: > 0 } ? (display.Width, display.Height) : (MaxWidth, MaxHeight),
    };

    /// <summary>What is really asked for, whatever the settings file says.</summary>
    public static (int Width, int Height, int Fps, int Mbps, bool Color444) Resolve(CustomQuality? custom, DisplayMode display)
    {
        custom ??= new();
        var (width, height) = SizeOf(custom.Size, display);
        var fps = custom.Fps == 120 && display.Does120 ? 120 : Fps;
        var mbps = custom.Mbps is { } chosen ? OnSlider(chosen) : Recommended(width, height, fps, custom.Color444);
        return (width, height, fps, mbps, custom.Color444);
    }

    /// <summary>Null when the host could not be asked.</summary>
    public static bool? Host444(int? hostCodecs) => hostCodecs is null ? null : (hostCodecs & HostAny444) != 0;

    public static string Describe(QualityMode mode, CustomQuality? custom = null, DisplayMode display = default)
    {
        if (mode == QualityMode.Sharp) return "유선이나 안정적인 와이파이. 60fps, 20Mbps (데이터 시간당 최대 약 9GB)";
        if (mode == QualityMode.Smooth) return "카페나 핫스팟. 60fps, 5Mbps (데이터 시간당 최대 약 2.3GB)";
        var (width, height, fps, mbps, color) = Resolve(custom, display);
        return $"{width}x{height} {fps}fps, {mbps}Mbps{(color ? ", 4:4:4" : "")} (데이터 시간당 최대 약 {mbps * 0.45:0.#}GB)";
    }

    /// <param name="screen">The laptop screen in pixels; (0, 0) when it could not be read.</param>
    /// <param name="laptopAv1">True only when the laptop was seen to decode AV1 in hardware.</param>
    /// <param name="hostCodecs">ServerCodecModeSupport of the host, null when it could not be read.</param>
    /// <param name="custom">Used for the custom setting only, together with <paramref name="display"/>.</param>
    public static StreamPlan Plan(
        QualityMode mode, (int Width, int Height) screen, bool? laptopAv1, int? hostCodecs, bool systemKeys = true,
        CustomQuality? custom = null, DisplayMode display = default)
    {
        var codec = "auto";
        string? reason = null;
        if (mode == QualityMode.Smooth)
        {
            reason = laptopAv1 is null ? "이 노트북의 AV1 하드웨어 디코딩을 확인하지 못해 코덱은 자동으로 둡니다."
                : laptopAv1 == false ? "이 노트북은 AV1 하드웨어 디코딩을 하지 않아 코덱은 자동으로 둡니다."
                : hostCodecs is null ? "본체의 AV1 지원을 확인하지 못해 코덱은 자동으로 둡니다."
                : (hostCodecs & HostAv1Main8) == 0 ? "본체가 AV1 인코딩을 지원하지 않아 코덱은 자동으로 둡니다."
                : null;
            if (reason is null) codec = "AV1";
        }
        var width = screen.Width > 0 ? Math.Min(MaxWidth, screen.Width) : MaxWidth;
        var height = screen.Height > 0 ? Math.Min(MaxHeight, screen.Height) : MaxHeight;
        var kbps = mode == QualityMode.Sharp ? SharpKbps : SmoothKbps;
        var fps = Fps;
        var color444 = false;
        if (mode == QualityMode.Custom)
        {
            (width, height, fps, var mbps, color444) = Resolve(custom, display);
            kbps = mbps * 1000;
            if (color444 && Host444(hostCodecs) == false)
            {
                color444 = false;
                reason = "본체가 4:4:4를 지원하지 않아 끄고 연결합니다.";
            }
        }
        // 4:4:4 is off unless asked for, whatever Moonlight has saved.
        // Moonlight takes the keys only while its window fills the screen.
        string[] keys = systemKeys ? ["--capture-system-keys", "fullscreen"] : [];
        return new(
            ["--resolution", $"{width}x{height}", "--fps", $"{fps}", "--bitrate", $"{kbps}", "--video-codec", codec, color444 ? "--yuv444" : "--no-yuv444", .. keys],
            codec, reason, $"{Name(mode)}: {width}x{height} {fps}fps {kbps}Kbps 코덱 {codec}{(color444 ? ", 4:4:4" : "")}{(systemKeys ? ", 단축키 본체로" : "")}");
    }

    public static int? HostCodecs(string? serverInfo)
    {
        if (serverInfo is null) return null;
        try
        {
            return int.TryParse((string?)XDocument.Parse(serverInfo.Trim()).Root?.Element("ServerCodecModeSupport"), out var value)
                ? value : null;
        }
        catch (System.Xml.XmlException) { return null; }
    }
}

public sealed record PingSample(int Sent, IReadOnlyList<int> Times, bool Relayed)
{
    public int Median => Times.Count == 0 ? 0 : Times.Order().ElementAt(Times.Count / 2);
    /// <summary>Average change from one reply to the next.</summary>
    public int Jitter => Times.Count < 2 ? 0 : (int)Times.Zip(Times.Skip(1), (a, b) => Math.Abs(a - b)).Average();
}

/// <summary>Only suggests. It never changes the choice and never holds up a start.</summary>
public static partial class NetworkAdvice
{
    public const int Pings = 4;   // with one-second limits this ends inside the probe's own limit
    public const int SlowMs = 60;
    public const int UnsteadyMs = 15;

    [GeneratedRegex(@"pong from .+ via (\S+) in (\d+)ms")] private static partial Regex Pong();

    /// <summary>Reads the output of `tailscale ping`.</summary>
    public static PingSample Parse(string output)
    {
        var replies = Pong().Matches(output);
        var lost = output.Split('\n').Count(l => l.Contains("timed out", StringComparison.OrdinalIgnoreCase));
        var via = replies.Count > 0 ? replies[^1].Groups[1].Value : "";
        return new(replies.Count + lost, replies.Select(m => int.Parse(m.Groups[2].Value)).ToList(),
            via.StartsWith("DERP", StringComparison.OrdinalIgnoreCase) || via.StartsWith("peer-relay", StringComparison.OrdinalIgnoreCase));
    }

    public static string? Advise(PingSample sample)
    {
        if (sample.Times.Count == 0) return null;
        var why = new List<string>();
        if (sample.Relayed) why.Add("중계 연결");
        if (sample.Median > SlowMs) why.Add($"지연 {sample.Median}ms");
        if (sample.Jitter > UnsteadyMs) why.Add($"흔들림 {sample.Jitter}ms");
        if (sample.Times.Count < sample.Sent) why.Add("응답 빠짐");
        return why.Count == 0 ? null : $"이 네트워크에서는 '{Quality.Name(QualityMode.Smooth)}'를 권합니다 ({string.Join(", ", why)}).";
    }

    public static string ForLog(PingSample sample) =>
        $"네트워크 측정: {(sample.Relayed ? "중계" : "직접")}, 응답 {sample.Times.Count}/{sample.Sent}, 중앙값 {sample.Median}ms, 흔들림 {sample.Jitter}ms";
}
