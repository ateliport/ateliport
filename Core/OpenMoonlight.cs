namespace RemoteLauncher.Core;

public enum MoonlightWindow { None, Streaming, Idle, Unknown }

/// <summary>A Moonlight that is already open when a start is asked for.</summary>
public static class OpenMoonlight
{
    /// <summary>A stream window is named "host - Moonlight", the program's own window just "Moonlight".
    /// Anything else cannot be told apart, and the user is asked.</summary>
    public static MoonlightWindow Look(IReadOnlyList<IRunningProgram> programs)
    {
        if (programs.Count == 0) return MoonlightWindow.None;
        var titles = programs.Select(p => p.WindowTitle ?? "").ToList();
        if (titles.Any(t => t.EndsWith(" - Moonlight", StringComparison.Ordinal))) return MoonlightWindow.Streaming;
        return titles.All(t => t == "Moonlight") ? MoonlightWindow.Idle : MoonlightWindow.Unknown;
    }

    /// <summary>For the user's "close it" button: each window is asked to close, and what is still there
    /// after the wait is ended. A process without a window can be ended no other way. False when one survives.</summary>
    public static async Task<bool> CloseAsync(IReadOnlyList<IRunningProgram> programs, TimeSpan limit, CancellationToken ct = default)
    {
        var asked = false;
        foreach (var program in programs)
            if (!program.HasExited) asked |= program.CloseWindow();
        if (asked)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(limit);
            try
            {
                foreach (var program in programs) await program.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
        foreach (var program in programs)
            if (!program.HasExited) program.TryStop();
        return programs.All(p => p.HasExited);
    }

    /// <summary>A helper an earlier launcher left behind: "moonlight list/pair" without a window.</summary>
    public static bool IsLeftoverHelper(string commandLine, string? windowTitle)
    {
        if (!string.IsNullOrEmpty(windowTitle)) return false;
        var line = commandLine.Trim();
        var end = line.StartsWith('"') ? line.IndexOf('"', 1) + 1 : line.IndexOf(' ');
        if (end <= 0) return false;
        var first = line[end..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is "list" or "pair";
    }
}
