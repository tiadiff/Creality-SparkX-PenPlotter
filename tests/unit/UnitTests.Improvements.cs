using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

// The speed changed while drawing, the search for the printers, the recent files
public static partial class UnitTests
{
    /// <summary>The lists are compared by what they contain.</summary>
    private static bool AreSame(Preferences a, Preferences b) =>
        a with { RecentFiles = b.RecentFiles } == b && a.RecentFiles.SequenceEqual(b.RecentFiles);

    private static void RecentFilesInPreferences()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "SparkXPenPlotter");
        string file = Path.Combine(folder, "settings.json");
        Directory.CreateDirectory(folder);

        var preferences = new Preferences { RecentFiles = new[] { @"C:\a\è «uno».svg", @"\\server\due.png" }, LastFile = @"C:\a\è «uno».svg" };
        PreferencesStore.Save(preferences);
        Check("recenti: andata e ritorno", AreSame(PreferencesStore.Load(), preferences), string.Join("|", PreferencesStore.Load().RecentFiles));

        // Written by the version of before, which did not know them
        File.WriteAllText(file, "{\"PrinterAddress\":\"1.2.3.4\",\"LastFile\":\"C:\\\\x.svg\"}");
        Preferences older = PreferencesStore.Load();
        Check("recenti: file della versione precedente", older.RecentFiles.Count == 0 && older.LastFile == @"C:\x.svg", older);

        File.WriteAllText(file, "{\"RecentFiles\":[null,\"\",\"  \",\"C:\\\\x.svg\"]}");
        Check("recenti: valori vuoti scartati", PreferencesStore.Load().RecentFiles.SequenceEqual(new[] { @"C:\x.svg" }));
        File.WriteAllText(file, "{\"RecentFiles\":null}");
        Check("recenti: elenco nullo", PreferencesStore.Load().RecentFiles.Count == 0);
        foreach (string damaged in new[] { "{\"RecentFiles\":7}", "{\"RecentFiles\":[7]}", "{\"RecentFiles\":{\"a\":1}}" })
        {
            File.WriteAllText(file, damaged);
            Check($"recenti: file danneggiato «{damaged}»", AreSame(PreferencesStore.Load(), new Preferences()));
        }
        Directory.Delete(folder, true);
    }

    /// <summary>The speed left by the job of before must not change this one, nor this one the next.</summary>
    private static void SpeedInFile()
    {
        PlotDrawing drawing = SampleDrawing();
        foreach (PlotJobKind kind in Enum.GetValues<PlotJobKind>())
        {
            foreach (bool isByHand in new[] { false, true })
            {
                PlotJob job = GCodeGenerator.Generate(drawing, new PlotterSettings(), new MotionLimits(), kind, registerContact: isByHand);
                string[] commands = job.GCode.Split('\n').Select(line => line.Split(';')[0].Trim()).Where(line => line != "").ToArray();
                int[] resets = Enumerable.Range(0, commands.Length).Where(i => commands[i].StartsWith("M220")).ToArray();
                int firstMove = Array.FindIndex(commands, command => command.StartsWith("G1 "));
                int lastMove = Array.FindLastIndex(commands, command => command.StartsWith("G1 "));
                string name = $"velocità nel file, {kind}, {(isByHand ? "a mano" : "dal programma")}";
                Check(name, resets.Length == 2 && resets.All(i => commands[i] == "M220 S100"), string.Join(",", resets));
                Check(name + ": prima di muoversi e dopo", resets[0] < firstMove && resets[1] > lastMove, $"{firstMove} {lastMove}");
            }
        }
        PlotJob rest = GCodeGenerator.Generate(drawing, new PlotterSettings(), new MotionLimits(), from: new PlotPosition(1, 0));
        Check("velocità nel file, ripresa", Regex.Matches(rest.GCode, "^M220 S100", RegexOptions.Multiline).Count == 2);
    }

    private static void SpeedOfRuns()
    {
        PlotJob job = GCodeGenerator.Generate(Comb(), new PlotterSettings(), new MotionLimits());
        IReadOnlyList<PlotMove> moves = ReadMoves(job);
        long PlaceAt(double seconds) => moves.Last(move => move.Seconds <= seconds).FilePosition;

        // The speed is set to a new value when a third of the drawing is made. The printer reads the file 2 seconds ahead
        foreach (double speed in new[] { 0.3, 0.5, 0.9, 1.0, 1.4, 2.0 })
        {
            foreach (double slowness in new[] { 1.0, 1.4 })
            {
                var run = new PlotRun(job, Start);
                double done = 0;
                double previous = 0;
                double worstRemaining = 0;
                double worstPosition = 0;
                double time = 0;
                double changedAt = double.NaN;
                while (done < job.Seconds)
                {
                    double now = done < job.Seconds / 3 ? 1 : speed;
                    if (now == speed && double.IsNaN(changedAt)) changedAt = time;
                    done = Math.Min(job.Seconds, done + 1.5 * now / slowness);
                    time += 1.5;
                    double read = Math.Min(job.Seconds, done + 2 * now / slowness);
                    run.Update(Sized(job, "printing", PlaceAt(read), time) with { SpeedPercent = 100 * now }, Start.AddSeconds(time));
                    Check("velocità: avanzamento crescente", run.Progress >= previous - 0.5, $"{previous} -> {run.Progress}");
                    previous = run.Progress;
                    if (time < 30 || time < changedAt + 6 || done >= job.Seconds) continue;

                    double missing = (job.Seconds - done) * slowness / now;
                    if (now != speed) missing = double.NaN; // The change to come cannot be known
                    if (!double.IsNaN(missing)) worstRemaining = Math.Max(worstRemaining, Math.Abs(run.Remaining.TotalSeconds - missing));
                    worstPosition = Math.Max(worstPosition, Math.Abs(run.Progress / 100 * job.Seconds - done));
                }
                double rest = job.Seconds * 2 / 3 * slowness / speed;
                Console.WriteLine($"velocità {speed:P0}, lentezza {slowness}: errore massimo sul tempo rimanente {worstRemaining:F1} s su {rest:F0}, sulla posizione {worstPosition:F1} s");
                Check($"velocità {speed}: tempo rimanente affidabile", worstRemaining < rest * 0.12 + 3, worstRemaining);
                Check($"velocità {speed}: posizione affidabile", worstPosition < 4 * Math.Max(1, speed), worstPosition);
                run.Update(Sized(job, "complete", job.GCode.Length, time), Start.AddSeconds(time + 1));
                Check($"velocità {speed}: completato", run.State == PlotRunState.Completed && run.Remaining == TimeSpan.Zero, run.State);
            }
        }

        // The time left changes as soon as the speed is read, without waiting for the pace to be measured again
        PlotRun half = HalfRun(job, out DateTime seen);
        double usual = half.Remaining.TotalSeconds;
        PrinterStateInfo same = Sized(job, "printing", PlaceAt((seen - Start).TotalSeconds), (seen - Start).TotalSeconds);
        half.Update(same with { SpeedPercent = 200 }, seen.AddSeconds(0.01));
        Check("velocità: il doppio dimezza il tempo", Math.Abs(half.Remaining.TotalSeconds - usual / 2) < 2, $"{usual} {half.Remaining}");
        half.Update(same with { SpeedPercent = 50 }, seen.AddSeconds(0.02));
        Check("velocità: la metà lo raddoppia", Math.Abs(half.Remaining.TotalSeconds - usual * 2) < 4, $"{usual} {half.Remaining}");

        // A value that makes no sense does not stop everything
        foreach (double odd in new[] { 0.0, -50, 1e9, 1e-9 })
        {
            half.Update(same with { SpeedPercent = odd }, seen.AddSeconds(0.03));
            Check($"velocità assurda {odd}", half.Remaining > TimeSpan.Zero && half.Remaining < TimeSpan.FromDays(1), half.Remaining);
        }

        // What is on the paper for sure: when the printer goes faster, more of what it has read is still to be drawn
        foreach (double speed in new[] { 1.0, 2.0 })
        {
            PlotRun stopped = HalfRun(job, out seen);
            double done = (seen - Start).TotalSeconds;
            double read = done + 2 * speed;
            stopped.Update(Sized(job, "printing", PlaceAt(read), done) with { SpeedPercent = 100 * speed }, seen.AddSeconds(0.1));
            stopped.Update(Sized(job, "printing", PlaceAt(read + 1.5 * speed), done + 1.5) with { SpeedPercent = 100 * speed }, seen.AddSeconds(1.6));
            stopped.Cancel();
            PlotPosition from = stopped.ResumeFrom!.Value;
            double from1 = job.SecondsAt(from);
            Check($"velocità {speed}: si riprende da un punto già disegnato", from1 <= done + 1.5 * speed + 0.1 && from1 > done - 12, $"{from1} {done}");
        }

        // The record of the speed, also when it was not there
        PlotRun fast = HalfRun(job, out seen);
        fast.Update(Sized(job, "printing", PlaceAt((seen - Start).TotalSeconds + 1), 1) with { SpeedPercent = 140 }, seen.AddSeconds(1.5));
        var twin = new PlotRun(job, JsonSerializer.Deserialize<PlotRunRecord>(JsonSerializer.Serialize(fast.Record))!);
        Check("velocità: nel ricordo", fast.Record.Speed == 1.4 && twin.Remaining == fast.Remaining && twin.Record == fast.Record, twin.Record);
        string older = Regex.Replace(JsonSerializer.Serialize(fast.Record), ",\"Speed\":[0-9.]+", "");
        var old = new PlotRun(job, JsonSerializer.Deserialize<PlotRunRecord>(older)!);
        Check("velocità: ricordo della versione precedente", !older.Contains("Speed\"") && old.Record.Speed == 1 && old.Progress == fast.Progress, older);
        var broken = new PlotRun(job, fast.Record with { Speed = 0 });
        Check("velocità: ricordo senza senso", broken.Remaining > TimeSpan.Zero && broken.Remaining < TimeSpan.FromDays(1), broken.Remaining);
    }

    private static void HostsOfNetwork()
    {
        static List<string> Find(string address, string mask) =>
            PrinterFinder.FindHosts(IPAddress.Parse(address), IPAddress.Parse(mask)).Select(host => host.ToString()).ToList();

        List<string> home = Find("192.168.1.20", "255.255.255.0");
        Check("rete /24: tutti gli altri", home.Count == 253 && home[0] == "192.168.1.1" && home[^1] == "192.168.1.254"
            && !home.Contains("192.168.1.20") && home.Contains("192.168.1.50"), home.Count);
        List<string> small = Find("10.0.0.130", "255.255.255.128");
        Check("rete /25", small.Count == 125 && small[0] == "10.0.0.129" && small[^1] == "10.0.0.254", $"{small.Count} {small[0]} {small[^1]}");
        List<string> wide = Find("172.16.5.9", "255.255.252.0");
        Check("rete /22 intera", wide.Count == 1021 && wide[0] == "172.16.4.1" && wide[^1] == "172.16.7.254", $"{wide.Count} {wide[0]} {wide[^1]}");
        List<string> large = Find("10.20.30.40", "255.0.0.0");
        Check("rete /8: solo gli indirizzi vicini", large.Count == 253 && large.All(host => host.StartsWith("10.20.30.")), large.Count);
        Check("rete /30", Find("10.0.0.1", "255.255.255.252").SequenceEqual(new[] { "10.0.0.2" }));
        Check("collegamento diretto", Find("10.0.0.1", "255.255.255.255").Count == 0 && Find("10.0.0.1", "255.255.255.254").Count == 0);
        Check("ultimo indirizzo possibile", Find("255.255.255.10", "255.255.255.0").Count == 253);
        Check("maschera mancante", Find("192.168.1.7", "0.0.0.0").Count == 253);
        Check("senza doppioni", home.Distinct().Count() == home.Count);

        Check("stampante trovata: nome e indirizzo", new FoundPrinter(new PrinterAddress("10.0.0.7", 7125), "SparkX").ToString() == "SparkX · 10.0.0.7");
        Check("stampante trovata: senza nome", new FoundPrinter(new PrinterAddress("10.0.0.7", 80), "").ToString() == "10.0.0.7:80");
    }

    /// <summary>A bed written deeper than what the printer reaches: the pen is left as far as it can go, and nothing else changes.</summary>
    private static void ParkingInsideLimits()
    {
        PlotDrawing drawing = SampleDrawing();
        var limits = new AxisLimits(-5, 260, -5, 235, -5, 250);
        var known = new MotionLimits { Axes = limits };
        foreach (PlotterSettings settings in new[]
        {
            new PlotterSettings(), new PlotterSettings { PenOffsetX = 12.34, PenOffsetY = -5.5 }, new PlotterSettings { BedWidth = 300, BedHeight = 400 }
        })
        {
            foreach (PlotJobKind kind in Enum.GetValues<PlotJobKind>())
            {
                foreach (bool isByHand in new[] { false, true })
                {
                    string name = $"parcheggio, {kind}, {(isByHand ? "a mano" : "dal programma")}, piatto da {settings.BedHeight}";
                    List<Step> free = Execute(GCodeGenerator.Generate(drawing, settings, new MotionLimits(), kind, registerContact: isByHand).GCode);
                    Near(name + ": senza stampante", free[^1].Y, settings.BedHeight - 20);

                    PlotJob job = GCodeGenerator.Generate(drawing, settings, known, kind, registerContact: isByHand);
                    List<Step> steps = Execute(job.GCode);
                    Near(name + ": X", steps[^1].X, 10);
                    Near(name + ": Y", steps[^1].Y, 235);
                    Near(name + ": in alto", steps[^1].Z, free[^1].Z);
                    Check(name + ": mai fuori dai limiti", steps.Where(s => !double.IsNaN(s.X)).All(s => s.X >= -5 && s.X <= 260 && s.Y >= -5 && s.Y <= 235));
                    Check(name + ": il lavoro ricorda i limiti", job.Motion.Axes == limits);

                    // Where the bed is as deep as written, the file is the one of always
                    var wide = new MotionLimits { Axes = new AxisLimits(-5, 500, -5, 500, -5, 250) };
                    Check(name + ": con lo spazio non cambia niente",
                        GCodeGenerator.Generate(drawing, settings, wide, kind, registerContact: isByHand).GCode ==
                        GCodeGenerator.Generate(drawing, settings, new MotionLimits(), kind, registerContact: isByHand).GCode);
                }
            }
        }
        Check("il punto più vicino", limits.Nearest(new Point2D(-20, 300)) == new Point2D(-5, 235) && limits.Nearest(new Point2D(7, 8)) == new Point2D(7, 8));

        // Remembered on the disk: the file written again has to be the one sent to the printer
        string folder = Path.Combine(AppContext.BaseDirectory, "SparkXPenPlotter");
        string sheetFile = Path.Combine(folder, "sheet.json");
        Directory.CreateDirectory(folder);
        PlotJob sent = GCodeGenerator.Generate(drawing, new PlotterSettings(), known);
        PlotRun run = HalfRun(sent, out _);
        SheetStore.Save(new SavedSheet("127.0.0.1:7125", null, new[] { Paper(drawing, new PlotterSettings(), run) }));
        DiskQueue.Finish();
        SavedSheet? found = SheetStore.Load();
        Check("limiti ricordati sul disco", found is { Drawings.Count: 1 } && found.Drawings[0].Run!.Job.GCode == sent.GCode
            && found.Drawings[0].Run!.Job.Motion == known, found?.Drawings.Count);

        // A sheet left by the version of before, which did not know the limits and has parked at the depth of the bed
        PlotJob older = GCodeGenerator.Generate(drawing, new PlotterSettings(), new MotionLimits());
        SheetStore.Save(new SavedSheet("127.0.0.1:7125", null, new[] { Paper(drawing, new PlotterSettings(), HalfRun(older, out _)) }));
        DiskQueue.Finish();
        string content = File.ReadAllText(sheetFile);
        string before = Regex.Replace(content, "\"Axes\":\\s*null,?", "");
        before = Regex.Replace(before, ",(\\s*})", "$1");
        Check("il campo nuovo c'era", before != content, content[..Math.Min(400, content.Length)]);
        File.WriteAllText(sheetFile, before);
        found = SheetStore.Load();
        Check("foglio della versione precedente", found is { Drawings.Count: 1 } && found.Drawings[0].Run!.Job.GCode == older.GCode, before[..Math.Min(400, before.Length)]);
        File.Delete(sheetFile);
        File.Delete(Path.Combine(folder, "progress.json"));
    }
}
