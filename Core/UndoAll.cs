namespace RemoteLauncher.Core;

/// <summary>Takes back what the launcher itself changed. Nothing it did not make is removed.</summary>
public static class UndoAll
{
    static readonly (string Prefix, Word Name)[] Kept =
    [
        ("unattended", L.KeptUnattended), ("sleep-ac:", L.KeptSleep), (UsbipSetupStep.Entry, L.KeptUsbip),
    ];

    /// <summary>An entry some step can still take back. Others are from earlier versions, and the installer has
    /// removed what they stood for.</summary>
    public static bool Knows(string entry) => Kept.Any(k => entry.StartsWith(k.Prefix, StringComparison.Ordinal));

    public const string ByHand =
        "직접 지워야 하는 것(런처가 지우지 않습니다): 직접 설치한 프로그램은 Windows 설정 > 앱, " +
        "Sunshine 계정과 페어링한 기기는 Sunshine 웹 화면에서 지웁니다.";

    public static async Task<IReadOnlyList<ISetupStep>> CandidatesAsync(IReadOnlyList<ISetupStep> steps)
    {
        var found = new List<ISetupStep>();
        // Last made first: the sign-in start goes before the copy it points at.
        foreach (var step in steps.Reverse())
        {
            if (step is UsbComponentStep) continue;   // a program, and one that needs a restart: only by its own button
            try { if ((await step.DetectAsync()).CanUndo) found.Add(step); }
            catch (Exception) { }   // shown below as left over, if the journal has it
        }
        return found;
    }

    public static async Task<string> RunAsync(IReadOnlyList<ISetupStep> candidates, IChangeJournal journal)
    {
        var lines = new List<string>();
        foreach (var step in candidates)
        {
            try { lines.Add($"{step.Title}: {(await step.UndoAsync()).Message}"); }
            catch (Exception ex) { lines.Add($"{step.Title}: 실패했습니다. {Failure.Say(ex)}"); }
        }
        var left = Kept.Where(k => journal.Find(k.Prefix) is not null).Select(k => k.Name.Text).ToList();
        if (left.Count > 0)
            lines.Add($"아직 남음: {string.Join(", ", left)}. 원격을 끝낸 상태에서 다시 눌러 보세요.");
        if (lines.Count == 0) lines.Add("런처가 바꾼 것이 없습니다.");
        lines.Add(ByHand);
        return string.Join("\n", lines);
    }
}
