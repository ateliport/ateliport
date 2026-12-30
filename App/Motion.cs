using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RemoteLauncher.App;

/// <summary>Small movements that answer a click. All of them are off when Windows' own animations are off.</summary>
public static class Motion
{
    public const int PressMs = 83;
    public const int ChoiceMs = 167;
    public const int PageMs = 250;

    static bool Moving => SystemParameters.ClientAreaAnimation;

    /// <summary>Starts fast and settles: cubic-bezier(0, 0, 0, 1).</summary>
    static void Play(IAnimatable on, DependencyProperty property, double from, double to, int ms)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), new KeySpline(0, 0, 0, 1)));
        on.BeginAnimation(property, animation);
    }

    public static readonly DependencyProperty PressProperty = DependencyProperty.RegisterAttached(
        "Press", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, e) =>
        {
            if (d is not UIElement element || e.NewValue is not true) return;
            element.PreviewMouseLeftButtonDown += (s, _) => Scale((UIElement)s, 0.98);
            element.PreviewMouseLeftButtonUp += (s, _) => Scale((UIElement)s, 1);
            element.MouseLeave += (s, _) => Scale((UIElement)s, 1);
        }));

    public static void SetPress(DependencyObject d, bool value) => d.SetValue(PressProperty, value);
    public static bool GetPress(DependencyObject d) => (bool)d.GetValue(PressProperty);

    static void Scale(UIElement element, double to)
    {
        if (!Moving) return;
        if (element.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            element.RenderTransform = scale = new ScaleTransform(1, 1);
            element.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        var from = scale.ScaleX;
        scale.ScaleX = scale.ScaleY = to;
        if (from == to) return;
        Play(scale, ScaleTransform.ScaleXProperty, from, to, PressMs);
        Play(scale, ScaleTransform.ScaleYProperty, from, to, PressMs);
    }

    /// <summary>The thumb of a switch.</summary>
    public static readonly DependencyProperty SlideToProperty = DependencyProperty.RegisterAttached(
        "SlideTo", typeof(bool?), typeof(Motion), new PropertyMetadata(null, (d, e) =>
        {
            if (d is not FrameworkElement thumb) return;
            var to = e.NewValue is true ? 24d : 0d;
            if (thumb.RenderTransform is not TranslateTransform move || move.IsFrozen) thumb.RenderTransform = move = new TranslateTransform();
            var from = move.X;
            move.X = to;
            if (Moving && thumb.IsLoaded && from != to) Play(move, TranslateTransform.XProperty, from, to, ChoiceMs);
        }));

    public static void SetSlideTo(DependencyObject d, bool? value) => d.SetValue(SlideToProperty, value);
    public static bool? GetSlideTo(DependencyObject d) => (bool?)d.GetValue(SlideToProperty);

    /// <summary>The mark behind the chosen half of a choice.</summary>
    public static readonly DependencyProperty FadeToProperty = DependencyProperty.RegisterAttached(
        "FadeTo", typeof(bool?), typeof(Motion), new PropertyMetadata(null, (d, e) =>
        {
            if (d is not FrameworkElement mark) return;
            var to = e.NewValue is true ? 1d : 0d;
            var from = mark.Opacity;
            mark.Opacity = to;
            if (Moving && mark.IsLoaded && from != to) Play(mark, UIElement.OpacityProperty, from, to, ChoiceMs);
        }));

    public static void SetFadeTo(DependencyObject d, bool? value) => d.SetValue(FadeToProperty, value);
    public static bool? GetFadeTo(DependencyObject d) => (bool?)d.GetValue(FadeToProperty);

    /// <summary>A page that has just been shown rises a little into place.</summary>
    /// <summary>Rows that open under a choice: they unroll from the top.</summary>
    public static void Unfold(FrameworkElement panel)
    {
        if (!Moving) return;
        var grow = new ScaleTransform(1, 1);
        panel.LayoutTransform = grow;
        var time = TimeSpan.FromMilliseconds(200);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0, 1, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        panel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, time) { FillBehavior = FillBehavior.Stop });
    }

    public static void Enter(FrameworkElement page)
    {
        if (!Moving) return;
        var rise = new TranslateTransform();
        page.RenderTransform = rise;
        Play(page, UIElement.OpacityProperty, 0, 1, PageMs);
        Play(rise, TranslateTransform.YProperty, 8, 0, PageMs);
    }
}
