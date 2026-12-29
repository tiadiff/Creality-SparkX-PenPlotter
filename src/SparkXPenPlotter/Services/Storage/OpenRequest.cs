namespace SparkXPenPlotter.Services;

/// <summary>A file chosen in Windows while the app is already open: the copy that has just been started leaves it to the first one.</summary>
public static class OpenRequest
{
    private sealed record Request(string Path, DateTime AskedAt);

    private static readonly TimeSpan Validity = TimeSpan.FromSeconds(30); // One nobody has taken must not come back another day
    private static readonly MemoryFile<Request> Memory = new("open.json");

    public static void Leave(string path) => Memory.Write(new Request(path, DateTime.UtcNow));

    /// <summary>Null when there is none.</summary>
    public static string? Take()
    {
        Request? request = Memory.Read();
        if (request == null) return null;

        Memory.Delete();
        return DateTime.UtcNow - request.AskedAt < Validity ? request.Path : null;
    }
}
