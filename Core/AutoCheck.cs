namespace RemoteLauncher.Core;

/// <summary>When the open page is read again by itself, so that nobody has to press a button for it. The pause is
/// counted from the end of the last look, so two never overlap, and it grows on a PC where a look takes long.</summary>
public sealed class AutoCheck
{
    public static readonly TimeSpan Open = TimeSpan.FromSeconds(3), InSession = TimeSpan.FromSeconds(5),
        Away = TimeSpan.FromMinutes(1), AfterChange = TimeSpan.FromSeconds(1), Longest = TimeSpan.FromSeconds(30);

    DateTime _ended = DateTime.MinValue;
    TimeSpan _took;
    bool _soon;

    /// <param name="seen">The window is open. Behind the clock only the tooltip is kept right.</param>
    public TimeSpan Pause(bool seen, bool inSession)
    {
        if (!seen) return Away;
        if (_soon) return AfterChange;
        var usual = inSession ? InSession : Open;
        var slow = _took * 4;
        return slow > Longest ? Longest : slow > usual ? slow : usual;
    }

    public bool Due(DateTime now, bool seen, bool inSession) => now - _ended >= Pause(seen, inSession);

    /// <summary>Something has just changed (a plug, the tablet link, the window came to the front).</summary>
    public void Soon() => _soon = true;

    public void Started() => _soon = false;

    public void Ended(DateTime now, TimeSpan took) => (_ended, _took) = (now, took);
}

/// <summary>Which of the looks every few seconds is worth a line in the log: only a change, and for each row at
/// most one a minute, so that a line that comes and goes does not push everything else out.</summary>
public sealed class CheckLog(Action<string> write, TimeProvider? clock = null)
{
    static readonly TimeSpan Apart = TimeSpan.FromMinutes(1);
    readonly Dictionary<string, (string Text, DateTimeOffset At)> _last = [];

    public void Note(string kind, IEnumerable<CheckResult> checks)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        foreach (var check in checks)
        {
            var key = $"{kind}:{check.Id}";
            var text = check.Level == Level.Ok ? "Ok" : $"{check.Level} {check.Detail}";
            if (_last.TryGetValue(key, out var last) ? last.Text == text || now - last.At < Apart : check.Level == Level.Ok) continue;
            _last[key] = (text, now);
            write($"{kind} {L.ForLog(check.Title)}: {text}");
        }
    }
}
