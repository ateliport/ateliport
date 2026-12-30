using System.Reflection;

namespace RemoteLauncher.Core;

/// <summary>Where the launcher keeps its settings and records. Only the launcher itself gets the real folders: a
/// test or a tool that has not named a folder of its own is stopped before it can write over the user's.</summary>
public static class DataFolder
{
    static string? _instead;

    /// <summary>For tests and tools, before anything else.</summary>
    public static void UseInstead(string folder) => _instead = folder;

    /// <summary>Nothing for the real launcher. With a folder of its own a test also has a name of its own for
    /// "only one launcher", so that it never speaks to the one the user has open.</summary>
    public static string Mark => _instead is null ? ""
        : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_instead)))[..12];

    /// <summary>settings.json, changes.json, activity.log and the like.</summary>
    public static string Settings => Under(Environment.SpecialFolder.ApplicationData, "settings");
    /// <summary>Downloaded and copied programs.</summary>
    public static string Local => Under(Environment.SpecialFolder.LocalApplicationData, "local");

    static string Under(Environment.SpecialFolder real, string name) =>
        Find(real, name, _instead, Assembly.GetEntryAssembly()?.GetName().Name);

    public static string Find(Environment.SpecialFolder real, string name, string? instead, string? program) =>
        instead is not null ? Path.Combine(instead, name)
        : program == "RemoteLauncher" ? Path.Combine(Environment.GetFolderPath(real), "RemoteLauncher")
        : throw new InvalidOperationException($"{program ?? "?"} is not the launcher: call DataFolder.UseInstead with a temporary folder first.");
}
