namespace SparkXPenPlotter.Models;

public enum PlotJobKind
{
    Drawing,
    DryRun, // The whole drawing without touching the paper
    Outline // Only the rectangle around the drawing, without touching the paper
}

/// <summary>A line of the file that moves the printer. After the last one there is the end of the job.</summary>
/// <param name="FilePosition">Byte the line starts from.</param>
/// <param name="Seconds">Estimated time from the start of the job to this line.</param>
/// <param name="Position">What the pen has already drawn when it gets to this line.</param>
/// <param name="Tip">Where the pen is when it gets to this line.</param>
/// <param name="Z">Height of the pen when it gets to this line.</param>
public readonly record struct PlotMove(long FilePosition, double Seconds, PlotPosition Position, Point2D Tip, double Z);

/// <summary>A G-code file ready to be sent, with what is needed to follow it while the printer executes it.</summary>
public sealed class PlotJob
{
    private readonly IReadOnlyList<PlotMove> _moves;

    public PlotJobKind Kind { get; }
    public PlotDrawing Drawing { get; }
    public string GCode { get; }
    public double Seconds { get; } // Estimated duration

    // What the file has been written with, besides the drawing and its settings: with them it can be written again
    public PlotPosition From { get; init; } // Where it begins, when it goes on with an interrupted drawing
    public MotionLimits Motion { get; init; } = new();

    /// <summary>What the short lifts save in this job or, when they are not used, what they would.</summary>
    public double ShortLiftSeconds { get; init; }

    public string FileName => GetFileName(Kind);

    public PlotJob(PlotJobKind kind, PlotDrawing drawing, string gcode, double seconds, IReadOnlyList<PlotMove> moves)
    {
        Kind = kind;
        Drawing = drawing;
        GCode = gcode;
        Seconds = seconds;
        _moves = moves;
    }

    private static string GetFileName(PlotJobKind kind) => kind switch
    {
        PlotJobKind.DryRun => "plotter_dryrun.gcode",
        PlotJobKind.Outline => "plotter_outline.gcode",
        _ => "plotter_draw.gcode"
    };

    /// <summary>What a file on the printer is, if this app has sent it: even before being closed and opened again.</summary>
    public static PlotJobKind? FindKind(string filename)
    {
        foreach (PlotJobKind kind in Enum.GetValues<PlotJobKind>())
        {
            if (GetFileName(kind) == filename) return kind;
        }
        return null;
    }

    public static bool IsPlotFile(string filename) => FindKind(filename) != null;

    /// <summary>When the line the printer is executing begins and ends.</summary>
    public (double Start, double End) SecondsAt(long filePosition)
    {
        int index = FindLast(move => move.FilePosition <= filePosition);
        return (_moves[index].Seconds, index + 1 < _moves.Count ? _moves[index + 1].Seconds : Seconds);
    }

    public PlotPosition PositionAt(double seconds) => _moves[FindLast(move => move.Seconds <= seconds)].Position;

    /// <summary>When the pen begins to draw from a point.</summary>
    public double SecondsAt(PlotPosition position)
    {
        int index = FindLast(move => move.Position.Stroke < position.Stroke ||
            (move.Position.Stroke == position.Stroke && move.Position.Point <= position.Point));

        // A long line is made of more than one move
        while (index > 0 && _moves[index - 1].Position == _moves[index].Position && _moves[index - 1].Z == _moves[index].Z) index--;
        return _moves[index].Seconds;
    }

    /// <summary>What the pen has drawn and where it is at a moment of the job, also half way through a line.</summary>
    public PlotMove PenAt(double seconds)
    {
        int index = FindLast(move => move.Seconds <= seconds);
        PlotMove start = _moves[index];
        if (index + 1 == _moves.Count) return start;

        PlotMove end = _moves[index + 1];
        double done = Math.Clamp((seconds - start.Seconds) / (end.Seconds - start.Seconds), 0, 1);
        return start with
        {
            Seconds = seconds,
            Tip = start.Tip.Towards(end.Tip, done),
            Z = start.Z + (end.Z - start.Z) * done
        };
    }

    /// <summary>Index of the last move that satisfies the condition: those after it do not. The first one if none does.</summary>
    private int FindLast(Func<PlotMove, bool> condition)
    {
        int first = 0;
        int last = _moves.Count - 1;
        while (first < last)
        {
            int middle = (first + last + 1) / 2;
            if (condition(_moves[middle])) first = middle;
            else last = middle - 1;
        }
        return first;
    }
}
