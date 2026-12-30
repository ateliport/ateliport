namespace RemoteLauncher.Core;

public static class Quiet
{
    /// <summary>Waits until <paramref name="state"/> has not changed for <paramref name="still"/>, so that a
    /// helper is not started while devices or the USB server are changing. Gives up waiting after the limit.</summary>
    public static async Task WaitAsync(
        Func<string> state, TimeSpan still, TimeSpan poll, TimeSpan limit, CancellationToken ct = default)
    {
        var all = System.Diagnostics.Stopwatch.StartNew();
        var same = System.Diagnostics.Stopwatch.StartNew();
        var last = state();
        while (same.Elapsed < still && all.Elapsed < limit)
        {
            await Task.Delay(poll, ct);
            var now = state();
            if (now == last) continue;
            last = now;
            same.Restart();
        }
    }
}
