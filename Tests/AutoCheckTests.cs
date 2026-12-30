using System.Text.RegularExpressions;
using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

/// <summary>The page that is read again by itself, and what is written down about it.</summary>
public class AutoCheckTests
{
    static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static TimeSpan Seconds(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void The_open_page_is_read_every_three_seconds_and_rarely_behind_the_clock()
    {
        var auto = new AutoCheck();
        Assert.True(auto.Due(Start, seen: true, inSession: false));   // the first one at once
        auto.Ended(Start, Seconds(0.2));

        Assert.False(auto.Due(Start + Seconds(2.9), true, false));
        Assert.True(auto.Due(Start + Seconds(3), true, false));
        Assert.False(auto.Due(Start + Seconds(4), true, inSession: true));
        Assert.True(auto.Due(Start + Seconds(5), true, inSession: true));
        Assert.False(auto.Due(Start + Seconds(59), seen: false, false));
        Assert.True(auto.Due(Start + Seconds(60), seen: false, false));
    }

    [Fact]
    public void A_change_is_looked_at_right_away_and_once()
    {
        var auto = new AutoCheck();
        auto.Ended(Start, Seconds(0.2));
        auto.Soon();
        Assert.False(auto.Due(Start + Seconds(0.5), true, false));   // a burst of changes is one look
        Assert.True(auto.Due(Start + Seconds(1), true, false));
        auto.Started();
        auto.Ended(Start + Seconds(1.2), Seconds(0.2));
        Assert.False(auto.Due(Start + Seconds(2.5), true, false));
    }

    [Theory]
    [InlineData(0.5, 3)]
    [InlineData(2, 8)]
    [InlineData(20, 30)]
    public void A_PC_where_it_takes_long_is_asked_less_often(double took, double pause)
    {
        var auto = new AutoCheck();
        auto.Ended(Start, Seconds(took));
        Assert.Equal(Seconds(pause), auto.Pause(seen: true, inSession: false));
    }

    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(Start);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Looks_every_few_seconds_fill_no_log()
    {
        var (clock, lines) = (new Clock(), new List<string>());
        var log = new CheckLog(lines.Add, clock);
        void Look(Level level, string detail = "")
        {
            log.Note("검사", [new("peer", "노트북 연결", level, detail)]);
            clock.Now += Seconds(3);
        }

        for (var i = 0; i < 5; i++) Look(Level.Ok, $"{i}");   // fine from the start: nothing to say
        Assert.Empty(lines);
        for (var i = 0; i < 5; i++) Look(Level.Problem, "오프라인");
        Assert.Equal(["검사 노트북 연결: Problem 오프라인"], lines);
        // Comes and goes for ten minutes.
        for (var i = 0; i < 200; i++) Look(i % 2 == 0 ? Level.Ok : Level.Problem, "오프라인");
        Assert.InRange(lines.Count, 2, 12);
        clock.Now += TimeSpan.FromMinutes(2);
        Look(Level.Problem, "꺼짐");
        clock.Now += TimeSpan.FromMinutes(2);
        Look(Level.Ok);
        Assert.Equal("검사 노트북 연결: Ok", lines[^1]);
    }

    [Fact]
    public void What_no_step_can_take_back_is_dropped_from_the_journal()
    {
        foreach (var kept in new[] { "unattended", "sleep-ac:STANDBYIDLE:x:1800", UsbipSetupStep.Entry }) Assert.True(UndoAll.Knows(kept));
        foreach (var old in new[] { "hub:laptop:1", "autouse", "vh-autostart", "vh-protected" }) Assert.False(UndoAll.Knows(old));
    }

    [Fact]
    public void The_program_and_its_documents_speak_of_VirtualHere_no_more()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "RemoteLauncher.slnx"))) folder = folder.Parent;
        var word = new Regex("virtualhere|vhui|vhusbd|auto-?use", RegexOptions.IgnoreCase);
        var found = new[] { "App", "Core", "Adapters" }
            .SelectMany(part => Directory.EnumerateFiles(Path.Combine(folder.FullName, part), "*.*", SearchOption.AllDirectories))
            .Where(f => Path.GetExtension(f) is ".cs" or ".xaml" && !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
            .Append(Path.Combine(folder.FullName, "docs", "INSTALL_KO.md"))
            .Where(f => word.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName);
        Assert.Empty(found);

        // The installer knows the names, to take away what earlier versions made; it does not say them.
        var script = File.ReadAllText(Path.Combine(folder.FullName, "installer", "RemoteLauncher.iss"));
        Assert.Contains("if CurStep = ssPostInstall then\n    RemoveOldLeftovers;", script.Replace("\r\n", "\n"));
        Assert.DoesNotContain(script.Split('\n'), l => l.Contains("VirtualHere") && l.Any(c => c is >= '가' and <= '힣'));
    }
}
