using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>Two panels that close over the screens while Moonlight comes or goes, then open again. They run on a
/// thread of their own, so that a busy launcher cannot leave them up, and take neither focus nor clicks.
/// Nothing that happens here reaches the session: it is written to the log and that is all.</summary>
public sealed class TransitionScreen(Action<string> log)
{
    const int CloseMs = 300, LeaveMs = 160, OpenMs = 420, DoneMs = 350;

    readonly object _gate = new();
    Transition? _current;
    Stopwatch _since = new();
    Dispatcher? _dispatcher;
    Panels? _panels;

    public bool IsUp(TransitionKind kind) => _current?.Kind == kind && _current.Due(_since.Elapsed) is null;

    /// <summary>Makes the window ahead of time and keeps it hidden, so that it is not late when it is needed.</summary>
    public void Prepare()
    {
        lock (_gate)
        {
            if (_dispatcher is { HasShutdownStarted: false }) return;
            try
            {
                using var ready = new ManualResetEventSlim();
                var thread = new Thread(() =>
                {
                    try
                    {
                        _panels = new Panels(log);
                        _dispatcher = Dispatcher.CurrentDispatcher;
                    }
                    catch (Exception ex) { log($"전환 화면을 만들지 못함: {Failure.Say(ex)}"); }
                    finally { ready.Set(); }
                    if (_panels is not null) Dispatcher.Run();
                }) { IsBackground = true };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.Wait(TimeSpan.FromSeconds(1));
            }
            catch (Exception ex) { log($"전환 화면을 만들지 못함: {Failure.Say(ex)}"); }
        }
    }

