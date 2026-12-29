using System.IO;

namespace SparkXPenPlotter.Services;

/// <summary>Where the app keeps what it has to remember. The tests use a folder of their own, never the one of the user.</summary>
public static class DataFolder
{
    public static string Path { get; set; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SparkXPenPlotter");
}
