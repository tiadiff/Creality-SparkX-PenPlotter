using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>What is on the sheet of a printer, to find it again after the app has been closed.</summary>
/// <param name="MountedPen">The color of the pen on the printer. Null when it is not known.</param>
public sealed record SavedSheet(string PrinterAddress, string? MountedPen, IReadOnlyList<PaperDrawing> Drawings)
{
    /// <summary>
    /// Something still has to be done on this sheet, or after it: a drawing in progress or left half way, the colors that are
    /// missing, the next texts of a series. A finished one is only to be taken away.
    /// </summary>
    public bool IsInUse => Drawings.Any(paper =>
        paper.Run is { IsActive: true } || paper.IsInterrupted
        || (paper.HasInk && (paper.Pen != null || paper.Placement.Text is { IsSeries: true })));
}

/// <summary>
/// Remembers the sheet in use on the disk. The lines are written only when a drawing begins or ends, and while it is made
/// only how far it has got. To be used from a single thread, except for <see cref="Load"/>.
/// </summary>
public static class SheetStore
{
    private static readonly MemoryFile<SheetContent> Sheet = new("sheet.json");
    private static readonly MemoryFile<PlotRunRecord> Progress = new("progress.json");

    /// <param name="Points">X and Y of the first point, then those of the second one and so on.</param>
    private sealed record SavedLine(int Color, double[] Points)
    {
        public static SavedLine From(VectorPath line) => new(line.Color, line.SelectMany(point => new[] { point.X, point.Y }).ToArray());

        public VectorPath ToPath() => new(Points.Chunk(2).Select(point => new Point2D(point[0], point[1]))) { Color = Color };
    }

    /// <param name="Bounds">The rectangle that decides the sizes of the drawing.</param>
    /// <param name="FileSize">Bytes of the file sent to the printer.</param>
    private sealed record SavedDrawing(
        string Name, PenColor? Pen, SheetPlacement Placement, PlotterSettings Settings, MotionLimits Motion, PlotPosition From,
        SavedLine[] Strokes, SavedLine[] Others, SavedLine Bounds, double Scale, int FileSize, PlotRunRecord Run);

    private sealed record SheetContent(string PrinterAddress, string? MountedPen, SavedDrawing[] Drawings);

    /// <summary>Writes everything, without making the window wait: the lines of a photograph are many.</summary>
    public static void Save(SavedSheet sheet)
    {
        if (!sheet.IsInUse)
        {
            DiskQueue.Add(() =>
            {
                Sheet.Delete();
                Progress.Delete();
            });
            return;
        }

        // In the meantime the drawings go on: how far they have got is read now
        var drawings = sheet.Drawings.Where(paper => paper.Run != null).Select(paper => (Paper: paper, paper.Run!.Record)).ToList();
        DiskQueue.Add(() =>
        {
            Sheet.Write(new SheetContent(
                sheet.PrinterAddress, sheet.MountedPen, drawings.Select(drawing => Pack(drawing.Paper, drawing.Record)).ToArray()));
            Progress.Delete();
        });
    }

    /// <summary>Writes how far a drawing already saved has got.</summary>
    public static void SaveProgress(PlotRunRecord progress) => DiskQueue.Add(() => Progress.Write(progress));

    /// <summary>Null when there is nothing to go on with.</summary>
    public static SavedSheet? Load()
    {
        try
        {
            if (Sheet.Read() is not SheetContent content) return null;

            PlotRunRecord? progress = Progress.Read();
            return new SavedSheet(
                content.PrinterAddress, content.MountedPen, content.Drawings.Select(saved => Unpack(saved, progress)).ToList());
        }
        catch (Exception)
        {
            return null; // Written by another version or changed by hand: anything can be missing
        }
    }

    private static SavedDrawing Pack(PaperDrawing paper, PlotRunRecord record)
    {
        PlotDrawing drawing = paper.Drawing;
        PlotJob job = paper.Run!.Job;
        return new SavedDrawing(
            paper.Name, paper.Pen, paper.Placement, paper.Settings, job.Motion, job.From,
            drawing.Strokes.Select(SavedLine.From).ToArray(), drawing.Others.Select(SavedLine.From).ToArray(),
            SavedLine.From(drawing.GetFrame().Strokes[0]), drawing.Scale, job.GCode.Length, record);
    }

    /// <summary>The file sent to the printer is written again: with it the positions told by the printer can be understood.</summary>
    private static PaperDrawing Unpack(SavedDrawing saved, PlotRunRecord? progress)
    {
        // The other things that can be missing are noticed when they are used below
        if (saved is not { Name: not null, Placement: { Options: not null, Sizes: not null } })
        {
            throw new InvalidOperationException("The file is not complete.");
        }

        var drawing = new PlotDrawing(
            saved.Strokes.Select(line => line.ToPath()).ToList(), saved.Scale,
            saved.Others.Select(line => line.ToPath()).ToList(), new[] { saved.Bounds.ToPath() });
        PlotJob job = GCodeGenerator.Generate(drawing, saved.Settings, saved.Motion, from: saved.From);

        // Another version of the app writes other lines: going on from the wrong point would ruin the sheet
        if (job.GCode.Length != saved.FileSize) throw new InvalidOperationException("The file is not the one sent to the printer.");

        bool isProgressNewer = progress != null && progress.StartedAt == saved.Run.StartedAt && progress.SeenAt > saved.Run.SeenAt;
        return new PaperDrawing(saved.Name, drawing, saved.Settings, saved.Pen, saved.Placement)
        {
            Run = new PlotRun(job, isProgressNewer ? progress! : saved.Run),
            From = saved.From
        };
    }
}
