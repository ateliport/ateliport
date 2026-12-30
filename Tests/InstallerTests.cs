using System.Text.RegularExpressions;

namespace RemoteLauncher.Tests;

/// <summary>Things the installer script and the app have to agree on.</summary>
public class InstallerTests
{
    static string Read(params string[] path)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "RemoteLauncher.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        return File.ReadAllText(Path.Combine([folder.FullName, .. path]));
    }

    [Fact]
    public void The_installer_waits_for_the_same_mutex_and_has_the_same_version()
    {
        var script = Read("installer", "RemoteLauncher.iss");

        var app = Read("App", "App.xaml.cs");
        Assert.Contains(@"RunningMutex = 'Local\RemoteLauncher';", script);
        Assert.Contains(@"@""Local\RemoteLauncher""", app);
        Assert.Contains(@"'Local\RemoteLauncher.Quit'", script);
        Assert.Contains(@"@""Local\RemoteLauncher.Quit""", app);
        // Asked to quit, never ended: a session would leave the tablet shared.
        Assert.DoesNotContain("taskkill", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TerminateProcess", script);
        // The name people see may change; where things are kept may not, so that upgrades keep them.
        Assert.Contains(@"DefaultDirName={autopf}\RemoteLauncher", script);
        Assert.Contains("AppId={{6F3A2C71-9B4E-4D8A-A1C6-2E5B7D90F413}", script);
        Assert.Contains("\"ProductName\")", script);
        Assert.Contains(@"#define FirstName ""원격 런처""", script);
        Assert.Contains(@"#define SecondName ""Farline""", script);
        Assert.Contains(@"Type: files; Name: ""{autoprograms}\{#FirstName}.lnk""", script);
        Assert.Contains(@"Type: files; Name: ""{autoprograms}\{#SecondName}.lnk""", script);
        // "Start with Windows" does not outlive the program.
        Assert.Contains("RemoveSignInEntry('RemoteLauncher');", script);
        // Undoing first is offered, by the argument the launcher knows; with nobody to choose, removal goes on.
        Assert.Contains($"'{RemoteLauncher.Core.Tray.UndoArgument}', '', SW_SHOWNORMAL, ewWaitUntilTerminated", script);
        Assert.Contains("MB_YESNOCANCEL or MB_DEFBUTTON3, IDNO)", script);
        // The licences of what is inside go with the program, and are made anew with each build.
        Assert.Contains(@"Source: ""..\publish\THIRD-PARTY-NOTICES.txt""; DestDir: ""{app}""", script);
        Assert.Contains("make-notices.ps1", Read("installer", "build.ps1"));
        Assert.Contains("Value = \"RemoteLauncher\";", Read("App", "StartWithWindows.cs"));
        // One place sets the version; the script reads it from the built program.
        var version = Regex.Match(Read("Directory.Build.props"), "<Version>(.+)</Version>").Groups[1].Value;
        Assert.NotEqual("", version);
        Assert.Contains("#define AppVersion GetStringFileInfo(", script);
        Assert.DoesNotContain("<Version>", Read("App", "App.csproj"));
        // Kept programs are never deleted: the settings folder is the only thing the script removes.
        // Folders: only settings are removed whole. Files: only the launcher's protected copy and its settings.
        Assert.Equal("DelTree(State", Assert.Single(Regex.Matches(script, @"\bDelTree\(\w+")).Value);
        Assert.All(Regex.Matches(script, @"\bDeleteFile\(.*").Select(m => m.Value.Trim()),
            call => Assert.StartsWith("DeleteFile(Folder + ", call));
        Assert.DoesNotContain("[UninstallDelete]", script);
        // Exactly the two installers the launcher downloads.
        foreach (var component in new[] { RemoteLauncher.Core.UsbComponents.Usbipd, RemoteLauncher.Core.UsbComponents.UsbipWin2 })
            Assert.Contains($@"DeleteFile(Folder + '\{Path.GetFileName(component.X64.Url.LocalPath)}');", script);
        // A task that runs as administrator is stopped, deleted and checked for; a 32-bit uninstaller sees
        // the real task folder only through sysnative.
        Assert.Contains("{sysnative}\\Tasks\\RemoteLauncher VirtualHere *", script);
        Assert.Contains("TaskCommand('End'", script);
        Assert.Contains("TaskCommand('Delete'", script);
        Assert.Contains("Result := RemoveTasks;", script);
        // Firewall entries are picked by the exact program path, never by name or wildcard.
        Assert.Contains("Where-Object { $_.Program -in @(", script);
        Assert.DoesNotContain("name=all", script);
        Assert.DoesNotContain("-DisplayName", script);
    }
}
