using System.Globalization;
using System.Text;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

public enum FindingKind
{
    Good,
    Attention, // It works, but it is better to know it
    Problem    // The plotter cannot be used like this
}

/// <summary>One thing looked at on the printer, with the text to show.</summary>
public sealed record Finding(FindingKind Kind, string Text)
{
    /// <summary>Seen before the text, also by who does not tell the colors apart.</summary>
    public string Mark => Kind switch
    {
        FindingKind.Good => "✓",
        FindingKind.Attention => "!",
        _ => "✕"
    };
}

/// <summary>What has been read from the printer, compared with what the pen needs.</summary>
/// <param name="Details">The parts of the configuration the answers come from: for who has to find out why something does not work.</param>
public sealed record PrinterReport(IReadOnlyList<Finding> Findings, string Details)
{
    public bool HasProblems => Findings.Any(finding => finding.Kind == FindingKind.Problem);

    public string Write(string title)
    {
        var text = new StringBuilder($"{title}\n\n");
        foreach (Finding finding in Findings)
        {
            string mark = finding.Kind switch
            {
                FindingKind.Good => "[bene]",
                FindingKind.Attention => "[attenzione]",
                _ => "[problema]"
            };
            text.Append($"{mark} {finding.Text}\n");
        }
        return text.Append($"\n{Details}").ToString();
    }
}

/// <summary>
/// Looks at a printer before trusting it with a pen. It only reads: nothing moves, nothing is written, and it can be done
/// also while the printer is working.
/// </summary>
public static class PrinterCheck
{
    /// <summary>The sections that decide what happens to the pen, as Klipper is running them.</summary>
    private static readonly string[] Sections =
    {
        "printer", "stepper_x", "stepper_y", "stepper_z", "force_move", "homing_override", KlipperConfig.AxisFlagsSection,
        "gcode_macro _IF_HOME_Z", "gcode_macro _IF_MOVE_XY", "gcode_macro _HOME_X", "gcode_macro _HOME_Y", "gcode_macro _HOME_Z",
        "gcode_macro PRES_CHECK", "bed_mesh", "filament_switch_sensor filament_sensor", "virtual_sdcard", "idle_timeout", "gcode_macro PAUSE",
        "gcode_macro PRINT_PREPARING"
    };

    private static readonly string[] SectionStarts = { "filament_switch_sensor ", "filament_motion_sensor " };

    public static async Task<PrinterReport> LookAsync(MoonrakerClient client, PlotterSettings settings, CancellationToken ct)
    {
        PrinterStateInfo status = await client.GetStatusAsync(ct);
        PrinterVersions versions = await client.ReadVersionsAsync(ct);
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> config = await client.ReadConfigTextsAsync(ct);
        RunningConfig? running = await client.GetRunningConfigAsync(ct);
        string? sensorless = await client.ReadConfigFileAsync("sensorless.cfg", ct);
        bool hasCopy = await client.ReadConfigFileAsync("sensorless.cfg.plotter_backup", ct) != null;

        var findings = new List<Finding>();
        void Add(FindingKind kind, string text) => findings.Add(new Finding(kind, text));

        Add(FindingKind.Good, $"Risponde. Klipper {versions.Klipper}, Moonraker {versions.Moonraker}.");
        CheckState(status, Add);
        if (running == null || config.Count == 0)
        {
            Add(FindingKind.Problem, "Klipper non comunica la sua configurazione: riavvialo e ripeti il controllo.");
        }
        else
        {
            bool canProtect = running.Features.CanDeclarePosition || await client.HasCommandAsync("SET_KINEMATIC_POSITION", ct);
            CheckMode(running.Mode, sensorless, hasCopy, Add);
            CheckFeatures(running.Features, canProtect, config, Add);
        }
        CheckReach(status, settings, Add);
        return new PrinterReport(findings, DescribeConfig(config));
    }

    private static void CheckState(PrinterStateInfo status, Action<FindingKind, string> add)
    {
        if (status.Link != PrinterLink.Ready)
        {
            add(FindingKind.Problem, status.BlockingReason!);
            return;
        }
        add(FindingKind.Good, status.IsBusy
            ? $"Sta eseguendo {status.Filename}: questo controllo legge soltanto e non la disturba."
            : "È ferma e pronta.");
        if (status.ExtruderTarget > 0 && !status.IsBusy)
        {
            add(FindingKind.Attention, $"L'ugello è acceso a {status.ExtruderTarget:0} °C: spegnilo prima di montare la penna.");
        }
        if (status.BedTarget > 0 && !status.IsBusy)
        {
            add(FindingKind.Attention, $"Il piatto è acceso a {status.BedTarget:0} °C: spegnilo prima di appoggiare il foglio.");
        }
        if (status.HasSkippedMove)
        {
            add(FindingKind.Attention, "Ha saltato un movimento oltre i suoi limiti: la posizione che mostra può essere sbagliata " +
                "finché non si azzerano gli assi.");
        }
    }

