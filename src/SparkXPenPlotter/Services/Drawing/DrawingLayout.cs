using System.Windows;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>Places the lines to draw on the sheet, which the app always sees at the center of the bed.</summary>
public static class DrawingLayout
{
    public const int MaxCopies = 20; // In a row, and in a column
    private const int MaxPoints = 2_000_000; // Of all the copies
    private const double Tolerance = 0.05; // mm: the points are rounded
    private const double MarkLength = 5; // mm: of the lines that show where to cut the sheet

    /// <param name="minStroke">Strokes shorter than this on paper (mm) are left out; 0 keeps them all.</param>
    /// <param name="exactScale">The scale already found for these lines, in place of the one that depends on the size chosen.</param>
    /// <param name="isChosen">Tells which lines are drawn now. The others count for the place and the scale: with one pen after
    /// the other, all the lines end up where they would be with a single one.</param>
    /// <param name="shapes">Those that cover the lines before them or have to be filled. Only when no line is left out.</param>
    /// <param name="frame">What is placed on the sheet, with the lines where they are inside it. Without it, only what they take.</param>
    /// <param name="markColor">Of the pen that draws the marks to cut the sheet, when they are needed.</param>
    public static PlotDrawing Place(
        IEnumerable<VectorPath> lines, DrawingOptions options, PlotterSettings settings, double minStroke = 0,
        double? exactScale = null, Predicate<VectorPath>? isChosen = null, IReadOnlyList<Shape>? shapes = null, PlotDrawing? frame = null,
        int markColor = 0)
    {
        var source = new PlotDrawing(lines.Select(line => Rotate(line, options.QuarterTurns)).ToList());
        if (minStroke > 0 && !source.IsEmpty)
        {
            double fullScale = exactScale ?? GetScale(source, options, settings);
            source = new PlotDrawing(source.Strokes.Where(stroke => stroke.TotalLength * fullScale >= minStroke).ToList());
        }
        if (source.IsEmpty) return PlotDrawing.Empty;

        PlotDrawing box = frame == null ? source : new PlotDrawing(new[] { Rotate(frame.GetFrame().Strokes[0], options.QuarterTurns) });
        double scale = exactScale ?? GetScale(box, options, settings);
        double centerX = (box.MinX + box.MaxX) / 2;
        double centerY = (box.MinY + box.MaxY) / 2;
        Size taken = options.HasParts ? GetPart(options, settings) : new Size(box.Width * scale, box.Height * scale);
        var step = new Point2D(Math.Round(taken.Width + options.Gap, 2), Math.Round(taken.Height + options.Gap, 2));
        var spread = new Point2D((options.Columns - 1) * step.X, (options.Rows - 1) * step.Y); // From the first copy to the last one
        Point2D shift = KeepInside(options.Shift, box.Width * scale + spread.X, box.Height * scale + spread.Y, settings);

        // The first copy is the one on the left of the row at the back
        var target = new Point2D(settings.PaperCenter.X + shift.X - spread.X / 2, settings.PaperCenter.Y + shift.Y + spread.Y / 2);

        // In a file Y goes down, on the bed it goes towards the back
        List<VectorPath> PlaceAll(IEnumerable<VectorPath> strokes) => strokes.Select(stroke => new VectorPath(stroke.Select(pt => new Point2D(
            Math.Round(target.X + (pt.X - centerX) * scale, 2),
            Math.Round(target.Y - (pt.Y - centerY) * scale, 2))))
        {
            Color = stroke.Color
        }).ToList();
        List<VectorPath> placed = PlaceAll(source.Strokes);

        var first = new PlotDrawing(frame == null ? placed : PlaceAll(box.Strokes));
        VectorPath[] corners =
        {
            new() { Move(new Point2D(first.MinX, first.MaxY), default), Move(new Point2D(first.MaxX, first.MinY), new Point2D(spread.X, -spread.Y)) }
        };

        // A drawing larger than the sheet cannot be made: its shapes would only take a lot of time
        List<VectorPath> painted = shapes is { Count: > 0 } && FindSizeProblem(new PlotDrawing(corners), settings) == null
            ? ShapePainter.Paint(placed, shapes, options.Fill, options.TipWidth, target)
            : placed;

        ILookup<bool, VectorPath> divided = painted.ToLookup(line => isChosen == null || isChosen(line));
        List<VectorPath> strokes = Repeat(StrokeOptimizer.Optimize(divided[true]), options, step);
        List<VectorPath> others = Repeat(divided[false].ToList(), options, step);
        if (options is { HasParts: true, Gap: 0 })
        {
            List<VectorPath> marks = FindCuts(options, settings, markColor);
            if (isChosen == null || isChosen(marks[0])) strokes.AddRange(StrokeOptimizer.Optimize(marks));
            else others.AddRange(marks);
        }
        return new PlotDrawing(strokes, scale, others, corners);
    }

