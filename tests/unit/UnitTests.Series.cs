using System.Diagnostics;
using System.IO;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

// The series: many texts, each in the place of a copy, on one sheet after the other
public static partial class UnitTests
{
    private const string FiveNames = "Anna\nBruno\nCarla\nDario\nElena";

    private static WrittenText MakeSeries(string content, int sheet = 0, TextAlign align = TextAlign.Center) =>
        new(new DrawingText { Content = content, IsSeries = true, Sheet = sheet, Align = align });

    private static void SeriesOfTexts()
    {
        var one = new DrawingOptions();
        var four = new DrawingOptions { Columns = 2, Rows = 2 };

        // How the texts are divided
        foreach ((string name, string content, int count, string last) in new[]
        {
            ("righe", "Anna\nBruno\nCarla", 3, "«Carla»"),
            ("righe di Windows", "Anna\r\nBruno\r\nCarla\r\n", 3, "«Carla»"),
            ("spazi intorno", "\n\n  Anna\n Bruno \n\n", 2, "«Bruno»"),
            ("colonne di un foglio di calcolo", "Anna\tBianchi\nBruno\tNeri", 2, "«Bruno Neri»"),
            ("testi di più righe", "Anna Bianchi\nVia Roma 1\n\nBruno Neri\nVia Po 2\n \nCarla Verdi", 3, "«Carla Verdi»"),
            ("più righe vuote", "Anna\n\n\n\nBruno", 2, "«Bruno»"),
            ("un testo solo", "Anna", 1, "«Anna»"),
            ("niente", " \n ", 1, "«»"),
        })
        {
            WrittenText series = MakeSeries(content);
            Check($"serie, {name}: quanti", series.CountSheets(one) == count && series.IsSeries == count > 1, series.CountSheets(one));
            Check($"serie, {name}: l'ultimo", series.DescribeSheet(count - 1, one) == last, series.DescribeSheet(count - 1, one));
        }
        Check("senza la serie le righe stanno insieme", new WrittenText(new DrawingText { Content = "a\nb" }).CountSheets(one) == 1);

        // What is on each sheet
        WrittenText names = MakeSeries(FiveNames, sheet: 1);
        Check("serie: fogli", names.CountSheets(four) == 2 && names.CountSheets(one) == 5);
        Check("serie: il foglio resta fra quelli che ci sono", MakeSeries(FiveNames, 4).FindSheet(four) == 1 && MakeSeries(FiveNames, 4).FindSheet(one) == 4);
        Check("serie: descrizione", names.DescribeSheet(0, four) == "da «Anna» a «Dario»" && names.DescribeSheet(1, four) == "«Elena»");
        Check("serie: nomi", names.Name == "Serie di 5 testi" && names.FileName == "Testo 2", names.Name + ", " + names.FileName);
        Check("serie: quanti testi", names.DescribeCopies(four) == "1 testo" && MakeSeries(FiveNames).DescribeCopies(four) == "4 testi");
        Check("copie: quante", new WrittenText(new DrawingText { Content = "a" }).DescribeCopies(four) == "4 copie");
        Check("posti: avanti e indietro", Enumerable.Range(0, 6).Select(i => DrawingLayout.FindPlace(i, new DrawingOptions { Columns = 3, Rows = 2 }))
            .SequenceEqual(new[] { 0, 1, 2, 5, 4, 3 }));

        var preferences = new Preferences { Text = new DrawingText { Content = FiveNames, IsSeries = true, Sheet = 3 } };
        PreferencesStore.Save(preferences);
        Check("serie: ritrovata al foglio in cui era", PreferencesStore.Load().Text == preferences.Text, PreferencesStore.Load().Text);
        PreferencesStore.Save(new Preferences());
    }