    private static void CheckMode(PrinterHardwareMode mode, string? sensorless, bool hasCopy, Action<FindingKind, string> add)
    {
        string copy = hasCopy ? " La copia della configurazione originale è sulla stampante." : "";
        if (KlipperConfig.FindHomeBlock(sensorless) is not string block)
        {
            add(FindingKind.Problem, "In sensorless.cfg non c'è il blocco della Home Z che il programma conosce: non saprebbe come " +
                "proteggere la penna.");
            return;
        }

        (FindingKind kind, string text) = mode switch
        {
            PrinterHardwareMode.ThreeDPrinting => (FindingKind.Good,
                "Ha la Home Z di fabbrica: il programma sa sostituirla e ne conserva una copia."),
            PrinterHardwareMode.PenPlotter => (FindingKind.Good,
                "La penna è protetta: la Home Z non scende, e la stampante rifiuta stampe 3D e calibrazioni."),
            PrinterHardwareMode.PenPlotterOutdated => (FindingKind.Attention,
                "La protezione della penna non è completa: la stampante va preparata di nuovo."),
            _ => (FindingKind.Attention, "Ha una Home Z personalizzata: quando la si prepara per la penna viene sostituita, e ne resta una copia.")
        };
        add(kind, text + copy);
        bool isRunningPlotter = mode is PrinterHardwareMode.PenPlotter or PrinterHardwareMode.PenPlotterOutdated;
        if (KlipperConfig.IsPlotterBlock(block) != isRunningPlotter)
        {
            add(FindingKind.Problem, "Il file sensorless.cfg è diverso da quello che Klipper sta usando: riavvia Klipper prima di " +
                "azzerare gli assi.");
        }
    }

    private static void CheckFeatures(
        PrinterFeatures features, bool canProtect, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> config,
        Action<FindingKind, string> add)
    {
        add(canProtect ? FindingKind.Good : FindingKind.Problem, canProtect
            ? "Accetta il comando che protegge la penna."
            : "Non accetta il comando che protegge la penna (SET_KINEMATIC_POSITION): il plotter non si può usare.");

        bool isVerified = features.AxisFlags.Contains("x_ready") && features.AxisFlags.Contains("y_ready");
        add(FindingKind.Good, isVerified
            ? "Le sue macro dicono quando X e Y sono azzerati: il programma lo verifica ogni volta."
            : "Le sue macro non dicono quando X e Y sono azzerati: il programma lo capisce dalla posizione.");

        if (features.HasForcedLeveling)
        {
            add(FindingKind.Attention, "Tasta tutto il piatto prima di eseguire un file (forced_leveling, in printer.cfg): " +
                "il programma lo disattiva quando la prepara per la penna, e lo rimette per la stampa 3D.");
        }

        string[] sensors = config.Keys.Where(name => name.StartsWith("filament_switch_sensor ")).ToArray();
        bool isSensorKnown = sensors.Length == 0 || sensors.Contains("filament_switch_sensor filament_sensor");
        add(isSensorKnown ? FindingKind.Good : FindingKind.Problem, isSensorKnown
            ? "Il sensore del filamento si può disattivare durante i disegni."
            : $"Il sensore del filamento ha un nome che il programma non conosce ({string.Join(", ", sensors)}): i disegni non partirebbero.");

        string minutes = (features.IdleTimeout / 60).ToString("0", CultureInfo.CurrentCulture);
        string time = features.IdleTimeout >= 86_400 ? "restano accesi anche a stampante ferma"
            : $"si spengono dopo {minutes} minuti senza movimenti";
        add(FindingKind.Good, $"I motori {time}.");
    }

    private static void CheckReach(PrinterStateInfo status, PlotterSettings settings, Action<FindingKind, string> add)
    {
        if (status.Limits is not AxisLimits limits) return;

        add(FindingKind.Good, $"Corsa degli assi: X da {limits.MinX:0.#} a {limits.MaxX:0.#}, Y da {limits.MinY:0.#} a {limits.MaxY:0.#}, " +
            $"Z fino a {limits.MaxZ:0.#} mm. Il programma usa solo la parte sopra il piatto.");
        bool isBedReached = limits.MinX <= 5 && limits.MinY <= 5 && limits.MaxX >= settings.BedWidth - 15 && limits.MaxY >= settings.BedHeight - 15;
        if (!isBedReached)
        {
            add(FindingKind.Attention, $"Il piatto scritto nelle impostazioni, {settings.BedWidth:0.#} × {settings.BedHeight:0.#} mm, " +
                "non corrisponde alla corsa degli assi: controllalo nelle «Impostazioni avanzate».");
        }
    }

    private static string DescribeConfig(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> config)
    {
        var text = new StringBuilder("Configurazione in uso, le parti che riguardano la penna:\n");
        IEnumerable<string> shown = Sections.Concat(config.Keys.Where(name => SectionStarts.Any(name.StartsWith))).Distinct();
        foreach (string name in shown)
        {
            if (!config.TryGetValue(name, out IReadOnlyDictionary<string, string>? options)) continue;

            text.Append($"\n[{name}]\n");
            foreach ((string option, string value) in options) text.Append($"{option}: {value}\n");
        }
        return text.ToString();
    }
}