    #region Parts

    /// <summary>The size of each of the equal parts of the sheet (mm).</summary>
    public static Size GetPart(DrawingOptions options, PlotterSettings settings) => new(
        Math.Max(0, (settings.PaperWidth - (options.Columns - 1) * options.Gap) / options.Columns),
        Math.Max(0, (settings.PaperHeight - (options.Rows - 1) * options.Gap) / options.Rows));

    /// <summary>Where the parts are on the bed. None when the sheet is not divided.</summary>
    public static IReadOnlyList<Rect> FindParts(DrawingOptions options, PlotterSettings settings)
    {
        if (!options.HasParts) return Array.Empty<Rect>();

        Size part = GetPart(options, settings);
        Point2D corner = settings.PaperCorner;
        return Enumerable.Range(0, options.CopyCount).Select(i => new Rect(new Point(
            corner.X + i % options.Columns * (part.Width + options.Gap), corner.Y + i / options.Columns * (part.Height + options.Gap)), part)).ToList();
    }

    /// <summary>Whether there is paper at a point of the sheet. Between two parts already cut there is only what holds them.</summary>
    public static bool IsOnPaper(Point2D point, DrawingOptions options, PlotterSettings settings) =>
        !options.HasParts || options.Gap == 0 || FindParts(options, settings).Any(part => part.Contains(point.X, point.Y));

    /// <summary>
    /// Shows where to cut: a short line at the two ends of each cut, inside the margins of the sheet, and a cross where two cuts
    /// meet. The ruler goes from one to the other.
    /// </summary>
    private static List<VectorPath> FindCuts(DrawingOptions options, PlotterSettings settings, int color)
    {
        Size part = GetPart(options, settings);
        Point2D corner = settings.PaperCorner;
        double[] columns = Enumerable.Range(1, options.Columns - 1).Select(i => corner.X + i * part.Width).ToArray();
        double[] rows = Enumerable.Range(1, options.Rows - 1).Select(i => corner.Y + i * part.Height).ToArray();
        double left = corner.X + settings.SafetyMargin;
        double right = corner.X + settings.PaperWidth - settings.SafetyMargin;
        double front = corner.Y + settings.SafetyMargin;
        double back = corner.Y + settings.PaperHeight - settings.SafetyMargin;

        var marks = new List<VectorPath>();
        void Add(double x, double y, double length, double height) => marks.Add(new VectorPath
        {
            new(Math.Round(x, 2), Math.Round(y, 2)), new(Math.Round(x + length, 2), Math.Round(y + height, 2))
        });
        foreach (double x in columns)
        {
            Add(x, front, 0, MarkLength);
            Add(x, back, 0, -MarkLength);
        }
        foreach (double y in rows)
        {
            Add(left, y, MarkLength, 0);
            Add(right, y, -MarkLength, 0);
        }
        foreach (double x in columns)
        {
            foreach (double y in rows)
            {
                Add(x - MarkLength / 2, y, MarkLength, 0);
                Add(x, y - MarkLength / 2, 0, MarkLength);
            }
        }
        return marks.ConvertAll(mark => new VectorPath(mark) { Color = color });
    }

    #endregion

    /// <summary>
    /// Where a copy is, counting the places as when reading. The copies are made going back and forth along the rows: each one
    /// is beside the one before.
    /// </summary>
    public static int FindPlace(int copy, DrawingOptions options)
    {
        int row = copy / options.Columns;
        int column = copy % options.Columns;
        return row * options.Columns + (row % 2 == 0 ? column : options.Columns - 1 - column);
    }

