namespace SparkXPenPlotter.Services;

/// <summary>
/// Writes on the disk one thing after the other, in the order they have been asked for, without making the window wait. A busy
/// disk can take a second, and in the meantime whoever looks at the printer must be able to stop it.
/// </summary>
public static class DiskQueue
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(5);
    private static readonly object Lock = new();

    private static Task _writing = Task.CompletedTask;

    public static void Add(Action write)
    {
        lock (Lock) _writing = _writing.ContinueWith(_ => Run(write), TaskScheduler.Default);
    }

    /// <summary>Waits for everything asked for so far: the app is about to end, or what has been written is read again.</summary>
    public static void Finish() => _writing.Wait(LongestWait);

    private static void Run(Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex) // Only this is not remembered: what comes after it has to be written all the same
        {
            ErrorLog.Add(ex);
        }
    }
}
