using System.Windows;
using System.Windows.Controls;

namespace RemoteLauncher.App;

/// <summary>A setting's row: its words on the left and its choice on the right, and in a narrow window the choice
/// under the words, so that they are not squeezed to a few letters a line. The choice is the first child.</summary>
public sealed class RowPanel : System.Windows.Controls.Panel
{
    const double LeastWords = 210;
    bool _under;

    protected override System.Windows.Size MeasureOverride(System.Windows.Size room)
    {
        if (InternalChildren.Count != 2) return default;
        var (choice, words) = (InternalChildren[0], InternalChildren[1]);
        choice.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        _under = room.Width - choice.DesiredSize.Width < LeastWords;
        words.Measure(new(_under ? room.Width : room.Width - choice.DesiredSize.Width, double.PositiveInfinity));
        var width = double.IsInfinity(room.Width) ? words.DesiredSize.Width + choice.DesiredSize.Width : room.Width;
        return new(width, _under ? words.DesiredSize.Height + choice.DesiredSize.Height
            : Math.Max(words.DesiredSize.Height, choice.DesiredSize.Height));
    }

    protected override System.Windows.Size ArrangeOverride(System.Windows.Size size)
    {
        if (InternalChildren.Count != 2) return size;
        var (choice, words) = (InternalChildren[0], InternalChildren[1]);
        var wanted = choice.DesiredSize;
        if (_under)
        {
            words.Arrange(new(0, 0, size.Width, words.DesiredSize.Height));
            // The margin that keeps it off the words at the side is not wanted on the left here.
            var margin = choice is FrameworkElement e ? e.Margin : default;
            choice.Arrange(new(-margin.Left, words.DesiredSize.Height, Math.Min(wanted.Width, size.Width + margin.Left), wanted.Height));
        }
        else
        {
            words.Arrange(new(0, 0, Math.Max(0, size.Width - wanted.Width), size.Height));
            choice.Arrange(new(size.Width - wanted.Width, 0, wanted.Width, size.Height));
        }
        return size;
    }
}
