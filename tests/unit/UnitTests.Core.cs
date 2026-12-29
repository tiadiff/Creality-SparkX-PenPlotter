using System.Diagnostics;
using System.IO;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

public static partial class UnitTests
{
    /// <summary>The lines of a drawing cut in pieces between one point and the next, whatever the order and the direction.</summary>
    private static List<string> FindSegments(IEnumerable<VectorPath> strokes) => strokes
        .SelectMany(stroke => stroke.Zip(stroke.Skip(1)))
        .Select(pair => new[] { pair.First, pair.Second }.OrderBy(pt => pt.X).ThenBy(pt => pt.Y).ToArray())
        .Select(ends => FormattableString.Invariant($"{ends[0].X:F2} {ends[0].Y:F2} {ends[1].X:F2} {ends[1].Y:F2}"))
        .OrderBy(text => text, StringComparer.Ordinal)
        .ToList();

    private static VectorPath Square(double x, double y, double side) =>
        Line(x, y, x + side, y, x + side, y + side, x, y + side, x, y);

    private static double ShortestTravels(List<VectorPath> strokes)
    {
        double best = double.MaxValue;
        var isTaken = new bool[strokes.Count];
        void Go(Point2D position, int count, double length)
        {
            if (length >= best) return;
            if (count == strokes.Count)
            {
                best = length;
                return;
            }
            for (int i = 0; i < strokes.Count; i++)
            {
                if (isTaken[i]) continue;
                isTaken[i] = true;
                Go(strokes[i][^1], count + 1, length + position.DistanceTo(strokes[i][0]));
                Go(strokes[i][0], count + 1, length + position.DistanceTo(strokes[i][^1]));
                isTaken[i] = false;
            }
        }
        Go(new Point2D(0, 0), 0, 0);
        return best;
    }

    private static void Routes()
    {
        var random = new Random(11);
        double Coordinate(double size) => Math.Round(random.NextDouble() * size, 2);

        // Against the shortest way there is, tried in full: it can be done only with a few strokes
        double sum = 0;
        double worst = 0;
        const int tests = 150;
        for (int test = 0; test < tests; test++)
        {
            var few = Enumerable.Range(0, 7).Select(_ => Line(Coordinate(170), Coordinate(120), Coordinate(170), Coordinate(120))).ToList();
            double ratio = TravelLength(StrokeOptimizer.Optimize(few)) / ShortestTravels(few);
            Check("percorso: non esiste di più breve", ratio > 1 - 1e-9, ratio);
            sum += ratio;
            worst = Math.Max(worst, ratio);
        }
        Console.WriteLine($"percorso di 7 tratti: in media {100 * (sum / tests - 1):F1}% più del più breve, al peggio {100 * (worst - 1):F0}%");
        Check("percorso: in media vicino al più breve", sum / tests < 1.05, sum / tests);

        // Far from each other: nothing is joined, so every segment must still be there
        for (int test = 0; test < 40; test++)
        {
            int count = random.Next(1, 300);
            var strokes = new List<VectorPath>();
            for (int i = 0; i < count; i++)
            {
                double x = i % 20 * 9;
                double y = i / 20 * 9;
                strokes.Add(random.Next(3) == 0
                    ? Square(x, y, 2 + Coordinate(5))
                    : Line(x, y, x + 1 + Coordinate(3), y + Coordinate(6), x + 6 + Coordinate(2), y + Coordinate(7)));
            }
            strokes = strokes.OrderBy(_ => random.Next()).ToList();
            List<string> before = FindSegments(strokes);
            List<VectorPath> result = StrokeOptimizer.Optimize(strokes);
            Check($"percorso {test}: le stesse linee", FindSegments(result).SequenceEqual(before));
            Check($"percorso {test}: gli stessi tratti", result.Count == strokes.Count, $"{result.Count} invece di {strokes.Count}");
            Check($"percorso {test}: i quadrati restano chiusi", result.Count(IsClosed) == strokes.Count(IsClosed));
            Check($"percorso {test}: non più lungo di quello dal più vicino",
                TravelLength(result) <= TravelLength(SlowGreedy(strokes)) + 1e-6, TravelLength(result));
            List<VectorPath> again = StrokeOptimizer.Optimize(strokes);
            Check($"percorso {test}: sempre lo stesso", result.Zip(again).All(pair => pair.First.SequenceEqual(pair.Second)));
        }

        // Two squares: the pen lands on the corner that faces it
        List<VectorPath> squares = StrokeOptimizer.Optimize(new[] { Square(10, 10, 20), Square(60, 10, 20) });
        Check("percorso: il secondo quadrato comincia dal lato del primo",
            squares.Count == 2 && squares[0][0].X == 30 && squares[1][0].X == 60, string.Join(" | ", squares.Select(s => s[0])));
        Check("percorso: un quadrato solo comincia dall'angolo più vicino",
            StrokeOptimizer.Optimize(new[] { Line(30, 30, 10, 30, 10, 10, 30, 10, 30, 30) })[0][0] == new Point2D(10, 10));

        // Lines side by side, as in a hatching: from one to the next, without ever going back
        var hatch = Enumerable.Range(0, 200).Select(i => Line(10, 10 + i * 0.5, 100, 10 + i * 0.5)).OrderBy(_ => random.Next()).ToList();
        Near("percorso: tratteggio", TravelLength(StrokeOptimizer.Optimize(hatch)), new Point2D(0, 0).DistanceTo(new Point2D(10, 10)) + 199 * 0.5, 0.01);
    }

