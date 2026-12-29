using System.IO;
using System.Text.Json;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

// Long lines, jobs nobody has followed, the sheet remembered on the disk
public static partial class UnitTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>Each line of the drawing is made of one or more pieces, one after the other, all on it.</summary>
    private static bool FollowsLines(List<(Point2D From, Point2D To)> pieces, List<(Point2D From, Point2D To)> lines)
    {
        int next = 0;
        foreach ((Point2D from, Point2D to) in lines)
        {
            Point2D reached = from;
            double length = from.DistanceTo(to);
            do
            {
                if (next == pieces.Count || pieces[next].From != reached) return false;
                double before = reached.DistanceTo(to);
                reached = pieces[next++].To;
                double detour = from.DistanceTo(reached) + reached.DistanceTo(to) - length;
                if (detour > 0.01 || reached.DistanceTo(to) > before) return false;
            }
            while (reached != to);
        }
        return next == pieces.Count;
    }

    private static void LongLines()
    {
        var slow = new PlotterSettings { DrawSpeed = 300, TravelSpeed = 1200 };
        var drawing = new PlotDrawing(new[] { Line(50, 60, 210, 60, 210, 61, 50, 200), Line(60, 70, 61, 70) });
        PlotJob job = GCodeGenerator.Generate(drawing, slow, new MotionLimits());
        IReadOnlyList<PlotMove> moves = ReadMoves(job);
        for (int i = 1; i < moves.Count; i++)
        {
            bool isFlat = moves[i].Z == moves[i - 1].Z;
            double limit = isFlat ? 0.5 + 1e-9 : 2.5;
            Check("nessun movimento più lungo di mezzo secondo", moves[i].Seconds - moves[i - 1].Seconds <= limit, moves[i].Seconds - moves[i - 1].Seconds);
        }

        // The time does not depend on how the lines are divided
        double drawn = (160 + 1 + new Point2D(210, 61).DistanceTo(new Point2D(50, 200)) + 1) / 5.0;
        Check("la durata resta quella delle linee intere", job.Seconds > drawn && job.Seconds < drawn + 40, $"{job.Seconds} {drawn}");

        // Where the pen begins to draw from each point: down on the paper and exactly there
        for (int stroke = 0; stroke < drawing.Strokes.Count; stroke++)
        {
            for (int point = 0; point < drawing.Strokes[stroke].Count - 1; point++)
            {
                PlotMove pen = job.PenAt(job.SecondsAt(new PlotPosition(stroke, point)) + 1e-9);
                Check("inizio della linea", pen.Position == new PlotPosition(stroke, point) && pen.Z == PlotterSettings.ContactZ
                    && pen.Tip.DistanceTo(drawing.Strokes[stroke][point]) < 0.001, $"{stroke}.{point}: {pen}");
            }
        }

        // Half way along a line that takes 32 seconds
        double begin = job.SecondsAt(new PlotPosition(0, 0));
        PlotMove middle = job.PenAt(begin + 16);
        Check("a metà di una linea lunga", middle.Position == default && middle.Tip.DistanceTo(new Point2D(130, 60)) < 1, middle);

        // Stopped there, the whole line has to be made again: nothing of it can be given for certain
        var run = new PlotRun(job, Start);
        long position = moves.Last(move => move.Seconds <= begin + 16).FilePosition;
        run.Update(Reading(job, "printing", position), Start.AddSeconds(1));
        Check("la posizione è quella vera, non la fine della linea", run.Position == default && run.Progress < 100 * (begin + 17) / job.Seconds, run.Progress);
        run.Update(Reading(job, "error", position) with { ErrorMessage = "x" }, Start.AddSeconds(2));
        Check("niente di certo da saltare", run.ResumeFrom == null, run.ResumeFrom);

        var second = new PlotRun(job, Start);
        double third = job.SecondsAt(new PlotPosition(0, 2)) + 10;
        position = moves.Last(move => move.Seconds <= third).FilePosition;
        second.Update(Reading(job, "printing", position), Start.AddSeconds(1));
        second.Update(Reading(job, "error", position) with { ErrorMessage = "x" }, Start.AddSeconds(2));
        Check("si riprende dall'inizio della linea interrotta", second.ResumeFrom == new PlotPosition(0, 2), second.ResumeFrom);

        PlotJob rest = GCodeGenerator.Generate(drawing, slow, new MotionLimits(), from: new PlotPosition(0, 2));
        Check("anche il resto è diviso", ReadMoves(rest).Zip(ReadMoves(rest).Skip(1)).All(pair =>
            pair.First.Z != pair.Second.Z || pair.Second.Seconds - pair.First.Seconds <= 0.5 + 1e-9));
    }

    private static PlotDrawing Comb()
    {
        VectorPath[] strokes = Enumerable.Range(0, 60).Select(i => Line(60 + i * 2, 60, 60 + i * 2, 110 + i % 7)).ToArray();
        return new PlotDrawing(strokes);
    }

    private static PrinterStateInfo Sized(PlotJob job, string state, long position, double seconds, long? size = null) =>
        Reading(job, state, position) with { FileSize = size ?? job.GCode.Length, JobSeconds = seconds };

    /// <summary>A run of which the first half has been seen.</summary>
    private static PlotRun HalfRun(PlotJob job, out DateTime seen, double part = 0.5)
    {
        var run = new PlotRun(job, Start);
        IReadOnlyList<PlotMove> moves = ReadMoves(job);
        seen = Start;
        for (double time = 0; time < job.Seconds * part; time += 1.5)
        {
            seen = Start.AddSeconds(time);
            run.Update(Sized(job, "printing", moves.Last(move => move.Seconds <= time).FilePosition, time), seen);
        }
        return run;
    }

    private static void RunsOutOfSight()
    {
        PlotJob job = GCodeGenerator.Generate(Comb(), new PlotterSettings(), new MotionLimits());
        IReadOnlyList<PlotMove> moves = ReadMoves(job);
        long later = moves.Last(move => move.Seconds <= job.Seconds * 0.8).FilePosition;

        // Found again while it is still drawing
        PlotRun run = HalfRun(job, out DateTime seen);
        DateTime back = seen.AddSeconds(60);
        run.Update(Sized(job, "printing", later, (back - Start).TotalSeconds), back);
        Check("ritrovato in corso", run.State == PlotRunState.Running && Math.Abs(run.Progress - 80) < 2, $"{run.State} {run.Progress}");
        Check("il tempo rimanente resta credibile", Math.Abs(run.Remaining.TotalSeconds - job.Seconds * 0.2) < 5, run.Remaining);

        run = HalfRun(job, out seen);
        run.Update(Sized(job, "paused", later, 9999), seen.AddSeconds(60));
        Check("ritrovato in pausa", run.State == PlotRunState.Paused, run.State);

        run = HalfRun(job, out seen);
        run.Update(Sized(job, "complete", job.GCode.Length, job.Seconds), seen.AddHours(9));
        Check("completato mentre nessuno guardava", run.State == PlotRunState.Completed && !run.IsEndUnknown, run.State);

        // Another file with the same name, sent by another computer
        run = HalfRun(job, out seen);
        run.Update(Sized(job, "printing", 500, 30, size: 777), seen.AddHours(9));
        Check("un altro lavoro con lo stesso nome non è questo", run.State == PlotRunState.Cancelled && run.IsEndUnknown, $"{run.State} {run.IsEndUnknown}");

        // Moonraker does not tell the size: the duration does
        run = HalfRun(job, out seen);
        back = seen.AddSeconds(60);
        run.Update(Sized(job, "printing", later, (back - Start).TotalSeconds - 5, size: 777), back);
        Check("riconosciuto dalla durata", run.State == PlotRunState.Running, run.State);

        // The printer has been switched off and on: it does not know anything
        run = HalfRun(job, out seen);
        run.Update(Reading(job, "standby", 0), seen.AddHours(1));
        Check("stampante riaccesa: fine ignota", run.State == PlotRunState.Cancelled && run.IsEndUnknown && !run.IsStoppedByUser);
        PlotPosition? from = run.ResumeFrom;
        Check("si riprende poco prima dell'ultimo punto visto", from is PlotPosition p && p.Stroke is > 20 and <= 30, from);
        run.Complete();
        Check("l'utente dice che è completo", run.State == PlotRunState.Completed && !run.IsEndUnknown && run.ResumeFrom == null && run.Progress == 100);

        // Closed just after the start: how far it has got is not known, but something may be on the sheet
        run = new PlotRun(job, Start);
        run.Update(Reading(job, "standby", 0), Start.AddHours(1));
        Check("fine ignota subito dopo l'avvio", run.IsEndUnknown && run.ResumeFrom == new PlotPosition(0, 0), run.ResumeFrom);

        // Cancelled from the screen a moment after the start, seen by the app
        run = new PlotRun(job, Start);
        run.Update(Sized(job, "printing", moves[2].FilePosition, 1), Start.AddSeconds(1));
        run.Update(Reading(job, "standby", 0), Start.AddSeconds(2.5));
        Check("interrotto subito: niente da riprendere", run.State == PlotRunState.Cancelled && run.ResumeFrom == null && !run.IsEndUnknown);

        // All the lines are made and the pen is going to its place
        PlotMove lift = moves.First(move => move.Position.Stroke == 60);
        run = HalfRun(job, out _, part: (lift.Seconds + 4.5) / job.Seconds);
        run.Cancel();
        Check("annullato mentre parcheggia: è completo", run.State == PlotRunState.Completed && run.ResumeFrom == null, run.State);

        run = HalfRun(job, out seen);
        run.Cancel();
        Check("interrotto dall'utente", run.State == PlotRunState.Cancelled && run.IsStoppedByUser && run.ResumeFrom != null);
        PlotRunRecord record = run.Record;
        run.Update(Sized(job, "printing", later, 100), seen.AddSeconds(3));
        Check("una volta finito non cambia più", run.Record == record, run.Record);

        // The record brings back everything
        run = HalfRun(job, out seen);
        var twin = new PlotRun(job, JsonSerializer.Deserialize<PlotRunRecord>(JsonSerializer.Serialize(run.Record))!);
        Check("il ricordo di un lavoro è completo", twin.Record == run.Record && twin.Progress == run.Progress && twin.Remaining == run.Remaining
            && twin.StartedAt == run.StartedAt, twin.Record);
        PrinterStateInfo next = Sized(job, "printing", later, (seen - Start).TotalSeconds + 1.5);
        run.Update(next, seen.AddSeconds(1.5));
        twin.Update(next, seen.AddSeconds(1.5));
        Check("e poi va avanti allo stesso modo", twin.Record == run.Record);

        // At random: the progress never goes out of its limits, whatever is read
        var random = new Random(11);
        string[] states = { "printing", "printing", "printing", "paused", "standby", "complete", "error", "cancelled" };
        for (int i = 0; i < 400; i++)
        {
            var wild = new PlotRun(job, Start);
            DateTime now = Start;
            for (int reading = 0; reading < 12; reading++)
            {
                now = now.AddSeconds(random.NextDouble() < 0.2 ? random.Next(3000) : 1.5);
                string state = states[random.Next(states.Length)];
                PrinterLink link = random.NextDouble() < 0.1 ? PrinterLink.Unreachable : random.NextDouble() < 0.05 ? PrinterLink.KlipperStopped : PrinterLink.Ready;
                wild.Update(Sized(job, state, random.Next(job.GCode.Length + 1), random.Next(4000), random.NextDouble() < 0.2 ? 5 : null) with { Link = link }, now);
                bool isRight = wild.Progress is >= 0 and <= 100 && wild.Remaining >= TimeSpan.Zero && wild.SeenAt <= now
                    && (wild.ResumeFrom is not PlotPosition stop || stop.Stroke < 60)
                    && (wild.State != PlotRunState.Completed || (wild.Progress == 100 && wild.ResumeFrom == null))
                    && (!wild.IsActive || !wild.IsEndUnknown);
                if (!isRight) Check("letture a caso", false, $"{state} {link} {wild.Record}");
            }
            var copy = new PlotRun(job, wild.Record);
            Check("letture a caso: il ricordo", copy.Record == wild.Record && copy.ResumeFrom == wild.ResumeFrom, wild.Record);
        }
    }

    private static PaperDrawing Paper(PlotDrawing drawing, PlotterSettings settings, PlotRun? run, PenColor? pen = null, PlotPosition from = default) =>
        new("prova è «così».svg", drawing, settings, pen, new SheetPlacement(
            @"C:\disegni\prova è.svg", new DateTime(2026, 12, 23, 1, 2, 3, DateTimeKind.Utc).AddTicks(1234567),
            new DrawingText { Content = "a\nb", Font = "Arial" }, new DrawingOptions { Shift = new Point2D(0.1, -0.30000000000000004) }, settings))
        {
            Run = run,
            From = from
        };

    private static void SavedSheets()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "SparkXPenPlotter");
        string sheetFile = Path.Combine(folder, "sheet.json");
        string progressFile = Path.Combine(folder, "progress.json");
        Directory.CreateDirectory(folder);
        File.Delete(sheetFile);
        File.Delete(progressFile);
        Check("foglio: niente da ritrovare", SheetStore.Load() == null);

        var settings = new PlotterSettings { PenOffsetX = 12.340000000000002, PenOffsetY = -5.55, DrawSpeed = 777 };
        var random = new Random(5);
        VectorPath[] strokes = Enumerable.Range(0, 80).Select(i => new VectorPath(
            Enumerable.Range(0, 2 + random.Next(9)).Select(_ => new Point2D(60 + random.NextDouble() * 140, 60 + random.NextDouble() * 140)))
        {
            Color = random.Next(0x1000000)
        }).ToArray();
        var drawing = new PlotDrawing(strokes, 0.123456789, new[] { Line(55, 55, 205, 205) }, new[] { Line(50, 50, 210, 210) });
        var motion = new MotionLimits(12000, 18.5, 333);
        var from = new PlotPosition(3, 1);
        PlotJob job = GCodeGenerator.Generate(drawing, settings, motion, from: from);
        PlotRun run = HalfRun(job, out DateTime seen);
        var red = new PenColor(0xff0000, "rosso");
        PaperDrawing paper = Paper(drawing, settings, run, red, from);
        SheetStore.Save(new SavedSheet("127.0.0.1:7125", "rosso", new[] { paper }));
        DiskQueue.Finish();

        SavedSheet? found = SheetStore.Load();
        Check("foglio: ritrovato", found is { PrinterAddress: "127.0.0.1:7125", MountedPen: "rosso", Drawings.Count: 1, IsInUse: true }, found);
        PaperDrawing twin = found!.Drawings[0];
        Check("foglio: stesse linee", twin.Drawing.IsSameAs(drawing));
        Check("foglio: stesso file per la stampante", twin.Run!.Job.GCode == job.GCode && twin.Run.Job.From == from && twin.Run.Job.Motion == motion);
        Check("foglio: stesso avanzamento", twin.Run.Record == run.Record, twin.Run.Record);
        Check("foglio: resto", twin.Name == paper.Name && twin.Pen == red && twin.Placement == paper.Placement && twin.Settings == settings && twin.From == from, twin);

        // Only the progress is written while it goes on
        run.Update(Sized(job, "printing", ReadMoves(job).Last(move => move.Seconds <= job.Seconds * 0.7).FilePosition, 100), seen.AddSeconds(1.5));
        SheetStore.SaveProgress(run.Record);
        DiskQueue.Finish();
        Check("foglio: avanzamento più recente", SheetStore.Load()!.Drawings[0].Run!.Record == run.Record);

        // The progress of another drawing, or an older one, does not count
        SheetStore.SaveProgress(run.Record with { StartedAt = Start.AddHours(1), DoneSeconds = 1 });
        DiskQueue.Finish();
        Check("foglio: avanzamento di un altro lavoro", SheetStore.Load()!.Drawings[0].Run!.Progress < 60 && SheetStore.Load()!.Drawings[0].Run!.Progress > 40,
            SheetStore.Load()!.Drawings[0].Run!.Progress);

        // Damaged files are as if they were not there
        string content = File.ReadAllText(sheetFile);
        foreach (string damaged in new[]
        {
            "", "{", "null", "[]", "{}", content[..(content.Length / 2)], content.Replace("\"FileSize\":", "\"FileSize\":1"),
            content.Replace("\"Drawings\":[", "\"Drawings\":[null,"), content.Replace("\"Placement\":{", "\"Placement\":null,\"X\":{"),
            content.Replace("\"Bounds\":{", "\"Bounds\":null,\"X\":{"), content.Replace("\"State\":\"Running\"", "\"State\":\"Boh\"")
        })
        {
            File.WriteAllText(sheetFile, damaged);
            SavedSheet? read = SheetStore.Load();
            Check("foglio danneggiato", read == null || (read.Drawings.All(p => p is { Run: not null, Placement: not null }) && read.Drawings.Count == 1),
                damaged[..Math.Min(60, damaged.Length)]);
        }
        File.WriteAllText(sheetFile, content);
        File.WriteAllText(progressFile, "{\"StartedAt\":");
        Check("avanzamento danneggiato: resta quello del foglio", SheetStore.Load() is { Drawings.Count: 1 });

        // Nothing left to do: the files disappear
        run.Complete();
        SheetStore.Save(new SavedSheet("127.0.0.1:7125", null, new[] { Paper(drawing, settings, run, from: from) }));
        DiskQueue.Finish();
        Check("foglio finito: niente da ricordare", !File.Exists(sheetFile) && !File.Exists(progressFile) && SheetStore.Load() == null);

        // Of a drawing with more colors a finished one is worth remembering: the others are missing
        SheetStore.Save(new SavedSheet("127.0.0.1:7125", "rosso", new[] { paper, Paper(drawing, settings, null, red) }));
        DiskQueue.Finish();
        found = SheetStore.Load();
        Check("colori: resta il primo, quello mai avviato no", found is { Drawings.Count: 1 } && found.Drawings[0].IsCompleted, found?.Drawings.Count);

        // Many savings one after the other: the last one counts, and no half file is ever read
        for (int i = 0; i < 40; i++)
        {
            SheetStore.Save(new SavedSheet("10.0.0." + i, "rosso", new[] { paper }));
            SheetStore.SaveProgress(run.Record);
            if (i % 5 == 0) Check("lettura durante la scrittura", SheetStore.Load() is null or { Drawings.Count: 1 });
        }
        DiskQueue.Finish();
        Check("vale l'ultimo salvataggio", SheetStore.Load()?.PrinterAddress == "10.0.0.39", SheetStore.Load()?.PrinterAddress);
        File.Delete(sheetFile);
        File.Delete(progressFile);
    }

    private static void GuideAfterInterruption()
    {
        PlotDrawing comb = Comb();
        PlotJob job = GCodeGenerator.Generate(comb, new PlotterSettings(), new MotionLimits());
        var ready = new GuideState
        {
            HasSource = true, Drawing = comb, DrawingSummary = "riepilogo", Address = PrinterAddress.Parse("10.0.0.1"),
            Status = new PrinterStateInfo { Link = PrinterLink.Ready, State = "standby", HomedAxes = "xyz" },
            Mode = PrinterHardwareMode.PenPlotter, HasContact = true
        };

        PlotRun failed = HalfRun(job, out DateTime seen);
        failed.Update(Reading(job, "error", 0) with { ErrorMessage = "x" }, seen.AddSeconds(1));
        PaperDrawing broken = Paper(comb, new PlotterSettings(), failed);
        Guide guide = PlotterGuide.FindNext(ready with { Interrupted = broken });
        Check("guida: riprendi come passo principale", guide is { Title: "Disegno interrotto", Action: GuideAction.Resume, ActionText: "Riprendi disegno" }
            && guide.Detail.Contains($"dal tratto {failed.ResumeFrom!.Value.Stroke + 1} di 60"), guide);
        guide = PlotterGuide.FindNext(ready with { Interrupted = broken, HasContact = false });
        Check("guida: prima il contatto, senza togliere il foglio", guide.Action == GuideAction.RegisterContact && guide.Detail.EndsWith("lascia il foglio dov'è."), guide);
        GuideState asleep = ready with { Interrupted = broken, Status = ready.Status with { HomedAxes = "" } };
        guide = PlotterGuide.FindNext(asleep with { HasContact = false });
        Check("guida: prima l'Home, senza togliere il foglio", guide.Action == GuideAction.Home && guide.Detail.EndsWith("lascia il foglio dov'è."), guide);
        guide = PlotterGuide.FindNext(asleep);
        Check("guida: con i motori spenti si riprende subito", guide.Action == GuideAction.Resume, guide);

        PlotRun unknown = HalfRun(job, out seen);
        unknown.Update(Reading(job, "standby", 0), seen.AddHours(1));
        guide = PlotterGuide.FindNext(ready with { Interrupted = Paper(comb, new PlotterSettings(), unknown) });
        Check("guida: fine ignota", guide is { Title: "Com'è finito il disegno?", Action: GuideAction.Resume }, guide);

        PlotRun stopped = HalfRun(job, out _);
        stopped.Cancel();
        guide = PlotterGuide.FindNext(ready with { Interrupted = Paper(comb, new PlotterSettings(), stopped) });
        Check("guida: fermato dall'utente", guide is { Title: "Disegno interrotto", Action: GuideAction.Draw } && guide.Detail.Contains("foglio nuovo"), guide);
        guide = PlotterGuide.FindNext(ready with { Interrupted = Paper(comb, new PlotterSettings(), stopped), HasContact = false });
        Check("guida: fermato dall'utente, il foglio può cambiare", !guide.Detail.Contains("lascia il foglio"), guide);

        // From a point of the drawing to the next thing to draw
        Check("dopo l'ultimo punto c'è il tratto seguente", comb.FindNext(new PlotPosition(4, 1)) == new PlotPosition(5, 0));
        Check("a metà resta lì", comb.FindNext(new PlotPosition(4, 0)) == new PlotPosition(4, 0));
        Check("alla fine resta alla fine", comb.FindNext(new PlotPosition(60, 0)) == new PlotPosition(60, 0));
    }
}
