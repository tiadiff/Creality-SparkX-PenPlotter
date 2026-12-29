using SparkXPenPlotter.Models;
using SparkXPenPlotter.Themes;

namespace SparkXPenPlotter.Services;

/// <summary>Position of the window on the screen.</summary>
public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool IsMaximized);

/// <summary>What the app remembers from one use to the next.</summary>
public sealed record Preferences
{
    public string PrinterAddress { get; init; } = "192.168.78.50";
    public PlotterSettings Settings { get; init; } = new();
    public DrawingOptions Options { get; init; } = new();
    public string? LastFile { get; init; } // Null when what was drawn was the text
    public IReadOnlyList<string> RecentFiles { get; init; } = Array.Empty<string>(); // The last one opened at the beginning
    public DrawingText Text { get; init; } = new();
    public TouchPoint TouchPoint { get; init; }
    public PenContact? Contact { get; init; }
    public WindowPlacement? Window { get; init; }
    public ThemeChoice Theme { get; init; }

    /// <summary>The guided procedure is opened with the app, unless the user has left it for the rest of the window.</summary>
    public bool StartsWithWizard { get; init; } = true;

    /// <summary>The printer whose axes have been seen going well without a pen: the checks of the first time are not needed again.</summary>
    public string? KnownPrinter { get; init; }

    /// <summary>The pen is on leaves that bend: it can be pressed a little on the paper. Null until the user has said it.</summary>
    public bool? IsHolderElastic { get; init; }
}

public static class PreferencesStore
{
    private static readonly MemoryFile<Preferences> Memory = new("settings.json", isIndented: true);

    private static Preferences? _last; // Of those asked for while the disk is busy, the only one worth writing

    /// <summary>Without a file, or with a damaged one, the app starts as it does the first time.</summary>
    public static Preferences Load()
    {
        DiskQueue.Finish();
        var usual = new Preferences();
        if (Memory.Read() is not Preferences saved) return usual;

        // In a file changed by hand anything can be null
        return saved with
        {
            PrinterAddress = saved.PrinterAddress ?? usual.PrinterAddress,
            Settings = saved.Settings ?? usual.Settings,
            Options = saved.Options ?? usual.Options,
            RecentFiles = (saved.RecentFiles ?? usual.RecentFiles).Where(path => !string.IsNullOrWhiteSpace(path)).ToList(),
            Text = saved.Text?.Content == null ? usual.Text : saved.Text
        };
    }

    /// <summary>The disk is not waited for: see <see cref="DiskQueue"/>.</summary>
    public static void Save(Preferences preferences)
    {
        _last = preferences;
        DiskQueue.Add(() =>
        {
            if (ReferenceEquals(_last, preferences)) Memory.Write(preferences);
        });
    }

    /// <summary>The next time the app starts as it does the first one. Returns where the old file is now, null when there is none.</summary>
    public static string? SetAside()
    {
        DiskQueue.Finish();
        return Memory.SetAside();
    }
}
