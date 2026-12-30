using RemoteLauncher.Adapters;
using RemoteLauncher.Core;
using Xunit;
using Xunit.Abstractions;

namespace RemoteLauncher.Tests;

public class QualityTests(ITestOutputHelper output)
{
    static string Line(StreamPlan plan) => string.Join(' ', plan.Args);

    [Fact]
    public void Sharp_leaves_the_codec_to_Moonlight()
    {
        var plan = Quality.Plan(QualityMode.Sharp, (2560, 1600), true, Quality.HostAv1Main8);

        Assert.Equal("--resolution 1920x1080 --fps 60 --bitrate 20000 --video-codec auto --no-yuv444 --capture-system-keys fullscreen", Line(plan));
        Assert.Null(plan.Reason);
    }

    [Fact]
    public void Smooth_asks_for_AV1_only_when_both_ends_are_known_to_do_it()
    {
        Assert.Equal("AV1", Quality.Plan(QualityMode.Smooth, (1920, 1080), true, 0x10101).Codec);
        foreach (var (laptop, host) in new (bool?, int?)[] { (false, 0x10000), (null, 0x10000), (true, 0x101), (true, null) })
        {
            var plan = Quality.Plan(QualityMode.Smooth, (1920, 1080), laptop, host);
            Assert.Equal("auto", plan.Codec);
            Assert.NotNull(plan.Reason);
            Assert.Contains("--bitrate 5000", Line(plan));
        }
    }

    [Fact]
    public void Shortcuts_stay_on_the_laptop_when_switched_off()
    {
        foreach (var mode in new[] { QualityMode.Sharp, QualityMode.Smooth })
        {
            Assert.Contains("--capture-system-keys fullscreen", Line(Quality.Plan(mode, (1920, 1080), true, 0x10000)));
            Assert.DoesNotContain("--capture-system-keys", Line(Quality.Plan(mode, (1920, 1080), true, 0x10000, systemKeys: false)));
        }
    }

    [Fact]
    public void A_smaller_screen_is_not_exceeded() =>
        Assert.Contains("--resolution 1366x768", Line(Quality.Plan(QualityMode.Sharp, (1366, 768), null, null)));

    [Fact]
    public void Codec_support_is_read_from_serverinfo()
    {
        Assert.Equal(65793, Quality.HostCodecs("<root><ServerCodecModeSupport>65793</ServerCodecModeSupport></root>"));
        Assert.Null(Quality.HostCodecs("<root/>"));
        Assert.Null(Quality.HostCodecs("not xml"));
        Assert.Null(Quality.HostCodecs(null));
    }

    [Fact]
    public void A_steady_direct_connection_gets_no_advice()
    {
        var sample = NetworkAdvice.Parse("pong from a (100.0.0.1) via 1.2.3.4:41641 in 12ms\npong from a (100.0.0.1) via 1.2.3.4:41641 in 14ms\n");

        Assert.Null(NetworkAdvice.Advise(sample));
    }

    [Fact]
    public void A_relayed_or_unsteady_connection_is_advised_and_the_log_has_no_address()
    {
        var sample = NetworkAdvice.Parse("pong from a (100.0.0.1) via DERP(tok) in 90ms\nping \"100.0.0.1\" timed out\npong from a (100.0.0.1) via DERP(tok) in 140ms\n");

        var advice = NetworkAdvice.Advise(sample);
        Assert.Contains("중계", advice);
        Assert.Contains("응답 빠짐", advice);
        Assert.DoesNotContain("100.0", NetworkAdvice.ForLog(sample));
        Assert.Null(NetworkAdvice.Advise(NetworkAdvice.Parse("")));
    }

    // Reads only; what this PC answers is shown in the test output.
    [Fact]
    public void This_PC_can_be_asked_about_screen_decoder_and_network()
    {
        var screen = WindowsMedia.ScreenSize();
        output.WriteLine($"screen {screen.Width}x{screen.Height}, av1 {WindowsMedia.CanDecodeAv1()}, network key {(WindowsMedia.NetworkKey() is null ? "none" : "read")}");

        Assert.True(screen.Width > 0);
    }
}

public class CustomQualityTests
{
    static readonly DisplayMode Wide = new(2560, 1600, 165), Plain = new(1920, 1080, 60);
    static string Line(CustomQuality? custom, DisplayMode display, int? host = null) =>
        string.Join(' ', Quality.Plan(QualityMode.Custom, (1920, 1080), null, host, custom: custom, display: display).Args);

    [Theory]
    [InlineData(1920, 1080, 60, false, 20)]
    [InlineData(2560, 1440, 60, false, 40)]
    [InlineData(3840, 2160, 60, false, 80)]
    [InlineData(1920, 1080, 120, false, 30)]
    [InlineData(3840, 2160, 120, true, 150)]
    [InlineData(640, 360, 60, false, 10)]
    public void The_recommended_bitrate_follows_Moonlight(int width, int height, int fps, bool color, int mbps) =>
        Assert.Equal(mbps, Quality.Recommended(width, height, fps, color));

    [Fact]
    public void The_real_pixels_of_the_display_are_asked_for() =>
        Assert.StartsWith("--resolution 2560x1600 --fps 60 --bitrate 45000 --video-codec auto --no-yuv444", Line(null, Wide));

    [Fact]
    public void A_chosen_bitrate_stays_when_the_size_changes()
    {
        Assert.Contains("--bitrate 100000", Line(new(StreamSize.FullHd, Mbps: 100), Wide));
        Assert.Contains("--bitrate 100000", Line(new(StreamSize.Uhd, Mbps: 100), Wide));
    }

    [Fact]
    public void Odd_values_are_brought_back_into_range()
    {
        Assert.Contains("--bitrate 150000", Line(new(Mbps: 9999), Plain));
        Assert.Contains("--bitrate 5000", Line(new(Mbps: -3), Plain));
        Assert.Contains("--resolution 1920x1080 --fps 60", Line(new((StreamSize)42, 999), default));
    }

    [Fact]
    public void A_120_is_only_asked_for_on_a_screen_that_shows_it()
    {
        Assert.Contains("--fps 120", Line(new(Fps: 120), Wide));
        Assert.Contains("--fps 60", Line(new(Fps: 120), Plain));
    }

    [Fact]
    public void The_full_colour_is_left_off_when_the_host_cannot_do_it()
    {
        var custom = new CustomQuality(Color444: true);
        Assert.Contains("--yuv444", Line(custom, Plain));
        Assert.Contains("--yuv444", Line(custom, Plain, Quality.HostAny444));
        Assert.Contains("--no-yuv444", Line(custom, Plain, 0x10101));
        Assert.Null(Quality.Host444(null));
    }

    [Fact]
    public void The_ready_settings_ignore_the_custom_one() =>
        Assert.Contains("--resolution 1920x1080 --fps 60 --bitrate 20000",
            string.Join(' ', Quality.Plan(QualityMode.Sharp, (2560, 1600), null, null, custom: new(StreamSize.Uhd, Mbps: 150), display: Wide).Args));
}
