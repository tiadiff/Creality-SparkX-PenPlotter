using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>The steps from a file to a drawing on paper, in the order they are made.</summary>
public enum PlotterStep
{
    Drawing,
    Printer,
    Pen,
    Draw
}

/// <summary>What the main button of the window does.</summary>
public enum GuideAction
{
    None,
    OpenFile,
    FindPrinter,
    RestartKlipper,
    PreparePlotter,
    ChangePen,
    Home,
    RegisterContact,
    Draw,
    Resume,
    NextSheet
}

/// <summary>The next thing to do, with the text to show.</summary>
public readonly record struct Guide(
    PlotterStep Step, string Title, string Detail, GuideAction Action = GuideAction.None, string ActionText = "");

/// <summary>Everything the next step depends on.</summary>
public sealed record GuideState
{
    public string? SettingsProblem { get; init; }
    public bool HasSource { get; init; } // A file or a text
    public bool IsText { get; init; }
    public bool IsProcessing { get; init; } // The lines to draw are being prepared
    public PlotDrawing Drawing { get; init; } = PlotDrawing.Empty;
    public string EmptyAdvice { get; init; } = ""; // What to do when there is nothing to draw
    public string? SizeProblem { get; init; }
    public string DrawingSummary { get; init; } = "";

    public PrinterAddress? Address { get; init; }
    public PrinterStateInfo Status { get; init; } = new();
    public PrinterHardwareMode? Mode { get; init; }
    public bool IsUnknownModeAccepted { get; init; }
    public string? ConfigurationProblem { get; init; } // It cannot be used as it is, even if the user wants to

    // For a drawing made with one pen for each color
    public string? PenToCheck { get; init; }   // The color to draw with, when it is not known which pen is mounted
    public string? PenToMount { get; init; }   // The color of the pen that has to take the place of the one mounted
    public bool IsColorDrawn { get; init; }    // The color chosen is already on the sheet
    public bool IsSheetComplete { get; init; } // With all the colors

    // For a series of texts that takes more than one sheet
    public int SheetNumber { get; init; } = 1;
    public int SheetCount { get; init; } = 1;
    public bool IsSheetDrawn { get; init; }
    public string NextTexts { get; init; } = ""; // Those of the next sheet

    public PaperDrawing? Interrupted { get; init; } // The drawing chosen, when it has been left half way on the sheet

    public TouchPoint TouchPoint { get; init; }
    public bool HasContact { get; init; }
    public string? ContactDoubt { get; init; }
    public bool HasOnlySlept { get; init; } // The doubt is only that the motors have been turned off, as after every job
    public string? ReachProblem { get; init; }
}

/// <summary>Tells the user one thing at a time: the first one that is missing to be able to draw.</summary>
public static class PlotterGuide
{
    private const string KeepSheet = " Per riprendere il disegno lascia il foglio dov'è.";

    public static Guide FindNext(GuideState state) =>
        CheckDrawing(state) ?? CheckPrinter(state) ?? CheckMode(state) ?? CheckColor(state) ?? CheckPen(state) ?? CheckSeries(state) ?? CheckResult(state);

    private static Guide? CheckDrawing(GuideState state)
    {
        const PlotterStep step = PlotterStep.Drawing;
        if (state.SettingsProblem != null)
        {
            return new Guide(step, "Correggi le impostazioni", state.SettingsProblem);
        }
        if (!state.HasSource)
        {
            return new Guide(step, "Scegli un disegno",
                "Apri un file SVG, DXF, PNG o JPG, o trascinalo su questa finestra. Oppure scrivi un testo nella scheda «Disegno».",
                GuideAction.OpenFile, "Apri file…");
        }
        if (state.Drawing.IsEmpty)
        {
            return state.IsProcessing
                ? new Guide(step, "Preparazione del disegno…", "")
                : new Guide(step, state.IsText ? "Manca il testo da disegnare" : "Nessuna linea da disegnare", state.EmptyAdvice);
        }
        return state.SizeProblem == null ? null : new Guide(step, "Il disegno non sta sul foglio", state.SizeProblem);
    }

