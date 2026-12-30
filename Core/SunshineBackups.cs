using System.Text.RegularExpressions;

namespace RemoteLauncher.Core;

/// <summary>Which of the launcher's copies of sunshine.conf have had their time.</summary>
public static partial class SunshineBackups
{
    /// <summary>Kept of each kind, besides the first copy ever made.</summary>
    public const int Keep = 5;

    [GeneratedRegex(@"^sunshine\.conf\.launcher-(?<kind>bak|used|before-undo)-(?<when>\d{8}-\d{6}-\d{3})$")]
    private static partial Regex Copy();

    /// <summary>The names to delete. Only files named exactly as the launcher names them are ever picked, and never
    /// the oldest one: that is the configuration as it was before the launcher touched it.</summary>
    public static IReadOnlyList<string> ToRemove(IEnumerable<string> names)
    {
        var copies = names.Select(name => (Name: name, Match: Copy().Match(name))).Where(c => c.Match.Success)
            .OrderBy(c => c.Match.Groups["when"].Value, StringComparer.Ordinal).ToList();
        return copies.Skip(1).GroupBy(c => c.Match.Groups["kind"].Value)
            .SelectMany(kind => kind.Reverse().Skip(Keep)).Select(c => c.Name).ToList();
    }
}