    private static void ShortLifts()
    {
        var usual = new PlotterSettings();
        PlotterSettings brief = usual with { HasShortLifts = true };
        var motion = new MotionLimits();
        // 3 mm from the first to the second, 20 mm from the second to the third
        var drawing = new PlotDrawing(new[] { Line(100, 100, 110, 100), Line(113, 100, 120, 100), Line(140, 100, 150, 100) });
        PlotJob slow = GCodeGenerator.Generate(drawing, usual, motion);
        PlotJob fast = GCodeGenerator.Generate(drawing, brief, motion);

        // From the first time the pen touches the paper to the last one: before and after it is higher
        List<Step> StepsOnSheet(PlotJob job)
        {
            List<Step> steps = Execute(job.GCode);
            int first = steps.FindIndex(step => step.Z == PlotterSettings.ContactZ);
            int last = steps.FindLastIndex(step => step.Z == PlotterSettings.ContactZ);
            return steps.GetRange(first, last - first + 1);
        }
        double HighestBetween(PlotJob job, double from, double to) =>
            StepsOnSheet(job).Where(step => step.X >= from && step.X <= to).Max(step => step.Z);
        Near("alzate: intere di serie", HighestBetween(slow, 110, 113), 8);
        Near("alzate: corte fra tratti vicini", HighestBetween(fast, 112.9, 113), 6);
        Near("alzate: intere fra tratti lontani", HighestBetween(fast, 125, 140), 8);
        Check("alzate: di serie nel G-Code non ce ne sono di corte", !slow.GCode.Contains("Z6.00"));
        Near("alzate: lo stesso risparmio, usate o no", slow.ShortLiftSeconds, fast.ShortLiftSeconds);
        Near("alzate: la durata cala di quanto detto", slow.Seconds - fast.Seconds, fast.ShortLiftSeconds);
        // Up at 800 mm/min and down at 600, with 100 mm/s² of acceleration: up by 1 mm the pen never gets to its speed
        double upwards = 3 / (800 / 60.0) + 800 / 60.0 / 100 - 2 * Math.Sqrt(1 / 100.0);
        double downwards = 2 / 10.0;
        Near("alzate: quanto si risparmia", fast.ShortLiftSeconds, upwards + downwards);

        PlotJob dry = GCodeGenerator.Generate(drawing, brief, motion, PlotJobKind.DryRun);
        Near("alzate: la prova in aria resta a 5 mm dal foglio", Execute(dry.GCode).Min(step => step.Z), 10);
        Check("alzate: la prova in aria le fa vedere", dry.GCode.Contains("Z11.00") && dry.GCode.Contains("Z13.00"));
        Near("alzate: stessa durata della prova in aria", dry.ShortLiftSeconds, fast.ShortLiftSeconds);
        Near("alzate: il contorno non ne ha", GCodeGenerator.Generate(drawing, brief, motion, PlotJobKind.Outline).ShortLiftSeconds, 0);

        PlotterSettings low = brief with { PenLift = 0.7 };
        PlotJob lowJob = GCodeGenerator.Generate(drawing, low, motion);
        Near("alzate: se la penna si alza già poco non cambia niente", lowJob.ShortLiftSeconds, 0);
        Check("alzate: stesso G-Code", lowJob.GCode == GCodeGenerator.Generate(drawing, low with { HasShortLifts = false }, motion).GCode);

        // From the last point of the first stroke: there is nothing left of it, and nothing to lift from
        PlotJob resumed = GCodeGenerator.Generate(drawing, brief, motion, from: new PlotPosition(0, 1));
        Near("alzate: ripresa dalla fine di un tratto", resumed.ShortLiftSeconds, 0);
        Check("alzate: tempi crescenti", ReadMoves(fast).Zip(ReadMoves(fast).Skip(1)).All(pair => pair.First.Seconds <= pair.Second.Seconds));

        PreferencesStore.Save(new Preferences { Settings = brief });
        Check("alzate: scelta ricordata", PreferencesStore.Load().Settings.HasShortLifts);
        PreferencesStore.Save(new Preferences());
        Check("alzate: di serie spente", !PreferencesStore.Load().Settings.HasShortLifts);
    }