    private static Guide? CheckPrinter(GuideState state)
    {
        const PlotterStep step = PlotterStep.Printer;
        PrinterStateInfo status = state.Status;
        if (state.Address is not PrinterAddress address)
        {
            return new Guide(step, "Scrivi l'indirizzo della stampante",
                "Lo trovi sul suo schermo, nelle impostazioni di rete. Oppure il programma può cercarla nella rete di questo computer.",
                GuideAction.FindPrinter, "Cerca nella rete");
        }
        return status.Link switch
        {
            PrinterLink.Connecting => new Guide(step, "Collegamento alla stampante…", $"Indirizzo {address}"),
            PrinterLink.Unreachable => new Guide(step, "Stampante non raggiungibile",
                $"Controlla che sia accesa e che l'indirizzo {address} sia giusto: il collegamento riparte da solo. " +
                    "Se l'indirizzo è cambiato, il programma può cercarla.",
                GuideAction.FindPrinter, "Cerca nella rete"),
            PrinterLink.KlipperStopped => new Guide(step, "La stampante è ferma", status.BlockingReason!,
                GuideAction.RestartKlipper, "Riavvia Klipper"),
            PrinterLink.KlipperStarting => new Guide(step, "La stampante si sta avviando…", "Attendi qualche secondo."),
            _ when status.IsBusy => new Guide(PlotterStep.Draw, "Stampante occupata", status.BlockingReason!),
            _ => null
        };
    }

    private static Guide? CheckMode(GuideState state)
    {
        const PlotterStep step = PlotterStep.Printer;
        if (state.ConfigurationProblem is string problem)
        {
            return new Guide(step, "Prepara la stampante per la penna", problem, GuideAction.PreparePlotter, "Prepara plotter");
        }

        return state.Mode switch
        {
            PrinterHardwareMode.PenPlotter => null,
            PrinterHardwareMode.Unknown when state.IsUnknownModeAccepted => null,
            null => new Guide(step, "Lettura della configurazione…", "Attendi qualche secondo."),
            PrinterHardwareMode.ThreeDPrinting => new Guide(step, "Prepara la stampante per la penna",
                "È in modalità stampa 3D: la sua Home Z schiaccerebbe la penna contro il piatto.",
                GuideAction.PreparePlotter, "Prepara plotter"),
            PrinterHardwareMode.PenPlotterOutdated => new Guide(step, "Aggiorna la protezione della penna",
                "Quella presente sulla stampante non è completa: può essere di una versione precedente del programma.",
                GuideAction.PreparePlotter, "Aggiorna"),
            _ => new Guide(step, "Prepara la stampante per la penna",
                "Ha una configurazione personalizzata. Se sai che la sua Home Z non tocca il piatto, puoi usarla com'è dalla scheda Stampante.",
                GuideAction.PreparePlotter, "Prepara plotter")
        };
    }

    /// <summary>The colors of a drawing are made with one pen after the other, without moving the sheet.</summary>
    private static Guide? CheckColor(GuideState state)
    {
        if (state.PenToMount is not string pen) return null;
        if (state.IsSheetComplete)
        {
            return new Guide(PlotterStep.Draw, "Disegno completato",
                $"Tutti i colori sono sul foglio. Per farne un'altra copia si riparte dal primo: {pen}.",
                GuideAction.ChangePen, "Un'altra copia");
        }
        return state.IsColorDrawn
            ? new Guide(PlotterStep.Pen, "Colore completato",
                $"Lascia il foglio dov'è e monta la penna del prossimo colore: {pen}.", GuideAction.ChangePen, "Cambia penna")
            : new Guide(PlotterStep.Pen, "Cambia la penna",
                $"Per il colore scelto, {pen}, non è quella montata.", GuideAction.ChangePen, "Cambia penna");
    }

