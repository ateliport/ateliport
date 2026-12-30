namespace RemoteLauncher.Core;

public static class StopCheck
{
    /// <summary>Asks for a stop and then waits until the thing is really gone. False when it is still there
    /// after the limit: a request that was accepted is not a program that has ended.</summary>
    public static bool StopAndWait(Action stop, Func<bool> alive, TimeSpan limit)
    {
        stop();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (alive())
        {
            if (waited.Elapsed >= limit) return false;
            Thread.Sleep(100);
        }
        return true;
    }
}