    /// <summary>The lines of all the copies. Each one is finished before the next.</summary>
    private static List<VectorPath> Repeat(List<VectorPath> lines, DrawingOptions options, Point2D step)
    {
        if (options.CopyCount == 1) return lines;
        if ((long)lines.Sum(line => line.Count) * options.CopyCount > MaxPoints)
        {
            throw new DrawingException("Con tante copie il disegno ha troppi punti: riduci le copie.");
        }

        var copies = new List<VectorPath>(lines.Count * options.CopyCount);
        for (int i = 0; i < options.CopyCount; i++)
        {
            int place = FindPlace(i, options);
            var distance = new Point2D(place % options.Columns * step.X, -(place / options.Columns) * step.Y);
            copies.AddRange(lines.Select(line => new VectorPath(line.Select(pt => Move(pt, distance))) { Color = line.Color }));
        }
        return copies;
    }

    private static Point2D Move(Point2D pt, Point2D distance) => new(Math.Round(pt.X + distance.X, 2), Math.Round(pt.Y + distance.Y, 2));

    private static VectorPath Rotate(VectorPath line, int quarterTurns) => new(line.Select(pt => (quarterTurns % 4) switch
    {
        1 => new Point2D(-pt.Y, pt.X),
        2 => new Point2D(-pt.X, -pt.Y),
        3 => new Point2D(pt.Y, -pt.X),
        _ => pt
    }))
    {
        Color = line.Color
    };

    /// <summary>The space for each copy inside the margins (mm), seen from a drawing that has not been rotated yet.</summary>
    public static (double Width, double Height) GetSpace(DrawingOptions options, PlotterSettings settings)
    {
        (double width, double height) = GetCell(options, settings);
        return options.QuarterTurns % 2 == 0 ? (width, height) : (height, width);
    }

    /// <summary>The space for each copy, as it is on the sheet. When the distances take it all, almost nothing is left.</summary>
    private static (double Width, double Height) GetCell(DrawingOptions options, PlotterSettings settings)
    {
        double margins = 2 * settings.SafetyMargin;
        if (options.HasParts) // Each part has its own margins
        {
            Size part = GetPart(options, settings);
            return (Math.Max(1, part.Width - margins), Math.Max(1, part.Height - margins));
        }
        double width = settings.PaperWidth - margins - (options.Columns - 1) * options.Gap;
        double height = settings.PaperHeight - margins - (options.Rows - 1) * options.Gap;
        return (Math.Max(1, width / options.Columns), Math.Max(1, height / options.Rows));
    }

    /// <summary>How many copies of a drawing stay inside the margins.</summary>
    /// <param name="width">Of a copy (mm).</param>
    /// <param name="height">Of a copy (mm).</param>
    /// <param name="isInParts">Whether each copy has margins of its own, in a part of the sheet.</param>
    public static (int Columns, int Rows) FindCopies(double width, double height, double gap, PlotterSettings settings, bool isInParts = false)
    {
        double margins = 2 * settings.SafetyMargin;
        int Count(double paper, double size)
        {
            double space = (isInParts ? paper : paper - margins) + Tolerance;
            double taken = isInParts ? size + margins : size;
            return (int)Math.Clamp(Math.Floor((space + gap) / (taken + gap)), 1, MaxCopies);
        }
        return (Count(settings.PaperWidth, width), Count(settings.PaperHeight, height));
    }

    /// <summary>The size of each copy (mm), when a drawing is made of more than one.</summary>
    public static (double Width, double Height) FindCopySize(PlotDrawing drawing, DrawingOptions options, PlotterSettings settings)
    {
        if (!options.HasParts)
        {
            return ((drawing.Width - (options.Columns - 1) * options.Gap) / options.Columns,
                (drawing.Height - (options.Rows - 1) * options.Gap) / options.Rows);
        }
        Size part = GetPart(options, settings);
        return (drawing.Width - (options.Columns - 1) * (part.Width + options.Gap), drawing.Height - (options.Rows - 1) * (part.Height + options.Gap));
    }

    /// <summary>Whether something of this size stays inside the margins.</summary>
    public static bool IsInside(double width, double height, PlotterSettings settings) =>
        width <= settings.PaperWidth - 2 * settings.SafetyMargin + Tolerance &&
        height <= settings.PaperHeight - 2 * settings.SafetyMargin + Tolerance;

    /// <summary>How far from the center of the sheet a drawing can go, on both sides, without leaving the margins (mm).</summary>
    public static (double X, double Y) FindRoom(double width, double height, PlotterSettings settings) => (
        Math.Max(0, (settings.PaperWidth - width) / 2 - settings.SafetyMargin),
        Math.Max(0, (settings.PaperHeight - height) / 2 - settings.SafetyMargin));

