using System.IO;

namespace SparkXPenPlotter.Services;

/// <summary>
/// The errors nobody expected, written next to the settings. The message on the screen is closed and forgotten: whoever has
/// to find the cause needs the date, the version and where it happened.
/// </summary>
public static class ErrorLog
{
    private const int MostText = 200_000; // Characters: beyond these the oldest errors are lost

    private static readonly object Lock = new();
    private static string? _last;

    public static string Path => System.IO.Path.Combine(DataFolder.Path, "errors.log");

    public static void Add(Exception error)
    {
        lock (Lock) // They can also come from outside the window
        {
            string details = error.ToString();
            if (details == _last) return; // One that comes back every second would fill the file

            _last = details;
            Version? version = typeof(ErrorLog).Assembly.GetName().Version;
            string entry = $"""
                {DateTime.Now:yyyy-MM-dd HH:mm:ss}  versione {version?.ToString(3)}, {Environment.OSVersion.VersionString}
                {details}


                """;
            try
            {
                Directory.CreateDirectory(DataFolder.Path);
                string text = (File.Exists(Path) ? File.ReadAllText(Path) : "") + entry;
                File.WriteAllText(Path, text.Length <= MostText ? text : text[^MostText..]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only the details are lost: the error itself is shown to the user
            }
        }
    }
}