    private static void SheetsOfSeries()
    {
        var settings = new PlotterSettings();
        var one = new DrawingOptions();
        var four = new DrawingOptions { Columns = 2, Rows = 2 };

        // Texts all equal are like the copies of one of them, whatever has been chosen
        foreach (string? font in new[] { null, "Arial" })
        foreach (bool isWrapped in new[] { false, true })
        foreach (DrawingOptions options in new[]
        {
            four, four with { Columns = 3, Rows = 1, QuarterTurns = 1 }, four with { SizePercent = 60, Shift = new Point2D(7, -4), CopyGap = 2.5 },
            four with { Columns = 1, Fill = FillStyle.Hatching, Tip = PenTip.Fine }
        })
        {
            var text = new DrawingText { Content = "Ciao Gigi", Font = font, IsWrapped = isWrapped };
            string equal = string.Join('\n', Enumerable.Repeat(text.Content, options.CopyCount));
            PlotDrawing copies = new WrittenText(text).Place(options, settings);
            PlotDrawing series = new WrittenText(text with { Content = equal, IsSeries = true }).Place(options, settings);

            string name = $"serie di testi uguali, {font ?? "penna"}, {options.Columns} × {options.Rows}{(isWrapped ? ", a capo" : "")}";
            double Ink(PlotDrawing drawing) => drawing.Strokes.Sum(stroke => stroke.TotalLength);
            Near($"{name}: stessa scala", series.Scale, copies.Scale, copies.Scale * 0.001);
            Near($"{name}: stessa linea", Ink(series), Ink(copies), Ink(copies) * 0.005);
            double farthest = series.Strokes.SelectMany(stroke => stroke).Max(pt => FindDistance(copies.Strokes, pt));
            Check($"{name}: stessi posti", farthest < 0.05, farthest);
            Check($"{name}: stesso contorno", Math.Abs(series.MinX - copies.MinX) < 0.03 && Math.Abs(series.MaxY - copies.MaxY) < 0.03);
        }

        // The letters are as high, and in the same place, on all the sheets
        const string names = "Anna\nGiorgio Pappagallo\nArna";
        foreach (TextAlign align in Enum.GetValues<TextAlign>())
        {
            PlotDrawing[] sheets = Enumerable.Range(0, 3).Select(sheet => MakeSeries(names, sheet, align).Place(one, settings)).ToArray();
            (double Left, double Right, double Bottom, double Top) Measure(PlotDrawing drawing)
            {
                List<Point2D> points = drawing.Strokes.SelectMany(stroke => stroke).ToList();
                return (points.Min(pt => pt.X), points.Max(pt => pt.X), points.Min(pt => pt.Y), points.Max(pt => pt.Y));
            }
            var (first, last) = (Measure(sheets[0]), Measure(sheets[2]));
            Check($"serie {align}: stessa scala", sheets.All(sheet => sheet.Scale == sheets[0].Scale));
            Check($"serie {align}: righe alla stessa altezza", Math.Abs(first.Top - last.Top) < 0.02 && Math.Abs(first.Bottom - last.Bottom) < 0.02, $"{first} {last}");
            Check($"serie {align}: stesso contorno", sheets.All(sheet => (sheet.MinX, sheet.MaxX, sheet.MinY, sheet.MaxY) == (sheets[0].MinX, sheets[0].MaxX, sheets[0].MinY, sheets[0].MaxY)));
            bool isAligned = align switch
            {
                TextAlign.Left => Math.Abs(first.Left - last.Left) < 0.02 && first.Left - sheets[0].MinX < 2,
                TextAlign.Right => Math.Abs(first.Right - last.Right) < 0.02 && sheets[0].MaxX - first.Right < 2,
                _ => Math.Abs((first.Left + first.Right) / 2 - settings.PaperCenter.X) < 1.5
            };
            Check($"serie {align}: allineata", isAligned, $"{first} {last}");
        }

        // Each text in its place, as when reading. On the last sheet some are left empty
        PlotDrawing full = MakeSeries(FiveNames).Place(four, settings);
        PlotDrawing rest = MakeSeries(FiveNames, 1).Place(four, settings);
        Point2D center = settings.PaperCenter;
        int[] FindQuarters(PlotDrawing drawing) => drawing.Strokes
            .Select(stroke => stroke.Select(pt => (pt.X > center.X ? 1 : 0) + (pt.Y < center.Y ? 2 : 0)).Distinct().Single())
            .Distinct().ToArray(); // Fails when a stroke goes from a place to another
        Check("serie: un testo in ogni posto, avanti e indietro", FindQuarters(full).SequenceEqual(new[] { 0, 1, 3, 2 }), string.Join(" ", FindQuarters(full)));
        Check("serie: sull'ultimo foglio uno solo, il primo", FindQuarters(rest).SequenceEqual(new[] { 0 }), string.Join(" ", FindQuarters(rest)));
        Check("serie: dentro i margini", DrawingLayout.FindSizeProblem(full, settings) == null);
        PlotDrawing elena = MakeSeries("Elena\nBruno").Place(four with { SizePercent = 50 }, settings);
        Check("serie: il primo testo è dietro a sinistra", FindQuarters(elena).SequenceEqual(new[] { 0, 1 }));
        Check("serie: testi che non si possono scrivere", MakeSeries("漢\n字").Place(one, settings).IsEmpty && MakeSeries("漢\nAnna").Place(one, settings).IsEmpty);

        // A long list does not keep waiting
        string many = string.Join('\n', Enumerable.Range(1, 300).Select(i => $"Nome {i} Cognome"));
        Stopwatch watch = Stopwatch.StartNew();
        PlotDrawing long300 = new WrittenText(new DrawingText { Content = many, IsSeries = true, IsWrapped = true, Font = "Arial" }).Place(four, settings);
        Console.WriteLine($"serie di 300 testi: {watch.ElapsedMilliseconds} ms");
        Check("serie lunga in poco tempo", watch.ElapsedMilliseconds < 3000 && !long300.IsEmpty, watch.ElapsedMilliseconds);

        // What the guide says after a sheet, and what is remembered of it
        var state = new GuideState
        {
            HasSource = true, IsText = true, Drawing = full, DrawingSummary = "riassunto", Address = PrinterAddress.Parse("127.0.0.1"),
            Status = new PrinterStateInfo { Link = PrinterLink.Ready }, Mode = PrinterHardwareMode.PenPlotter, HasContact = true,
            SheetNumber = 1, SheetCount = 2, NextTexts = "«Elena»"
        };
        Check("guida: foglio da fare", PlotterGuide.FindNext(state) is { Action: GuideAction.Draw, Title: "Tutto pronto" });
        Guide next = PlotterGuide.FindNext(state with { IsSheetDrawn = true });
        Check("guida: foglio fatto", next.Action == GuideAction.NextSheet && next.Title == "Foglio 1 di 2 completato" && next.Detail.Contains("«Elena»"), next);
        Guide end = PlotterGuide.FindNext(state with { IsSheetDrawn = true, SheetNumber = 2, NextTexts = "" });
        Check("guida: serie finita", end is { Action: GuideAction.NextSheet, Title: "Serie completata", ActionText: "Ricomincia" }, end);
        Check("guida: senza contatto prima si registra", PlotterGuide.FindNext(state with { IsSheetDrawn = true, HasContact = false }).Step == PlotterStep.Pen);

        PlotJob job = GCodeGenerator.Generate(full, settings, new MotionLimits());
        var run = new PlotRun(job, Start);
        run.Complete();
        PaperDrawing done = Paper(full, settings, run);
        Check("foglio finito: da togliere e basta", !new SavedSheet("127.0.0.1", null, new[] { done }).IsInUse);
        PaperDrawing part = done with { Placement = done.Placement with { Text = new DrawingText { Content = FiveNames, IsSeries = true } } };
        Check("foglio di una serie: si ricorda, per andare avanti", new SavedSheet("127.0.0.1", null, new[] { part }).IsInUse);
    }
}
