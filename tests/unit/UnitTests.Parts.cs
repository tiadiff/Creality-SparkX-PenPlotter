using System.IO;
using System.Windows;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

// The sheet divided in equal parts, to be cut or already cut
public static partial class UnitTests
{
    private static readonly DrawingOptions FourParts = new() { Columns = 2, Rows = 2, IsInParts = true };

    private static Rect Surround(IEnumerable<VectorPath> strokes)
    {
        List<Point2D> points = strokes.SelectMany(stroke => stroke).ToList();
        return new Rect(new Point(points.Min(pt => pt.X), points.Min(pt => pt.Y)), new Point(points.Max(pt => pt.X), points.Max(pt => pt.Y)));
    }

    private static bool IsNear(double a, double b, double tolerance = 0.02) => Math.Abs(a - b) <= tolerance;

    private static void PartsOfSheet()
    {
        Check("parti: metà e metà", DrawingLayout.GetPart(FourParts, Sheet) == new Size(100, 75), DrawingLayout.GetPart(FourParts, Sheet));
        var tray = new PlotterSettings { PaperWidth = 178, PaperHeight = 118, SafetyMargin = 10 };
        Check("parti: vassoio", DrawingLayout.GetPart(FourParts with { PartGap = 8 }, tray) == new Size(85, 55), DrawingLayout.GetPart(FourParts with { PartGap = 8 }, tray));
        Check("parti: una copia sola usa tutto il foglio", !(FourParts with { Columns = 1, Rows = 1 }).HasParts && DrawingLayout.FindParts(new DrawingOptions { Columns = 2 }, Sheet).Count == 0);
        Check("parti: restano per un altro disegno", (FourParts with { QuarterTurns = 1 }).ForAnotherDrawing() is { Columns: 2, Rows: 2, IsInParts: true, QuarterTurns: 0 });
        Check("copie: non restano per un altro disegno", (FourParts with { IsInParts = false }).ForAnotherDrawing() is { Columns: 1, Rows: 1 });

        // A rectangle stays at the center of each part, whatever has been chosen
        VectorPath card = Line(0, 0, 30, 0, 30, 12, 0, 12, 0, 0);
        foreach ((int columns, int rows, double gap, PlotterSettings settings, int turns, int percent) in new[]
        {
            (2, 2, 0.0, Sheet, 0, 100), (2, 2, 8.0, tray, 0, 100), (3, 1, 0.0, Sheet, 1, 100), (1, 2, 0.0, Sheet, 0, 50), (2, 3, 4.0, Sheet, 2, 80),
            (4, 3, 0.0, new PlotterSettings { PaperWidth = 250, PaperHeight = 176, SafetyMargin = 10 }, 3, 100)
        })
        {
            var options = new DrawingOptions { Columns = columns, Rows = rows, IsInParts = true, PartGap = gap, QuarterTurns = turns, SizePercent = percent };
            string name = $"parti {columns} × {rows}, distanza {gap}";
            PlotDrawing drawing = DrawingLayout.Place(new[] { card }, options, settings);
            IReadOnlyList<Rect> parts = DrawingLayout.FindParts(options, settings);
            Rect[] copies = drawing.Strokes.Take(options.CopyCount).Select(stroke => Surround(new[] { stroke })).ToArray();
            VectorPath[] marks = drawing.Strokes.Skip(options.CopyCount).ToArray();

            bool isCentered = copies.All(copy => parts.Count(part =>
                IsNear(copy.X + copy.Width / 2, part.X + part.Width / 2) && IsNear(copy.Y + copy.Height / 2, part.Y + part.Height / 2)) == 1);
            Check($"{name}: ogni copia al centro della sua", isCentered && copies.Select(copy => (Math.Round(copy.X), Math.Round(copy.Y))).Distinct().Count() == options.CopyCount);
            bool isInside = copies.All(copy => parts.Any(part => Rect.Inflate(part, 0.02 - settings.SafetyMargin, 0.02 - settings.SafetyMargin).Contains(copy)));
            Check($"{name}: dentro i margini di ogni parte", isInside);
            bool isLargest = percent < 100 || copies.All(copy =>
                IsNear(copy.Width, parts[0].Width - 2 * settings.SafetyMargin, 0.05) || IsNear(copy.Height, parts[0].Height - 2 * settings.SafetyMargin, 0.05));
            Check($"{name}: più grande possibile", isLargest, copies[0]);
            (double width, double height) = DrawingLayout.FindCopySize(drawing, options, settings);
            Check($"{name}: misura di una copia", IsNear(width, copies[0].Width, 0.05) && IsNear(height, copies[0].Height, 0.05), $"{width} × {height}, {copies[0]}");

            // The marks: two for each cut, and a cross where two of them meet
            int cuts = columns - 1 + rows - 1;
            Check($"{name}: quanti segni", marks.Length == (gap > 0 ? 0 : 2 * cuts + 2 * (columns - 1) * (rows - 1)), marks.Length);
            var safe = new Rect(settings.PaperCorner.X, settings.PaperCorner.Y, settings.PaperWidth, settings.PaperHeight);
            safe.Inflate(0.02 - settings.SafetyMargin, 0.02 - settings.SafetyMargin);
            bool isBetween = marks.All(mark => mark.All(pt => safe.Contains(new Point(pt.X, pt.Y)))
                && !copies.Any(copy => copy.IntersectsWith(Surround(new[] { mark }))));
            Check($"{name}: segni dentro il foglio e lontani dalle copie", isBetween);
            double Cut(double corner, double size, int count, int i) => corner + size / count * i;
            bool isOnCuts = marks.All(mark =>
                Enumerable.Range(1, columns).Any(i => mark.All(pt => IsNear(pt.X, Cut(settings.PaperCorner.X, settings.PaperWidth, columns, i), 0.01)))
                || Enumerable.Range(1, rows).Any(i => mark.All(pt => IsNear(pt.Y, Cut(settings.PaperCorner.Y, settings.PaperHeight, rows, i), 0.01))));
            Check($"{name}: segni sui tagli", isOnCuts);

            Rect outline = Surround(drawing.GetOutline().Strokes);
            Rect everything = Surround(drawing.Strokes);
            Check($"{name}: il contorno comprende i segni", IsNear(outline.X, everything.X) && IsNear(outline.Width, everything.Width) && IsNear(outline.Height, everything.Height));
            Rect frame = Surround(drawing.GetFrame().Strokes);
            Rect group = copies.Aggregate(Rect.Union);
            Check($"{name}: le misure sono quelle delle copie", IsNear(frame.X, group.X) && IsNear(frame.Y, group.Y) && IsNear(frame.Width, group.Width) && IsNear(frame.Height, group.Height));
            Check($"{name}: sta sul foglio", DrawingLayout.FindSizeProblem(drawing, settings) == null);
        }

        // Moved: every copy the same way, and never out of the margins of its part
        PlotDrawing moved = DrawingLayout.Place(new[] { card }, FourParts with { SizePercent = 50, Shift = new Point2D(500, -500) }, Sheet);
        Rect firstCopy = Surround(moved.Strokes.Take(1)); // At the back on the left
        Check("parti: spostando ci si ferma ai margini della parte", IsNear(firstCopy.Right, 30 + 100 - 15) && IsNear(firstCopy.Top, 205 - 75 + 15), firstCopy);
        (double roomX, double roomY) = DrawingLayout.FindRoom(moved.Width, moved.Height, Sheet);
        Check("parti: spazio per spostare", IsNear(roomX, 17.5) && roomY > 10, $"{roomX} {roomY}");

        Check("parti: quante ne stanno", DrawingLayout.FindCopies(60, 20, 0, Sheet, isInParts: true) == (2, 3), DrawingLayout.FindCopies(60, 20, 0, Sheet, isInParts: true));
        PlotDrawing large = DrawingLayout.Place(new[] { card }, FourParts, Sheet, exactScale: 3);
        Check("parti: a misure reali può non starci", DrawingLayout.FindSizeProblem(large, Sheet, 4) != null);
    }

