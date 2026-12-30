using RemoteLauncher.Core;

namespace RemoteLauncher.Adapters;

public sealed class WindowsHostChanges : IHostChanges
{
    public Task<CommandResult> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct = default) =>
        new WindowsProbe().RunAsync(exe, args, ct);
}