    private static void ErrorsWritten()
    {
        if (File.Exists(ErrorLog.Path)) File.Delete(ErrorLog.Path);
        Exception Fail(string message)
        {
            try
            {
                throw new InvalidOperationException(message);
            }
            catch (InvalidOperationException ex)
            {
                return ex;
            }
        }

        Exception first = Fail("primo problema");
        for (int i = 0; i < 5; i++) ErrorLog.Add(first);
        string text = File.ReadAllText(ErrorLog.Path);
        Check("registro: una volta sola", text.Split("primo problema").Length == 2, text);
        Check("registro: data, versione e punto del programma",
            text.StartsWith(DateTime.Now.ToString("yyyy-MM-dd")) && text.Contains("versione ") && text.Contains(nameof(ErrorsWritten)), text);

        ErrorLog.Add(Fail("secondo problema"));
        ErrorLog.Add(first);
        text = File.ReadAllText(ErrorLog.Path);
        Check("registro: uno dopo l'altro", text.Split("primo problema").Length == 3 && text.Contains("secondo problema"));

        for (int i = 0; i < 40; i++) ErrorLog.Add(Fail($"problema {i} " + new string('x', 10_000)));
        text = File.ReadAllText(ErrorLog.Path);
        Check("registro: non cresce senza fine", text.Length <= 200_000 && text.Contains("problema 39") && !text.Contains("primo problema"), text.Length);
        File.Delete(ErrorLog.Path);

        // The folder cannot be made, because there is a file with its name
        string usual = DataFolder.Path;
        string file = WriteFile("cartella", "");
        DataFolder.Path = Path.Combine(file, "dentro");
        ErrorLog.Add(Fail("senza cartella"));
        Check("registro: un problema del disco non ferma nulla", !File.Exists(ErrorLog.Path));
        DataFolder.Path = usual;
        File.Delete(file);
    }

    private static void PreferencesSetAside()
    {
        PreferencesStore.Save(new Preferences { PrinterAddress = "10.0.0.7" });
        string? aside = PreferencesStore.SetAside();
        Check("impostazioni messe da parte", aside != null && File.ReadAllText(aside).Contains("10.0.0.7"), aside);
        Check("impostazioni: si riparte dalle iniziali", PreferencesStore.Load().PrinterAddress == new Preferences().PrinterAddress);
        Check("impostazioni: niente da mettere da parte", PreferencesStore.SetAside() == null);
        if (aside != null) File.Delete(aside);
    }

    private static void BusyDisk()
    {
        // The window does not wait, and of what has been asked for in the meantime only the last one is written
        using (var isFree = new ManualResetEventSlim())
        {
            DiskQueue.Add(isFree.Wait);
            Stopwatch clock = Stopwatch.StartNew();
            for (int i = 1; i <= 50; i++) PreferencesStore.Save(new Preferences { PrinterAddress = $"10.0.0.{i}" });
            Check("disco occupato: la finestra non aspetta", clock.ElapsedMilliseconds < 300, clock.ElapsedMilliseconds);
            isFree.Set();
        }
        Check("disco occupato: resta l'ultima scelta", PreferencesStore.Load().PrinterAddress == "10.0.0.50", PreferencesStore.Load().PrinterAddress);

        // Something that cannot be written does not stop what comes after it
        DiskQueue.Add(() => throw new InvalidOperationException("scrittura impossibile"));
        PreferencesStore.Save(new Preferences { PrinterAddress = "10.0.0.99" });
        Check("disco: un errore non ferma quello che segue", PreferencesStore.Load().PrinterAddress == "10.0.0.99");
        Check("disco: l'errore è nel registro", File.ReadAllText(ErrorLog.Path).Contains("scrittura impossibile"));
        DiskQueue.Add(() => throw new InvalidOperationException("ultima scrittura impossibile"));
        DiskQueue.Finish(); // At the end of the app nothing is thrown

        File.Delete(ErrorLog.Path);
        PreferencesStore.Save(new Preferences());
        DiskQueue.Finish();
    }
}
