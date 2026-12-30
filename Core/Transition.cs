namespace RemoteLauncher.Core;

/// <summary>What the session tells about Moonlight's window, for the transition screen.</summary>
public enum StreamMoment
{
    /// <summary>Moonlight is about to be started.</summary>
    Opening,
    Started,
    /// <summary>The stream window is there.</summary>
    Shown,
    /// <summary>The stream window is gone. Not said when it is closed only to open again.</summary>
    Closing,
    Ended,
    /// <summary>Windows is asking something that the user has to see.</summary>
    Waiting,
}

public enum TransitionKind { Connect, Disconnect }

public enum LiftWhen { HostScreenShown, BeforeMoonlightWindow }

public enum LiftReason { Done, Failed, TimeLimit }

/// <summary>When a screen that covers the switching is to be lifted. Times are counted from the moment it was
/// put up. It may be told from one thread and asked from another.</summary>
public sealed class Transition(TransitionKind kind, LiftWhen when = Transition.Lift)
{
    /// <summary>The one place to change if covering Moonlight's window turns out to disturb it.</summary>
    public const LiftWhen Lift = LiftWhen.HostScreenShown;

    public static readonly TimeSpan AfterWindow = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan BeforeWindowLeast = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DisconnectLeast = TimeSpan.FromSeconds(1.4);
    public static readonly TimeSpan DisconnectLimit = TimeSpan.FromSeconds(4);
    /// <summary>The longest the launcher waits for the panels to close before it ends Moonlight anyway.</summary>
    public static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(0.6);
    /// <summary>A stream window that went longer ago than this has been seen to go: covering then only adds a
    /// second change of the screen.</summary>
    public static readonly TimeSpan TooLate = TimeSpan.FromSeconds(0.3);

    /// <summary>For a stream that ended without the launcher asking for it. Nothing is covered when the user had
    /// the stream window minimized.</summary>
    public static bool WorthCovering(TimeSpan since, bool minimized) => !minimized && since <= TooLate;

    /// <summary>The dark window is kept under the stream window only while that one fills its screen in front:
    /// it must never be what the user sees of the laptop.</summary>
    public static bool BackdropWanted(bool visible, bool minimized, bool fillsScreen, bool inFront) =>
        visible && !minimized && fillsScreen && inFront;

    /// <summary>With the dark window already under it, nothing of the laptop has shown, however late it is.</summary>
    public static bool CoverWhenGone(bool backdropUnder, TimeSpan since, bool minimized) =>
        backdropUnder || WorthCovering(since, minimized);

    readonly object _gate = new();
    TimeSpan? _reached;
    bool _failed;

    public TransitionKind Kind => kind;
    public TimeSpan Limit => kind == TransitionKind.Connect ? ConnectLimit : DisconnectLimit;

    public void On(StreamMoment moment, TimeSpan at)
    {
        lock (_gate)
        {
            var reached = kind == TransitionKind.Disconnect ? moment == StreamMoment.Ended
                : moment == (when == LiftWhen.HostScreenShown ? StreamMoment.Shown : StreamMoment.Started);
            if (reached) _reached ??= at;
            // Something to read or answer, or a start that ended without getting there.
            if (moment == StreamMoment.Waiting || (kind == TransitionKind.Connect && moment == StreamMoment.Ended && _reached is null))
                _failed = true;
        }
    }

    public void Fail()
    {
        lock (_gate) _failed = true;
    }

    /// <summary>Null while it is to stay.</summary>
    public LiftReason? Due(TimeSpan now)
    {
        lock (_gate)
        {
            if (_failed) return LiftReason.Failed;
            if (_reached is { } at)
            {
                var due = kind == TransitionKind.Disconnect ? Later(at, DisconnectLeast)
                    : when == LiftWhen.HostScreenShown ? at + AfterWindow : Later(at, BeforeWindowLeast);
                if (now >= due) return LiftReason.Done;
            }
            return now >= Limit ? LiftReason.TimeLimit : null;
        }
    }

    static TimeSpan Later(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