    private static void PartsWithPens()
    {
        // The marks are made once, with the darkest pen
        const string body = "<path d='M10 10H90' stroke='red'/><path d='M10 50H90' stroke='black'/><path d='M10 90H90' stroke='yellow'/>";
        var file = new VectorFile("a.svg", ReadSvg(body));
        PlotDrawing together = file.Place(FourParts, Sheet);
        Check("parti a colori, una penna sola", together.Strokes.Count == 12 + 6 && together.Others.Count == 0, together.Strokes.Count);
        foreach (PenColor pen in file.GetPens(FourParts))
        {
            PlotDrawing one = file.Place(FourParts with { Color = pen.Rgb }, Sheet);
            int marks = pen.Name == "nero" ? 6 : 0;
            Check($"parti a colori, {pen.Name}", one.Strokes.Count == 4 + marks && one.Others.Count == 8 + 6 - marks, $"{one.Strokes.Count} {one.Others.Count}");
            Check($"parti a colori, {pen.Name}: stesso posto", one.IsSameAs(one) && IsNear(one.MinX, together.MinX) && IsNear(one.MaxY, together.MaxY));
        }

        // A name in each part, also on the last sheet, which is not full
        var names = new DrawingText { Content = FiveNames, IsSeries = true, Sheet = 1 };
        PlotDrawing last = new WrittenText(names).Place(FourParts, Sheet);
        IReadOnlyList<Rect> parts = DrawingLayout.FindParts(FourParts, Sheet);
        VectorPath[] written = last.Strokes.SkipLast(6).ToArray();
        Check("parti in serie: l'ultimo nome è nella prima", written.Length > 0 && Rect.Inflate(parts[2], -14.98, -14.98).Contains(Surround(written)), Surround(written));
        Check("parti in serie: i segni ci sono lo stesso", last.Strokes.TakeLast(6).All(mark => mark.Count == 2 && IsNear(mark.TotalLength, 5)));

        // Half way through, saved and found again: the marks and the sizes are still there
        PlotJob job = GCodeGenerator.Generate(together, Sheet, new MotionLimits());
        SheetStore.Save(new SavedSheet("127.0.0.1:7125", null, new[] { Paper(together, Sheet, HalfRun(job, out _)) }));
        DiskQueue.Finish();
        PlotDrawing? found = SheetStore.Load()?.Drawings[0].Drawing;
        Check("parti: ritrovate riaprendo", found != null && found.IsSameAs(together)
            && Surround(found.GetOutline().Strokes) == Surround(together.GetOutline().Strokes) && Surround(found.GetFrame().Strokes) == Surround(together.GetFrame().Strokes));
        SheetStore.Save(new SavedSheet("127.0.0.1:7125", null, Array.Empty<PaperDrawing>()));
        DiskQueue.Finish();

        // The pen has to get to the marks too, and the outline goes around them
        PlotDrawing small = file.Place(FourParts with { SizePercent = 20 }, Sheet);
        var limits = new AxisLimits(50, 260, 0, 260, 0, 0); // The marks on the left are at X 45, the copies further on the right
        Check("parti: copie raggiungibili", small.MinX > 60 && DrawingLayout.FindReachProblem(file.Place(FourParts with { SizePercent = 20, PartGap = 0.01 }, Sheet), Sheet, limits) == null, small.MinX);
        Check("parti: segni da raggiungere", DrawingLayout.FindReachProblem(small, Sheet, limits)?.Contains("5 mm verso destra") == true, DrawingLayout.FindReachProblem(small, Sheet, limits));
        PlotDrawing outline = GCodeGenerator.Generate(small, Sheet, new MotionLimits(), PlotJobKind.Outline).Drawing;
        Check("parti: il contorno in aria gira intorno ai segni", IsNear(outline.MinX, 45) && IsNear(outline.MaxX, 215), $"{outline.MinX} {outline.MaxX}");
    }
}
