namespace RemoteLauncher.Core;

/// <summary>Where the other programs are expected to be.</summary>
public sealed record KnownPaths(string TailscaleExe, string MoonlightExe, string SunshineConfig)
{
    /// <summary>Next to the config file, which is where Sunshine writes it by default.</summary>
    public string SunshineLog => Path.Combine(Path.GetDirectoryName(SunshineConfig) ?? "", "sunshine.log");

    /// <summary>usbip-win2 on the desktop and usbipd-win on the laptop, where their installers put them.</summary>
    public string UsbipExe { get; init; } = "usbip.exe";
    public string UsbipdExe { get; init; } = "usbipd.exe";

    /// <summary>What the usbip setup changed, under Program Files so that only administrators can change it.</summary>
    public string UsbipFolder { get; init; } = "usbip-setup";

    public static KnownPaths Default()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new KnownPaths(
            Path.Combine(programFiles, "Tailscale", "tailscale.exe"),
            Path.Combine(programFiles, "Moonlight Game Streaming", "Moonlight.exe"),
            Path.Combine(programFiles, "Sunshine", "config", "sunshine.conf"))
        {
            UsbipExe = Path.Combine(programFiles, "USBip", "usbip.exe"), UsbipdExe = Path.Combine(programFiles, "usbipd-win", "usbipd.exe"),
            UsbipFolder = Path.Combine(programFiles, "RemoteLauncher", "Usbip"),
        };
    }
}
