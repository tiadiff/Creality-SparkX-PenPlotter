using System.IO;
using System.Text.RegularExpressions;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

// The configuration of the printer: what is recognised, what is changed and what is left alone
public static partial class UnitTests
{
    // Made like the file of the printer: other blocks before and after, and some inside the one that matters
    private const string Sensorless = """
        [force_move]
        enable_force_move: true

        [homing_override]
        axes: xyz
        gcode:
          {% set home_all = 'X' not in params and 'Y' not in params %}
          {% if home_all or 'Y' in params %}
            _HOME_Y
          {% endif %}
          {% if home_all or 'Z' in params %}
            {% if x_axes[2] is not defined %}
              PRES_CHECK RUN=1
            {% endif %}
            _HOME_Z
          {% endif %}
          M204 S10000

        """;

    private static void HomeBlocks()
    {
        string? block = KlipperConfig.FindHomeBlock(Sensorless);
        Check("blocco Home Z: finisce al suo endif", block != null && block.Contains("_HOME_Z") && block.EndsWith("{% endif %}") && !block.Contains("M204"), block);

        string changed = KlipperConfig.ReplaceHomeBlock(Sensorless, block!, KlipperConfig.PlotterHomeBlock);
        Check("blocco Home Z: il resto del file resta com'era", changed.Replace(KlipperConfig.PlotterHomeBlock, block) == Sensorless);
        Check("blocco Home Z: niente scende più", !changed.Contains("_HOME_Z") && !changed.Contains("PRES_CHECK"), changed);
        Check("blocco Home Z: riconosciuto", KlipperConfig.DetectMode(changed) == PrinterHardwareMode.PenPlotter, KlipperConfig.DetectMode(changed));
        Check("blocco Home Z: di fabbrica", KlipperConfig.DetectMode(Sensorless) == PrinterHardwareMode.ThreeDPrinting, KlipperConfig.DetectMode(Sensorless));
        string? again = KlipperConfig.FindHomeBlock(changed);
        Check("blocco Home Z: si ritrova per rimetterlo", again == KlipperConfig.PlotterHomeBlock
            && KlipperConfig.ReplaceHomeBlock(changed, again, block!) == Sensorless, again);

        // Written by the versions of before, the pen is protected but nobody else is stopped
        string[] rows = KlipperConfig.PlotterHomeBlock.Split('\n');
        int guard = Array.FindIndex(rows, row => row.Contains("not in params"));
        string older = string.Join('\n', rows.Where((_, index) => index < guard || index > guard + 2));
        Check("blocco Home Z: quello di prima si aggiorna", guard > 0 && older.Contains("SET_KINEMATIC_POSITION Z=25.0 SET_HOMED=Z")
            && KlipperConfig.DetectMode(older) == PrinterHardwareMode.PenPlotterOutdated, older);
        Check("blocco Home Z: gli altri si fermano prima di ogni movimento", rows[guard + 1].Contains(KlipperConfig.PrintRefusal)
            && rows[guard + 2].Trim() == "{% endif %}" && rows.Take(guard).All(row => !Regex.IsMatch(row, @"^\s*(G\d|SET_)")), KlipperConfig.PlotterHomeBlock);
        string permission = Regex.Match(rows[guard], @"'(\w+)' not in params").Groups[1].Value;
        Check("blocco Home Z: il programma ha il permesso", permission != "" && !permission.Any("XYZ".Contains)
            && Regex.IsMatch(KlipperConfig.PlotterHomeCommand, $@"^G28 {permission}\d$"), KlipperConfig.PlotterHomeCommand);
        Check("messaggio per chi stampa: solo lettere semplici", KlipperConfig.PrintRefusal.All(letter => char.IsAscii(letter) && !"\"'\\#;{}".Contains(letter)));

        int flat = Array.FindIndex(rows, row => row.Trim() == KlipperConfig.FlatBedCommand);
        int declared = Array.FindIndex(rows, row => row.Contains("SET_KINEMATIC_POSITION"));
        Check("blocco Home Z: il piatto è piano prima di dichiarare l'altezza", flat > guard && flat < declared, KlipperConfig.PlotterHomeBlock);

        string plain = KlipperConfig.PlainPlotterHomeBlock;
        Check("senza le variabili delle macro: solo quella riga in meno", !plain.Contains("SET_GCODE_VARIABLE")
            && plain.Split('\n').Length == KlipperConfig.PlotterHomeBlock.Split('\n').Length - 1, plain);
        Check("senza le variabili delle macro: riconosciuto", KlipperConfig.DetectMode(plain) == PrinterHardwareMode.PenPlotter);

        // The pen can only go up, whatever the block contains
        string[] moves = KlipperConfig.PlotterHomeBlock.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("G1")).ToArray();
        Check("la Home Z della penna sale soltanto", moves.Length == 1 && moves[0] == "G1 Z5.0 F600", string.Join(" | ", moves));

