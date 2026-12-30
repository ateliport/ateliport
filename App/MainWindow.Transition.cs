using System.Diagnostics;
using System.Windows;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>Laptop side: what puts the transition screen up and takes it down.</summary>
public partial class MainWindow
{
    TransitionScreen? _screen;
    TransitionScreen Screen => _screen ??= new TransitionScreen(text => Dispatcher.BeginInvoke(() => _log.Add(text)));

    void WatchForQuestions() => Dialogs.Opening += () => _screen?.Lift();   // a question must be seen

    bool Covers => _settings.Transition && _role == Role.Client;

    Task CoverFor(TransitionKind kind)
    {
        if (!Covers) return Task.CompletedTask;
        var connect = kind == TransitionKind.Connect;
        // Over a full screen stream the launcher's own words are not seen, so the wait for the USB devices is said here.
        var note = connect && _settings.TabletOn == true && !_skipTablet ? "USB 장치는 최대 30초쯤 걸릴 수 있습니다." : "";
        return Screen.Cover(kind, connect ? L.Connecting : L.Disconnecting, connect ? L.InRemote : L.BackToLaptop, note: note);
    }

    /// <summary>The launcher's own Disconnect: the panels are closed first, then Moonlight is asked to end.
    /// They are never waited for longer than a moment.</summary>
    async Task CoverBeforeLeaving()
    {
        _screen?.Expect();
        if (!Covers) return;
        var took = Stopwatch.StartNew();
        try
        {
            var closed = CoverFor(TransitionKind.Disconnect);
            var shown = await Task.WhenAny(closed, Task.Delay(Transition.CloseWait)) == closed;
            _log.Add($"해제 전환 (런처의 종료): {(shown ? "덮인 것을 확인" : "덮임을 기다리지 않음")}, {took.ElapsedMilliseconds} ms 뒤 종료 요청");
        }
        catch (Exception ex) { _log.Add($"전환 화면 오류: {Failure.Say(ex)}"); }
    }

    void OnStreamMoment(StreamMoment moment)
    {
        if (moment == StreamMoment.Opening) _ = CoverFor(TransitionKind.Connect);
        // Followed from here on: the dark window under it, and at once when it goes by itself.
        else if (moment == StreamMoment.Shown && Covers && _session?.StreamProcessId is { } id)
            Screen.Watch(id, L.Disconnecting, L.BackToLaptop);
        _screen?.On(moment);
    }

    /// <summary>After a session: nothing of this stays running.</summary>
    void ReleaseTransition()
    {
        if (_screen?.IsUp(TransitionKind.Connect) == true) _screen.Lift();
        _screen?.Release();
        if (_screen is not null) _ = GiveMemoryBack();
    }

    /// <summary>The launcher waits by the clock for hours, so what a session needed is handed back once the
    /// screen has gone. Not while the next one is on.</summary>
    async Task GiveMemoryBack()
    {
        await Task.Delay(TimeSpan.FromSeconds(6));
        if (!_inSession) GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    void Transition_Click(object sender, RoutedEventArgs e)
    {
        _settings.Transition = TransitionBox.IsChecked == true;
        _settings.Save();
        if (!_settings.Transition) _screen?.Release();
        else if (_session is { Starting: false, WasConnected: true, StreamProcessId: { } id } && Covers)
            Screen.Watch(id, L.Disconnecting, L.BackToLaptop);
    }
}
