using Microsoft.Win32;
using RemoteLauncher.Core;

namespace RemoteLauncher.App;

/// <summary>The current user's own sign-in entry. No administrator rights; the registry is the setting.
/// The uninstaller removes it.</summary>
static class StartWithWindows
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Value = "RemoteLauncher";

    static string Command => Tray.StartCommand(Environment.ProcessPath!);

    public static bool IsOn
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Key);
                return string.Equals(key?.GetValue(Value) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
        }
    }

    public static void Set(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        if (on) key.SetValue(Value, Command);
        else key.DeleteValue(Value, throwOnMissingValue: false);
    }
}
