using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>The launcher's own question and message windows, in the same look as the main window.</summary>
public static class Dialogs
{
    /// <summary>Said before any of these windows is shown.</summary>
    public static event Action? Opening;

    public static Window Window(Window? owner, string title, UIElement content)
    {
        Opening?.Invoke();
        var window = new Window
        {
            Title = title, Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            MaxHeight = SystemParameters.WorkArea.Height,
            Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Dress(window);
        return window;
    }

    /// <summary>A Korean explanation inside one of these windows.</summary>
    public static TextBlock Sentence(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Text");
        return block;
    }

    /// <summary>Dark background, light text and a dark title bar.</summary>
    public static void Dress(Window window)
    {
        window.SetResourceReference(Control.BackgroundProperty, "Brush.Window");
        window.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        window.SetResourceReference(Control.FontFamilyProperty, "Font.Main");
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            var on = 1;
            _ = DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));   // immersive dark mode
            var caption = 0x151515;                                        // Windows 11; ignored before it
            _ = DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
        };
    }

    /// <summary>Like the Windows message box: closing the window is never taken for "yes".</summary>
    public static MessageBoxResult Show(Window? owner, string text, string title, MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.None, MessageBoxResult byDefault = MessageBoxResult.None)
    {
        var yesNo = button == MessageBoxButton.YesNo;
        var result = yesNo ? MessageBoxResult.No : MessageBoxResult.OK;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(20) };
        if (image == MessageBoxImage.Warning)
        {
            var mark = new System.Windows.Shapes.Path { StrokeThickness = 1.75, Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
            mark.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "Icon.Warn");
            mark.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Brush.Warn");
            panel.Children.Add(mark);
        }
        panel.Children.Add(Sentence(text));
        panel.Children.Add(buttons);
        var window = Window(owner, title, panel);

        void Add(Word word, MessageBoxResult value, bool cancel)
        {
            var answer = new Button { Content = word.Text, Margin = new Thickness(8, 4, 0, 0), MinWidth = 88, IsCancel = cancel, IsDefault = value == byDefault };
            answer.Click += (_, _) => { result = value; window.Close(); };
            buttons.Children.Add(answer);
            if (value == byDefault) window.Loaded += (_, _) => answer.Focus();
        }

        if (yesNo)
        {
            Add(L.Yes, MessageBoxResult.Yes, cancel: false);
            Add(L.No, MessageBoxResult.No, cancel: true);
        }
        else Add(L.Ok, MessageBoxResult.OK, cancel: true);
        window.ShowDialog();
        return result;
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
