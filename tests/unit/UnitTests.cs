
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

public static partial class UnitTests
{
    private static int _failed;
    private static int _passed;

    private static void Check(string name, bool isOk, object? detail = null)
    {
        if (isOk) _passed++;
        else _failed++;
        if (!isOk) Console.WriteLine($"ERRORE {name} | {detail}");
    }

    private static void Near(string name, double value, double expected, double tolerance = 1e-6) =>
        Check(name, Math.Abs(value - expected) <= tolerance, FormattableString.Invariant($"{value} invece di {expected}"));

    public static int Run()
    {
        CultureInfo.CurrentCulture = new CultureInfo("it-IT");
        Addresses();
        Optimizer();
        Routes();
        ShortLifts();
        ErrorsWritten();
        PreferencesSetAside();
        BusyDisk();
        Layout();
        Generator();
        Runs();
        LongLines();
        RunsOutOfSight();
        SavedSheets();
        Guides();
        GuideAfterInterruption();
        PreferencesFile();
        RecentFilesInPreferences();
        SpeedInFile();
        ParkingInsideLimits();
        SpeedOfRuns();
        HostsOfNetwork();
        Sources();
        Sizes();
        Texts();
        SeriesOfTexts();
        SheetsOfSeries();
        PartsOfSheet();
        PartsWithPens();
        PaperBetweenParts();
        HomeBlocks();
        FilamentSensor();
        ForcedLeveling();
        FeaturesOfPrinter();
        AreaOverBed();
        ReportOfPrinter();
        SkippedInSvg();
        SvgTexts();
        Colors();
        Shading();
        RealSize();
        PenPositions();
        Positions();
        ShapesInSvg();
        MapOfShapes();
        Filling();
        FillingWithColors();
        FillingAtRandom();
        DxfCurves();
        DxfPolylines();
        DxfBlocks();
        DxfLayersAndColors();
        DxfHatches();
        DxfTexts();
        DxfFiles();
        CompressedSvg();
        Copies();
        SavedDrawings();
        Examples();
        RequestsToOpen();
        SymbolsOfPen();
        ThemeColors();
        WizardNames();
        WizardOnDisk();
        WizardHomeStopped();
        WizardWithoutProblems();
        WizardWithProblems();
        Console.WriteLine($"superati {_passed}, falliti {_failed}");
        return _failed;
    }

