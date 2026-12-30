namespace RemoteLauncher.Core;

public enum TrayItem { Open, Connect, Disconnect, Cancel, TabletOn, TabletOff, Quit }

/// <summary>What the tray offers and what closing the window does.</summary>
public static class Tray
{
    /// <summary>The argument of a start that shows no window.</summary>
    public const string Argument = "--tray";
    /// <summary>Given by the uninstaller: open, offer "Undo all", and quit when the window is closed.</summary>
    public const string UndoArgument = "--undo";

    /// <summary>True when the window's close button only hides the window. A quit that was asked for, and
    /// Windows shutting down, are never turned into that.</summary>
    public static bool StaysInTray(bool keepInTray, bool quitting, bool windowsEnding) =>
        keepInTray && !quitting && !windowsEnding;

    /// <param name="starting">A session is on but there is no stream to disconnect yet.</param>
    public static IReadOnlyList<TrayItem> Menu(Role? role, bool inSession, bool starting, bool canConnect, bool tabletOn)
    {
        var items = new List<TrayItem> { TrayItem.Open };
        if (role == Role.Client)
        {
            if (inSession) items.Add(starting ? TrayItem.Cancel : TrayItem.Disconnect);
            else if (canConnect) items.Add(TrayItem.Connect);
            items.Add(tabletOn ? TrayItem.TabletOff : TrayItem.TabletOn);
        }
        items.Add(TrayItem.Quit);
        return items;
    }

    /// <summary>What Windows is given to run at sign-in.</summary>
    public static string StartCommand(string program) => $"\"{program}\" {Argument}";
}