        string cli = File.ReadAllText(Path.Combine(FindRepository(), "cli", "manage_printer_config.py")).Replace("\r", "");
        Check("cli: stesso blocco per la penna", cli.Contains(KlipperConfig.PlotterHomeBlock));
        Check("cli: stesso blocco di fabbrica", cli.Contains(KlipperConfig.FactoryHomeBlock));
    }

    private static void FilamentSensor()
    {
        static string Config(string pause, string pin) => $"""
            [filament_switch_sensor altro]
            pause_on_runout: true
            switch_pin: nozzle_mcu:PA1

            [filament_switch_sensor filament_sensor]
            # di fabbrica
            pause_on_runout: {pause}
            switch_pin: {pin}
            runout_gcode:
              M117 finito

            [printer]
            max_accel: 10000

            """;

        string factory = Config("true", "!nozzle_mcu:PA1");
        string plotter = KlipperConfig.SetPauseOnRunout(factory, false);
        Check("sensore: cambia solo il suo", plotter == Config("false", "!nozzle_mcu:PA1"), plotter);
        Check("sensore: torna com'era", KlipperConfig.RestoreFilamentSensor(plotter, factory) == factory);
        Check("sensore: senza copia si riaccende", KlipperConfig.RestoreFilamentSensor(plotter, null) == factory);

        string quiet = Config("False", "!nozzle_mcu:PA1");
        Check("sensore: chi non lo voleva lo ritrova spento",
            KlipperConfig.RestoreFilamentSensor(plotter, quiet) == plotter, KlipperConfig.RestoreFilamentSensor(plotter, quiet));

        string old = Config("false", "nozzle_mcu:PA1"); // Left by the first versions of the scripts
        Check("sensore: contatto rimesso al dritto", KlipperConfig.RestoreFilamentSensor(old, factory) == factory);
        Check("sensore: contatto rimesso al dritto anche senza copia", KlipperConfig.RestoreFilamentSensor(old, null) == factory);
        string upright = Config("true", "nozzle_mcu:PA1");
        Check("sensore: se era così di fabbrica resta così", KlipperConfig.RestoreFilamentSensor(old, upright) == upright);
        string another = Config("false", "nozzle_mcu:PA11");
        Check("sensore: un altro contatto non si tocca",
            KlipperConfig.RestoreFilamentSensor(another, null) == Config("true", "nozzle_mcu:PA11"), KlipperConfig.RestoreFilamentSensor(another, null));
    }

    private static void ForcedLeveling()
    {
        static string Config(string leveling) => $"""
            [printer]
            max_accel: 10000

            [virtual_sdcard]
            path: /usr/data/printer_data/gcodes
            # prima del primo file
            {leveling}
            offset_value: -0.1

            [altro]
            forced_leveling: true

            """;

        foreach (string yes in new[] { "true", "True", "1", "yes", "on" })
        {
            string stopped = KlipperConfig.StopForcedLeveling(Config("forced_leveling: " + yes));
            Check($"livellamento {yes}: spento solo il suo", stopped == Config("forced_leveling: false # true without the pen"), stopped);
            Check($"livellamento {yes}: torna acceso", KlipperConfig.RestoreForcedLeveling(stopped) == Config("forced_leveling: true"));
        }
        string windows = Config("forced_leveling = true   # commento").Replace("\n", "\r\n");
        Check("livellamento: il resto della riga resta com'era",
            KlipperConfig.RestoreForcedLeveling(KlipperConfig.StopForcedLeveling(windows)) == windows, KlipperConfig.StopForcedLeveling(windows));
        foreach (string nothing in new[] { "forced_leveling: false", "", "#forced_leveling: true", "forced_leveling: 10" })
        {
            Check($"livellamento «{nothing}»: niente da cambiare", KlipperConfig.StopForcedLeveling(Config(nothing)) == Config(nothing)
                && KlipperConfig.RestoreForcedLeveling(Config(nothing)) == Config(nothing), KlipperConfig.StopForcedLeveling(Config(nothing)));
        }

        var leveled = new PrinterFeatures { HasForcedLeveling = true };
        Check("livellamento: la penna non è ancora protetta",
            KlipperConfig.DetectMode(KlipperConfig.PlotterHomeBlock, leveled) == PrinterHardwareMode.PenPlotterOutdated);
        Check("livellamento: in stampa 3D non conta", KlipperConfig.DetectMode(Sensorless, leveled) == PrinterHardwareMode.ThreeDPrinting);

        string cli = File.ReadAllText(Path.Combine(FindRepository(), "cli", "manage_printer_config.py")).Replace("\r", "");
        Check("cli: stesso segno accanto all'opzione", cli.Contains("LEVELING_OFF = \"false # true without the pen\""));
        Check("cli: stesso messaggio per chi stampa", cli.Contains($"PRINT_REFUSAL = \"{KlipperConfig.PrintRefusal}\""));
        Check("cli: stesso permesso", cli.Contains($"PLOTTER_HOME_COMMAND = \"{KlipperConfig.PlotterHomeCommand}\""));
    }

    private static void FeaturesOfPrinter()
    {
        static PrinterFeatures Read(Dictionary<string, string> options, params string[] flags) =>
            KlipperConfig.ReadFeatures((section, option) => options.GetValueOrDefault($"{section}/{option}"), flags);

        PrinterFeatures nothing = Read(new());
        Check("configurazione vuota", !nothing.CanDeclarePosition && !nothing.HasForcedLeveling && nothing.IdleTimeout == 600 && nothing.AxisFlags.Count == 0, nothing);

        PrinterFeatures creality = Read(new()
        {
            ["force_move/enable_force_move"] = "true",
            ["virtual_sdcard/forced_leveling"] = "False",
            ["idle_timeout/timeout"] = "99999999"
        }, "gcode", "variable_x_ready", "variable_y_ready");
        Check("configurazione di Creality", creality.CanDeclarePosition && !creality.HasForcedLeveling && creality.IdleTimeout == 99999999, creality);
        Check("solo le variabili della macro", creality.AxisFlags.SequenceEqual(new[] { "x_ready", "y_ready" }), string.Join(",", creality.AxisFlags));

        foreach (string yes in new[] { "true", "True", "1", "yes", "on", " ON " })
        {
            PrinterFeatures leveled = Read(new() { ["virtual_sdcard/forced_leveling"] = yes });
            Check($"livellamento forzato: {yes}", leveled.HasForcedLeveling);
        }
        Check("numeri scritti male", Read(new() { ["idle_timeout/timeout"] = "mai" }).IdleTimeout == 600);

        Guide guide = PlotterGuide.FindNext(new GuideState
        {
            HasSource = true,
            Drawing = new PlotDrawing(new[] { Line(100, 100, 120, 120) }),
            Address = new PrinterAddress("127.0.0.1", 7125),
            Status = new PrinterStateInfo { Link = PrinterLink.Ready, State = "standby" },
            Mode = PrinterHardwareMode.Unknown,
            IsUnknownModeAccepted = true,
            ConfigurationProblem = "tocca il piatto"
        });
        Check("guida: configurazione da correggere", guide.Action == GuideAction.PreparePlotter && guide.Detail == "tocca il piatto", guide);
    }

    private static void AreaOverBed()
    {
        var bed = new PlotterSettings();
        AxisLimits printer = new(-8, 280, -3, 262, -10, 255);
        Check("solo sopra il piatto", printer.Over(bed) == new AxisLimits(0, 260, 0, 260, -10, 255), printer.Over(bed));
        AxisLimits small = new(0, 220, 10, 200, 0, 250);
        Check("più piccola del piatto", small.Over(bed) == small, small.Over(bed));
        AxisLimits strange = new(300, 400, 0, 200, 0, 250);
        Check("fuori dal piatto: nessun limite impossibile", strange.Over(bed) == strange, strange.Over(bed));
        Point2D parking = printer.Over(bed).Nearest(bed.ParkingPlace);
        Check("il parcheggio è sopra il piatto", parking == bed.ParkingPlace, parking);
    }

    private static void PaperBetweenParts()
    {
        var sheet = new PlotterSettings { PaperWidth = 178, PaperHeight = 118 };
        var tray = new DrawingOptions { IsInParts = true, Columns = 2, Rows = 2, PartGap = 8 };
        Check("vassoio: al centro non c'è carta", !DrawingLayout.IsOnPaper(sheet.PaperCenter, tray, sheet));
        Check("vassoio: nell'angolo sì", DrawingLayout.IsOnPaper(sheet.PaperCorner, tray, sheet));
        Check("da ritagliare: il foglio è intero", DrawingLayout.IsOnPaper(sheet.PaperCenter, tray with { PartGap = 0 }, sheet));
        Check("tre per tre: al centro c'è una parte", DrawingLayout.IsOnPaper(sheet.PaperCenter, tray with { Columns = 3, Rows = 3 }, sheet));
        Check("una copia sola: il foglio è intero", DrawingLayout.IsOnPaper(sheet.PaperCenter, tray with { Columns = 1, Rows = 1 }, sheet));
        Check("copie senza parti: il foglio è intero", DrawingLayout.IsOnPaper(sheet.PaperCenter, tray with { IsInParts = false }, sheet));
    }

    private static void ReportOfPrinter()
    {
        var good = new PrinterReport(new[] { new Finding(FindingKind.Good, "uno"), new Finding(FindingKind.Attention, "due") }, "resto");
        Check("rapporto: un'attenzione non è un problema", !good.HasProblems);
        Check("rapporto: testo", good.Write("titolo") == "titolo\n\n[bene] uno\n[attenzione] due\n\nresto", good.Write("titolo"));
        Check("rapporto: problema", new PrinterReport(new[] { new Finding(FindingKind.Problem, "tre") }, "").HasProblems);
    }
}