    private static string WriteFile(string name, string content)
    {
        string path = Path.Combine(Path.GetTempPath(), $"prova_{Guid.NewGuid():N}_{name}");
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>The drawing goes where it is asked, but never outside the margins.</summary>
    private static void Positions()
    {
        var settings = new PlotterSettings(); // A sheet of 200 × 150 mm in the middle of a bed of 260 × 260, with margins of 15
        var options = new DrawingOptions { SizePercent = 50 };
        var lines = new List<VectorPath> { Line(0, 0, 0, 100), Line(0, 100, 50, 100) }; // 30 × 60 mm on paper
        Point2D Middle(PlotDrawing drawing) => new((drawing.MinX + drawing.MaxX) / 2, (drawing.MinY + drawing.MaxY) / 2);
        void IsAt(string name, PlotDrawing drawing, double x, double y)
        {
            Near($"{name}: X", Middle(drawing).X, x, 0.011);
            Near($"{name}: Y", Middle(drawing).Y, y, 0.011);
        }

        PlotDrawing middle = DrawingLayout.Place(lines, options, settings);
        PlotDrawing moved = DrawingLayout.Place(lines, options with { Shift = new Point2D(20, -10) }, settings);
        IsAt("spostato", moved, 150, 120);
        Near("spostato: stessa larghezza", moved.Width, middle.Width, 0.011);
        Near("spostato: stessa altezza", moved.Height, middle.Height, 0.011);
        Near("spostato: stessa scala", moved.Scale, middle.Scale);
        Near("spostato: stessa lunghezza", moved.Strokes.Sum(s => s.TotalLength), middle.Strokes.Sum(s => s.TotalLength), 0.03);

        PlotDrawing far = DrawingLayout.Place(lines, options with { Shift = new Point2D(1000, -1000) }, settings);
        Near("oltre i margini: si ferma a destra", far.MaxX, 215, 0.011);
        Near("oltre i margini: si ferma davanti", far.MinY, 70, 0.011);
        PlotDrawing other = DrawingLayout.Place(lines, options with { Shift = new Point2D(-1000, 1000) }, settings);
        Near("oltre i margini: si ferma a sinistra", other.MinX, 45, 0.011);
        Near("oltre i margini: si ferma dietro", other.MaxY, 190, 0.011);

        PlotDrawing turned = DrawingLayout.Place(lines, options with { Shift = new Point2D(20, -10), QuarterTurns = 1 }, settings);
        IsAt("girato e spostato", turned, 150, 120);
        PlotDrawing full = DrawingLayout.Place(lines, new DrawingOptions { Shift = new Point2D(20, -10) }, settings);
        IsAt("alto come lo spazio: si sposta solo di lato", full, 150, 130);
        PlotDrawing large = DrawingLayout.Place(lines, options with { Shift = new Point2D(20, -10) }, settings, exactScale: 5);
        IsAt("più grande del foglio: al centro", large, 130, 130);
        PlotDrawing dot = DrawingLayout.Place(new[] { Line(5, 5) }, options with { Shift = new Point2D(-1000, 1000) }, settings);
        Check("un punto nell'angolo dei margini", dot.Strokes[0][0] == new Point2D(45, 190), dot.Strokes[0][0]);

        // With one pen after the other all the lines are where they would be with a single one
        var colored = new List<VectorPath> { lines[0], new(lines[1]) { Color = 0xff0000 } };
        PlotDrawing foot = DrawingLayout.Place(
            colored, options with { Shift = new Point2D(20, -10) }, settings, isChosen: line => line.Color == 0xff0000);
        Near("una penna: X del piede", foot.MinX, 135, 0.011);
        Near("una penna: Y del piede", foot.MinY, 90, 0.011);
        Check("una penna: il resto è spostato insieme", foot.Others.Count == 1 && foot.Others[0].All(pt => Math.Abs(pt.X - 135) < 0.011)
            && Math.Abs(foot.Others[0].Max(pt => pt.Y) - 150) < 0.011, string.Join(" ", foot.Others.SelectMany(s => s)));

        Check("un altro disegno torna al centro", (options with { Shift = new Point2D(3, 4) }).ForAnotherDrawing() == options);

        // The advice given when the nozzle cannot follow the pen is followed: after it nothing is wrong
        var random = new Random(11);
        int onSheet = 0;
        int withSheet = 0;
        for (int i = 0; i < 3000; i++)
        {
            PlotterSettings offset = settings with { PenOffsetX = random.Next(-140, 140), PenOffsetY = random.Next(-140, 140) };
            DrawingOptions chosen = new()
            {
                SizePercent = random.Next(10, 101),
                QuarterTurns = random.Next(4),
                Shift = new Point2D(random.Next(-60, 60), random.Next(-60, 60))
            };
            PlotDrawing drawing = DrawingLayout.Place(lines, chosen, offset);
            string? problem = DrawingLayout.FindReachProblem(drawing, offset, null);
            if (problem == null) continue;

            double x = 0;
            double y = 0;
            string advice = problem.Split(',')[0];
            foreach (Match move in Regex.Matches(advice, @"(\d+) mm verso (il )?(\w+)"))
            {
                double distance = double.Parse(move.Groups[1].Value);
                switch (move.Groups[3].Value)
                {
                    case "destra": x = distance; break;
                    case "sinistra": x = -distance; break;
                    case "retro": y = distance; break;
                    case "fronte": y = -distance; break;
                }
            }
            Check("il consiglio dice dove", x != 0 || y != 0, problem);
            if (problem.Contains("spostalo sul foglio"))
            {
                onSheet++;
                Point2D now = new(Middle(drawing).X - 130 + x, Middle(drawing).Y - 130 + y);
                PlotDrawing better = DrawingLayout.Place(lines, chosen with { Shift = now }, offset);
                Check("spostato sul foglio la penna ci arriva", DrawingLayout.FindReachProblem(better, offset, null) == null,
                    $"{problem} -> {DrawingLayout.FindReachProblem(better, offset, null)}");
            }
            else
            {
                // The sheet moves and the pen touches again its center: the offset found is different
                withSheet++;
                Check("consiglia di spostare il foglio", problem.Contains("sposta il foglio di"), problem);
                PlotterSettings again = offset with { PenOffsetX = offset.PenOffsetX - x, PenOffsetY = offset.PenOffsetY - y };
                Check("spostato il foglio la penna ci arriva", DrawingLayout.FindReachProblem(drawing, again, null) == null,
                    $"{problem} -> {DrawingLayout.FindReachProblem(drawing, again, null)}");
            }
        }
        Check("provati tutti e due i consigli", onSheet > 300 && withSheet > 300, $"{onSheet} {withSheet}");
        Console.WriteLine($"portata: {onSheet} volte basta spostare il disegno, {withSheet} serve spostare il foglio");

        // How long it takes to have a photo ready again after it has been moved
        var pixels = new byte[3000 * 2000];
        for (int i = 0; i < pixels.Length; i++)
        {
            double wave = Math.Sin(i % 3000 / 90.0) * Math.Cos(i / 3000 / 70.0);
            pixels[i] = (byte)(128 + 110 * wave);
        }
        var photo = new ImageFile("foto.png", new GrayImage(pixels, 3000, 2000));
        foreach (ImageStyle style in Enum.GetValues<ImageStyle>())
        {
            foreach (PenTip tip in Enum.GetValues<PenTip>())
            {
                DrawingOptions look = new DrawingOptions { Style = style, SizePercent = 80 }.For(tip);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                PlotDrawing first = photo.Place(look, settings);
                long firstTime = clock.ElapsedMilliseconds;
                clock.Restart();
                PlotDrawing second = photo.Place(look with { Shift = new Point2D(5, 5) }, settings);
                long secondTime = clock.ElapsedMilliseconds;
                clock.Restart();
                GCodeGenerator.Generate(second, settings, new MotionLimits());
                Console.WriteLine($"foto {style} {tip}: {first.Strokes.Count} tratti, {firstTime} ms, spostata {secondTime} ms, file {clock.ElapsedMilliseconds} ms");
            }
        }
    }

    /// <summary>Between two lines of the file the pen is where the drawing says.</summary>
    private static void PenPositions()
    {
        PlotterSettings settings = new() { PenOffsetX = 12.34, PenOffsetY = -5.5 };
        PlotDrawing drawing = SampleDrawing();
        PlotJob job = GCodeGenerator.Generate(drawing, settings, new MotionLimits());

        PlotMove start = job.PenAt(0);
        Check("simulazione: parte dal centro, in alto", start.Tip == settings.PaperCenter && start.Z == settings.TravelZ && start.Position == default, start);
        PlotMove end = job.PenAt(job.Seconds);
        Check("simulazione: alla fine tutto disegnato", end.Position == new PlotPosition(drawing.Strokes.Count, 0), end);
        Near("simulazione: alla fine parcheggiata X", end.Tip.X, 10 + 12.34);
        Near("simulazione: alla fine parcheggiata Y", end.Tip.Y, 240 - 5.5);
        Near("simulazione: alla fine in alto", end.Z, settings.RestZ);
        Check("simulazione: oltre la fine non cambia", job.PenAt(job.Seconds + 100).Tip == end.Tip);
        Check("fine del file: tutto fatto", job.SecondsAt(job.GCode.Length) == (job.Seconds, job.Seconds), job.SecondsAt(job.GCode.Length));

        PlotMove before = start;
        double inked = 0;
        const int steps = 5000;
        for (int i = 1; i <= steps; i++)
        {
            PlotMove now = job.PenAt(job.Seconds * i / steps);
            bool isBack = now.Position.Stroke < before.Position.Stroke
                || (now.Position.Stroke == before.Position.Stroke && now.Position.Point < before.Position.Point);
            Check("simulazione: non torna indietro", !isBack);
            double speed = now.Tip.DistanceTo(before.Tip) / (job.Seconds / steps);
            Check("simulazione: velocità credibile", speed <= settings.TravelSpeed / 60.0 * 1.001, speed);
            if (now.Z == PlotterSettings.ContactZ && before.Z == PlotterSettings.ContactZ) inked += now.Tip.DistanceTo(before.Tip);
            if (now.Z == PlotterSettings.ContactZ && now.Position.Stroke < drawing.Strokes.Count)
            {
                VectorPath stroke = drawing.Strokes[now.Position.Stroke];
                Point2D from = stroke[now.Position.Point];
                Point2D to = stroke[Math.Min(now.Position.Point + 1, stroke.Count - 1)];
                double detour = from.DistanceTo(now.Tip) + now.Tip.DistanceTo(to) - from.DistanceTo(to);
                Check("simulazione: la punta è sulla linea", detour < 1e-6, $"{now} {from} {to}");
            }
            before = now;
        }
        double length = drawing.Strokes.Sum(stroke => stroke.TotalLength);
        Check("simulazione: percorre tutte le linee", Math.Abs(inked - length) < length * 0.02, $"{inked} {length}");
    }

    private static void RealSize()
    {
        (string Header, double Width, double Height)[] cases =
        {
            ("width=\"100mm\" height=\"50mm\" viewBox=\"0 0 100 50\"", 100, 50),
            ("width=\"10cm\" height=\"5cm\" viewBox=\"0 0 1000 500\"", 100, 50),
            ("width=\"2in\" height=\"1in\" viewBox=\"0 0 20 10\"", 50.8, 25.4),
            ("width=\"192\" height=\"96\"", 50.8, 25.4),
            ("viewBox=\"0 0 192 96\"", 50.8, 25.4),
            ("width=\"100%\" height=\"100%\" viewBox=\"0 0 192 96\"", 50.8, 25.4)
        };
        var settings = new PlotterSettings();
        var real = new DrawingOptions { IsRealSize = true };
        foreach ((string header, double width, double height) in cases)
        {
            string path = WriteFile("misure.svg",
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" {header}><path d=\"M0 0 L1000 0 L1000 500 Z\" stroke=\"red\" transform=\"scale({Unit(header)})\"/></svg>");
            DrawingSource source = DrawingSource.Load(path);
            Check("data del file", source.FileTime == File.GetLastWriteTimeUtc(path), source.FileTime);
            PlotDrawing drawing = source.Place(real, settings);
            Near($"misure reali: larghezza {header}", drawing.Width, width, 0.011);
            Near($"misure reali: altezza {header}", drawing.Height, height, 0.011);
            Near("misure reali al centro", (drawing.MinX + drawing.MaxX) / 2, 130, 0.011);
            PlotDrawing half = source.Place(real with { SizePercent = 50, QuarterTurns = 1 }, settings);
            Near($"metà e girato: larghezza {header}", half.Width, height / 2, 0.011);
            Near($"metà e girato: altezza {header}", half.Height, width / 2, 0.011);
            Near("senza misure reali riempie il foglio", source.Place(new DrawingOptions(), settings).Width, 170, 0.011);
            Check("ci sta", DrawingLayout.FindSizeProblem(drawing, settings) == null);
            string? problem = DrawingLayout.FindSizeProblem(drawing, settings with { SafetyMargin = 65 });
            Check("non ci sta", problem != null && problem.Contains(FormattableString.Invariant($"{width:0.#}").Replace('.', ',')), problem);
            File.Delete(path);
        }
        foreach (double margin in new[] { 10.0, 15, 33.33 })
        {
            for (int percent = 10; percent <= 100; percent += 5)
            {
                var options = new DrawingOptions { SizePercent = percent };
                PlotDrawing drawing = DrawingLayout.Place(new[] { Line(0, 0, 123.456, 78.9) }, options, settings with { SafetyMargin = margin });
                Check($"sta sempre nei margini {margin} {percent}", DrawingLayout.FindSizeProblem(drawing, settings with { SafetyMargin = margin }) == null);
            }
        }
        Check("vuoto: nessun problema", DrawingLayout.FindSizeProblem(PlotDrawing.Empty, settings) == null);
        Check("un altro disegno", new DrawingOptions { IsRealSize = true, QuarterTurns = 3, SizePercent = 40, Tip = PenTip.Fine }.ForAnotherDrawing()
            == new DrawingOptions { SizePercent = 40, Tip = PenTip.Fine });
    }

    /// <summary>The scale that makes 1000 units as wide as the page.</summary>
    private static string Unit(string header) =>
        header.Contains("0 0 100 50") ? "0.1" : header.Contains("0 0 1000") ? "1" : header.Contains("0 0 20 10") ? "0.02" : "0.192";

    private static void Sizes()
    {
        var before = new PlotterSettings { PenOffsetX = 12, PenOffsetY = -7, DrawSpeed = 900 };
        var small = new PlotterSettings { PaperWidth = 148, PaperHeight = 105.5, DrawSpeed = 3000 };
        foreach (TouchPoint point in Enum.GetValues<TouchPoint>())
        {
            PlotterSettings settings = before with { OffsetPoint = point };
            PlotterSettings resized = settings.WithSizesOf(small);
            Check($"misure cambiate {point}", resized.PaperWidth == 148 && resized.PaperHeight == 105.5 && resized.DrawSpeed == 900, resized);
            if (settings.FindTouchPoint(point) is Point2D touched)
            {
                // The nozzle was there when the pen touched the paper: it has to go back to the same place
                Point2D nozzleBefore = settings.NozzleFor(touched);
                Point2D nozzleAfter = resized.NozzleFor(resized.FindTouchPoint(point)!.Value);
                Near($"stesso posto {point}", nozzleBefore.DistanceTo(nozzleAfter), 0, 0.011);
            }
            else
            {
                Check("scritta a mano: non cambia", resized.PenOffsetX == 12 && resized.PenOffsetY == -7, resized);
            }
            PlotterSettings back = resized.WithSizesOf(settings);
            Near($"andata e ritorno {point}", Math.Abs(back.PenOffsetX - 12) + Math.Abs(back.PenOffsetY + 7), 0, 0.011);
        }
        PlotterSettings corner = (before with { OffsetPoint = TouchPoint.PaperCorner }).WithSizesOf(small);
        Check("angolo: la posizione segue il foglio", corner.PenOffsetX == 38 && Math.Abs(corner.PenOffsetY - 15.25) < 0.001, corner);
        PlotterSettings bed = (before with { OffsetPoint = TouchPoint.PaperCenter }).WithSizesOf(new PlotterSettings { BedWidth = 300 });
        Check("centro: segue il piatto", bed.PenOffsetX == 32 && bed.PenOffsetY == -7, bed);
    }

    private static void Addresses()
    {
        (string Text, string? Expected)[] cases =
        {
            ("192.168.1.5", "192.168.1.5"), (" 192.168.1.5 ", "192.168.1.5"), ("http://192.168.1.5/", "192.168.1.5"),
            ("192.168.1.5:7125", "192.168.1.5"), ("192.168.1.5:80", "192.168.1.5:80"), ("k1.local", "k1.local"),
            ("sparkx-i7", "sparkx-i7"), ("192.168.1", null), ("192.168.1.300", null), ("", null), ("a b", null),
            ("192.168.1.5:0", null), ("192.168.1.5:70000", null), ("192.168.1.", null), ("http://", null), ("5", null),
            ("https://stampante.casa:8080/", "stampante.casa:8080")
        };
        foreach ((string text, string? expected) in cases)
        {
            string? result = PrinterAddress.Parse(text)?.ToString();
            Check($"indirizzo «{text}»", result == expected, result);
        }
        Check("indirizzo null", PrinterAddress.Parse(null) == null);
    }

    private static VectorPath Line(params double[] values)
    {
        var path = new VectorPath();
        for (int i = 0; i < values.Length; i += 2) path.Add(new Point2D(values[i], values[i + 1]));
        return path;
    }

    private static double TravelLength(IEnumerable<VectorPath> strokes)
    {
        double total = 0;
        var position = new Point2D(0, 0);
        foreach (VectorPath stroke in strokes)
        {
            total += position.DistanceTo(stroke[0]);
            position = stroke[^1];
        }
        return total;
    }

    private static List<VectorPath> SlowGreedy(List<VectorPath> strokes)
    {
        var left = strokes.Select(stroke => new VectorPath(stroke)).ToList();
        var sorted = new List<VectorPath>();
        var position = new Point2D(0, 0);
        while (left.Count > 0)
        {
            int best = 0;
            bool isReversed = false;
            double shortest = double.MaxValue;
            for (int i = 0; i < left.Count; i++)
            {
                double first = left[i][0].DistanceTo(position);
                double last = left[i][^1].DistanceTo(position);
                if (first < shortest) (shortest, best, isReversed) = (first, i, false);
                if (last < shortest) (shortest, best, isReversed) = (last, i, true);
            }
            VectorPath stroke = left[best];
            left.RemoveAt(best);
            if (isReversed) stroke.Reverse();
            sorted.Add(stroke);
            position = stroke[^1];
        }
        return sorted;
    }

    private static void Optimizer()
    {
        var random = new Random(7);
        double Coordinate(double size) => Math.Round(random.NextDouble() * size, 2);

        for (int test = 0; test < 60; test++)
        {
            int count = random.Next(1, 400);
            double width = test % 5 == 0 ? 0 : 200;   // All on one line
            double height = test % 7 == 0 ? 0.5 : 150;
            var strokes = Enumerable.Range(0, count)
                .Select(_ => Line(Coordinate(width), Coordinate(height), Coordinate(width), Coordinate(height), Coordinate(width), Coordinate(height)))
                .ToList();
            string before = string.Join(";", strokes.Select(s => string.Join(",", s)));
            List<VectorPath> result = StrokeOptimizer.Optimize(strokes);
            Check("ottimizzatore: ingresso non modificato", before == string.Join(";", strokes.Select(s => string.Join(",", s))));

            List<VectorPath> slow = SlowGreedy(strokes);
            Check($"ottimizzatore {test}: mai più lungo di andare sempre dal più vicino",
                TravelLength(result) <= TravelLength(slow) + 0.1 * count * 0.2 + 1e-6, $"{TravelLength(result):F1} contro {TravelLength(slow):F1}");
            Near($"ottimizzatore {test}: stessa lunghezza disegnata", result.Sum(s => s.TotalLength), strokes.Sum(s => s.TotalLength), 0.1 * count);
        }

        List<VectorPath> twice = StrokeOptimizer.Optimize(new[] { Line(0, 0, 10, 0), Line(10, 0, 0, 0), Line(0, 0, 10, 0), Line(50, 50, 60, 60) });
        Check("doppioni eliminati", twice.Count == 2, twice.Count);

        List<VectorPath> joined = StrokeOptimizer.Optimize(new[] { Line(20, 0, 30, 0), Line(10, 0, 0, 0), Line(20, 0.05, 10, 0) });
        Check("tratti consecutivi uniti", joined.Count == 1 && joined[0].Count == 5, string.Join(" | ", joined.Select(s => string.Join(",", s))));

        List<VectorPath> square = StrokeOptimizer.Optimize(new[] { Line(0, 0, 10, 0), Line(10, 0, 10, 10), Line(10, 10, 0, 10), Line(0, 10, 0, 0) });
        Check("quadrato in un solo tratto", square.Count == 1 && square[0].Count == 5 && square[0][0] == square[0][^1], square.Count);

        List<VectorPath> dots = StrokeOptimizer.Optimize(new[] { Line(5, 5), Line(5, 5, 5, 5), Line(9, 9, 9, 9, 9, 9), new VectorPath() });
        Check("punti singoli", dots.Count == 2 && dots.All(d => d.Count == 2 && d[0] == d[1]), string.Join(" | ", dots.Select(s => string.Join(",", s))));

        Check("vuoto", StrokeOptimizer.Optimize(Array.Empty<VectorPath>()).Count == 0);

        foreach (int count in new[] { 10_000, 100_000 })
        {
            var many = Enumerable.Range(0, count).Select(_ =>
            {
                double x = Coordinate(200);
                double y = Coordinate(150);
                return Line(x, y, x + Coordinate(3), y + Coordinate(3));
            }).ToList();
            var clock = Stopwatch.StartNew();
            List<VectorPath> result = StrokeOptimizer.Optimize(many);
            Console.WriteLine($"ottimizzatore: {count} tratti in {clock.ElapsedMilliseconds} ms, viaggi {TravelLength(many):F0} -> {TravelLength(result):F0} mm");
            Check("ottimizzatore veloce", clock.ElapsedMilliseconds < 5000);
        }

        // Everything in one place: no cell can divide it
        var pile = Enumerable.Range(0, 20_000).Select(i => Line(100, 100, 100 + i * 0.01, 100)).ToList();
        var pileClock = Stopwatch.StartNew();
        List<VectorPath> pileResult = StrokeOptimizer.Optimize(pile);
        Console.WriteLine($"ottimizzatore: 20000 tratti dallo stesso punto in {pileClock.ElapsedMilliseconds} ms ({pileResult.Count} tratti)");
    }

    private static void Layout()
    {
        var settings = new PlotterSettings();
        var options = new DrawingOptions();

        // An L in the file: Y goes down
        var lines = new List<VectorPath> { Line(0, 0, 0, 100), Line(0, 100, 50, 100) };
        PlotDrawing drawing = DrawingLayout.Place(lines, options, settings);
        Near("altezza utile", drawing.Height, 120, 0.011);
        Near("larghezza in proporzione", drawing.Width, 60, 0.011);
        Near("centro X", (drawing.MinX + drawing.MaxX) / 2, 130, 0.011);
        Near("centro Y", (drawing.MinY + drawing.MaxY) / 2, 130, 0.011);
        Check("la L resta una L", drawing.Strokes.Any(s => s.Any(p => p.X == drawing.MinX && p.Y == drawing.MaxY)) &&
            drawing.Strokes.Any(s => s.Any(p => p.X == drawing.MaxX && p.Y == drawing.MinY)) &&
            !drawing.Strokes.Any(s => s.Any(p => p.X == drawing.MaxX && p.Y == drawing.MaxY)));

        // Rotated clockwise the foot of the L goes to the left, pointing down
        PlotDrawing turned = DrawingLayout.Place(lines, options with { QuarterTurns = 1 }, settings);
        Near("ruotata: larghezza", turned.Width, 170, 0.011);
        Near("ruotata: altezza", turned.Height, 85, 0.011);
        Check("ruotata in senso orario", turned.Strokes.Any(s => s.Any(p => p.X == turned.MaxX && p.Y == turned.MaxY)) &&
            turned.Strokes.Any(s => s.Any(p => p.X == turned.MinX && p.Y == turned.MinY)) &&
            !turned.Strokes.Any(s => s.Any(p => p.X == turned.MaxX && p.Y == turned.MinY)));
        Check("quattro rotazioni = nessuna", DrawingLayout.Place(lines, options with { QuarterTurns = 4 }, settings).Strokes
            .SelectMany(s => s).SequenceEqual(drawing.Strokes.SelectMany(s => s)));

        PlotDrawing half = DrawingLayout.Place(lines, options with { SizePercent = 50 }, settings);
        Near("metà", half.Height, 60, 0.011);

        PlotDrawing horizontal = DrawingLayout.Place(new[] { Line(0, 5, 100, 5) }, options, settings);
        Near("linea orizzontale: larghezza", horizontal.Width, 170, 0.011);
        Near("linea orizzontale: altezza", horizontal.Height, 0);

        PlotDrawing dot = DrawingLayout.Place(new[] { Line(5, 5) }, options, settings);
        Check("un punto resta al centro", !dot.IsEmpty && dot.Strokes[0][0] == new Point2D(130, 130), dot.IsEmpty);

        PlotDrawing filtered = DrawingLayout.Place(new[] { Line(0, 0, 100, 0), Line(0, 50, 1, 50), Line(0, 100, 1000, 100) }, options, settings, 4);
        Check("scartati i tratti corti", filtered.Strokes.Count == 2, filtered.Strokes.Count);
        Check("nessun tratto rimasto", DrawingLayout.Place(new[] { Line(0, 0, 1, 0) }, options, settings, 1000).IsEmpty);
        Check("nessuna linea", DrawingLayout.Place(Array.Empty<VectorPath>(), options, settings).IsEmpty);

        Check("raggiungibile", DrawingLayout.FindReachProblem(drawing, settings, null) == null);
        string? problem = DrawingLayout.FindReachProblem(turned, settings with { PenOffsetX = 60, PenOffsetY = -100 }, null);
        Console.WriteLine("portata: " + problem);
        Check("non raggiungibile", problem != null && problem.Contains("verso destra") && problem.Contains("verso il fronte"), problem);
        var wide = new AxisLimits(-10, 280, -10, 270, -10, 260); // Out of the bed there are the cutter and the place to clean the nozzle
        Check("raggiungibile con i limiti veri", DrawingLayout.FindReachProblem(drawing, settings, wide) == null);
        string? cutter = DrawingLayout.FindReachProblem(turned, settings with { PenOffsetX = 80 }, wide);
        Check("mai fuori dal piatto, anche se la stampante ci arriva", cutter?.Contains("verso destra") == true, cutter);
        string? tooLarge = DrawingLayout.FindReachProblem(turned, settings, new AxisLimits(0, 100, 0, 100, 0, 100));
        Check("troppo grande", tooLarge != null && tooLarge.Contains("più grande"), tooLarge);
        Check("vuoto raggiungibile", DrawingLayout.FindReachProblem(PlotDrawing.Empty, settings, null) == null);
    }

    private readonly record struct Step(double X, double Y, double Z, long FilePosition);

    /// <summary>Reads the G-code as the printer does and returns the positions of the nozzle.</summary>
    private static List<Step> Execute(string gcode, double startZ = 23)
    {
        var steps = new List<Step>();
        double x = double.NaN, y = double.NaN, z = startZ, baseZ = 0;
        long position = 0;
        foreach (string line in gcode.Split('\n'))
        {
            string command = line.Split(';')[0].Trim();
            if (command.StartsWith("G1 "))
            {
                foreach (string word in command.Split(' ').Skip(1))
                {
                    double value = double.Parse(word[1..], CultureInfo.InvariantCulture);
                    if (word[0] == 'X') x = value;
                    if (word[0] == 'Y') y = value;
                    if (word[0] == 'Z') z = value + baseZ;
                }
                steps.Add(new Step(x, y, z, position));
            }
            else if (command.StartsWith("G92 Z"))
            {
                baseZ = z - double.Parse(command[5..], CultureInfo.InvariantCulture);
            }
            position += Encoding.UTF8.GetByteCount(line) + 1;
        }
        return steps;
    }

    private static PlotDrawing SampleDrawing() => new(new[]
    {
        Line(100, 100, 150, 100, 150, 140), Line(60, 60, 60, 61), Line(80, 80, 80, 80), Line(170, 180, 100, 100)
    });

    private static void Generator()
    {
        var settings = new PlotterSettings { PenOffsetX = 12.34, PenOffsetY = -5.5 };
        var motion = new MotionLimits();
        PlotDrawing drawing = SampleDrawing();
        PlotJob job = GCodeGenerator.Generate(drawing, settings, motion);
        List<Step> steps = Execute(job.GCode);

        Check("nessuna virgola nei numeri", !Regex.IsMatch(job.GCode, @"\d,\d"));
        Check("nessun Home e nessun G92", !Regex.IsMatch(job.GCode, @"^(G28|G92)", RegexOptions.Multiline));
        string[] commands = job.GCode.Split('\n').Where(line => line != "" && line[0] != ';').ToArray();
        int flat = Array.FindIndex(commands, line => line.StartsWith(KlipperConfig.FlatBedCommand));
        Check("il piatto è piano prima di ogni movimento", flat >= 0 && flat < Array.FindIndex(commands, line => line.StartsWith("G1")), flat);
        Check("nome del file", job.FileName == "plotter_draw.gcode");
        Check("un byte per carattere", Encoding.UTF8.GetByteCount(job.GCode) == job.GCode.Length);

        // Each horizontal move is either in the air or along a stroke
        var drawn = new List<(Point2D From, Point2D To)>();
        for (int i = 1; i < steps.Count; i++)
        {
            Step a = steps[i - 1];
            Step b = steps[i];
            bool isHorizontal = a.X != b.X || a.Y != b.Y;
            Check("mai diagonale in Z", !(isHorizontal && !double.IsNaN(a.X) && a.Z != b.Z));
            if (a.Z == PlotterSettings.ContactZ && b.Z == PlotterSettings.ContactZ)
            {
                drawn.Add((new Point2D(Math.Round(a.X + 12.34, 2), Math.Round(a.Y - 5.5, 2)), new Point2D(Math.Round(b.X + 12.34, 2), Math.Round(b.Y - 5.5, 2))));
            }
            Check("mai sotto il foglio", b.Z >= PlotterSettings.ContactZ, b.Z);
        }
        var expected = drawing.Strokes.SelectMany(s => s.Zip(s.Skip(1))).ToList();
        Check("tutti i segmenti, nell'ordine", FollowsLines(drawn, expected.Select(p => (p.First, p.Second)).ToList()), string.Join(" ", drawn));
        Near("alla fine è in alto", steps[^1].Z, settings.RestZ);
        Near("parcheggio X", steps[^1].X, 10);
        Near("parcheggio Y", steps[^1].Y, 240);

        PlotJob dry = GCodeGenerator.Generate(drawing, settings, motion, PlotJobKind.DryRun);
        Near("prova in aria a +5", Execute(dry.GCode).Min(s => s.Z), PlotterSettings.ContactZ + 5);
        PlotJob outline = GCodeGenerator.Generate(drawing, settings, motion, PlotJobKind.Outline);
        Near("contorno a +5", Execute(outline.GCode).Min(s => s.Z), PlotterSettings.ContactZ + 5);
        Check("contorno: un solo tratto", outline.Drawing.Strokes.Count == 1 && outline.FileName == "plotter_outline.gcode");
        List<Step> outlineSteps = Execute(outline.GCode);
        foreach (Point2D corner in outline.Drawing.Strokes[0])
        {
            Check("contorno: tocca l'angolo " + corner, outlineSteps.Any(s =>
                Math.Abs(s.Z - 10) < 0.001 && new Point2D(s.X + 12.34, s.Y - 5.5).DistanceTo(corner) < 0.01));
        }

        PlotJob manual = GCodeGenerator.Generate(drawing, settings, motion, registerContact: true);
        List<Step> manualSteps = Execute(manual.GCode, startZ: 1.7);
        Near("file avviato a mano: il foglio è dov'era la punta", manualSteps.Min(s => s.Z), 1.7);
        Check("file avviato a mano: prima si alza", manualSteps[0].Z > 1.7 + 2.9 && double.IsNaN(manualSteps[0].X), manualSteps[0]);

        // The acceleration of the pen while drawing, and at the end the one the printer had
        static string Accelerations(PlotJob made) => string.Join(" ", Regex.Matches(made.GCode, @"^M204 S(\d+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
        Check("accelerazione: dolce, poi quella della stampante", Accelerations(job) == "2000 10000", Accelerations(job));
        Check("accelerazione: scelta prima di muoversi", job.GCode.IndexOf("\nM204") < job.GCode.IndexOf("\nG1"));
        PlotJob weak = GCodeGenerator.Generate(drawing, settings, new MotionLimits(1500));
        Check("accelerazione: mai più di quella della stampante", Accelerations(weak) == "1500 1500", Accelerations(weak));
        PlotJob quick = GCodeGenerator.Generate(drawing, settings with { Acceleration = 8000 }, motion);
        Check("accelerazione: conta nella durata", Accelerations(quick) == "8000 10000" && quick.Seconds < job.Seconds && job.Seconds < weak.Seconds,
            $"{quick.Seconds} {job.Seconds} {weak.Seconds}");

        // From the second point of the first stroke
        PlotJob resumed = GCodeGenerator.Generate(drawing, settings, motion, from: new PlotPosition(0, 1));
        List<Step> resumedSteps = Execute(resumed.GCode);
        Step firstDown = resumedSteps.First(s => s.Z == PlotterSettings.ContactZ);
        Near("ripresa dal punto giusto X", firstDown.X + 12.34, 150);
        Near("ripresa dal punto giusto Y", firstDown.Y - 5.5, 100);
        Check("ripresa: più breve", resumed.Seconds < job.Seconds);
        Check("ripresa da un tratto già finito", GCodeGenerator.Generate(drawing, settings, motion, from: new PlotPosition(0, 2)).GCode.Contains("; Stroke 2/4"));
        Check("ripresa: posizione iniziale", resumed.PositionAt(0) == new PlotPosition(0, 1), resumed.PositionAt(0));

        // The table of the moves follows the file
        Check("posizioni nel file", Execute(job.GCode).Select(s => s.FilePosition).SequenceEqual(ReadMoves(job).SkipLast(1).Select(m => m.FilePosition)));
        double last = -1;
        foreach (PlotMove move in ReadMoves(job))
        {
            Check("tempi crescenti", move.Seconds >= last);
            last = move.Seconds;
        }
        Check("durata totale", job.Seconds == last, job.Seconds);
        Check("la fine dopo l'ultimo spostamento", ReadMoves(job)[^1].Seconds > ReadMoves(job)[^2].Seconds);
        Check("all'inizio niente è disegnato", job.PositionAt(0) == default);
        Check("alla fine è tutto disegnato", job.PositionAt(job.Seconds) == new PlotPosition(4, 0), job.PositionAt(job.Seconds));

        // A long straight line: the time is its length divided by the speed, plus the moves around it
        var line = new PlotDrawing(new[] { Line(50, 130, 200, 130) });
        PlotJob lineJob = GCodeGenerator.Generate(line, new PlotterSettings(), motion);
        double expectedSeconds = 150 / 25.0 + 25.0 / 2000 // The line
            + Travel(new Point2D(130, 130).DistanceTo(new Point2D(50, 130))) // From the center to its beginning
            + Travel(new Point2D(200, 130).DistanceTo(new Point2D(10, 240)))
            + Vertical(15, 800) + Vertical(18, 600) + Vertical(3, 800) + Vertical(15, 1000);
        Near("stima della durata", lineJob.Seconds, expectedSeconds, 0.001);
    }

    private static double Travel(double distance) => distance / 50 + 50.0 / 2000; // With the acceleration of the pen

    private static double Vertical(double distance, double feed)
    {
        const double accel = 100; // As the SparkX i7 has it from the factory
        double speed = Math.Min(feed / 60, 20);
        return distance >= speed * speed / accel ? distance / speed + speed / accel : 2 * Math.Sqrt(distance / accel);
    }

    private static IReadOnlyList<PlotMove> ReadMoves(PlotJob job) =>
        (IReadOnlyList<PlotMove>)typeof(PlotJob).GetField("_moves", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(job)!;

    private static PrinterStateInfo Reading(PlotJob job, string state, long position) => new()
    {
        Link = PrinterLink.Ready,
        State = state,
        Filename = state is "standby" ? "" : job.FileName,
        FilePosition = position,
        HomedAxes = "xyz"
    };

    private static void Runs()
    {
        var random = new Random(3);
        var strokes = Enumerable.Range(0, 200).Select(i => Line(60 + i * 0.5, 60, 60 + i * 0.5, 150 + random.Next(40))).ToArray();
        var drawing = new PlotDrawing(strokes);
        PlotJob job = GCodeGenerator.Generate(drawing, new PlotterSettings(), new MotionLimits());
        IReadOnlyList<PlotMove> moves = ReadMoves(job);
        DateTime start = new(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);

        foreach (double slowness in new[] { 1.0, 1.4, 0.8, 3.0 })
        {
            var run = new PlotRun(job, start);
            double previous = 0;
            double worstRemaining = 0;
            double worstPosition = 0;
            for (double time = 0; time < job.Seconds * slowness; time += 1.5)
            {
                // The file is read up to 2 seconds before the moves are made
                double done = Math.Min(time / slowness, job.Seconds);
                double read = Math.Min((time + 2) / slowness, job.Seconds);
                long position = moves.Last(m => m.Seconds <= read).FilePosition;
                run.Update(Reading(job, "printing", position), start.AddSeconds(time));
                Check("avanzamento crescente", run.Progress >= previous - 0.5, $"{previous} -> {run.Progress}");
                previous = run.Progress;
                if (time > 60)
                {
                    worstRemaining = Math.Max(worstRemaining, Math.Abs(run.Remaining.TotalSeconds - (job.Seconds * slowness - time)));
                    worstPosition = Math.Max(worstPosition, Math.Abs(run.Progress / 100 * job.Seconds - done));
                }
            }
            Console.WriteLine($"lavoro da {job.Seconds:F0} s, lentezza {slowness}: errore massimo sul tempo rimanente {worstRemaining:F1} s, sulla posizione {worstPosition:F1} s");
            Check("tempo rimanente affidabile", worstRemaining < job.Seconds * slowness * 0.1, worstRemaining);
            run.Update(Reading(job, "complete", job.GCode.Length), start.AddSeconds(job.Seconds * slowness + 1));
            Check("completato", run.State == PlotRunState.Completed && run.Progress == 100 && run.Remaining == TimeSpan.Zero, run.State);
            Check("completato: niente da riprendere", run.ResumeFrom == null);
        }

        // Paused and then given up
        var paused = new PlotRun(job, start);
        long middle = moves[moves.Count / 2].FilePosition;
        paused.Update(Reading(job, "printing", middle), start.AddSeconds(1));
        paused.Update(Reading(job, "paused", middle), start.AddSeconds(2));
        double progress = paused.Progress;
        paused.Update(Reading(job, "paused", middle), start.AddSeconds(500));
        Check("in pausa non avanza", paused.State == PlotRunState.Paused && paused.Progress == progress, paused.Progress);
        paused.Update(Reading(job, "standby", 0), start.AddSeconds(502));
        Check("annullato dallo schermo", paused.State == PlotRunState.Cancelled, paused.State);
        PlotPosition? from = paused.ResumeFrom;
        PlotPosition reached = job.PositionAt(job.SecondsAt(middle).Start);
        Check("si può riprendere poco prima", from is PlotPosition p && p.Stroke <= reached.Stroke && p.Stroke >= reached.Stroke - 2, $"{from} / {reached}");

        var failed = new PlotRun(job, start);
        failed.Update(Reading(job, "printing", middle), start.AddSeconds(1));
        failed.Update(Reading(job, "error", middle) with { ErrorMessage = "Move out of range" }, start.AddSeconds(2));
        Check("errore", failed.State == PlotRunState.Failed && failed.Problem == "Move out of range" && failed.ResumeFrom != null, failed.State);

        var stopped = new PlotRun(job, start);
        stopped.Update(Reading(job, "printing", middle), start.AddSeconds(1));
        stopped.Update(new PrinterStateInfo { Link = PrinterLink.Unreachable }, start.AddSeconds(3));
        Check("rete assente: resta in corso", stopped.State == PlotRunState.Running);
        stopped.Update(new PrinterStateInfo { Link = PrinterLink.KlipperStopped, LinkProblem = "MCU shutdown" }, start.AddSeconds(5));
        Check("Klipper fermo", stopped.State == PlotRunState.Failed && stopped.Problem.Contains("MCU shutdown"), stopped.Problem);

        var early = new PlotRun(job, start);
        early.Update(Reading(job, "printing", 0), start.AddSeconds(1));
        early.Update(Reading(job, "standby", 0), start.AddSeconds(2));
        Check("annullato all'inizio: niente da riprendere", early.State == PlotRunState.Cancelled && early.ResumeFrom == null, early.ResumeFrom);

        // Some printers go back to standby at the end
        var standby = new PlotRun(job, start);
        for (double time = 0; time < job.Seconds - 1; time += 1.5)
        {
            standby.Update(Reading(job, "printing", moves.Last(m => m.Seconds <= time + 2).FilePosition), start.AddSeconds(time));
        }
        standby.Update(Reading(job, "standby", 0), start.AddSeconds(job.Seconds + 0.5));
        Check("finito e tornato in attesa", standby.State == PlotRunState.Completed, standby.State);

        // The network is lost for a while and the job ends in the meantime
        var away = new PlotRun(job, start);
        away.Update(Reading(job, "printing", middle), start.AddSeconds(1));
        away.Update(Reading(job, "complete", job.GCode.Length), start.AddSeconds(900));
        Check("finito senza rete", away.State == PlotRunState.Completed);

        PlotJob tiny = GCodeGenerator.Generate(new PlotDrawing(new[] { Line(130, 130, 130, 131) }), new PlotterSettings(), new MotionLimits());
        var tinyRun = new PlotRun(tiny, start);
        tinyRun.Update(Reading(tiny, "complete", tiny.GCode.Length), start.AddSeconds(1));
        Check("lavoro brevissimo", tinyRun.State == PlotRunState.Completed && tinyRun.Progress == 100);
    }

    private static void Guides()
    {
        var ready = new PrinterStateInfo { Link = PrinterLink.Ready, State = "standby", HomedAxes = "xyz" };
        var state = new GuideState();
        void Expect(string name, PlotterStep step, GuideAction action)
        {
            Guide guide = PlotterGuide.FindNext(state);
            Check("guida: " + name, guide.Step == step && guide.Action == action, guide);
            Check("guida: testo del pulsante, " + name, (guide.Action == GuideAction.None) == (guide.ActionText == ""), guide);
        }

        Expect("nessun file", PlotterStep.Drawing, GuideAction.OpenFile);
        state = state with { HasSource = true, IsProcessing = true };
        Expect("in elaborazione", PlotterStep.Drawing, GuideAction.None);
        state = state with { IsProcessing = false };
        Expect("disegno vuoto", PlotterStep.Drawing, GuideAction.None);
        Guide noText = PlotterGuide.FindNext(state with { IsText = true, EmptyAdvice = "consiglio" });
        Check("guida: testo vuoto", noText.Title == "Manca il testo da disegnare" && noText.Detail == "consiglio", noText);
        Check("guida: non sta sul foglio", PlotterGuide.FindNext(state with { Drawing = SampleDrawing(), SizeProblem = "troppo grande" })
            is { Title: "Il disegno non sta sul foglio", Detail: "troppo grande", Action: GuideAction.None });
        state = state with { Drawing = SampleDrawing(), DrawingSummary = "riepilogo" };
        Expect("nessun indirizzo", PlotterStep.Printer, GuideAction.FindPrinter);
        state = state with { Address = PrinterAddress.Parse("10.0.0.1") };
        Expect("collegamento", PlotterStep.Printer, GuideAction.None);
        state = state with { Status = new PrinterStateInfo { Link = PrinterLink.Unreachable } };
        Expect("non raggiungibile", PlotterStep.Printer, GuideAction.FindPrinter);
        state = state with { Status = new PrinterStateInfo { Link = PrinterLink.KlipperStopped, LinkProblem = "Errore" } };
        Expect("ferma", PlotterStep.Printer, GuideAction.RestartKlipper);
        state = state with { Status = new PrinterStateInfo { Link = PrinterLink.KlipperStarting } };
        Expect("in avvio", PlotterStep.Printer, GuideAction.None);
        state = state with { Status = ready with { State = "printing", Filename = "cubo.gcode" } };
        Expect("occupata", PlotterStep.Draw, GuideAction.None);
        state = state with { Status = ready };
        Expect("modalità da leggere", PlotterStep.Printer, GuideAction.None);
        state = state with { Mode = PrinterHardwareMode.ThreeDPrinting };
        Expect("stampa 3D", PlotterStep.Printer, GuideAction.PreparePlotter);
        state = state with { Mode = PrinterHardwareMode.PenPlotterOutdated };
        Expect("vecchia versione", PlotterStep.Printer, GuideAction.PreparePlotter);
        state = state with { Mode = PrinterHardwareMode.Unknown };
        Expect("sconosciuta", PlotterStep.Printer, GuideAction.PreparePlotter);
        state = state with { IsUnknownModeAccepted = true, Status = ready with { HomedAxes = "xy" } };
        Expect("sconosciuta accettata, da azzerare", PlotterStep.Pen, GuideAction.None);
        state = state with { Mode = PrinterHardwareMode.PenPlotter };
        Expect("da azzerare", PlotterStep.Pen, GuideAction.Home);

        void ExpectPen(string name, GuideState changed, PlotterStep step, string title, string detail)
        {
            Guide guide = PlotterGuide.FindNext(changed);
            Check("penne: " + name, guide.Step == step && guide.Action == GuideAction.ChangePen && guide.Title == title
                && guide.Detail.Contains(detail) && guide.Detail.Contains("blu") && guide.ActionText != "", guide);
        }
        GuideState anotherPen = state with { PenToMount = "blu" };
        ExpectPen("scelta a mano", anotherPen, PlotterStep.Pen, "Cambia la penna", "non è quella montata");
        ExpectPen("prossimo colore", anotherPen with { IsColorDrawn = true }, PlotterStep.Pen, "Colore completato", "Lascia il foglio dov'è");
        ExpectPen("foglio completo", anotherPen with { IsColorDrawn = true, IsSheetComplete = true }, PlotterStep.Draw, "Disegno completato", "un'altra copia");
        ExpectPen("anche con il contatto", anotherPen with { Status = ready, HasContact = true }, PlotterStep.Pen, "Cambia la penna", "colore scelto");
        Check("penne: prima la modalità plotter", PlotterGuide.FindNext(anotherPen with { Mode = PrinterHardwareMode.ThreeDPrinting })
            .Action == GuideAction.PreparePlotter);
        Check("penne: foglio completo con la stessa penna", PlotterGuide.FindNext(state with { IsSheetComplete = true, IsColorDrawn = true })
            .Action == GuideAction.Home);

        state = state with { Status = ready };
        Expect("contatto", PlotterStep.Pen, GuideAction.RegisterContact);
        Check("penne: nessun colore da controllare", PlotterGuide.FindNext(state).Detail.StartsWith("Con le frecce"));
        Check("penne: colore da controllare", PlotterGuide.FindNext(state with { PenToCheck = "blu" }).Detail
            .StartsWith("Monta la penna: blu. Con le frecce"));
        state = state with { HasContact = true, ReachProblem = "non arriva" };
        Expect("non arriva", PlotterStep.Draw, GuideAction.None);
        state = state with { ReachProblem = null, ContactDoubt = "dubbio" };
        Expect("dubbio", PlotterStep.Draw, GuideAction.Draw);
        Check("guida: mostra il dubbio", PlotterGuide.FindNext(state).Detail == "dubbio");
        state = state with { ContactDoubt = null };
        Expect("pronto", PlotterStep.Draw, GuideAction.Draw);
        Check("guida: mostra il riepilogo", PlotterGuide.FindNext(state).Detail == "riepilogo");

        GuideState asleep = state with { Status = ready with { HomedAxes = "" }, ContactDoubt = "motori", HasOnlySlept = true };
        Guide rested = PlotterGuide.FindNext(asleep);
        Check("guida: a motori spenti si può disegnare", rested is { Title: "Tutto pronto", Action: GuideAction.Draw }
            && rested.Detail.StartsWith("riepilogo. ") && rested.Detail.Contains("azzera X e Y da sola"), rested);
        Check("guida: motori riaccesi", PlotterGuide.FindNext(asleep with { Status = ready }) is { Title: "Tutto pronto", Detail: "riepilogo" });
        Check("guida: a motori spenti un dubbio vero si mostra", PlotterGuide.FindNext(asleep with { HasOnlySlept = false })
            is { Title: "Controlla il contatto con il foglio", Detail: "motori", Action: GuideAction.Draw });
        Check("guida: senza contatto si azzera tutto", PlotterGuide.FindNext(asleep with { HasContact = false }).Action == GuideAction.Home);
        Check("pagina di Fluidd", PrinterAddress.Parse("stampante.local:80")!.Value.FluiddPage == "http://stampante.local:4408");
        state = state with { SettingsProblem = "errore" };
        Expect("impostazioni sbagliate", PlotterStep.Drawing, GuideAction.None);
    }

    private static void PreferencesFile()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "SparkXPenPlotter");
        string file = Path.Combine(folder, "settings.json");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);

        Check("senza file", PreferencesStore.Load() == new Preferences());

        var preferences = new Preferences
        {
            PrinterAddress = "10.0.0.7:80",
            Settings = new PlotterSettings { PaperWidth = 148, PaperHeight = 105, PenOffsetX = -12.34, DrawSpeed = 900 },
            Options = new DrawingOptions { Tip = PenTip.Fine, Threshold = 33, MinStroke = 2.5, SizePercent = 80, QuarterTurns = 3, Shift = new Point2D(-12.5, 7.25) },
            TouchPoint = TouchPoint.PaperCorner,
            LastFile = @"C:\cartella\è un file.svg",
            Text = new DrawingText { Content = "due\nrighe «è»", Font = "Arial", Align = TextAlign.Right, IsWrapped = true },
            Contact = new PenContact("10.0.0.7", -3.303, new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local)) { Adjustment = -0.05 },
            Window = new WindowPlacement(-5, 10, 1200, 800, true)
        };
        PreferencesStore.Save(preferences);
        Preferences loaded = PreferencesStore.Load();
        Check("andata e ritorno", AreSame(loaded, preferences), loaded);
        string text = File.ReadAllText(file);
        Console.WriteLine(text);
        Check("nessun file temporaneo", Directory.GetFiles(folder).Length == 1);
        Check("solo i valori scelti", !text.Contains("RestZ") && !text.Contains("PaperCenter") && text.Contains("\"Fine\""));

        foreach (string damaged in new[] { "", "{", "null", "[]", "{\"Settings\":null,\"Options\":null,\"PrinterAddress\":null}", "{\"TouchPoint\":7}", "{\"Settings\":{\"BedWidth\":\"x\"}}", "\0\0\0\0" })
        {
            File.WriteAllText(file, damaged);
            Preferences usual = PreferencesStore.Load();
            Check($"file danneggiato «{damaged}»", AreSame(usual, new Preferences()), usual);
        }
        File.WriteAllText(file, "{\"PrinterAddress\":\"1.2.3.4\",\"Altro\":1}");
        Check("file parziale", AreSame(PreferencesStore.Load(), new Preferences { PrinterAddress = "1.2.3.4" }));

        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            PreferencesStore.Save(preferences); // Nothing is thrown
            DiskQueue.Finish();                 // It has been tried, before the folder is deleted
        }
        Directory.Delete(folder, true);
    }

    private static void Sources()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "disegni");
        Directory.CreateDirectory(folder);
        string Write(string name, string text)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, text);
            return path;
        }
        void ExpectProblem(string name, string path, string part)
        {
            try
            {
                DrawingSource.Load(path);
                Check(name, false, "nessun errore");
            }
            catch (DrawingException ex)
            {
                Check(name, ex.Message.Contains(part), ex.Message);
            }
        }
        ExpectProblem("file mancante", Path.Combine(folder, "manca.svg"), "non esiste più");
        ExpectProblem("immagine mancante", Path.Combine(folder, "manca.png"), "non esiste più");
        ExpectProblem("cartella mancante", Path.Combine(folder, "x", "manca.png"), "non esiste più");
        ExpectProblem("formato non supportato", Write("a.xyz", ""), "non supportato");
        ExpectProblem("formato di un programma di grafica", Write("a.pdf", ""), "esportalo come SVG");
        ExpectProblem("formato di un CAD", Write("a.dwg", ""), "salvalo come DXF");
        ExpectProblem("modello 3D", Write("a.stl", ""), "modello 3D");
        ExpectProblem("senza linee", Write("vuoto.svg", "<svg xmlns='http://www.w3.org/2000/svg'><g/></svg>"), "vuoto.svg non contiene linee da disegnare.");
        ExpectProblem("solo immagini", Write("immagini.svg", "<svg xmlns='http://www.w3.org/2000/svg'><image href='a.png'/></svg>"),
            "immagini.svg non contiene linee da disegnare. Nel file 1 immagine non viene disegnata");
        ExpectProblem("svg danneggiato", Write("rotto.svg", "<svg><line"), "Impossibile leggere");
        ExpectProblem("immagine danneggiata", Write("rotta.png", "non è un'immagine"), "rotta.png non è un'immagine, o è danneggiato");

        DrawingSource source = DrawingSource.Load(Write("ok.svg",
            "<svg xmlns='http://www.w3.org/2000/svg'><line x1='0' y1='0' x2='100' y2='0' stroke='black'/><line x1='0' y1='0' x2='0' y2='1' stroke='black'/></svg>"));
        var settings = new PlotterSettings();
        var options = new DrawingOptions();
        PlotDrawing first = source.Place(options, settings);
        Check("svg: niente scartato", first.Strokes.Sum(s => s.Count) >= 3, first.Strokes.Count);
        Check("stesso disegno se cambia la velocità", ReferenceEquals(first, source.Place(options, settings with { DrawSpeed = 900, PenLift = 5, PenOffsetX = 7 })));
        Check("disegno nuovo se cambia il foglio", !ReferenceEquals(first, source.Place(options, settings with { PaperWidth = 100 })));
        Check("svg: non è un'immagine", source is VectorFile && source.Name == "ok.svg");
        Directory.Delete(folder, true);
    }

    private static void Texts()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 àèéìòù ÀÈÉÌÒÙ çñüöäß .,;:!?'\"()[]{}<>@#%&*+-=/\\_|^~€£$°«»“”‘’–—…";
        List<string> missing = StrokeFont.Instance.FindMissing(alphabet).ToList();
        Check("penna: tutti i caratteri comuni", missing.Count == 0, string.Join(" ", missing));
        Check("penna: a capo e tabulazioni non mancano", !StrokeFont.Instance.FindMissing("a\r\nb\tc").Any());
        List<string> unknown = StrokeFont.Instance.FindMissing("a漢漢字🚀").ToList();
        Check("penna: caratteri che mancano, una volta sola", unknown.SequenceEqual(new[] { "漢", "字", "🚀" }), string.Join(" ", unknown));
        Check("penna: le faccine diventano un sorriso", !StrokeFont.Instance.FindMissing("😀🙂❤").Any()
            && StrokeFont.Instance.Write("😀").Count == StrokeFont.Instance.Write("☺").Count);
        Check("penna: solo caratteri che mancano", new[] { false, true }.All(isWrapped =>
            new WrittenText(new DrawingText { Content = "漢字", IsWrapped = isWrapped }).Place(new DrawingOptions(), new PlotterSettings()).IsEmpty));

        foreach (string? font in new[] { null, "Arial", "Segoe Script", "Un carattere che non esiste" })
        {
            string name = font ?? "penna";
            ILettering lettering = font == null ? StrokeFont.Instance : new OutlineFont(font);
            foreach (char letter in "AEHILTXZ")
            {
                if (font == "Segoe Script") break; // Its capital letters are not all equally high
                List<VectorPath> strokes = lettering.Write(letter.ToString());
                double top = strokes.Min(stroke => stroke.Min(point => point.Y));
                double bottom = strokes.Max(stroke => stroke.Max(point => point.Y));
                Check($"{name}: «{letter}» alta 14", Math.Abs(top) < 0.25 && Math.Abs(bottom - 14) < 0.25, $"{top:F2} {bottom:F2}");
            }
            double single = lettering.Measure("prova");
            Check($"{name}: larghezza della riga", lettering.Measure("prova prova") > 2 * single, single);
            Check($"{name}: riga vuota", lettering.Write("").Count == 0 && lettering.Measure("") < 0.001, lettering.Measure(""));
            Check($"{name}: solo spazi", lettering.Write("   ").Count == 0);
        }

        // Every size and every sheet: the text stays inside the margins and is as large as they allow
        string[] contents =
        {
            "a", "Ciao", "Ciao mondo", "riga uno\nriga due\n\nriga quattro", "\n\nin mezzo\n\n", "gjpqy", "   rientro",
            "parolalunghissimasenzaspazichenonsipuòdividere e poi altre parole corte per riempire la riga",
            string.Join(' ', Enumerable.Repeat("Lorem ipsum dolor sit amet", 40))
        };
        foreach (string content in contents)
        foreach (string? font in new[] { null, "Arial" })
        foreach (bool isWrapped in new[] { false, true })
        foreach ((double paperWidth, double paperHeight) in new[] { (200.0, 150.0), (105.0, 148.0), (250.0, 40.0) })
        foreach (int turns in new[] { 0, 1 })
        foreach (int percent in new[] { 100, 35 })
        {
            var settings = new PlotterSettings { PaperWidth = paperWidth, PaperHeight = paperHeight };
            var options = new DrawingOptions { QuarterTurns = turns, SizePercent = percent };
            var text = new DrawingText { Content = content, Font = font, IsWrapped = isWrapped };
            PlotDrawing drawing = new WrittenText(text).Place(options, settings);
            string name = $"testo «{content[..Math.Min(12, content.Length)]}» {font} a capo {isWrapped} {paperWidth}×{paperHeight} rotazioni {turns} {percent}%";
            double freeWidth = paperWidth - 30;
            double freeHeight = paperHeight - 30;
            Check(name + ": non è vuoto", !drawing.IsEmpty);
            Check(name + ": nei margini", drawing.Width <= freeWidth + 0.02 && drawing.Height <= freeHeight + 0.02, $"{drawing.Width} × {drawing.Height}");
            Check(name + ": al centro", Math.Abs(drawing.MinX + drawing.MaxX - 260) < 0.05 && Math.Abs(drawing.MinY + drawing.MaxY - 260) < 0.05);
            if (!isWrapped && percent == 100)
            {
                Check(name + ": grande quanto il foglio", Math.Abs(drawing.Width - freeWidth) < 0.05 || Math.Abs(drawing.Height - freeHeight) < 0.05, $"{drawing.Width} × {drawing.Height}");
            }
            if (isWrapped && percent == 100)
            {
                PlotDrawing whole = new WrittenText(text with { IsWrapped = false }).Place(options, settings);
                Check(name + ": andando a capo non rimpicciolisce", drawing.Scale > whole.Scale * 0.98, $"{whole.Scale} -> {drawing.Scale}");
            }
        }

        // Aligned rows: each one reaches the side chosen
        foreach ((TextAlign align, bool isLeft, bool isRight) in new[] { (TextAlign.Left, true, false), (TextAlign.Right, false, true) })
        {
            var text = new DrawingText { Content = "HHHHHHHH\nHH", Align = align };
            (List<List<VectorPath>> texts, double? scale) = TextVectorizer.Write(text, new[] { text.Content }, 170, 120, 100);
            List<VectorPath> strokes = texts[0];
            List<VectorPath> second = strokes.Where(stroke => stroke.Min(point => point.Y) > 14.5).ToList();
            double left = second.Min(stroke => stroke.Min(point => point.X)) - strokes.Min(stroke => stroke.Min(point => point.X));
            double right = strokes.Max(stroke => stroke.Max(point => point.X)) - second.Max(stroke => stroke.Max(point => point.X));
            Check($"allineamento {align}", scale == null && (Math.Abs(left) < 0.01) == isLeft && (Math.Abs(right) < 0.01) == isRight, $"{left} {right}");
        }

        foreach (string empty in new[] { "", " ", "\n", " \n \t" })
        foreach (bool isWrapped in new[] { false, true })
        {
            var source = new WrittenText(new DrawingText { Content = empty, IsWrapped = isWrapped });
            Check("testo vuoto", source.Place(new DrawingOptions(), new PlotterSettings()).IsEmpty && source.Name == "Testo" && source.Warning == null, source.Name);
        }
        var named = new WrittenText(new DrawingText { Content = "Una frase lunga che non sta nel titolo 漢" });
        Check("testo: nome accorciato", named.Name == "Testo «Una frase lunga che non…»" && named.FileName == "Testo", named.Name);
        Check("testo: avviso", named.Warning != null && named.Warning.Contains("漢"), named.Warning);
        var emoji = new WrittenText(new DrawingText { Content = "12345678901234567890123😀 e poi altro" });
        Check("testo: un'emoji non si divide", !emoji.Name.Any(c => char.IsHighSurrogate(c)) || emoji.Name.Contains("😀"), emoji.Name);
    }

    private static void Shading()
    {
        const double width = 170;
        const double height = 120;
        ImageStyle[] styles = { ImageStyle.Hatching, ImageStyle.Waves };
        GrayImage Make(int columns, int rows, Func<int, int, double> level)
        {
            var pixels = new byte[columns * rows];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)Math.Clamp(level(i % columns, i / columns), 0, 255);
            return new GrayImage(pixels, columns, rows);
        }
        double Length(IEnumerable<VectorPath> strokes) => strokes.Sum(stroke => stroke.TotalLength);
        bool IsInside(IEnumerable<VectorPath> strokes, double w, double h) => strokes.SelectMany(stroke => stroke)
            .All(pt => pt.X >= -1e-9 && pt.X <= w + 1e-9 && pt.Y >= -1e-9 && pt.Y <= h + 1e-9);

        foreach (ImageStyle style in styles)
        {
            foreach (PenTip tip in Enum.GetValues<PenTip>())
            {
                DrawingOptions options = new DrawingOptions { Style = style }.For(tip);
                string name = $"{style} {tip}";
                Check($"{name}: bianco vuoto", ImageShader.Shade(Make(300, 200, (_, _) => 255), options, width, height).Count == 0);
                Check($"{name}: un pixel bianco", ImageShader.Shade(Make(1, 1, (_, _) => 255), options, width, height).Count == 0);

                List<VectorPath> pixel = ImageShader.Shade(Make(1, 1, (_, _) => 0), options, width, height);
                var square = new PlotDrawing(pixel);
                Check($"{name}: un pixel nero è un quadrato", square.Width > 115 && square.Height > 115 && IsInside(pixel, 120, 120), $"{square.Width} {square.Height}");

                // Thin black lines on white paper: the paper must stay white, whatever the share of black is
                List<VectorPath> drawn = ImageShader.Shade(
                    Make(1000, 700, (x, y) => x is < 8 or > 991 || y is < 8 or > 691 ? 0 : 255), options, width, height);
                double inTheMiddle = drawn.SelectMany(stroke => stroke).Count(pt => pt.X is > 30 and < 140 && pt.Y is > 30 and < 90);
                Check($"{name}: la carta resta bianca", inTheMiddle == 0 && drawn.Count > 0, $"{inTheMiddle} di {drawn.Count}");

                // A dark square far from the borders is all there is to draw
                List<VectorPath> cropped = ImageShader.Shade(
                    Make(900, 900, (x, y) => x is >= 600 and < 700 && y is >= 100 and < 150 ? 20 : 255), options, width, height);
                var box = new PlotDrawing(cropped);
                Check($"{name}: il bianco attorno non conta", box.Width > 160 && box.Height > 75 && IsInside(cropped, 170, 85.0001), $"{box.Width} {box.Height}");

                // From white to black in ten vertical bands: each has more ink than the one before
                GrayImage bands = Make(1000, 700, (x, _) => 255 - x / 100 * 28);
                List<VectorPath> shaded = ImageShader.Shade(bands, options, width, height);
                Check($"{name}: nei margini", IsInside(shaded, width, height));
                var ink = new double[10];
                foreach (VectorPath stroke in shaded)
                {
                    for (int i = 1; i < stroke.Count; i++)
                    {
                        // Divided into small pieces, each in its band. The first band is white: it has been left out
                        double pieces = Math.Ceiling(stroke[i - 1].DistanceTo(stroke[i]) / 0.2);
                        for (int piece = 0; piece < pieces; piece++)
                        {
                            double x = stroke[i - 1].X + (stroke[i].X - stroke[i - 1].X) * (piece + 0.5) / pieces;
                            ink[1 + Math.Min(8, (int)(x / (900 * height / 700) * 9))] += stroke[i - 1].DistanceTo(stroke[i]) / pieces;
                        }
                    }
                }
                bool isGrowing = Enumerable.Range(2, 8).All(i => ink[i] > ink[i - 1] * 0.98) && ink[9] > ink[1] * 2;
                Check($"{name}: più scuro, più inchiostro", isGrowing, string.Join(" ", ink.Select(value => $"{value:0}")));

                double before = 0;
                foreach (int threshold in new[] { 140, 100, 60, 20 })
                {
                    double length = Length(ImageShader.Shade(bands, options with { Threshold = threshold }, width, height));
    Check($"{name}: più dettaglio, più linee ({threshold})", length > before * 1.1, $"{before:0} -> {length:0}");
                    before = length;
                }
                if (style == ImageStyle.Hatching)
                {
                    Check($"{name}: niente trattini", shaded.All(stroke => stroke.Count == 2 && stroke.TotalLength >= 2 * options.TipWidth - 0.2));
                }

                // Almost the same gray everywhere: the noise is not a drawing
                var random = new Random(5);
                GrayImage plain = Make(600, 400, (_, _) => 128 + random.Next(-3, 4));
                List<VectorPath> plainLines = ImageShader.Shade(plain, options, width, height);
                Check($"{name}: il rumore non si vede", plainLines.Count < 800, plainLines.Count);

                // Extreme proportions and small spaces
                foreach ((int columns, int rows) in new[] { (1000, 1), (1, 1000), (3, 2), (1400, 10) })
                {
                    foreach (double size in new[] { 1, 0.1 })
                    {
                        List<VectorPath> strange = ImageShader.Shade(Make(columns, rows, (_, _) => 0), options, width * size, height * size);
                        Check($"{name}: {columns} × {rows} al {size:0%}", IsInside(strange, width * size, height * size) && strange.All(s => s.Count > 1));
                    }
                }
            }
        }

        // The whole way, from the file to the sheet
        string path = Path.Combine(AppContext.BaseDirectory, "sfumature.bmp");
        const int side = 300;
        using (var file = new BinaryWriter(File.Create(path)))
        {
            // 8 bits per pixel, from white to black
            int stride = (side + 3) / 4 * 4;
            file.Write((byte)'B');
            file.Write((byte)'M');
            file.Write(54 + 1024 + stride * side);
            file.Write(0);
            file.Write(54 + 1024);
            file.Write(40);
            file.Write(side);
            file.Write(side);
            file.Write((short)1);
            file.Write((short)8);
            for (int i = 0; i < 6; i++) file.Write(0);
            for (int i = 0; i < 256; i++) file.Write(i * 0x10101);
            for (int y = 0; y < side; y++) for (int x = 0; x < stride; x++) file.Write((byte)(255 - x * 255 / stride));
        }
        DrawingSource source = DrawingSource.Load(path);
        var settings = new PlotterSettings();
        foreach (ImageStyle style in Enum.GetValues<ImageStyle>())
        {
            for (int turns = 0; turns < 4; turns++)
            {
                foreach (int size in new[] { 100, 40 })
                {
                    var options = new DrawingOptions { Style = style, QuarterTurns = turns, SizePercent = size, Threshold = 20, MinStroke = 1 };
                    PlotDrawing drawing = source.Place(options, settings);
                    string name = $"dal file: {style}, girata {turns}, {size}%";
                    if (style != ImageStyle.Edges)
                    {
                        double fill = Math.Max(drawing.Width / (1.7 * size), drawing.Height / (1.2 * size));
                        Check($"{name}: grande quanto deve", fill is > 0.9 and < 1.0001, $"{drawing.Width} × {drawing.Height}");
                    }
                    Check($"{name}: al centro", drawing.IsEmpty || Math.Abs((drawing.MinX + drawing.MaxX) / 2 - 130) < 0.02 && Math.Abs((drawing.MinY + drawing.MaxY) / 2 - 130) < 0.02);
                    Check($"{name}: ricordato", ReferenceEquals(drawing, source.Place(options with { }, settings)));
                }
            }
        }
        Check("lo stile cambia il disegno", !ReferenceEquals(
            source.Place(new DrawingOptions { Style = ImageStyle.Waves }, settings), source.Place(new DrawingOptions { Style = ImageStyle.Hatching }, settings)));
        File.Delete(path);

        var noise = new Random(1);
        GrayImage large = Make(1400, 1400, (x, y) => 128 + 100 * Math.Sin(x / 40.0) * Math.Cos(y / 55.0) + noise.Next(-20, 20));
        foreach (ImageStyle style in styles)
        {
            DrawingOptions options = new DrawingOptions { Style = style }.For(PenTip.Detailed);
            var watch = Stopwatch.StartNew();
            List<VectorPath> strokes = ImageShader.Shade(large, options, 230, 230);
            long shadeTime = watch.ElapsedMilliseconds;
            PlotDrawing placed = DrawingLayout.Place(strokes, options, new PlotterSettings { PaperWidth = 260, PaperHeight = 260 }, exactScale: 1);
            Console.WriteLine($"{style} 1400 × 1400, 230 mm: {strokes.Count} tratti in {shadeTime} ms, ordinati in {watch.ElapsedMilliseconds - shadeTime} ms");
            Check($"{style}: veloce", watch.ElapsedMilliseconds < 3000, watch.ElapsedMilliseconds);
            Check($"{style}: sta sul foglio", placed.Width <= 230.01 && placed.Height <= 230.01);
        }
    }

    private static void Colors()
    {
        (string Written, int? Expected)[] written =
        {
            ("none", null), ("transparent", null), ("NONE", null), ("#f00", 0xff0000), ("#F008", 0xff0000), ("#f000", null),
            ("#12ab9F", 0x12ab9f), ("#12ab9f80", 0x12ab9f), ("#12ab9f00", null), ("#12", 0), ("#zzzzzz", 0), ("#", 0),
            ("red", 0xff0000), ("Red", 0xff0000), ("lightgrey", 0xd3d3d3), ("darkslategray", 0x2f4f4f), ("lime", 0x00ff00),
            ("rgb(255, 128, 0)", 0xff8000), ("rgb(100%,50%,0%)", 0xff8000), ("rgba(1,2,3,0)", null), ("rgba(1,2,3,.5)", 0x010203),
            ("rgb(1 2 3 / 0%)", null), ("rgb(1 2 3 / 40%)", 0x010203), ("rgb(300,-5,1.4)", 0xff0001), ("rgb(1,2)", 0),
            ("hsl(0,100%,50%)", 0xff0000), ("hsl(120, 100%, 25%)", 0x008000), ("hsl(-120,100%,50%)", 0x0000ff),
            ("hsl(600deg 100% 50%)", 0x0000ff), ("hsla(60,100%,50%,0)", null), ("hsl(30,100%,50%)", 0xff8000),
            ("url(#gradient)", 0), ("context-fill", 0), ("che ne so", 0), ("", 0), ("rgb(1e2,0,0)", 0x640000)
        };
        foreach ((string text, int? expected) in written)
        {
            Check($"colore «{text}»", SvgColor.Read(text) == expected, $"{SvgColor.Read(text):x} invece di {expected:x}");
        }

        const string line = "<path class='a b' id='uno' d='M0 0L9 9'/>";
        (string Name, string Body, int[] Expected)[] cases =
        {
            ("nero", line, new[] { 0 }),
            ("attributo", "<path stroke='red' d='M0 0L9 9'/>", new[] { 0xff0000 }),
            ("il tratto prima del riempimento", "<path stroke='red' fill='blue' d='M0 0L9 9'/>", new[] { 0xff0000 }),
            ("solo riempimento", "<path stroke='none' fill='blue' d='M0 0L9 9'/>", new[] { 0x0000ff }),
            ("ereditato", "<g stroke='red'><g><path d='M0 0L9 9'/></g></g>", new[] { 0xff0000 }),
            ("currentColor", "<g color='red' stroke='currentColor'><path d='M0 0L9 9'/><path color='lime' stroke='currentcolor' d='M0 0L9 9'/></g>", new[] { 0xff0000, 0x00ff00 }),
            ("style vince", "<path stroke='red' style='stroke: lime !important' d='M0 0L9 9'/>", new[] { 0x00ff00 }),
            ("classe", $"<style>.a{{stroke:red}}</style>{line}", new[] { 0xff0000 }),
            ("vince l'ultima classe", $"<style>.b{{stroke:red}} .a{{stroke:lime}}</style>{line}", new[] { 0x00ff00 }),
            ("vince l'id", $"<style>#uno{{stroke:red}} .a{{stroke:lime}}</style>{line}", new[] { 0xff0000 }),
            ("elenco di selettori", $"<style>rect, .a , .z{{stroke:red;}}</style>{line}", new[] { 0xff0000 }),
            ("commenti", $"<style>/* .a{{stroke:lime}} */ .a{{/*x*/stroke:red}}</style>{line}", new[] { 0xff0000 }),
            ("in un CDATA", $"<style><![CDATA[ <!-- .a{{stroke:red}} --> ]]></style>{line}", new[] { 0xff0000 }),
            ("dopo un import", $"<style>@import url('x.css'); .a{{stroke:red}}</style>{line}", new[] { 0xff0000 }),
            ("dentro @media", $"<style>.a{{stroke:red}} @media print {{ .a{{stroke:lime}} }} .z{{fill:none}}</style>{line}", new[] { 0xff0000 }),
            ("discendente", $"<style>g .a{{stroke:red}} g>path.b{{stroke:lime}}</style><g>{line}</g><g><g>{line}</g></g>{line}", new[] { 0x00ff00, 0x00ff00, 0 }),
            ("figlio diretto", $"<style>#x > .a{{stroke:red}}</style><g id='x'>{line}<g>{line}</g></g>", new[] { 0xff0000, 0 }),
            ("prefisso di Inkscape", "<path xmlns:i='http://i' i:stroke='red' stroke='lime' d='M0 0L9 9'/>", new[] { 0x00ff00 }),
            ("nascosto da una classe", $"<style>.a{{display:none}}</style>{line}<path d='M0 0L9 9'/>", new[] { 0 }),
            ("trasparente", "<path opacity='0' d='M0 0L9 9'/><g style='opacity:0.0'><path d='M0 0L9 9'/></g><path opacity='.5' d='M0 0L9 9'/>", new[] { 0 }),
            ("niente di dipinto", $"<style>.a{{fill:none}}</style>{line}<path stroke='red' d='M0 0L9 9'/>", new[] { 0xff0000 }),
            ("passaggio del mouse", $"<style>.a:hover{{display:none}} .a{{stroke:red}}</style>{line}", new[] { 0xff0000 }),
            ("non capito: niente escluso", $"<style>.a[x]{{display:none}} .b{{display:none}}</style>{line}", new[] { 0 }),
            ("non capito ma senza effetto", $"<style>.a[x]{{stroke-width:2}} .b{{display:none}}</style>{line}<path stroke='red' d='M0 0L9 9'/>", new[] { 0xff0000 }),
            ("usato altrove", "<defs><path id='p' d='M0 0L9 9'/></defs><use href='#p' stroke='red'/><use href='#p' stroke='lime'/>", new[] { 0xff0000, 0x00ff00 }),
            ("sfondo con foglio di stile", "<style>.s{fill:#eee} .a{stroke:red;fill:none}</style><rect class='s' width='300' height='150'/><rect class='a' width='300' height='150'/>", new[] { 0xff0000 }),
        };
        foreach ((string name, string body, int[] expected) in cases)
        {
            int[] colors = SvgParser.ParseSvg($"<svg xmlns='http://www.w3.org/2000/svg'>{body}</svg>").Lines.Select(path => path.Color).ToArray();
            Check($"colori: {name}", colors.SequenceEqual(expected), string.Join(" ", colors.Select(color => color.ToString("x6"))));
        }

        static VectorPath Colored(int color, double length) =>
            new(new[] { new Point2D(0, 0), new Point2D(length, 0) }) { Color = color };
        void ExpectPens(string name, string expected, params VectorPath[] lines)
        {
            string names = string.Join(", ", new PenSet(lines).Colors.Select(pen => pen.Name + (pen.IsWhite ? "!" : "")));
            Check($"penne: {name}", names == expected, names);
        }
        ExpectPens("nessuna", "");
        ExpectPens("una", "rosso", Colored(0xff0000, 5));
        ExpectPens("dal chiaro allo scuro", "bianco!, giallo, verde, rosso, blu, nero", Colored(0, 1), Colored(0x0000ff, 1),
            Colored(0xff0000, 1), Colored(0x00a000, 1), Colored(0xffff00, 1), Colored(0xffffff, 1));
        ExpectPens("simili unite", "rosso, nero", Colored(0xff0000, 5), Colored(0xe01010, 2), Colored(0x101010, 5), Colored(0, 6));
        ExpectPens("due verdi", "verde chiaro, verde scuro", Colored(0x40ff40, 5), Colored(0x006000, 5));
        ExpectPens("tre grigi", "grigio 1, grigio 2, grigio 3", Colored(0xc0c0c0, 5), Colored(0x808080, 5), Colored(0x505050, 5));
        ExpectPens("nomi", "rosa, arancione, azzurro, marrone, fucsia, viola", Colored(0xffb6c1, 1), Colored(0xffa500, 1),
            Colored(0x38bdf8, 1), Colored(0xff00ff, 1), Colored(0x8b4513, 1), Colored(0x6a0dad, 1));
        var pens = new PenSet(new[] { Colored(0xff0000, 5), Colored(0xe01010, 2), Colored(0, 1) });
        Check("penne: la più usata dà il colore", pens.FindPen(0xe01010)?.Rgb == 0xff0000 && pens.FindPen(0)?.Rgb == 0 && pens.FindPen(0x00ff00) == null);

        // One pen after the other, every line ends up where it would be with a single pen
        string file = WriteFile("colori.svg", "<svg xmlns='http://www.w3.org/2000/svg' fill='none'>" +
            "<path stroke='red' d='M0 0L50 5'/><path stroke='#e00' d='M7 7L9 9'/><path stroke='blue' d='M100 20L70 60L10 80'/><path stroke='yellow' d='M40 90L41 33'/></svg>");
        DrawingSource source = DrawingSource.Load(file);
        IReadOnlyList<PenColor> needed = source.GetPens(new DrawingOptions());
        Check("tre penne", needed.Select(pen => pen.Name).SequenceEqual(new[] { "giallo", "rosso", "blu" }), string.Join(" ", needed));
        foreach (DrawingOptions options in new[] { new DrawingOptions(), new DrawingOptions { QuarterTurns = 1, SizePercent = 60 }, new DrawingOptions { IsRealSize = true } })
        {
            static HashSet<string> Describe(IEnumerable<VectorPath> strokes) =>
                strokes.Select(stroke => string.Join(" ", stroke[0].X < stroke[^1].X ? stroke : stroke.AsEnumerable().Reverse())).ToHashSet();
            var settings = new PlotterSettings();
            PlotDrawing whole = source.Place(options, settings);
            Check("con una penna non mancano linee", whole.Strokes.Count == 4 && whole.Others.Count == 0);
            var found = new HashSet<string>();
            foreach (PenColor pen in needed)
            {
                PlotDrawing part = source.Place(options with { Color = pen.Rgb }, settings);
                Check($"{pen.Name}: le altre linee non sono sue", part.Strokes.Count + part.Others.Count == 4 && part.Strokes.Count == (pen.Name == "rosso" ? 2 : 1), part.Strokes.Count);
                Check($"{pen.Name}: stesso posto", (part.MinX, part.MaxX, part.MinY, part.MaxY, part.Scale) == (whole.MinX, whole.MaxX, whole.MinY, whole.MaxY, whole.Scale));
                Check($"{pen.Name}: le altre sono quelle rimaste", Describe(part.Others.Concat(part.Strokes)).SetEquals(Describe(whole.Strokes)));
                found.UnionWith(Describe(part.Strokes));
            }
            Check("tutte le linee, una volta sola", found.SetEquals(Describe(whole.Strokes)), string.Join(" | ", found));
        }
        Check("un colore che non c'è: niente da disegnare", source.Place(new DrawingOptions { Color = 0x123456 }, new PlotterSettings()).IsEmpty);

        // Going back to a color, its drawing is the one that may already be on the sheet
        var yellow = new DrawingOptions { Color = needed[0].Rgb };
        PlotDrawing first = source.Place(yellow, new PlotterSettings());
        PlotDrawing other = source.Place(yellow with { Color = needed[1].Rgb }, new PlotterSettings());
        Check("un altro colore è un altro disegno", first != other);
        Check("di nuovo il primo: lo stesso disegno", source.Place(yellow, new PlotterSettings { PenOffsetX = 3, PenLift = 9 }) == first);
        Check("un'altra grandezza: non è lo stesso", source.Place(yellow with { SizePercent = 50 }, new PlotterSettings()) != first);
        Check("tornando alla prima è rifatto", source.Place(yellow, new PlotterSettings()) != first);
        Check("un altro disegno: di nuovo tutto insieme", new DrawingOptions { Color = 5 }.ForAnotherDrawing().Color == null);
        File.Delete(file);
    }

    /// <summary>Which areas of a file have something inside, and what.</summary>
    private static void ShapesInSvg()
    {
        void Expect(string name, string body, params string[] expected)
        {
            VectorContent content = ReadSvg(body);
            string[] found = content.Shapes
                .Select(shape => $"{shape.First}+{shape.Count} {shape.Color:x6}{(shape.IsEvenOdd ? " evenodd" : "")}")
                .ToArray();
            Check($"forme: {name}", found.SequenceEqual(expected), string.Join(" | ", found));
        }
        const string box = "x='10' y='10' width='50' height='50'";
        Expect("nessun colore scritto: nero", $"<rect {box}/>", "0+1 000000");
        Expect("tutte le forme chiuse",
            "<circle cx='50' cy='50' r='9' fill='red'/><ellipse cx='50' cy='50' rx='9' ry='4' fill='#00f'/>" +
            "<polygon points='0,0 9,0 9,9' fill='lime'/><path d='M0 0H9V9Z' fill='#fff'/>",
            "0+1 ff0000", "1+1 0000ff", "2+1 00ff00", "3+1 ffffff");
        Expect("le aperte sono chiuse da chi le colora", "<polyline points='0,0 9,0 9,9' fill='red'/><path d='M0 0H9V9' fill='red'/>", "0+1 ff0000", "1+1 ff0000");
        Expect("più contorni, una forma", "<path d='M0 0H90V90H0Z M20 20H40V40H20Z M50 50H60V60H50Z'/>", "0+3 000000");
        Expect("le linee dritte non hanno un interno",
            "<path d='M0 0L50 50'/><path d='M0 0H9H50H7'/><polyline points='1,1 5,5 9,9'/><line x2='50' y2='20' stroke='red' fill='red'/>");
        Expect("una dritta in mezzo alle altre non conta", "<path d='M0 0L50 50'/><path d='M0 0H9V9Z'/>", "1+1 000000");
        Expect("senza riempimento", $"<rect {box} fill='none' stroke='red'/><rect {box} fill='transparent' stroke='red'/><rect {box} fill-opacity='0' stroke='red'/>");
        Expect("nascoste", $"<rect {box} display='none'/><rect {box} visibility='hidden'/><g opacity='0'><rect {box}/></g><defs><rect {box}/></defs>");
        Expect("lo sfondo non si disegna", $"<rect width='400' height='300' fill='#eee'/><rect {box}/>", "0+1 000000");
        Expect("lo sfondo con un bordo è una cornice", "<rect width='400' height='300' fill='#eee' stroke='red'/>", "0+1 eeeeee");
        Expect("fogli di stile", $"<style>.a {{ fill: #0a0; fill-rule: evenodd }}</style><rect class='a' {box}/>", "0+1 00aa00 evenodd");
        Expect("regola ereditata", $"<g fill-rule='evenodd'><rect {box}/><rect {box} fill-rule='nonzero'/><g style='fill-rule:nonzero'><rect {box}/></g></g><rect {box}/>",
            "0+1 000000 evenodd", "1+1 000000", "2+1 000000", "3+1 000000");
        Expect("quasi trasparenti: conta ciò che c'è sotto",
            $"<rect {box} opacity='0.4'/><rect {box} fill-opacity='30%'/><g opacity='0.6'><rect {box} opacity='0.7'/></g><g fill-opacity='.2'><rect {box}/></g>");
        Expect("poco trasparenti",
            $"<rect {box} opacity='0.6'/><rect {box} fill-opacity='70%'/><g opacity='0.8'><rect {box} opacity='0.8'/></g><g fill-opacity='.2'><rect {box} fill-opacity='1'/></g>",
            "0+1 000000", "1+1 000000", "2+1 000000", "3+1 000000");
        Expect("usate più volte", $"<defs><path id='a' d='M0 0H9V9Z'/></defs><use href='#a' fill='red'/><use xlink:href='#a' x='50'/>", "0+1 ff0000", "1+1 000000");
        Expect("colore del testo", $"<g color='#123456'><rect {box} fill='currentColor'/></g>", "0+1 123456");
        Expect("figura vuota prima", "<path d=''/><path d='M5 5'/><rect width='0' height='9'/><path d='M0 0H9V9Z'/>", "0+1 000000");

        // A pen has a single color: a gradient becomes its average
        const string stops = "<stop offset='0' stop-color='#ff0000'/><stop offset='1' stop-color='#0000ff'/>";
        void ExpectGradient(string name, string defs, string fill, params string[] expected) =>
            Expect($"sfumatura {name}", $"<defs>{defs}</defs><rect {box} fill='{fill}'/>", expected);
        ExpectGradient("media", $"<linearGradient id='g'>{stops}</linearGradient>", "url(#g)", "0+1 800080");
        ExpectGradient("fra virgolette", $"<radialGradient id='g'>{stops}</radialGradient>", "url(&quot;#g&quot;)", "0+1 800080");
        ExpectGradient("con i colori di un'altra", $"<linearGradient id='g' href='#h'/><linearGradient id='h' xlink:href='#i'/><linearGradient id='i'>{stops}</linearGradient>", "url(#g)", "0+1 800080");
        ExpectGradient("che gira su se stessa", "<linearGradient id='g' href='#h'/><linearGradient id='h' href='#g'/>", "url(#g)", "0+1 000000");
        ExpectGradient("che non c'è: il colore di riserva", "", "url(#g) #00ff00", "0+1 00ff00");
        ExpectGradient("che non c'è", "", "url(#g)", "0+1 000000");
        ExpectGradient("in uno stile", "<linearGradient id='g'><stop style='stop-color:#204060'/></linearGradient>", "url(#g)", "0+1 204060");
        ExpectGradient("che svanisce", "<linearGradient id='g'><stop stop-color='red'/><stop stop-color='red' stop-opacity='0'/></linearGradient>", "url(#g)", "0+1 ff0000");
        ExpectGradient("quasi invisibile", "<linearGradient id='g'><stop stop-color='red' stop-opacity='.1'/><stop stop-color='red' stop-opacity='0'/></linearGradient>", "url(#g)");
        ExpectGradient("di un motivo", "<pattern id='g'><rect width='5' height='5'/></pattern>", "url(#g)", "0+1 000000");

        // The outline of a letter with its holes is a single shape
        VectorContent text = ReadSvg("<text x='50' y='200' font-size='100' font-family='Arial' fill='#00f'>O8i</text>");
        Check("forme: un testo", text.Shapes.Count == 1 && text.Shapes[0].Count == text.Lines.Count && text.Shapes[0].Color == 0xff, string.Join(" | ", text.Shapes));
        Check("forme: contorni di un testo", text.Lines.Count == 2 + 3 + 2, text.Lines.Count);
        Check("forme: testo senza riempimento", ReadSvg("<text x='50' y='200' font-size='100' fill='none' stroke='red'>O</text>").Shapes.Count == 0);
    }

    /// <summary>Whether a point is inside some closed lines, found by counting the turns around it.</summary>
    private static bool IsInside(IEnumerable<VectorPath> outlines, bool isEvenOdd, Point2D pt)
    {
        int turns = 0;
        foreach (VectorPath outline in outlines)
        {
            for (int i = 0; i < outline.Count; i++)
            {
                (Point2D a, Point2D b) = (outline[i], outline[(i + 1) % outline.Count]);
                if ((a.Y <= pt.Y) == (b.Y <= pt.Y)) continue;
                if (a.X + (pt.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X) <= pt.X) turns += b.Y > a.Y ? 1 : -1;
            }
        }
        return isEvenOdd ? turns % 2 != 0 : turns != 0;
    }

    private static void MapOfShapes()
    {
        var random = new Random(7);
        int points = 0;
        for (int round = 0; round < 60; round++)
        {
            var lines = new List<VectorPath>();
            var shapes = new List<Shape>();
            for (int i = random.Next(1, 12); i > 0; i--)
            {
                int first = lines.Count;
                double size = random.Next(1, 30);
                var place = new Point2D(random.NextDouble() * 50, random.NextDouble() * 50);
                for (int k = random.Next(1, 4); k > 0; k--)
                {
                    lines.Add(new VectorPath(Enumerable.Range(0, random.Next(3, 9)).Select(_ => new Point2D(
                        Math.Round(place.X + random.NextDouble() * size, 2), Math.Round(place.Y + random.NextDouble() * size, 2)))));
                }
                shapes.Add(new Shape(first, lines.Count - first, 0, random.Next(2) == 0));
            }

            var map = new ShapeMap(lines, shapes);
            var bounds = new PlotDrawing(lines);
            string wrong = "";
            for (double x = bounds.MinX - 0.35; x < bounds.MaxX + 0.5; x += 0.7)
            {
                for (double y = bounds.MinY - 0.35; y < bounds.MaxY + 0.5; y += 0.7)
                {
                    var middle = new Point2D(
                        bounds.MinX + (Math.Floor((x - bounds.MinX) / map.PixelSize) + 0.5) * map.PixelSize,
                        bounds.MinY + (Math.Floor((y - bounds.MinY) / map.PixelSize) + 0.5) * map.PixelSize);
                    int expected = shapes.FindLastIndex(shape => IsInside(shape.FindOutlines(lines), shape.IsEvenOdd, middle));
                    points++;
                    if (map.FindAt(middle) != expected) wrong += $" {middle}: {map.FindAt(middle)} invece di {expected}";
                }
            }
            Check($"mappa a caso {round}", wrong == "", wrong[..Math.Min(wrong.Length, 200)]);
        }
        Check("mappa: abbastanza punti", points > 50000, points);

        // Squares side by side leave nothing between them, and do not go over the others
        var tiles = new List<VectorPath>();
        for (int i = 0; i < 100; i++)
        {
            (double x, double y) = (i % 10 * 1.23, i / 10 * 1.23);
            tiles.Add(new VectorPath { new(x, y), new(x + 1.23, y), new(x + 1.23, y + 1.23), new(x, y + 1.23) });
        }
        var tileMap = new ShapeMap(tiles, Enumerable.Range(0, 100).Select(i => new Shape(i, 1)).ToList());
        bool isFull = Enumerable.Range(0, 122 * 122).All(i => tileMap.FindAt(new Point2D(0.05 + i % 122 * 0.1, 0.05 + i / 122 * 0.1)) >= 0);
        Check("mappa: nessun vuoto fra forme vicine", isFull);

        // Outside, on the border and in the sizes that are not usual
        var one = new ShapeMap(new[] { Line(0, 0, 10, 0, 10, 10, 0, 10) }, new[] { new Shape(0, 1) });
        Check("mappa: fuori", one.FindAt(new Point2D(-0.01, 5)) < 0 && one.FindAt(new Point2D(5, 10.01)) < 0 && one.FindAt(new Point2D(1e9, -1e9)) < 0);
        Check("mappa: intorno al bordo", one.FindAround(new Point2D(0.02, 5)) == (-1, 0) && one.FindAround(new Point2D(5, 5)) == (0, 0) && one.FindAround(new Point2D(-1, -1)) == (-1, -1));
        Check("mappa: forma senza larghezza", new ShapeMap(new[] { Line(3, 0, 3, 10, 3, 5) }, new[] { new Shape(0, 1) }).FindAt(new Point2D(3, 5)) < 0);
        Check("mappa: forma di un punto", new ShapeMap(new[] { Line(3, 3, 3, 3, 3, 3) }, new[] { new Shape(0, 1) }).FindAt(new Point2D(3, 3)) < 0);
        var large = new ShapeMap(new[] { Line(0, 0, 1000, 0, 1000, 900, 0, 900) }, new[] { new Shape(0, 1) });
        Check("mappa: un foglio enorme sta in memoria", large.PixelSize is > 0.2 and < 0.3 && large.FindAt(new Point2D(999, 899)) == 0, large.PixelSize);
    }

    #region Filling

    // The drawings of these tests are always 100 × 100 mm, as their files: the two lines in the corners see to it
    private const string Corners = "<path d='M0 0H1M99 100H100' fill='none' stroke='black'/>";
    private static readonly PlotterSettings FillingSheet = new() { PaperWidth = 130, PaperHeight = 130 };

    private static VectorFile ReadFile(string body) => new("prova.svg", ReadSvg(Corners + body));

    private static PlotDrawing DrawFilled(string body, FillStyle fill, PenTip tip = PenTip.Marker, int? color = null) =>
        ReadFile(body).Place(new DrawingOptions { Fill = fill, Tip = tip, Color = color }, FillingSheet);

    /// <summary>From the coordinates of the file to those of the bed.</summary>
    private static Point2D OnBed(double x, double y) => new(80 + x, 180 - y);

    private static double FindDistance(IEnumerable<VectorPath> strokes, Point2D pt)
    {
        double nearest = double.MaxValue;
        foreach (VectorPath stroke in strokes)
        {
            for (int i = 1; i < stroke.Count; i++)
            {
                (Point2D a, Point2D b) = (stroke[i - 1], stroke[i]);
                (double dx, double dy) = (b.X - a.X, b.Y - a.Y);
                double square = dx * dx + dy * dy;
                double part = square == 0 ? 0 : Math.Clamp(((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / square, 0, 1);
                nearest = Math.Min(nearest, pt.DistanceTo(a.Towards(b, part)));
            }
        }
        return nearest;
    }

    /// <param name="depth">How far inside the area a point of the file is. Negative outside.</param>
    /// <param name="edge">From where the ink has to be everywhere.</param>
    private static void ExpectInk(string name, IReadOnlyList<VectorPath> strokes, double tip, Func<double, double, double> depth, double edge = 0)
    {
        int dry = 0;
        int dirty = 0;
        string places = "";
        for (double x = 1.6; x < 98.5; x += 0.7)
        {
            for (double y = 1.6; y < 98.5; y += 0.7)
            {
                double inside = depth(x, y);
                bool hasInk = FindDistance(strokes, OnBed(x, y)) <= tip / 2 + 0.03;
                bool isDry = inside >= edge && !hasInk;
                bool isDirty = inside <= -tip / 2 - 0.15 && hasInk;
                if (isDry) dry++;
                if (isDirty) dirty++;
                if ((isDry || isDirty) && places.Length < 200) places += FormattableString.Invariant($" {(isDry ? '-' : '+')}({x:0.0} {y:0.0})");
            }
        }
        Check($"riempimento: {name}", dry + dirty == 0, $"{dry} punti senza inchiostro, {dirty} di troppo:{places}");
    }

    private static double InBox(double x, double y, double left, double top, double right, double bottom) =>
        Math.Min(Math.Min(x - left, right - x), Math.Min(y - top, bottom - y));

    private static double InCircle(double x, double y, double cx, double cy, double r) => r - new Point2D(x, y).DistanceTo(new Point2D(cx, cy));

    private static void Filling()
    {
        const string square = "<rect x='20' y='20' width='60' height='60'/>";
        foreach (PenTip tip in Enum.GetValues<PenTip>())
        {
            double width = new DrawingOptions { Tip = tip }.TipWidth;
            ExpectInk($"quadrato, punta {tip}", DrawFilled(square, FillStyle.Solid, tip).Strokes, width, (x, y) => InBox(x, y, 20, 20, 80, 80));
        }
        ExpectInk("cerchio", DrawFilled("<circle cx='50' cy='50' r='37'/>", FillStyle.Solid).Strokes, 1, (x, y) => InCircle(x, y, 50, 50, 36.95));
        ExpectInk("quadrato bucato (evenodd)", DrawFilled("<path fill-rule='evenodd' d='M10 10H90V90H10Z M30 30H70V70H30Z'/>", FillStyle.Solid).Strokes, 1,
            (x, y) => Math.Min(InBox(x, y, 10, 10, 90, 90), -InBox(x, y, 30, 30, 70, 70)));
        ExpectInk("quadrato bucato dal verso opposto", DrawFilled("<path d='M10 10H90V90H10Z M30 30V70H70V30Z'/>", FillStyle.Solid).Strokes, 1,
            (x, y) => Math.Min(InBox(x, y, 10, 10, 90, 90), -InBox(x, y, 30, 30, 70, 70)));
        ExpectInk("stesso verso: nessun buco", DrawFilled("<path d='M10 10H90V90H10Z M30 30H70V70H30Z'/>", FillStyle.Solid).Strokes, 1,
            (x, y) => InBox(x, y, 10, 10, 90, 90));
        ExpectInk("ruotato", ReadFile("<rect x='10' y='20' width='60' height='30'/>").Place(new DrawingOptions { Fill = FillStyle.Solid, QuarterTurns = 1 }, FillingSheet).Strokes, 1,
            (x, y) => InBox(x, y, 50, 10, 80, 70));
        ExpectInk("aperto: chiuso dal riempimento", DrawFilled("<path d='M10 10H90V90'/>", FillStyle.Solid).Strokes, 1,
            (x, y) => Math.Min(InBox(x, y, 10, 10, 90, 90), (x - y) / Math.Sqrt(2)), edge: 0.5);

        // Where a white shape has covered it, the sheet has to stay white
        foreach (FillStyle style in Enum.GetValues<FillStyle>())
        {
            PlotDrawing hole = DrawFilled(square + "<circle cx='50' cy='50' r='15' fill='white' stroke='none'/>", style);
            double nearest = Enumerable.Range(0, 360).Min(i => FindDistance(hole.Strokes, OnBed(50 + i % 14 * Math.Cos(i), 50 + i % 14 * Math.Sin(i))));
            Check($"riempimento {style}: cerchio bianco vuoto", nearest > 0.8, nearest);
        }
        ExpectInk("cerchio bianco sul nero", DrawFilled(square + "<circle cx='50' cy='50' r='15' fill='white'/>", FillStyle.Solid).Strokes, 1,
            (x, y) => Math.Min(InBox(x, y, 20, 20, 80, 80), -InCircle(x, y, 50, 50, 15)), edge: 0.45);

        // The lines of the hatching: at 45°, at the same distance, from a point that moves with the drawing
        foreach (PenTip tip in Enum.GetValues<PenTip>())
        {
            double width = new DrawingOptions { Tip = tip }.TipWidth;
            VectorPath[] rows = DrawFilled(square, FillStyle.Hatching, tip).Strokes
                .Where(stroke => stroke.Count == 2 && stroke[0].X != stroke[1].X && stroke[0].Y != stroke[1].Y)
                .ToArray();
            double[] places = rows.Select(row => (row[0].Y - 130 - (row[0].X - 130)) / Math.Sqrt(2) / (2.5 * width) - 0.5).OrderBy(place => place).ToArray();
            Check($"tratteggio {tip}: a 45°", rows.All(row => Math.Abs((row[1].Y - row[0].Y) / (row[1].X - row[0].X) - 1) < 0.02), rows.Length);
            Check($"tratteggio {tip}: distanze", places.All(place => Math.Abs(place - Math.Round(place)) < 0.02), string.Join(" ", places.Take(9)));
            Check($"tratteggio {tip}: nessuna riga mancante", places.Zip(places.Skip(1)).All(pair => Math.Abs(pair.Second - pair.First - 1) < 0.04) && rows.Length >= 60 * Math.Sqrt(2) / 2.5 / width - 3, rows.Length);
            Check($"tratteggio {tip}: dentro il contorno", rows.All(row => row.All(pt => InBox(pt.X, pt.Y, 100, 100, 160, 160) > width * 0.25)));
        }
        PlotDrawing solid = DrawFilled(square, FillStyle.Solid);
        Check("pieno: la penna si alza poco", solid.Strokes.Count <= 5, solid.Strokes.Count);

        // Two shapes of the same color are a single area: the lines go from one to the other
        PlotDrawing pair = DrawFilled("<g fill='red' stroke='red'><rect x='10' y='10' width='40' height='80'/><rect x='50' y='10' width='40' height='80'/></g>", FillStyle.Hatching);
        Check("tratteggio: due forme vicine sono una sola", pair.Strokes.Count(stroke => stroke.Count == 2 && stroke[0].X < 129 && stroke[1].X > 131 || stroke.Count == 2 && stroke[1].X < 129 && stroke[0].X > 131) > 15);

        // The place, the sizes and the scale are those of the outlines
        foreach (DrawingOptions options in new[] { new DrawingOptions(), new DrawingOptions { SizePercent = 40, Shift = new Point2D(12, -7), QuarterTurns = 3 } })
        {
            VectorFile file = ReadFile(square + "<circle cx='30' cy='30' r='28' fill='red'/>");
            PlotDrawing empty = file.Place(options, FillingSheet);
            foreach (FillStyle style in new[] { FillStyle.Hatching, FillStyle.Solid })
            {
                PlotDrawing filled = file.Place(options with { Fill = style }, FillingSheet);
                Check($"riempimento {style}: stesso posto", (filled.MinX, filled.MaxX, filled.MinY, filled.MaxY, filled.Scale) == (empty.MinX, empty.MaxX, empty.MinY, empty.MaxY, empty.Scale));
                Check($"riempimento {style}: tutto dentro", filled.Strokes.All(stroke => stroke.All(pt => pt.X >= empty.MinX && pt.X <= empty.MaxX && pt.Y >= empty.MinY && pt.Y <= empty.MaxY)));
                Check($"riempimento {style}: più linee", filled.Strokes.Sum(stroke => stroke.TotalLength) > empty.Strokes.Sum(stroke => stroke.TotalLength) * 1.3);
            }
        }
        VectorFile moving = ReadFile("<g transform='scale(.5)'>" + square + "</g>");
        var half = new DrawingOptions { Fill = FillStyle.Hatching, SizePercent = 50 };
        PlotDrawing here = moving.Place(half, FillingSheet);
        PlotDrawing there = moving.Place(half with { Shift = new Point2D(10, -20) }, FillingSheet);
        bool isSame = here.Strokes.Count == there.Strokes.Count && here.Strokes.Zip(there.Strokes).All(strokes =>
            strokes.First.Count == strokes.Second.Count && strokes.First.Zip(strokes.Second).All(points => points.Second.DistanceTo(new Point2D(points.First.X + 10, points.First.Y - 20)) < 0.15));
        Check("tratteggio: spostando il disegno le righe vengono con lui", isSame, $"{here.Strokes.Count} {there.Strokes.Count}");

        // At its real size it may not be inside the sheet: it cannot be drawn, and its lines are not worth the time
        VectorFile giant = ReadFile("<path d='M10 10H50000V50000H10Z'/>");
        var watch = Stopwatch.StartNew();
        PlotDrawing outside = giant.Place(new DrawingOptions { Fill = FillStyle.Solid, IsRealSize = true }, FillingSheet);
        Check("più grande del foglio: solo i contorni", outside.Strokes.Count == 3 && watch.ElapsedMilliseconds < 500, $"{outside.Strokes.Count} linee, {watch.ElapsedMilliseconds} ms");

        // Shapes smaller than the tip are only their outline
        PlotDrawing dots = DrawFilled(string.Concat(Enumerable.Range(0, 50).Select(i => $"<rect x='{i * 2}' y='50' width='.7' height='.7'/>")), FillStyle.Solid);
        Check("forme più piccole della punta", dots.Strokes.Count == 52, dots.Strokes.Count);

        // The letters have their holes, and the ones that touch have nothing between them
        foreach (string font in new[] { "Arial", "Times New Roman", "Comic Sans MS", "Segoe Script" })
        {
            var written = new WrittenText(new DrawingText { Content = "O", Font = font });
            PlotDrawing letter = written.Place(new DrawingOptions { Fill = FillStyle.Solid }, FillingSheet);
            var middle = new Point2D((letter.MinX + letter.MaxX) / 2, (letter.MinY + letter.MaxY) / 2);
            Check($"«O» in {font}: vuota in mezzo", written.HasShapes && letter.Strokes.Count > 2 && FindDistance(letter.Strokes, middle) > 5, FindDistance(letter.Strokes, middle));
        }
        var pen = new WrittenText(new DrawingText { Content = "O" });
        Check("con le lettere a tratto unico non c'è niente da riempire", !pen.HasShapes
            && pen.Place(new DrawingOptions { Fill = FillStyle.Solid }, FillingSheet).Strokes.Count == pen.Place(new DrawingOptions(), FillingSheet).Strokes.Count);

        // A drawing with a lot of shapes does not keep the user waiting
        string many = string.Concat(Enumerable.Range(0, 5000).Select(i => FormattableString.Invariant(
            $"<circle cx='{2 + i % 100 * 0.96:0.##}' cy='{2 + i / 100 * 1.9:0.##}' r='1.5' fill='{(i % 3 == 0 ? "red" : i % 3 == 1 ? "blue" : "black")}'/>")));
        VectorFile crowd = ReadFile(many);
        foreach (PenTip tip in new[] { PenTip.Marker, PenTip.Detailed })
        {
            watch.Restart();
            PlotDrawing crowded = crowd.Place(new DrawingOptions { Fill = FillStyle.Solid, Tip = tip }, FillingSheet);
            Console.WriteLine($"5000 cerchi, punta {tip}: {watch.ElapsedMilliseconds} ms, {crowded.Strokes.Count} linee");
            Check("5000 cerchi in poco tempo", watch.ElapsedMilliseconds < 4000, watch.ElapsedMilliseconds);
        }
        var full = new DrawingOptions { Fill = FillStyle.Solid, Tip = PenTip.Detailed };
        watch.Restart();
        PlotDrawing page = ReadFile("<path d='M0 0H100V100H0Z'/>").Place(full, new PlotterSettings { PaperWidth = 250, PaperHeight = 250, SafetyMargin = 0 });
        Console.WriteLine($"foglio intero: {watch.ElapsedMilliseconds} ms, {page.Strokes.Sum(stroke => stroke.TotalLength) / 1000:0} m");
        Check("foglio intero in poco tempo", watch.ElapsedMilliseconds < 2000, watch.ElapsedMilliseconds);
    }

    /// <summary>What is covered is not drawn, and each pen fills what is seen of its color.</summary>
    private static void FillingWithColors()
    {
        const string red = "<rect x='10' y='10' width='50' height='50' fill='red'/>";
        const string blue = "<rect x='40' y='40' width='50' height='50' fill='blue'/>";
        VectorFile file = ReadFile(red + blue);
        string Names(FillStyle style) => string.Join(" ", file.GetPens(new DrawingOptions { Fill = style }).Select(pen => pen.Name));
        Check("riempimento: penne", Names(FillStyle.None) == "rosso blu nero" && Names(FillStyle.Solid) == "rosso blu nero", Names(FillStyle.Solid));

        double InRed(double x, double y) => Math.Min(InBox(x, y, 10, 10, 60, 60), -InBox(x, y, 40, 40, 90, 90));
        double InBlue(double x, double y) => InBox(x, y, 40, 40, 90, 90);
        PlotDrawing Draw(FillStyle style, int? color) => file.Place(new DrawingOptions { Fill = style, Color = color }, FillingSheet);
        ExpectInk("rosso coperto dal blu", Draw(FillStyle.Solid, 0xff0000).Strokes, 1, InRed, edge: 0.45);
        ExpectInk("blu sopra il rosso", Draw(FillStyle.Solid, 0x0000ff).Strokes, 1, InBlue);
        foreach (FillStyle style in Enum.GetValues<FillStyle>())
        {
            PlotDrawing drawn = Draw(style, 0xff0000);
            Check($"riempimento {style}: le altre penne restano da fare", drawn.Strokes.All(line => line.Color == 0) && drawn.Others.Select(line => line.Color).ToHashSet().SetEquals(new[] { 0x0000ff, 0 }),
                string.Join(" ", drawn.Others.Select(line => line.Color.ToString("x")).Distinct()));
            Check($"riempimento {style}: ognuna le sue", Draw(style, 0x0000ff).Others.Count(line => line.Color == 0) == 2 && Draw(style, 0).Strokes.Count == 2);
        }
        foreach (FillStyle style in Enum.GetValues<FillStyle>())
        {
            Check($"riempimento {style}: il rosso coperto non si disegna", FindDistance(Draw(style, 0xff0000).Strokes, OnBed(60, 50)) > 10);
        }
        var whole = new DrawingOptions { Color = 0xff0000, HasCoveredLines = true };
        Check("vuoto, con le linee coperte: il rosso è intero", FindDistance(file.Place(whole, FillingSheet).Strokes, OnBed(60, 50)) < 0.01);
        Check("linee coperte: la scelta non vale per un altro disegno", !whole.ForAnotherDrawing().HasCoveredLines);

        // When the choice is offered
        foreach ((string name, string body, bool expected) in new[]
        {
            ("due colori sovrapposti", red + blue, true),
            ("due colori lontani", red + "<rect x='70' y='70' width='20' height='20' fill='blue'/>", false),
            ("bianco su una linea", "<path d='M0 50H100' stroke='black'/><rect x='10' y='10' width='50' height='50' fill='white'/>", true),
            ("colori non scritti", "<rect x='10' y='10' width='50' height='50'/><rect x='40' y='40' width='50' height='50'/>", false),
            ("colore scritto nel gruppo", "<g fill='green'><rect x='10' y='10' width='50' height='50'/><rect x='40' y='40' width='50' height='50'/></g>", true),
            ("solo contorni", "<g fill='none' stroke='red'><rect x='10' y='10' width='50' height='50'/><rect x='40' y='40' width='50' height='50'/></g>", false),
        })
        {
            Check($"linee coperte: {name}", new VectorFile("a.svg", ReadSvg(body)).CanShowCovered(new DrawingOptions()) == expected);
        }
        Check("linee coperte: con le forme piene non c'è scelta", !file.CanShowCovered(new DrawingOptions { Fill = FillStyle.Solid }));

        // With white shapes only there is nothing to fill: how it was done for another drawing must not count in secret
        VectorFile paper = ReadFile("<path d='M0 50H100' stroke='black'/><rect x='10' y='10' width='50' height='50' fill='white'/>");
        List<string> plain = FindSegments(paper.Place(new DrawingOptions(), FillingSheet).Strokes);
        foreach (FillStyle style in Enum.GetValues<FillStyle>())
        {
            var options = new DrawingOptions { Fill = style };
            Check($"solo forme bianche, {style}: stesse linee", FindSegments(paper.Place(options, FillingSheet).Strokes).SequenceEqual(plain));
            Check($"solo forme bianche, {style}: si sceglie se nascondere", paper.CanShowCovered(options) && !paper.HasShapes);
        }

        // With a single pen a lighter color has fewer lines: the darkest one is as before
        const string shades = "<rect x='10' y='10' width='35' height='80' fill='black'/><rect x='55' y='10' width='35' height='80' fill='#888'/>";
        foreach (FillStyle style in new[] { FillStyle.Hatching, FillStyle.Solid })
        {
            PlotDrawing together = DrawFilled(shades, style);
            double Ink(double left, double right) => together.Strokes.Sum(stroke => stroke.Zip(stroke.Skip(1))
                .Where(side => (side.First.X + side.Second.X) / 2 - 80 > left && (side.First.X + side.Second.X) / 2 - 80 < right)
                .Sum(side => side.First.DistanceTo(side.Second)));
            double ratio = Ink(55.5, 89.5) / Ink(10.5, 44.5);
            Check($"insieme, {style}: il grigio è più chiaro", style == FillStyle.Solid ? ratio is > 0.25 and < 0.45 : ratio is > 0.4 and < 0.6, ratio);
            Check($"insieme, {style}: tutto con una penna", together.Others.Count == 0);
        }
        Check("un colore solo è pieno, anche se è chiaro", ReadSvg("").Lines.Count == 0 && new VectorFile("a.svg", ReadSvg("<rect x='9' y='9' width='50' height='50' fill='#ddd'/>"))
            .Place(new DrawingOptions { Fill = FillStyle.Solid }, FillingSheet).Strokes.Sum(stroke => stroke.TotalLength) > 100 * 100 / 0.8);

        // What a shape covers
        double[] Rows(string body, FillStyle style) => DrawFilled(body, style).Strokes
            .Where(stroke => stroke.All(pt => Math.Abs(pt.Y - OnBed(0, 50).Y) < 0.01))
            .SelectMany(stroke => new[] { stroke[0].X - 80, stroke[^1].X - 80 })
            .OrderBy(x => x)
            .ToArray();
        bool AreNear(double[] found, params double[] expected) => found.Length == expected.Length && found.Zip(expected).All(pair => Math.Abs(pair.First - pair.Second) < 0.25);
        const string line = "<path d='M0 50H100' stroke='black'/>";
        foreach ((string name, string body, FillStyle style, double[] expected) in new[]
        {
            ("linea sopra", red + line, FillStyle.Hatching, new double[] { 0, 100 }),
            ("linea sotto il rosso", line + red, FillStyle.Hatching, new double[] { 0, 10, 60, 100 }),
            ("linea sotto il rosso, pieno", line + red, FillStyle.Solid, new double[] { 0, 10, 60, 100 }),
            ("linea sotto il rosso, vuoto", line + red, FillStyle.None, new double[] { 0, 10, 60, 100 }),
            ("linea sotto un colore non scritto, vuoto", line + "<rect x='10' y='10' width='50' height='50'/>", FillStyle.None, new double[] { 0, 100 }),
            ("linea sotto un colore non scritto, pieno", line + "<rect x='10' y='10' width='50' height='50'/>", FillStyle.Hatching, new double[] { 0, 10, 60, 100 }),
            ("linea sopra il rosso, vuoto", red + line, FillStyle.None, new double[] { 0, 100 }),
            ("linea in un buco, vuoto", line + "<path fill='red' fill-rule='evenodd' d='M10 10H90V90H10Z M30 30H70V70H30Z'/>", FillStyle.None, new double[] { 0, 10, 30, 70, 90, 100 }),
            ("linea sotto il bianco, vuoto", line + "<rect x='10' y='10' width='50' height='50' fill='#fff' stroke='red'/>", FillStyle.None, new double[] { 0, 10, 60, 100 }),
            ("linea sotto una forma senza riempimento", line + "<rect x='10' y='10' width='50' height='50' fill='none' stroke='red'/>", FillStyle.Solid, new double[] { 0, 100 }),
            ("linea sotto una forma trasparente", line + "<rect x='10' y='10' width='50' height='50' fill='red' fill-opacity='.3' stroke='red'/>", FillStyle.Solid, new double[] { 0, 100 }),
            ("linea coperta per poco", line + "<rect x='30' y='10' width='.5' height='80' fill='red'/>", FillStyle.Hatching, new double[] { 0, 100 }),
            ("linea sul bordo di una forma bianca", line + "<rect x='10' y='50' width='50' height='40' fill='white'/>", FillStyle.None, new double[] { 0, 100 }),
            ("linea sul bordo di una forma bianca, pieno", line + "<rect x='10' y='50' width='50' height='40' fill='white'/>", FillStyle.Solid, new double[] { 0, 100 }),
            ("linea in un buco", line + "<path fill='red' fill-rule='evenodd' d='M10 10H90V90H10Z M30 30H70V70H30Z'/>", FillStyle.Hatching, new double[] { 0, 10, 30, 70, 90, 100 }),
        })
        {
            double[] found = Rows(body, style);
            Check($"coperte: {name}", AreNear(found, expected), string.Join(" ", found));
        }
        Check("coperte: niente sotto una forma grande", DrawFilled("<path d='M20 20L80 80M20 80L80 20' stroke='black'/><rect x='10' y='10' width='80' height='80' fill='white' stroke='red'/>", FillStyle.None).Strokes.Count == 3);

        // The outline shared by two shapes is drawn by the one above
        PlotDrawing twins = DrawFilled("<rect x='10' y='10' width='50' height='50' fill='red'/><rect x='10' y='10' width='50' height='50' fill='blue'/>", FillStyle.Hatching, color: 0xff0000);
        Check("coperte: di due forme uguali si vede quella sopra", twins.IsEmpty && ReadFile(red + blue).GetEmptyAdvice(new DrawingOptions { Color = 0xff0000, Fill = FillStyle.Hatching }).Contains("scegli «Pieno»"));

        // The white shapes are the sheet itself, unless there is nothing else or their pen is chosen
        const string white = "<rect x='30' y='30' width='40' height='40' fill='white'/>";
        VectorFile papers = new("a.svg", ReadSvg("<g stroke='black' fill='white'><rect x='5' y='5' width='40' height='40'/><rect x='50' y='5' width='40' height='40'/></g>"));
        Check("riquadri bianchi con le linee nere: niente da riempire", !papers.HasShapes && papers.GetPens(new DrawingOptions { Fill = FillStyle.Solid }).Count == 1);
        Check("riquadri bianchi: uguali con ogni stile", Enum.GetValues<FillStyle>().All(style => papers.Place(new DrawingOptions { Fill = style }, FillingSheet).Strokes.Count == 2));
        VectorFile onBlack = new("a.svg", ReadSvg("<rect x='5' y='5' width='40' height='40' fill='white'/><rect x='50' y='5' width='40' height='40' fill='#fefefe'/>"));
        Check("tutto bianco: si riempie", onBlack.HasShapes && onBlack.Place(new DrawingOptions { Fill = FillStyle.Hatching }, FillingSheet).Strokes.Count > 20);
        VectorFile mixed = ReadFile(red + white);
        Check("bianco e altri colori", mixed.HasShapes && mixed.GetPens(new DrawingOptions()).Select(pen => pen.Name).SequenceEqual(new[] { "bianco", "rosso", "nero" }));
        PlotDrawing whiteInk = mixed.Place(new DrawingOptions { Fill = FillStyle.Solid, Color = 0xffffff }, FillingSheet);
        ExpectInk("penna bianca", whiteInk.Strokes, 1, (x, y) => InBox(x, y, 30, 30, 70, 70));
        PlotDrawing onlyInk = mixed.Place(new DrawingOptions { Fill = FillStyle.Solid }, FillingSheet);
        Check("pieno, tutto insieme: il contorno bianco non si disegna", FindDistance(onlyInk.Strokes, OnBed(70, 60)) > 5);
        VectorFile whiteOutside = new("a.svg", ReadSvg("<rect x='0' y='0' width='100' height='100' fill='white'/><circle cx='50' cy='50' r='20' fill='red'/>"));
        PlotDrawing smaller = whiteOutside.Place(new DrawingOptions { Fill = FillStyle.Solid }, FillingSheet);
        Near("il bianco conta per le dimensioni", smaller.Width, 100, 0.01);
        Check("ma non per le linee", smaller.Strokes.All(stroke => stroke.All(pt => pt.DistanceTo(new Point2D(130, 130)) < 20.1)));

        // Similar colors are filled by the same pen, and what no line has needs one more
        VectorFile similar = ReadFile("<rect x='10' y='10' width='30' height='30' fill='#ff0000'/><rect x='50' y='10' width='30' height='30' fill='#e01010'/><rect x='10' y='50' width='30' height='30' fill='#0f0' stroke='red'/>");
        Check("riempimento: colori simili", similar.GetPens(new DrawingOptions()).Select(pen => pen.Name).SequenceEqual(new[] { "rosso", "nero" })
            && similar.GetPens(new DrawingOptions { Fill = FillStyle.Hatching }).Select(pen => pen.Name).SequenceEqual(new[] { "verde", "rosso", "nero" }),
            string.Join(" ", similar.GetPens(new DrawingOptions { Fill = FillStyle.Hatching })));
        PlotDrawing green = similar.Place(new DrawingOptions { Fill = FillStyle.Solid, Color = 0x00ff00 }, FillingSheet);
        ExpectInk("un colore che è solo dentro una forma", green.Strokes, 1, (x, y) => InBox(x, y, 10, 50, 40, 80), edge: 0.45);
        PlotDrawing reds = similar.Place(new DrawingOptions { Fill = FillStyle.Solid, Color = 0xff0000 }, FillingSheet);
        Check("due rossi con una penna", FindDistance(reds.Strokes, OnBed(25, 25)) < 0.6 && FindDistance(reds.Strokes, OnBed(65, 25)) < 0.6);
    }

    /// <summary>Shapes of any form one over the other: each pen has to leave its ink where its color is seen.</summary>
    private static void FillingAtRandom()
    {
        var random = new Random(11);
        string[] names = { "black", "red", "blue", "white" };
        int[] inks = { 0, 0xff0000, 0x0000ff };
        (double X, double Y)[] around = new[] { 0.3, 0.6, 0.85 }
            .SelectMany(radius => Enumerable.Range(0, 16).Select(i => (radius * Math.Cos(i * Math.PI / 8), radius * Math.Sin(i * Math.PI / 8))))
            .Append((0, 0))
            .ToArray();
        int wet = 0;
        int clean = 0;
        for (int round = 0; round < 24; round++)
        {
            var body = new StringBuilder();
            var shapes = new List<(VectorPath Outline, int Color, bool IsEvenOdd)>();
            for (int i = random.Next(2, 9); i > 0; i--)
            {
                int color = random.Next(4);
                bool isEvenOdd = random.Next(2) == 0;
                double size = random.Next(15, 90);
                var place = new Point2D(random.NextDouble() * (99 - size), random.NextDouble() * (99 - size));
                var outline = new VectorPath(Enumerable.Range(0, random.Next(3, 8)).Select(_ => new Point2D(
                    Math.Round(place.X + random.NextDouble() * size, 2), Math.Round(place.Y + random.NextDouble() * size, 2))));
                shapes.Add((outline, color, isEvenOdd));
                string points = string.Join(" ", outline.Select(pt => FormattableString.Invariant($"{pt.X},{pt.Y}")));
                body.Append($"<polygon points='{points}' fill='{names[color]}' fill-rule='{(isEvenOdd ? "evenodd" : "nonzero")}'/>");
            }
            int FindColor(Point2D pt)
            {
                int index = shapes.FindLastIndex(shape => IsInside(new[] { shape.Outline }, shape.IsEvenOdd, pt));
                return index < 0 ? -1 : shapes[index].Color;
            }

            VectorFile file = ReadFile(body.ToString());
            for (int ink = 0; ink < inks.Length; ink++)
            {
                if (!shapes.Exists(shape => shape.Color == ink)) continue;

                List<VectorPath> strokes = file.Place(new DrawingOptions { Fill = FillStyle.Solid, Color = inks[ink] }, FillingSheet).Strokes.ToList();

                // The end of a very sharp angle can be between two of the points around: there the outline is seen all the same
                List<Point2D> outlines = shapes.SelectMany((shape, i) => shape.Color != ink ? new List<Point2D>() : shape.Outline
                    .Zip(shape.Outline.Skip(1).Append(shape.Outline[0]))
                    .SelectMany(side => Enumerable.Range(0, 401).Select(k => side.First.Towards(side.Second, k / 400.0)))
                    .Where(pt => !shapes.Skip(i + 1).Any(above => IsInside(new[] { above.Outline }, above.IsEvenOdd, pt)))
                    .ToList()).ToList();
                string wrong = "";
                for (double x = 3.1; x < 97; x += 1.3)
                {
                    for (double y = 3.1; y < 97; y += 1.3)
                    {
                        int same = around.Count(step => FindColor(new Point2D(x + step.X, y + step.Y)) == ink);
                        if (same != 0 && same != around.Length) continue;
                        if (same == 0 && outlines.Exists(pt => pt.DistanceTo(new Point2D(x, y)) < 0.9)) continue;

                        bool hasInk = FindDistance(strokes, OnBed(x, y)) <= 0.53;
                        if (same == 0) clean++;
                        else wet++;
                        if (hasInk != (same != 0)) wrong += FormattableString.Invariant($" {(hasInk ? '+' : '-')}({x:0.0} {y:0.0})");
                    }
                }
                Check($"forme a caso {round}, {names[ink]}", wrong == "", $"{wrong[..Math.Min(wrong.Length, 160)]} | {body}");
            }
        }
        Check("forme a caso: abbastanza punti", wet > 9000 && clean > 200000, $"{wet} {clean}");
    }

    #endregion

    private static void SkippedInSvg()
    {
        const string page = "<div xmlns='http://www.w3.org/1999/xhtml'>ciao</div>";
        (string Name, string Body, int Texts, int Images)[] cases =
        {
            ("niente", "", 0, 0),
            ("testo vuoto", "<text> </text>", 0, 0),
            ("testo nascosto", "<text display='none'>a</text><g visibility='hidden'><text>b</text></g><text opacity='0'>c</text>", 0, 0),
            ("testo senza colore", "<text fill='none'>a</text>", 0, 0),
            ("testo in un simbolo mai usato", "<defs><text>a</text></defs>", 0, 0),
            ("testo verticale", "<text writing-mode='tb'>ciao</text><text style='writing-mode: vertical-rl'>ciao</text>", 2, 0),
            ("testo su una linea che non c'è", "<text><textPath href='#manca'>ciao</textPath></text>", 1, 0),
            ("testo su una linea troppo corta", "<defs><path id='p' d='M0 0H1'/></defs><text><textPath href='#p'>MMM</textPath></text>", 1, 0),
            ("pagina web", $"<foreignObject width='9' height='9'>{page}</foreignObject>", 1, 0),
            ("pagina web vuota", "<foreignObject width='9' height='9'> </foreignObject>", 0, 0),
            ("pagina web in un'altra versione", $"<switch><foreignObject>{page}</foreignObject><g/></switch>", 0, 0),
            ("una pagina e un'immagine", $"<foreignObject>{page}</foreignObject><image href='a.png' width='5' height='5'/>", 1, 1),
            ("immagine senza file", "<image width='5' height='5'/>", 0, 0),
        };
        foreach ((string name, string body, int texts, int images) in cases)
        {
            VectorContent content = SvgParser.ParseSvg($"<svg xmlns='http://www.w3.org/2000/svg'><path d='M0 0L9 9' stroke='black'/>{body}</svg>");
            Check($"svg: {name}", content.Lines.Count == 1 && content.TextCount == texts && content.ImageCount == images,
                $"{content.Lines.Count} linee, {content.TextCount} testi, {content.ImageCount} immagini");
        }

        // The words used for them
        (int Texts, int Images, string Expected)[] descriptions =
        {
            (1, 0, "Nel file 1 testo non viene disegnato: per averlo sul foglio, convertilo in tracciati nel programma di grafica."),
            (3, 0, "Nel file 3 testi non vengono disegnati: per averli sul foglio, convertili in tracciati nel programma di grafica."),
            (0, 1, "Nel file 1 immagine non viene disegnata: per averla sul foglio, convertila in tracciati nel programma di grafica."),
            (0, 2, "Nel file 2 immagini non vengono disegnate: per averle sul foglio, convertile in tracciati nel programma di grafica."),
            (1, 2, "Nel file 1 testo e 2 immagini non vengono disegnati: per averli sul foglio, convertili in tracciati nel programma di grafica."),
        };
        foreach ((int texts, int images, string expected) in descriptions)
        {
            string? text = VectorFile.DescribeSkipped(new VectorContent(new(), new(), texts, images, Array.Empty<string>()));
            Check($"svg: {texts} testi e {images} immagini a parole", text == expected, text);
        }
    }

    private static VectorContent ReadSvg(string body) => SvgParser.ParseSvg(
        $"<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' viewBox='0 0 400 300'>{body}</svg>");

    private static (double Left, double Top, double Right, double Bottom) Bounds(IEnumerable<VectorPath> lines)
    {
        List<Point2D> points = lines.SelectMany(line => line).ToList();
        return points.Count == 0
            ? (double.NaN, double.NaN, double.NaN, double.NaN)
            : (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
    }

    /// <summary>Two ways of writing the same thing.</summary>
    private static void SameSvg(string name, string body, string twin, double tolerance = 1e-6)
    {
        List<VectorPath> lines = ReadSvg(body).Lines;
        List<VectorPath> expected = ReadSvg(twin).Lines;
        bool isSame = lines.Count > 0 && lines.Count == expected.Count && lines.Zip(expected).All(pair =>
            pair.First.Count == pair.Second.Count && pair.First.Color == pair.Second.Color &&
            pair.First.Zip(pair.Second).All(points => points.First.DistanceTo(points.Second) <= tolerance));
        Check($"testo svg: {name}", isSame, $"{lines.Count} linee {Bounds(lines)}, attese {expected.Count} {Bounds(expected)}");
    }

    private static void SvgTexts()
    {
        const string text = "<text x='10' y='50' font-size='20' font-family='Arial'>ciao mondo</text>";
        (double left, double top, double right, double bottom) = Bounds(ReadSvg("<text x='10' y='50' font-size='20' font-family='Arial'>H</text>").Lines);
        Near("testo svg: sta sulla sua riga", bottom, 50, 0.01);
        Near("testo svg: altezza delle maiuscole", bottom - top, 20 * 0.716, 0.02);
        Check("testo svg: comincia dalla sua x", left is > 10 and < 13 && right is > 20 and < 25, $"{left} {right}");

        (string Name, string Body)[] twins =
        {
            ("caratteristiche ereditate", "<g font-size='20' style='font-family: Arial'><text x='10' y='50'>ciao mondo</text></g>"),
            ("in un tspan", "<text font-size='20'><tspan x='10' y='50' font-family='Arial'>ciao mondo</tspan></text>"),
            ("in due tspan", "<text x='10' y='50' font-size='9'><tspan font-size='20'><tspan>ciao mondo</tspan></tspan></text>"),
            ("in un collegamento", "<a href='x'><text x='10' y='50' font-size='20'><a>ciao mondo</a></text></a>"),
            ("tspan nascosto", "<text x='10' y='50' font-size='20'><tspan display='none'>non </tspan>ciao mondo</text>"),
            ("spazi e righe", "<text x='10' y='50' font-size='20'>\n   ciao \t\n  mondo\n </text>"),
            ("CDATA, commenti e titolo", "<text x='10' y='50' font-size='20'><title>altro</title>ciao<!-- no --><![CDATA[ mondo]]></text>"),
            ("millimetri e punti", "<text x='2.6458333333333335mm' y='50px' font-size='15pt'>ciao mondo</text>"),
            ("percentuali", "<text x='2.5%' y='16.666666666666668%' font-size='125%'>ciao mondo</text>"),
            ("em", "<text x='0.5em' y='2.5em' font-size='1.25em'>ciao mondo</text>"),
            ("em di em", "<g font-size='10'><text x='10' y='50' font-size='2em'>ciao mondo</text></g>"),
            ("parole per la misura", "<g font-size='larger'><text x='10' y='50' style='font-size:20px'>ciao mondo</text></g>"),
            ("dx e dy", "<text dx='10' dy='50' font-size='20'>ciao mondo</text>"),
            ("x e dx insieme", "<text x='4' y='20' font-size='20'><tspan dx='6' dy='1.5em'>ciao mondo</tspan></text>"),
            ("spostato", "<text transform='translate(10 50)' font-size='20'>ciao mondo</text>"),
            ("ingrandito", "<g transform='scale(2)'><text x='5' y='25' font-size='10'>ciao mondo</text></g>"),
            ("usato altrove", "<defs><text id='t' font-size='20'>ciao mondo</text></defs><use xlink:href='#t' x='10' y='50'/>"),
            ("dal foglio di stile", "<style>.a{font-size:20px;font-family:'Arial'} text{font-size:9px}</style><text class='a' x='10' y='50'>ciao mondo</text>"),
            ("font", "<text x='10' y='50' style='font: 20px Arial'>ciao mondo</text>"),
            ("font con interlinea", "<g font-weight='bold' font-style='italic'><text x='10' y='50' style='font: normal 400 20px/1.5 Un Carattere, Arial'>ciao mondo</text></g>"),
            ("sans-serif", "<text x='10' y='50' font-size='20' font-family='Non Esiste, sans-serif'>ciao mondo</text>"),
            ("nome PostScript", "<text x='10' y='50' font-size='20' font-family=\"'ArialMT'\">ciao mondo</text>"),
            ("Helvetica", "<text x='10' y='50' font-size='20' font-family='Helvetica'>ciao mondo</text>"),
            ("nome tra virgolette", "<text x='10' y='50' font-size='20' font-family='\"arial\", serif'>ciao mondo</text>"),
            ("carattere che manca", "<text x='10' y='50' font-size='20' font-family='Non Esiste'>ciao mondo</text>"),
            ("carattere che è un file", "<text x='10' y='50' font-size='20' font-family='\\\\server\\x#Arial'>ciao mondo</text>"),
            ("ancora all'inizio", "<g text-anchor='end'><text x='10' y='50' font-size='20' text-anchor='start'>ciao mondo</text></g>"),
            ("ruotato di zero", "<text x='10' y='50' rotate='0' font-size='20'>ciao mondo</text>"),
            ("switch di un diagramma", "<switch><foreignObject requiredFeatures='http://www.w3.org/TR/SVG11/feature#Extensibility'><div xmlns='http://www.w3.org/1999/xhtml'>ciao</div></foreignObject><text x='10' y='50' font-size='20'>ciao mondo</text></switch>"
                + "<switch><g requiredFeatures='http://www.w3.org/TR/SVG11/feature#Extensibility'/><a href='x'><text x='50%' y='100%'>Text is not SVG - cannot display</text></a></switch>"),
            ("switch di Illustrator", "<switch><foreignObject requiredExtensions='http://ns.adobe.com/AdobeIllustrator/10.0/' width='1' height='1'/><g><text x='10' y='50' font-size='20'>ciao mondo</text></g></switch>"),
            ("switch con le lingue", "<switch><text systemLanguage='xx'>altro</text><text systemLanguage='yy, xx-XX'>altro</text><text x='10' y='50' font-size='20'>ciao mondo</text></switch>"),
        };
        foreach ((string name, string body) in twins) SameSvg(name, body, text);

        // Variants of the same font
        const string bold = "<text x='10' y='50' font-size='20' font-weight='bold'>ciao</text>";
        SameSvg("grassetto 700", "<text x='10' y='50' font-size='20' font-weight='700'>ciao</text>", bold);
        SameSvg("grassetto in font", "<text x='10' y='50' style='font: bold 20px/2 Arial, serif'>ciao</text>", bold);
        SameSvg("grassetto PostScript", "<text x='10' y='50' font-size='20' font-family='Arial-BoldMT'>ciao</text>", bold);
        SameSvg("più grasso", "<text x='10' y='50' font-size='20' font-weight='bolder'>ciao</text>", bold);
        const string italic = "<text x='10' y='50' font-size='20' font-style='italic'>ciao</text>";
        SameSvg("corsivo in font", "<text x='10' y='50' style='font: italic 20px Arial'>ciao</text>", italic);
        SameSvg("corsivo PostScript", "<text x='10' y='50' font-size='20' font-family='Arial-ItalicMT'>ciao</text>", italic);
        SameSvg("obliquo", "<g font-style='oblique'><text x='10' y='50' font-size='20'>ciao</text></g>", italic);
        const string serif = "<text x='10' y='50' font-size='20' font-family='Times New Roman'>ciao</text>";
        foreach (string font in new[] { "serif", "Times", "TimesNewRomanPSMT", "times new roman" })
        {
            SameSvg(font, $"<text x='10' y='50' font-size='20' font-family='{font}'>ciao</text>", serif);
        }
        double Width(string body)
        {
            var bounds = Bounds(ReadSvg(body).Lines);
            return bounds.Right - bounds.Left;
        }
        const string plain = "<text x='10' y='50' font-size='20'>ciao</text>";
        Check("testo svg: il grassetto è più largo", Width(bold) > Width(plain) * 1.02, $"{Width(bold)} {Width(plain)}");
        Check("testo svg: le grazie cambiano il disegno", Math.Abs(Width(serif) - Width(plain)) > 1);

        // Fonts that are not there: each one once, and only if there is no other
        VectorContent missing = ReadSvg("<text font-family='Alfa'>a</text><text font-family='Alfa'>b<tspan font-weight='bold'>c</tspan></text>"
            + "<text font-family='Beta, Verdana'>d</text><text font-family=\"'Gamma Pro', Delta\">e</text><text>f</text>");
        Check("testo svg: caratteri che mancano", missing.MissingFonts.SequenceEqual(new[] { "Alfa", "Gamma Pro" }), string.Join("|", missing.MissingFonts));
        Check("testo svg: caratteri tutti presenti", ReadSvg(text).MissingFonts.Count == 0);

        // Letters placed one by one
        SameSvg("una x per lettera", "<text x='10 40 70' y='50 60'>abc</text>", "<text x='10' y='50'>a</text><text x='40' y='60'>b</text><text x='70' y='60'>c</text>");
        SameSvg("x con le virgole", "<text x='10,40,70' y='50'>a b</text>", "<text x='10' y='50'>a</text><text x='70' y='50'>b</text>");
        SameSvg("la x più interna vince", "<text x='10 99 70' y='50'>a<tspan x='40'>b</tspan>c</text>", "<text x='10' y='50'>a</text><text x='40' y='50'>b</text><text x='70' y='50'>c</text>");
        SameSvg("dy resta anche dopo", "<text x='10' y='50'>a<tspan x='40' dy='8'>b</tspan><tspan x='70'>c</tspan></text>", "<text x='10' y='50'>a</text><text x='40' y='58'>b</text><text x='70' y='58'>c</text>");
        SameSvg("righe", "<text y='20'>\n  <tspan x='10' dy='1.2em'>uno</tspan>\n  <tspan x='10' dy='1.2em'>due</tspan>\n</text>", "<text x='10' y='39.2'>uno</text><text x='10' y='58.4'>due</text>");
        SameSvg("ruotate", "<text x='10 40' y='50' rotate='30'>ab</text>", "<text transform='translate(10 50) rotate(30)'>a</text><text transform='translate(40 50) rotate(30)'>b</text>");
        SameSvg("ruotate diversamente", "<text x='10 40 70' y='50' rotate='30 -10'>abc</text>",
            "<text transform='translate(10 50) rotate(30)'>a</text><text transform='translate(40 50) rotate(-10)'>b</text><text transform='translate(70 50) rotate(-10)'>c</text>");
        SameSvg("lettere fatte di due caratteri", "<text x='10 40' y='50'>e\u0301b</text>", "<text x='10' y='50'>e\u0301</text><text x='40' y='50'>b</text>");
        double letter = new OutlineFont("Arial").Measure("HH") / new OutlineFont("Arial").Measure("H");
        Near("testo svg: due lettere, il doppio di una", letter, 2, 1e-6);
        var spaced = Bounds(ReadSvg("<text x='10' y='50' letter-spacing='5'>HHHH</text>").Lines);
        var joined = Bounds(ReadSvg("<text x='10' y='50'>HHHH</text>").Lines);
        Near("testo svg: spazio tra le lettere", spaced.Right - joined.Right, 15, 1e-6);
        Near("testo svg: spazio tra le lettere, inizio", spaced.Left, joined.Left, 1e-6);
        var preserved = Bounds(ReadSvg("<text x='10' y='50' xml:space='preserve'>  H</text>").Lines);
        Near("testo svg: spazi conservati", preserved.Left - joined.Left, 2 * 0.2778 * 16, 0.01);
        var css = Bounds(ReadSvg("<text x='10' y='50' style='white-space: pre'>\n H</text>").Lines);
        Near("testo svg: spazi conservati dallo stile", css.Left, preserved.Left, 1e-6);

        // The side of the text that is at its x
        foreach (string content in new[] { "HHH", " HHH ", "<tspan>HHH</tspan> " })
        {
            var start = Bounds(ReadSvg($"<text x='200' y='50'>{content}</text>").Lines);
            var middle = Bounds(ReadSvg($"<text x='200' y='50' text-anchor='middle'>{content}</text>").Lines);
            var end = Bounds(ReadSvg($"<text x='200' y='50' style='text-anchor: end'>{content}</text>").Lines);
            Near($"testo svg: centrato «{content}»", (middle.Left + middle.Right) / 2, 200, 0.02);
            Near($"testo svg: a destra «{content}»", 200 - end.Right, start.Left - 200, 0.03);
        }
        SameSvg("ogni riga al centro", "<text text-anchor='middle' y='20'>\n<tspan x='100'>uno</tspan>\n<tspan x='100' dy='20'>tredici</tspan>\n</text>",
            "<text text-anchor='middle' x='100' y='20'>uno</text><text text-anchor='middle' x='100' y='40'>tredici</text>");
        SameSvg("al centro dopo dx", "<text text-anchor='middle' x='100' dx='7' y='20'>uno</text>", "<text text-anchor='middle' x='107' y='20'>uno</text>");
        SameSvg("al centro in due pezzi", "<text text-anchor='middle' x='100' y='20'>HH<tspan>HH</tspan></text>", "<text text-anchor='middle' x='100' y='20'>HHHH</text>");

        // The height of the text that is at its y
        double Top(string line) => Bounds(ReadSvg($"<text x='10' y='100' font-size='20' {line}>H</text>").Lines).Top;
        double usual = Top("");
        Near("testo svg: al centro in altezza", Top("dominant-baseline='middle'") - usual, 0.519 / 2 * 20, 0.02);
        Near("testo svg: al centro della riga", Top("style='dominant-baseline:central'") - usual, (0.922 - 1.15 / 2) * 20, 0.05);
        Check("testo svg: appeso", Top("dominant-baseline='hanging'") is > 99 and < 101, Top("dominant-baseline='hanging'"));
        Check("testo svg: sotto la riga", Top("dominant-baseline='text-before-edge'") is > 100 and < 105);
        Check("testo svg: sopra la riga", Top("alignment-baseline='text-after-edge'") < usual - 3);
        double Shifted(string shift) => Bounds(ReadSvg($"<text x='10' y='100' font-size='20'><tspan baseline-shift='{shift}'>H</tspan></text>").Lines).Bottom;
        Near("testo svg: apice", Shifted("super"), 92, 0.01);
        Near("testo svg: pedice", Shifted("sub"), 104, 0.01);
        Near("testo svg: alzato", Shifted("25%"), 95, 0.01);
        Near("testo svg: non alzato", Shifted("baseline"), 100, 0.01);

        // Along a line
        const string track = "<defs><path id='p' d='M10 50H390'/><path id='g' d='M200 0V300' transform='translate(5 0)'/><path id='c' d='M100 150a100 100 0 0 1 200 0a100 100 0 0 1-200 0'/></defs>";
        SameSvg("lungo una linea dritta", track + "<text font-size='20'><textPath href='#p'>HHH</textPath></text>", "<text x='10' y='50' font-size='20' letter-spacing='0.0000001'>HHH</text>", 1e-3);
        SameSvg("lungo una linea, da metà", track + "<text text-anchor='middle'><textPath xlink:href='#p' startOffset='50%'>HHH</textPath></text>", "<text x='200' y='50' text-anchor='middle' letter-spacing='0.0000001'>HHH</text>", 1e-3);
        SameSvg("lungo una linea, spostato", track + "<text dy='-4'><textPath href='#p' startOffset='30'>H</textPath></text>", "<text x='40' y='46'>H</text>", 1e-3);
        SameSvg("lungo una linea che scende", track + "<text><textPath href='#g' startOffset='20'>H</textPath></text>", "<text transform='translate(205 20) rotate(90)'>H</text>", 1e-3);
        foreach (int size in new[] { 10, 25 })
        {
            List<VectorPath> round = ReadSvg(track + $"<text font-size='{size}'><textPath href='#c'>HTHTHTHTHTHTHTHTHTHTHTHTHTHTHTHTHTHTHTHTHTHT</textPath></text>").Lines;
            List<double> distances = round.SelectMany(line => line).Select(point => point.DistanceTo(new Point2D(200, 150))).ToList();
            Check($"testo svg: intorno a un cerchio {size}", distances.Min() > 99.6 && distances.Max() < 100 + size * 0.716 + 1.2, $"{distances.Min()} {distances.Max()}");
            // The small text is too short to go all the way round
            var circle = Bounds(round);
            Check($"testo svg: tutto intorno {size}", size < 25 || (circle.Left < 100 && circle.Right > 300 && circle.Top < 50 && circle.Bottom > 250), circle);
        }

        // Colors
        List<VectorPath> colored = ReadSvg("<text x='10' y='50' fill='red'>I<tspan fill='blue'>I</tspan><tspan fill='none' stroke='#00ff00'>I</tspan>I</text>").Lines;
        Check("testo svg: colori", colored.Select(line => line.Color).SequenceEqual(new[] { 0xff0000, 0x0000ff, 0x00ff00, 0xff0000 }), string.Join(" ", colored.Select(line => line.Color.ToString("x6"))));
        Check("testo svg: colori in fila", colored.Zip(colored.Skip(1)).All(pair => Bounds(new[] { pair.First }).Right < Bounds(new[] { pair.Second }).Left));

        // Whatever is written, the file can be read
        string[] values = { "", "0", "-5", "1e400", "NaN", "10 20", "abc", "50%", "1e-300", "9999999999", "inherit", "2em", "none", "super", ",,", "  " };
        string[] names = { "x", "y", "dx", "dy", "rotate", "font-size", "font-weight", "font-family", "letter-spacing", "text-anchor", "dominant-baseline", "baseline-shift", "font", "style", "transform", "writing-mode", "white-space" };
        string[] contents = { "", " ", "a", "😀👍🏽", "漢字", "العربية", "e\u0301\u0301", "\u200d", "\u00a0", "a&#10;b", "&lt;", "fi ffi", "👨‍👩‍👧" };
        var random = new Random(7);
        for (int i = 0; i < 600; i++)
        {
            string Attributes() => string.Join(' ', names.OrderBy(_ => random.Next()).Take(random.Next(5)).Select(name => $"{name}='{values[random.Next(values.Length)]}'"));
            string Content() => contents[random.Next(contents.Length)];
            string body = $"{track}<text {Attributes()}>{Content()}<tspan {Attributes()}>{Content()}<textPath href='#{"pgcz"[random.Next(4)]}' startOffset='{values[random.Next(values.Length)]}'>{Content()}</textPath></tspan>{Content()}</text>";
            try
            {
                VectorContent content = ReadSvg(body);
                Check("testo svg: solo punti veri", content.Lines.All(line => line.Count > 1 && line.All(point => double.IsFinite(point.X) && double.IsFinite(point.Y))), body);
            }
            catch (Exception ex)
            {
                Check("testo svg: nessun errore", false, $"{ex.GetType().Name} {ex.Message} {body}");
            }
        }

        // Many labels, as on a map
        var watch = Stopwatch.StartNew();
        VectorContent map = ReadSvg(string.Concat(Enumerable.Range(0, 1000).Select(i => $"<text x='{i % 40 * 10}' y='{i / 40 * 10}' font-size='3'>Via {i}</text>")));
        Console.WriteLine($"1000 etichette lette in {watch.ElapsedMilliseconds} ms, {map.Lines.Count} linee");
    }
}