    /// <summary>The place nearest to the one asked where the drawing is inside the margins.</summary>
    public static Point2D KeepInside(Point2D shift, double width, double height, PlotterSettings settings)
    {
        (double x, double y) = FindRoom(width, height, settings);
        return new Point2D(Math.Clamp(shift.X, -x, x), Math.Clamp(shift.Y, -y, y));
    }

    /// <summary>The largest scale that keeps the drawing in its space, reduced to the size chosen.</summary>
    private static double GetScale(PlotDrawing source, DrawingOptions options, PlotterSettings settings)
    {
        (double width, double height) = GetCell(options, settings);
        double scale = Math.Min(width / source.Width, height / source.Height);

        // Only a dot: both sizes are zero and any scale is right
        return (double.IsFinite(scale) ? scale : 1) * options.SizePercent / 100;
    }

    /// <summary>
    /// Checks that the drawing is inside the margins: at the size written in its file it may not be. Returns the problem
    /// to show, or null when there is none.
    /// </summary>
    /// <param name="copies">How many the drawing is made of.</param>
    public static string? FindSizeProblem(PlotDrawing drawing, PlotterSettings settings, int copies = 1)
    {
        if (IsInside(drawing.Width, drawing.Height, settings)) return null;

        double width = settings.PaperWidth - 2 * settings.SafetyMargin;
        double height = settings.PaperHeight - 2 * settings.SafetyMargin;
        string sizes = $"{drawing.Width:0.#} × {drawing.Height:0.#} mm, ma dentro i margini ce ne sono {width:0.#} × {height:0.#}";
        return copies == 1
            ? $"A misure reali è di {sizes}: riduci la dimensione, usa un foglio più grande o togli «Misure reali»."
            : $"Le {copies} copie occupano {sizes}: riducine il numero o la distanza, oppure usa un foglio più grande.";
    }

    /// <summary>
    /// Checks that the nozzle, which is beside the pen, can go wherever the tip has to draw.
    /// Returns the problem to show, or null when there is none.
    /// </summary>
    /// <param name="limits">What the printer says it can reach. In any case the nozzle has to stay over the bed.</param>
    public static string? FindReachProblem(PlotDrawing drawing, PlotterSettings settings, AxisLimits? limits)
    {
        if (drawing.IsEmpty) return null;

        drawing = drawing.GetOutline(); // The marks to cut the sheet have to be reached too
        limits = limits?.Over(settings) ?? new AxisLimits(0, settings.BedWidth, 0, settings.BedHeight, 0, 0);
        if (drawing.Width > limits.MaxX - limits.MinX || drawing.Height > limits.MaxY - limits.MinY)
        {
            return "Il disegno è più grande dell'area che la stampante può raggiungere: riduci le sue dimensioni.";
        }

        Point2D first = settings.NozzleFor(new Point2D(drawing.MinX, drawing.MinY));
        Point2D last = settings.NozzleFor(new Point2D(drawing.MaxX, drawing.MaxY));
        Point2D corner = settings.PaperCorner;
        double margin = settings.SafetyMargin;
        var moves = new List<string>();
        bool isRoomEnough = true; // Moving the drawing is easier than moving the sheet
        void Require(double missing, double room, string direction)
        {
            if (missing <= 0.005) return;

            double distance = Math.Ceiling(missing);
            moves.Add($"{distance:0} mm verso {direction}");
            isRoomEnough &= distance <= room;
        }
        Require(limits.MinX - first.X, corner.X + settings.PaperWidth - margin - drawing.MaxX, "destra");
        Require(last.X - limits.MaxX, drawing.MinX - corner.X - margin, "sinistra");
        Require(limits.MinY - first.Y, corner.Y + settings.PaperHeight - margin - drawing.MaxY, "il retro");
        Require(last.Y - limits.MaxY, drawing.MinY - corner.Y - margin, "il fronte");
        if (moves.Count == 0) return null;

        string way = string.Join(" e di ", moves);
        return isRoomEnough
            ? $"La penna non arriva su tutto il disegno: spostalo sul foglio di {way}, oppure sposta il foglio e registra di nuovo il contatto."
            : $"La penna non arriva su tutto il disegno: sposta il foglio di {way} e registra di nuovo il contatto, oppure riduci il disegno.";
    }
}
