using RemoteLauncher.Core;

namespace RemoteLauncher.Tests;

public class RebootStepTests
{
    const string Scheme = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    sealed class Journal : IChangeJournal
    {
        public readonly HashSet<string> All = [];
        public bool Contains(string id) => All.Contains(id);
        public void Add(string id) => All.Add(id);
        public void Remove(string id) => All.Remove(id);
        public string? Find(string prefix) => All.FirstOrDefault(e => e.StartsWith(prefix, StringComparison.Ordinal));
    }

    sealed class Changes : IHostChanges
    {
        public bool Unattended;
        public bool RefuseSet;
        public readonly Dictionary<string, uint> Ac = new() { ["STANDBYIDLE"] = 1800, ["HIBERNATEIDLE"] = 0 };
        public readonly List<string> Changed = [];
        public Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default)
        {
            var output = "";
            if (args[0] == "debug") output = $$"""{"ForceDaemon":{{(Unattended ? "true" : "false")}}}""";
            else if (args[0] == "set") { if (RefuseSet) return Result(1, ""); Unattended = args[1] == "--unattended=true"; Changed.Add(args[1]); }
            // The shape powercfg prints on a Korean Windows: GUIDs, then minimum, maximum, step, AC, DC.
            else if (args[0] == "/query") output = $"""
                전원 구성표 GUID: {Scheme}  (고성능)
                  하위 그룹 GUID: 238c9fa8-0aad-41ed-83f4-97be242c8f20
                      가능한 최소 설정: 0x00000000
                      가능한 최대 설정: 0xffffffff
                      가능한 설정 증가: 0x00000001
                    현재 AC 전원 설정 색인: 0x{Ac[args[3]]:x8}
                    현재 DC 전원 설정 색인: 0x00000384
                """;
            else if (args[0] == "/setacvalueindex") { Ac[args[3]] = uint.Parse(args[4]); Changed.Add($"{args[3]}={args[4]}"); }
            return Result(0, output);
        }

        static Task<CommandResult> Result(int code, string output) => Task.FromResult(new CommandResult(code, output));

    }

    readonly Journal _journal = new();
    readonly Changes _changes = new();
    readonly FakeProbe _probe = new();

    [Fact]
    public async Task Unattended_is_switched_on_and_back()
    {
        var step = new TailscaleUnattendedStep(_probe, FakeProbe.Paths, _journal, _changes);
        Assert.True((await step.DetectAsync()).Needed);

        Assert.True((await step.ApplyAsync()).Success);
        Assert.True(_changes.Unattended);
        Assert.True((await step.UndoAsync()).Success);
        Assert.False(_changes.Unattended);
    }

    [Fact]
    public async Task Unattended_that_was_already_on_is_not_offered_for_undo()
    {
        _changes.Unattended = true;
        var step = new TailscaleUnattendedStep(_probe, FakeProbe.Paths, _journal, _changes);

        Assert.False((await step.DetectAsync()).CanUndo);
        Assert.False((await step.UndoAsync()).Success);
        Assert.Empty(_changes.Changed);
    }

    [Fact]
    public async Task A_refused_unattended_change_is_not_recorded()
    {
        _changes.RefuseSet = true;

        Assert.False((await new TailscaleUnattendedStep(_probe, FakeProbe.Paths, _journal, _changes).ApplyAsync()).Success);
        Assert.Empty(_journal.All);
    }

    [Fact]
    public async Task Sleep_is_turned_off_and_the_old_time_comes_back()
    {
        var step = new SleepStep(_journal, _changes);
        var state = await step.DetectAsync();
        Assert.True(state.Needed);
        Assert.Contains("30분", state.Text);
        Assert.Empty(_changes.Changed);

        Assert.True((await step.ApplyAsync()).Success);
        Assert.Equal(0u, _changes.Ac["STANDBYIDLE"]);
        Assert.False((await step.DetectAsync()).Needed);

        Assert.True((await step.UndoAsync()).Success);
        Assert.Equal(1800u, _changes.Ac["STANDBYIDLE"]);
        Assert.Equal(["STANDBYIDLE=0", "STANDBYIDLE=1800"], _changes.Changed);
        Assert.Empty(_journal.All);
    }
}