    private static Guide? CheckPen(GuideState state)
    {
        if (state.HasContact) return null; // Even with the motors off: X and Y are homed when something starts

        const PlotterStep step = PlotterStep.Pen;
        string sheet = IsToBeResumed(state) ? KeepSheet : "";
        if (!state.Status.IsHomed)
        {
            return state.Mode == PrinterHardwareMode.PenPlotter
                ? new Guide(step, "Azzera gli assi",
                    $"La penna si solleva e va sopra il foglio, senza mai scendere.{sheet}",
                    GuideAction.Home, "Azzera assi")
                : new Guide(step, "Azzera gli assi dallo schermo della stampante",
                    $"Con una configurazione personalizzata il programma non lo fa da solo.{sheet}");
        }
        string place = state.TouchPoint switch
        {
            TouchPoint.PaperCenter => "il centro del foglio",
            TouchPoint.PaperCorner => "l'angolo del foglio davanti a sinistra",
            _ => "il foglio"
        };
        string mounting = state.PenToCheck is string pen ? $"Monta la penna: {pen}. " : "";
        return new Guide(step, "Fai toccare il foglio alla penna",
            $"{mounting}Con le frecce abbassa la penna finché la punta sfiora {place}, poi registra il contatto.{sheet}",
            GuideAction.RegisterContact, "Registra contatto");
    }

    /// <summary>The texts of a series go on from a sheet to the next.</summary>
    private static Guide? CheckSeries(GuideState state)
    {
        if (state.SheetCount == 1 || !state.IsSheetDrawn) return null;

        const PlotterStep step = PlotterStep.Draw;
        return state.SheetNumber < state.SheetCount
            ? new Guide(step, $"Foglio {state.SheetNumber} di {state.SheetCount} completato",
                $"Mettine uno nuovo allo stesso posto. Il prossimo: {state.NextTexts}.", GuideAction.NextSheet, "Foglio successivo")
            : new Guide(step, "Serie completata",
                $"Tutti i {state.SheetCount} fogli sono fatti. Per rifarne uno sceglilo nella scheda «Disegno».",
                GuideAction.NextSheet, "Ricomincia");
    }

    /// <summary>It was not the user who stopped the drawing: what he wants is to finish it.</summary>
    private static bool IsToBeResumed(GuideState state) => state.Interrupted is { Run.IsStoppedByUser: false };

    private static Guide CheckResult(GuideState state)
    {
        const PlotterStep step = PlotterStep.Draw;
        if (state.ReachProblem != null) return new Guide(step, "La penna non arriva dappertutto", state.ReachProblem);

        if (state.Interrupted is { Run: { ResumeFrom: PlotPosition stop } run } interrupted)
        {
            string stroke = $"dal tratto {stop.Stroke + 1} di {interrupted.Drawing.Strokes.Count}";
            if (run.IsStoppedByUser)
            {
                return new Guide(step, "Disegno interrotto",
                    $"Riprendilo {stroke} nella scheda «Disegna», oppure ricomincia " +
                    (interrupted.Pen == null ? "su un foglio nuovo." : "questo colore da capo."),
                    GuideAction.Draw, "Disegna su carta");
            }
            return run.IsEndUnknown
                ? new Guide(step, "Com'è finito il disegno?",
                    $"La stampante non lo ricorda. Se manca qualcosa lascia il foglio dov'è: riprende {stroke}. Se c'è tutto, dillo nella scheda «Disegna».",
                    GuideAction.Resume, "Riprendi disegno")
                : new Guide(step, "Disegno interrotto",
                    $"Lascia il foglio dov'è: riprende {stroke}. Se non serve più, dillo nella scheda «Disegna».",
                    GuideAction.Resume, "Riprendi disegno");
        }

        if (state.ContactDoubt is string doubt && !state.HasOnlySlept)
        {
            return new Guide(step, "Controlla il contatto con il foglio", doubt, GuideAction.Draw, "Disegna su carta");
        }
        string waking = state.Status.IsHomed ? "" : ". La stampante ha spento i motori: prima di cominciare azzera X e Y da sola.";
        return new Guide(step, "Tutto pronto", state.DrawingSummary + waking, GuideAction.Draw, "Disegna su carta");
    }
}