    /// <summary>Puts the panels up; one already up in the same direction is left as it is. The task ends once
    /// they are fully closed on the screen, and also when they cannot be shown: nobody is to wait for them
    /// longer than that.</summary>
    public Task Cover(TransitionKind kind, string waiting, string done, bool atOnce = false, string note = "")
    {
        if (IsUp(kind)) return Task.CompletedTask;
        Prepare();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_dispatcher is not { } dispatcher || _panels is not { } panels) return Task.CompletedTask;
        _current?.Fail();
        var transition = _current = new Transition(kind);
        var since = _since = Stopwatch.StartNew();
        var moving = SystemParameters.ClientAreaAnimation;
        log($"전환 화면 시작 ({(kind == TransitionKind.Connect ? "연결" : "해제")})");
        dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
        {
            try { panels.Cover(transition, since, waiting, done, note, moving, atOnce, closed); }
            catch (Exception ex)
            {
                log($"전환 화면 오류: {Failure.Say(ex)}");
                panels.Hide();
                closed.TrySetResult();
            }
        });
        return closed.Task;
    }

    StreamWindowWatch? _watch;
    /// <summary>Set while the launcher itself is ending the stream, or opening it again.</summary>
    volatile bool _expected;

    /// <summary>Follows the stream window of that program: the dark window under it, and the panels at once when
    /// it goes without the launcher having asked.</summary>
    public void Watch(int processId, string waiting, string done)
    {
        _expected = false;
        Prepare();
        _dispatcher?.BeginInvoke(() =>
        {
            try
            {
                _watch?.Dispose();
                _watch = new StreamWindowWatch(processId, (under, since, minimized) => Gone(under, since, minimized, waiting, done));
            }
            catch (Exception ex) { log($"원격 창을 따라가지 못함: {Failure.Say(ex)}"); }
        });
    }

    public void Expect() => _expected = true;

    async void Gone(bool under, TimeSpan since, bool minimized, string waiting, string done)
    {
        try
        {
            if (_expected || IsUp(TransitionKind.Connect))
            {
                _watch?.Clear();
                return;
            }
            if (!Transition.CoverWhenGone(under, since, minimized))
            {
                log($"해제 전환 (창이 사라짐): 덮지 않음 ({(minimized ? "창이 최소화되어 있었음" : $"{since.TotalMilliseconds:0} ms 뒤에야 알아챔")})");
                return;
            }
            var took = Stopwatch.StartNew();
            var watch = _watch;
            await Cover(TransitionKind.Disconnect, waiting, done, atOnce: true);
            log($"해제 전환 (창이 사라짐): {(under ? "아래 깔아 둔 창으로 가림, " : "")}알아챔 {since.TotalMilliseconds:0} ms, 덮임 {since.TotalMilliseconds + took.ElapsedMilliseconds:0} ms");
            // The panels say they are closed a little before the screen shows them: the dark window stays well
            // past that, and goes long before they open.
            await Task.Delay(500);
            watch?.Clear();
        }
        catch (Exception ex) { log($"전환 화면 오류: {Failure.Say(ex)}"); }
    }

    public void On(StreamMoment moment) => _current?.On(moment, _since.Elapsed);

    public void Lift() => _current?.Fail();

    /// <summary>Lets the window and its thread go. One that is still up leaves by itself first.</summary>
    public void Release()
    {
        Dispatcher? dispatcher;
        Panels? panels;
        lock (_gate)
        {
            (dispatcher, panels) = (_dispatcher, _panels);
            (_dispatcher, _panels) = (null, null);
        }
        dispatcher?.BeginInvoke(() =>
        {
            _watch?.Dispose();
            _watch = null;
            panels!.CloseWhenDone();
        });
    }

    /// <summary>The window itself. Everything in here runs on the screen's own thread.</summary>
    sealed class Panels
    {
        readonly Action<string> _log;
        readonly Window _window;
        readonly Rectangle _top, _bottom, _line;
        readonly Ellipse _far;
        readonly StackPanel _middle;
        readonly TextBlock _label, _note;
        readonly Grid _root;
        readonly TranslateTransform _down = new(), _up = new();
        readonly ScaleTransform _grow = new(0, 1);
        readonly Brush _light = Brush(0xE6, 0xE6, 0xE6), _ok = Brush(0x8C, 0xC7, 0xA5), _dim = Brush(0x6F, 0x6F, 0x6F);
        readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(30) };
        readonly DispatcherTimer _last = new();
        Transition? _transition;
        Stopwatch _since = new();
        string _done = "";
        bool _moving, _lifting, _closeAfter;
        int _round;

        public Panels(Action<string> log)
        {
            _log = log;
            var fill = Brush(0x0E, 0x0E, 0x0E);
            _top = new Rectangle { Fill = fill, VerticalAlignment = VerticalAlignment.Top, RenderTransform = _down };
            _bottom = new Rectangle { Fill = fill, VerticalAlignment = VerticalAlignment.Bottom, RenderTransform = _up };
            _line = new Rectangle { Fill = _light, Height = 2, RenderTransform = _grow };
            var track = new Grid { Width = 250, Margin = new Thickness(14, 0, 14, 0) };
            track.Children.Add(new Rectangle { Fill = Brush(0x3A, 0x3A, 0x3A), Height = 2 });
            track.Children.Add(_line);
            _far = new Ellipse { Width = 9, Height = 9, Fill = _dim };
            var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            dots.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = _light });
            dots.Children.Add(track);
            dots.Children.Add(_far);
            _label = new TextBlock
            {
                Foreground = _light, FontSize = 20, FontWeight = FontWeights.Medium,
                FontFamily = new FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#Pretendard, Segoe UI, Malgun Gothic"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0),
            };
            _middle = new StackPanel { Width = 360, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            _middle.Children.Add(dots);
            _middle.Children.Add(_label);
            _note = new TextBlock
            {
                Foreground = _dim, FontSize = 13, FontFamily = new FontFamily("Segoe UI, Malgun Gothic"),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0),
            };
            _middle.Children.Add(_note);
            _root = new Grid();
            _root.Children.Add(_top);
            _root.Children.Add(_bottom);
            _root.Children.Add(_middle);
            _window = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowActivated = false, ShowInTaskbar = false, Topmost = true, Focusable = false, IsHitTestVisible = false,
                Width = 200, Height = 200, Title = "Remote Launcher transition", Content = _root,
            };
            _window.SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(_window).Handle;
                // Drawn by the processor: drawn by the graphics card, a window of all screens leaves well over 100 MB
                // behind it for as long as the launcher runs, and it was no smoother that way.
                if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target) target.RenderMode = RenderMode.SoftwareOnly;
                // click-through, never activated, not in Alt+Tab
                SetWindowLongPtr(handle, -20, GetWindowLongPtr(handle, -20) | 0x20 | 0x80 | 0x08000000);
            };
            new WindowInteropHelper(_window).EnsureHandle();
            _tick.Tick += (_, _) =>
            {
                if (_lifting || _transition?.Due(_since.Elapsed) is not { } reason) return;
                _lifting = true;
                _tick.Stop();
                Open(reason);
            };
            // Whatever else goes wrong, the window does not stay.
            _last.Tick += (_, _) => Hide();
        }

        public void Cover(Transition transition, Stopwatch since, string waiting, string done, string note, bool moving, bool atOnce,
            TaskCompletionSource closed)
        {
            var round = ++_round;
            _transition = transition;
            _since = since;
            _done = done;
            _moving = moving;
            _lifting = false;
            var connect = transition.Kind == TransitionKind.Connect;

            var handle = new WindowInteropHelper(_window).Handle;
            SetWindowPos(handle, -1, GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79), 0x0010);
            var scale = VisualTreeHelper.GetDpi(_window).DpiScaleX;
            var height = GetSystemMetrics(79) / scale / 2 + 1;
            _top.Height = _bottom.Height = height;
            // The words stand in the middle of the main screen, which is where Moonlight opens.
            _middle.Margin = new Thickness(
                (GetSystemMetrics(0) / 2.0 - GetSystemMetrics(76)) / scale - 180,
                (GetSystemMetrics(1) / 2.0 - GetSystemMetrics(77)) / scale - 30, 0, 0);

            _label.Text = waiting;
            _note.Text = note;
            _line.Fill = _light;
            _far.Fill = _dim;
            Set(_down, TranslateTransform.YProperty, moving && !atOnce ? -height : 0);
            Set(_up, TranslateTransform.YProperty, moving && !atOnce ? height : 0);
            Set(_middle, UIElement.OpacityProperty, moving && !atOnce ? 0 : 1);
            Set(_grow, ScaleTransform.ScaleXProperty, connect ? 0 : 1);
            _last.Interval = transition.Limit + TimeSpan.FromSeconds(2);
            _last.Start();
            var first = !atOnce && !connect;
            void Drawn(object? sender, EventArgs e)
            {
                CompositionTarget.Rendering -= Drawn;
                _log($"전환 화면 첫 프레임 (해제): {since.ElapsedMilliseconds} ms");
            }
            if (first) CompositionTarget.Rendering += Drawn;
            var closing = connect ? CloseMs : LeaveMs;
            _window.Show();
            if (moving)
            {
                if (!atOnce)
                {
                    Move(_down, TranslateTransform.YProperty, 0, closing);
                    Move(_up, TranslateTransform.YProperty, 0, closing);
                    Move(_middle, UIElement.OpacityProperty, 1, closing);
                }
                Move(_grow, ScaleTransform.ScaleXProperty, connect ? 0.82 : 0.1, connect ? 3100 : 1100);
            }
            _tick.Start();
            Report(round, moving && !atOnce ? closing : 0, closed);
        }

        /// <summary>Says "closed" once the closed panels have been drawn.</summary>
        async void Report(int round, int after, TaskCompletionSource closed)
        {
            try
            {
                if (after > 0) await Task.Delay(after);
                // two passes: the one that lays out the last step, and the one after it
                for (var i = 0; i < 2; i++) await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                if (round == _round) _ = DwmFlush();
            }
            catch (Exception ex) { _log($"전환 화면 오류: {Failure.Say(ex)}"); }
            finally { closed.TrySetResult(); }
        }

        async void Open(LiftReason reason)
        {
            var round = _round;
            var connect = _transition!.Kind == TransitionKind.Connect;
            try
            {
                _log($"전환 화면 걷음 ({(connect ? "연결" : "해제")}): {reason switch { LiftReason.Done => "정상", LiftReason.Failed => "실패·확인 필요", _ => "최대 시간" }}, {_since.Elapsed.TotalSeconds:0.0}초");
                if (reason != LiftReason.Done) { Hide(); return; }
                _label.Text = _done;
                if (connect) _line.Fill = _far.Fill = _ok;
                if (_moving) Move(_grow, ScaleTransform.ScaleXProperty, connect ? 1 : 0, 250);
                else Set(_grow, ScaleTransform.ScaleXProperty, connect ? 1 : 0);
                await Task.Delay(DoneMs);
                if (round != _round) return;
                // With Windows' animations off the words still change, then the panels are simply gone.
                if (!_moving) { Hide(); return; }
                Move(_down, TranslateTransform.YProperty, -_top.Height, OpenMs);
                Move(_up, TranslateTransform.YProperty, _bottom.Height, OpenMs);
                Move(_middle, UIElement.OpacityProperty, 0, 167);
                await Task.Delay(OpenMs);
                if (round == _round) Hide();
            }
            catch (Exception ex)
            {
                _log($"전환 화면 오류: {Failure.Say(ex)}");
                Hide();
            }
        }

        public void Hide()
        {
            _tick.Stop();
            _last.Stop();
            // Left empty, so that the next showing does not begin with the old picture.
            Set(_down, TranslateTransform.YProperty, -_top.Height - 1);
            Set(_up, TranslateTransform.YProperty, _bottom.Height + 1);
            Set(_middle, UIElement.OpacityProperty, 0);
            _window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                if (_tick.IsEnabled) return;   // covering again already
                _window.Hide();
                if (_closeAfter) Close();
            });
        }

        public void CloseWhenDone()
        {
            if (_window.IsVisible) _closeAfter = true;
            else Close();
        }

        void Close()
        {
            _window.Close();
            _window.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        }

        static void Set(IAnimatable on, DependencyProperty property, double value)
        {
            on.BeginAnimation(property, null);
            ((DependencyObject)on).SetValue(property, value);
        }

        static void Move(IAnimatable on, DependencyProperty property, double to, int ms) => on.BeginAnimation(property,
            new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    static SolidColorBrush Brush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
