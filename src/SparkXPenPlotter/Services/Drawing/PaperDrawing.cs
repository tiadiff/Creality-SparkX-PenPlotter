using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>What decides where the lines are on the sheet: the colors with the same placement make a single drawing.</summary>
/// <param name="Path">The file they come from. Null for a text.</param>
/// <param name="FileTime">When that file was saved: another version of it can have other lines.</param>
/// <param name="Options">Only size, rotation and position: the others do not move the lines.</param>
/// <param name="Sizes">Only those of the bed and of the sheet.</param>
public sealed record SheetPlacement(string? Path, DateTime? FileTime, DrawingText? Text, DrawingOptions Options, PlotterSettings Sizes);

/// <summary>A drawing for the paper, or already on it: if it has been interrupted, this is what can be resumed.</summary>
/// <param name="Pen">The color of its lines. Null when it is made with a single pen.</param>
public sealed record PaperDrawing(string Name, PlotDrawing Drawing, PlotterSettings Settings, PenColor? Pen, SheetPlacement Placement)
{
    public PlotRun? Run { get; init; } // Null before it is started

    /// <summary>Where the pen begins. What comes before is already on the sheet, or the user does not want it.</summary>
    public PlotPosition From { get; init; }

    public bool IsCompleted => Run?.State == PlotRunState.Completed;
    public bool IsInterrupted => Run?.ResumeFrom != null; // It can be resumed
    public bool HasInk => IsCompleted || IsInterrupted;
}
