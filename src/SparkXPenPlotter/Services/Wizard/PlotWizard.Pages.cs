using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

// What the pages of the guided procedure say
public sealed partial class PlotWizard
{
    #region Names

    public static WizardChapter GetChapter(WizardStep step) => step switch
    {
        <= WizardStep.ChooseFill => WizardChapter.Drawing,
        <= WizardStep.WatchSimulation => WizardChapter.Sheet,
        <= WizardStep.PreparePlotter => WizardChapter.Printer,
        <= WizardStep.StopHere => WizardChapter.Axes,
        <= WizardStep.TakeCapOff => WizardChapter.Pen,
        <= WizardStep.RegisterContact => WizardChapter.Contact,
        <= WizardStep.WatchDryRun => WizardChapter.Trials,
        <= WizardStep.Stopped => WizardChapter.Paper,
        _ => WizardChapter.End
    };

    public static string GetName(WizardChapter chapter) => chapter switch
    {
        WizardChapter.Drawing => "Disegno",
        WizardChapter.Sheet => "Foglio",
        WizardChapter.Printer => "Stampante",
        WizardChapter.Axes => "Assi",
        WizardChapter.Pen => "Penna",
        WizardChapter.Contact => "Altezza",
        WizardChapter.Trials => "Prove",
        WizardChapter.Paper => "Su carta",
        _ => "Fine"
    };

    public static string GetName(WizardStep step) => step switch
    {
        WizardStep.Welcome => "Si comincia",
        WizardStep.LeftHalfway => "Disegno a metà",
        WizardStep.ChooseDrawing => "Che cosa",
        WizardStep.ChooseSample => "Un esempio",
        WizardStep.WriteText => "Il testo",
        WizardStep.ChooseLetters => "Le lettere",
        WizardStep.ChooseSeries => "Uno o tanti",
        WizardStep.AlignRows => "Le righe",
        WizardStep.ChoosePens => "Quante penne",
        WizardStep.ChooseTip => "La punta",
        WizardStep.ChooseStyle => "Lo stile",
        WizardStep.ChooseDetail => "I particolari",
        WizardStep.ChooseFill => "Dentro le forme",
        WizardStep.ChoosePaper => "Il formato",
        WizardStep.TurnPaper => "Il verso",
        WizardStep.ChooseSize => "La dimensione",
        WizardStep.PlaceDrawing => "Il posto",
        WizardStep.ChooseCopies => "Le copie",
        WizardStep.WatchSimulation => "L'anteprima",
        WizardStep.MountHolder => "Il portapenna",
        WizardStep.MoveByHand => "Muovere a mano",
        WizardStep.TakePenOff => "Via la penna",
        WizardStep.TurnOn => "Accendere",
        WizardStep.FreeBed => "Piatto libero",
        WizardStep.TurnCameraOff => "La telecamera",
        WizardStep.CheckPrinter => "Il controllo",
        WizardStep.ReadReport => "L'esito",
        WizardStep.PreparePlotter => "La protezione",
        WizardStep.KeepPen => "Stessa penna?",
        WizardStep.StayClose => "Vicino",
        WizardStep.HomeAxes => "Azzerare",
        WizardStep.JudgeHome => "Com'è andata",
        WizardStep.StopHere => "Fermi qui",
        WizardStep.FixSheet => "Il foglio",
        WizardStep.MakeRoom => "Fare posto",
        WizardStep.MountPen => "Montare",
        WizardStep.TightenPen => "Stringere",
        WizardStep.TakeCapOff => "Il cappuccio",
        WizardStep.ChoosePoint => "Il punto",
        WizardStep.AlignTip => "Centrarlo",
        WizardStep.LowerFar => "Scendere",
        WizardStep.LowerNear => "Più piano",
        WizardStep.LowerTouch => "Sfiorare",
        WizardStep.PressMore => "Un filo in più",
        WizardStep.RegisterContact => "Registrare",
        WizardStep.TryPen => "La lineetta",
        WizardStep.JudgeTrial => "Com'è venuta",
        WizardStep.RunOutline => "Il contorno",
        WizardStep.WatchOutline => "Il giro in aria",
        WizardStep.JudgeOutline => "Sta sul foglio?",
        WizardStep.OfferDryRun => "Tutto in aria?",
        WizardStep.WatchDryRun => "La prova in aria",
        WizardStep.LastLook => "Ultimo sguardo",
        WizardStep.WatchFirstLines => "Le prime linee",
        WizardStep.WatchDrawing => "Si disegna",
        WizardStep.Stopped => "Interrotto",
        WizardStep.Finished => "Completato",
        WizardStep.ParkForPen => "Penna da parte",
        WizardStep.SwapPen => "Altra penna",
        WizardStep.SwapSheet => "Altro foglio",
        WizardStep.TakeSheet => "Prendere il foglio",
        WizardStep.WhatNext => "E adesso?",
        WizardStep.PutPenAway => "Via la penna",
        WizardStep.RestorePrinting => "Stampa 3D",
        _ => "Tutto fatto"
    };

    private static string JoinNames(IReadOnlyList<string> names) =>
        names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} e {names[^1]}";

    #endregion

    #region Obstacles

    /// <summary>What has been asked is being done.</summary>
    private static WizardPage DescribeWork(WizardPage page, WizardState state) => page with
    {
        NextProblem = $"{state.Activity ?? "Un momento"}…",
        SecondText = "",
        IsWaiting = true
    };

    /// <summary>What has to be put right before the step can be made. Null when nothing is in the way.</summary>
    private WizardPage? DescribeObstacle(WizardState state)
    {
        Need need = FindNeed(Step);
        PrinterStateInfo status = state.Status;
        if (IsWatching && status.Link == PrinterLink.Unreachable)
        {
            return CreateSearch("La stampante non risponde",
                "Continua il lavoro da sola: appena risponde si vede a che punto è.", "Aspetto che risponda.");
        }
        if (need < Need.Printer && Step != WizardStep.TurnOn) return null;

        if (status.Link == PrinterLink.KlipperStopped)
        {
            return new WizardPage(Step, "La stampante si è fermata", status.BlockingReason!)
            {
                Hint = "Premi «Prosegui» per riavviarla. Se dopo servirà azzerare gli assi o registrare l'altezza, ti ci riporto io.",
                Picture = WizardPicture.Trouble,
                NextCommand = WizardCommand.RestartKlipper,
                IsObstacle = true
            };
        }
        if (status.Link == PrinterLink.KlipperStarting)
        {
            return CreateWaiting(
                "La stampante si sta avviando", "Ci mette qualche secondo: appena è pronta si va avanti.", "Aspetto che sia pronta.");
        }
        if (need < Need.Printer) return null;

        if (state.Address == null)
        {
            return CreateSearch("Dov'è la stampante?",
                "Scrivi il suo indirizzo: lo trovi sul suo schermo, nelle impostazioni di rete.", "Serve l'indirizzo della stampante.");
        }
        if (status.Link == PrinterLink.Connecting)
        {
            return CreateWaiting("Mi collego alla stampante", "Un momento: sta per rispondere.", "Aspetto che risponda.");
        }
        if (!state.IsConnected)
        {
            return CreateSearch("La stampante non risponde",
                "Controlla che sia accesa e collegata alla rete: il collegamento riparte da solo.", "Aspetto che risponda.");
        }
        if (status.IsBusy)
        {
            WizardPage page = CreateWaiting("La stampante è occupata",
                $"Sta eseguendo {status.Filename}, al {status.Progress:0}%. Appena finisce si va avanti.", "Aspetto che finisca.");
            return page with { Picture = WizardPicture.Printing };
        }
        if (state.Mode == null && (need >= Need.Protection || Step == WizardStep.PreparePlotter))
        {
            return CreateWaiting("Un momento", "Leggo la configurazione della stampante.", "Lettura della configurazione…");
        }
        if (need == Need.Axes && state.IsAsleep)
        {
            return new WizardPage(Step, "I motori si sono spenti",
                "Succede quando la stampante resta ferma a lungo. Premi «Prosegui» e li riaccendo.")
            {
                Hint = "La penna si alza un po' e torna sopra il foglio: l'altezza registrata resta valida.",
                Picture = WizardPicture.HomeUp,
                NextCommand = WizardCommand.WakeMotors,
                IsObstacle = true
            };
        }
        if (need == Need.Contact && Step != WizardStep.KeepPen && state.ContactDoubt is string doubt)
        {
            return new WizardPage(Step, "L'altezza è ancora giusta?", doubt)
            {
                Picture = WizardPicture.Contact,
                NextText = "Sì, è giusta",
                NextCommand = WizardCommand.ConfirmContact,
                SecondText = "No, la registro",
                IsObstacle = true
            };
        }
        return null;
    }

    private WizardPage CreateWaiting(string title, string text, string problem) => new(Step, title, text)
    {
        Picture = WizardPicture.Waiting,
        NextProblem = problem,
        IsWaiting = true,
        IsObstacle = true
    };

    /// <summary>It waits for the printer, which may also be somewhere else.</summary>
    private WizardPage CreateSearch(string title, string text, string problem) => CreateWaiting(title, text, problem) with
    {
        Hint = "Se il suo indirizzo è cambiato scrivi quello nuovo, oppure cercala.",
        Picture = WizardPicture.PowerOn,
        Tool = WizardTool.Address
    };

    #endregion

    #region Drawing & Sheet

    private WizardPage Describe(WizardState state) => GetChapter(Step) switch
    {
        WizardChapter.Drawing => DescribeDrawing(state),
        WizardChapter.Sheet => DescribeSheet(state),
        WizardChapter.Printer => DescribePrinter(state),
        WizardChapter.Axes => DescribeAxes(state),
        WizardChapter.Pen => DescribePen(state),
        WizardChapter.Contact => DescribeContact(state),
        WizardChapter.Trials => DescribeTrials(state),
        WizardChapter.Paper => DescribePaper(state),
        _ => DescribeEnd(state)
    };

    private WizardPage DescribeDrawing(WizardState state)
    {
        // With another style, or with more details, there can be lines in a picture that has none as it is now
        bool isUndecided = state.IsImage && Step is (WizardStep.ChooseDrawing or WizardStep.ChooseTip or WizardStep.ChooseStyle);
        string? problem =
            state.IsPreparing ? "Preparazione del disegno…"
            : state.HasDrawing || isUndecided ? null
            : state.DrawingProblem ?? "Prima serve qualcosa da disegnare.";
        switch (Step)
        {
            case WizardStep.Welcome:
                return new WizardPage(Step, "Dal foglio bianco al disegno finito",
                    "Ti accompagno un passo alla volta: leggi, fai quello che c'è scritto e premi «Prosegui».")
                {
                    Hint = "Puoi tornare indietro, o uscire e riprendere da dove eri. «Arresto di emergenza», in alto a destra, ferma la stampante " +
                        "in qualsiasi momento.",
                    Picture = WizardPicture.Overview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.FirstTime, "È la prima volta",
                            "Con tutti i controlli: montaggio, verifica della stampante e una prova senza penna.", IsFirstTime),
                        new(WizardOption.Usual, "L'ho già fatto", "Solo quello che serve per questo disegno.", !IsFirstTime)
                    }
                };

            case WizardStep.LeftHalfway:
                bool isResumed = AnswerTo(Step, WizardOption.Resume) == WizardOption.Resume;
                return new WizardPage(Step, "C'è un disegno rimasto a metà", $"{state.HalfDone}.")
                {
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.Resume, "Finiscilo", "Il foglio deve essere rimasto dov'era.", isResumed),
                        new(WizardOption.OtherDrawing, "Lascialo così", "Si parte con un altro disegno: questo non si potrà più finire.", !isResumed)
                    }
                };

            case WizardStep.ChooseDrawing:
                var choices = new List<WizardChoice>();
                if (state.DrawingName != "")
                {
                    choices.Add(new WizardChoice(WizardOption.KeepDrawing, state.DrawingName, state.DrawingSummary, true) { Icon = "\uE76D" });
                }
                choices.Add(new WizardChoice(WizardOption.OpenFile, "Un file…", "SVG, DXF, un'immagine o una fotografia.") { Icon = "\uE8E5" });
                choices.Add(new WizardChoice(WizardOption.WriteText, "Un testo", "Biglietti, etichette, lettere.") { Icon = "\uE8D2" });
                choices.Add(new WizardChoice(WizardOption.Samples, "Un esempio", "Già pronto, per provare.") { Icon = "\uE8F1" });
                return new WizardPage(Step, "Che cosa disegniamo?", state.DrawingName == ""
                    ? "Scegli da dove cominciare."
                    : "Va bene quello che vedi, oppure scegli altro.")
                {
                    Hint = state is { IsImage: true, HasDrawing: false, IsPreparing: false }
                        ? "Per ora non ha linee: fra poco scegli come disegnarla."
                        : state.DrawingWarning,
                    Picture = WizardPicture.Preview,
                    Choices = choices,
                    NextProblem = problem
                };

            case WizardStep.ChooseSample:
                return new WizardPage(Step, "Quale esempio?", "Il primo è il più adatto per cominciare: pochi tratti e pochi minuti.")
                {
                    Picture = WizardPicture.Preview,
                    Choices = state.Samples
                        .Select((sample, i) => new WizardChoice(WizardOption.Sample, sample.Name, sample.Use, Index: i))
                        .ToList(),
                    NextProblem = "Scegline uno dall'elenco."
                };

            case WizardStep.WriteText:
                return new WizardPage(Step, "Scrivi il testo", "Vai a capo dove vuoi: le lettere diventano grandi quanto permette il foglio.")
                {
                    Hint = state.DrawingWarning != "" ? state.DrawingWarning
                        : "Per tanti segnaposto, etichette o buste scrivi una riga per ognuno.",
                    Picture = WizardPicture.Preview,
                    Tool = WizardTool.Text,
                    NextProblem = state.IsPreparing || state.HasDrawing ? problem : "Scrivi almeno una parola."
                };

            case WizardStep.ChooseLetters:
                return new WizardPage(Step, "Che lettere usiamo?", "Quelle fatte per la penna sono le più veloci, e si leggono anche se piccole.")
                {
                    Hint = state.DrawingWarning != "" ? state.DrawingWarning : state.LettersHeight,
                    Picture = WizardPicture.Preview,
                    Tool = state.HasWindowsLetters ? WizardTool.Font : WizardTool.None,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.PenLetters, "Fatte per la penna", "Ogni lettera con un solo tratto.", !state.HasWindowsLetters),
                        new(WizardOption.WindowsLetters, "Un carattere di Windows",
                            "La penna ne segue il contorno: poi si può riempire.", state.HasWindowsLetters)
                    },
                    NextProblem = problem
                };

            case WizardStep.ChooseSeries:
                return new WizardPage(Step, "Un testo solo, o tanti?", "Hai scritto più di una riga.")
                {
                    Hint = state.IsSeries && state.SheetCount > 1
                        ? $"Servono {state.SheetCount} fogli: ti dico io quando cambiarli."
                        : "",
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.SingleText, "È un testo solo", "Tutte le righe insieme.", !state.IsSeries),
                        new(WizardOption.ManyTexts, "Ogni riga è un biglietto", "Segnaposto, etichette, buste: con lettere della stessa altezza.",
                            state.IsSeries)
                    },
                    NextProblem = problem
                };

            case WizardStep.AlignRows:
                return new WizardPage(Step, "Come mettiamo le righe?", "Si vede subito nell'anteprima.")
                {
                    Hint = state.LettersHeight,
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.RowsLeft, "A sinistra", "Come in una lettera.", state.Align == TextAlign.Left),
                        new(WizardOption.RowsCenter, "Al centro", "Come in un invito.", state.Align == TextAlign.Center),
                        new(WizardOption.RowsRight, "A destra", "", state.Align == TextAlign.Right)
                    },
                    NextProblem = problem
                };

            case WizardStep.ChoosePens:
                List<string> names = state.Pens.Select(pen => pen.Name).ToList();
                return new WizardPage(Step, "Una penna sola, o una per colore?", $"Il disegno ha {names.Count} colori: {JoinNames(names)}.")
                {
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.OnePen, "Una penna sola", "Tutto con la stessa: è il modo più semplice.", state.ChosenPen == null),
                        new(WizardOption.PenForEachColor, "Una penna per colore",
                            "Ti dico io quando cambiarla. Il foglio resta fermo fino all'ultima.", state.ChosenPen != null)
                    },
                    NextProblem = problem
                };

            case WizardStep.ChooseTip:
                return new WizardPage(Step, "Che punta ha la penna?", "Da questo dipende quanto possono essere vicine le linee.")
                {
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.Marker, "Pennarello", "Tratto di circa 1 mm: poche linee, ben distanziate.", state.Tip == PenTip.Marker),
                        new(WizardOption.Fine, "Penna a sfera", "Tratto di circa 0,5 mm.", state.Tip == PenTip.Fine),
                        new(WizardOption.Detailed, "Punta fine", "Tratto di circa 0,3 mm: il massimo dei particolari.", state.Tip == PenTip.Detailed)
                    },
                    NextProblem = problem
                };

            case WizardStep.ChooseStyle:
                return new WizardPage(Step, "Come la disegniamo?", "Un'immagine può diventare linee in tre modi: guarda l'anteprima e scegli.")
                {
                    Hint = state.HasDrawing || state.IsPreparing ? state.DrawingSummary
                        : "Così non viene nessuna linea: prova il tratteggio, o fra un momento chiedi più particolari.",
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.Edges, "Bordi", "La penna segue i contorni: per loghi e scritte.", state.Style == ImageStyle.Edges),
                        new(WizardOption.Hatching, "Tratteggio", "Più linee dove è scuro: per le fotografie.", state.Style == ImageStyle.Hatching),
                        new(WizardOption.Waves, "Onde", "Righe che ondeggiano di più dove è scuro: il più veloce.", state.Style == ImageStyle.Waves)
                    },
                    NextProblem = problem
                };

            case WizardStep.ChooseDetail:
                return new WizardPage(Step, "Quanti particolari?", "Con più particolari ci sono più linee, e serve più tempo.")
                {
                    Hint = state.DrawingSummary,
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.FewDetails, "Pochi", "Solo le linee più importanti.", state.Detail == WizardOption.FewDetails),
                        new(WizardOption.UsualDetails, "Il giusto", "Quelli consigliati per la punta scelta.",
                            state.Detail == WizardOption.UsualDetails),
                        new(WizardOption.ManyDetails, "Tanti", "Anche le sfumature più leggere.", state.Detail == WizardOption.ManyDetails)
                    },
                    NextProblem = problem
                };

            default:
                return new WizardPage(Step, state.IsText ? "E dentro le lettere?" : "E dentro le forme?",
                    "Si possono lasciare vuote o riempire d'inchiostro.")
                {
                    Hint = state.DrawingSummary,
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.FillNone, "Vuoto", "Solo i contorni: è il più veloce.", state.Fill == FillStyle.None),
                        new(WizardOption.FillHatching, "Tratteggio", "Linee inclinate, più fitte dove il colore è scuro.",
                            state.Fill == FillStyle.Hatching),
                        new(WizardOption.FillSolid, "Pieno", "Tutto coperto d'inchiostro: serve molto più tempo.", state.Fill == FillStyle.Solid)
                    },
                    NextProblem = problem
                };
        }
    }

    private WizardPage DescribeSheet(WizardState state)
    {
        string? problem = state.IsPreparing ? "Preparazione del disegno…" : state.DrawingProblem;
        switch (Step)
        {
            case WizardStep.ChoosePaper:
                bool isOther = state.Paper == state.Papers.Count - 1;
                return new WizardPage(Step, "Che foglio usi?",
                    isOther ? "Scrivi le sue misure, in millimetri." : "Scegli il formato che hai davanti.")
                {
                    Hint = "Un A4 intero non sta sul piatto: usa un A5, oppure taglialo a 260 mm.",
                    Picture = WizardPicture.Preview,
                    Tool = isOther ? WizardTool.Paper : WizardTool.None,
                    Choices = state.Papers
                        .Select((paper, i) => new WizardChoice(WizardOption.Paper, paper.Name, paper.Size, i == state.Paper, i))
                        .ToList(),
                    NextProblem = problem
                };

            case WizardStep.TurnPaper:
                return new WizardPage(Step, "Come lo metti sul piatto?", "Guardando la stampante di fronte.")
                {
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.Wide, "Sdraiato", "Il lato lungo va da sinistra a destra.", !state.IsTall),
                        new(WizardOption.Tall, "In piedi", "Il lato lungo va dal fronte al retro.", state.IsTall)
                    },
                    NextProblem = problem
                };

            case WizardStep.ChooseSize:
                return new WizardPage(Step, "Quanto grande?", "Sposta il cursore e guarda l'anteprima: la linea verde è il margine del foglio.")
                {
                    Hint = state.DrawingSummary,
                    Picture = WizardPicture.Preview,
                    Tool = WizardTool.Size,
                    NextProblem = problem
                };

            case WizardStep.PlaceDrawing:
                return new WizardPage(Step, "In che punto del foglio?", "Trascina il disegno sull'anteprima con il mouse, oppure lascialo dov'è.")
                {
                    Picture = WizardPicture.Preview,
                    Tool = WizardTool.Place,
                    NextProblem = problem
                };

            case WizardStep.ChooseCopies when state.IsSeries:
                int texts = Math.Max(state.CopiesInSheet, state.CopyCount);
                return new WizardPage(Step, "Quanti biglietti per foglio?", $"A questa dimensione su un foglio ce ne stanno {texts}.")
                {
                    Hint = state.SheetCount > 1 ? $"Servono {state.SheetCount} fogli." : "Basta un foglio.",
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.OneCopy, "Uno", "Un foglio per ogni biglietto.", state.CopyCount == 1),
                        new(WizardOption.FullSheet, "Riempi il foglio", $"{texts} per foglio, da ritagliare.", state.CopyCount > 1)
                    },
                    NextProblem = problem
                };

            case WizardStep.ChooseCopies:
                int count = Math.Max(state.CopiesInSheet, state.CopyCount);
                return new WizardPage(Step, "Una copia, o di più?", $"A questa dimensione sul foglio ce ne stanno {count}.")
                {
                    Hint = state.DrawingSummary,
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.OneCopy, "Una sola", "Al posto scelto prima.", state.CopyCount == 1),
                        new(WizardOption.FullSheet, "Riempi il foglio", $"{count} copie uguali.", state.CopyCount > 1)
                    },
                    NextProblem = problem
                };

            default:
                return new WizardPage(Step, "Guarda come verrà", "Qui a fianco la penna fa tutto il disegno in pochi secondi. È quello che vuoi?")
                {
                    Hint = $"Dal vero: {state.DrawingSummary}.",
                    Picture = WizardPicture.Preview,
                    NextProblem = problem,
                    SecondText = "Rivedi",
                    SecondCommand = WizardCommand.Replay
                };
        }
    }

    #endregion

    #region Printer & Axes

    private WizardPage DescribePrinter(WizardState state)
    {
        switch (Step)
        {
            case WizardStep.MountHolder:
                return new WizardPage(Step, "Monta il portapenna", "A stampante spenta, sul frontale della testina.")
                {
                    Points = new[]
                    {
                        "Pulisci il frontale con l'alcol.",
                        "Incolla la base sotto la finestrella ovale, 2-3 mm sopra il bordo in basso, con il biadesivo da 1 mm. " +
                            "Premi per mezzo minuto.",
                        "Aspetta un'ora, poi avvita il supporto con le due viti M3."
                    },
                    Hint = "È già montato, o tieni la penna con due fascette? Va bene lo stesso: basta che stia ferma e verticale.",
                    Picture = WizardPicture.Holder
                };

            case WizardStep.MoveByHand:
                return new WizardPage(Step, "Muovi tutto a mano", "Sempre a stampante spenta: infila la penna e controlla che non tocchi niente.")
                {
                    Points = new[]
                    {
                        "Fai scorrere piano la testina da un lato all'altro, fino in fondo.",
                        "Poi il piatto, avanti e indietro.",
                        "Guarda il telaio, i cavi, il tubo del filamento, la leva a sinistra e la spazzola a destra."
                    },
                    Hint = "Se tocca, sposta il portapenna o fai sporgere meno la penna prima di andare avanti.",
                    Picture = WizardPicture.HandMoves,
                    Checks = new[] { "La penna non tocca niente, in nessun punto" }
                };

            case WizardStep.TakePenOff:
                return new WizardPage(Step, "Adesso togli la penna",
                    "La prima volta gli assi si muovono senza: se qualcosa non va, non si rompe niente.")
                {
                    Picture = WizardPicture.PenOff,
                    Checks = new[] { "La penna non è sulla testina" }
                };

            case WizardStep.TurnOn:
                return new WizardPage(Step, state.IsConnected ? "È accesa e collegata" : "Accendi la stampante", state.IsConnected
                    ? $"Risponde all'indirizzo {state.Address}."
                    : "Appena è pronta il programma se ne accorge da solo.")
                {
                    Hint = state.IsConnected ? "" : "È accesa ma non risponde? Sul suo schermo apri Impostazioni, poi " +
                        "«Root account information», e accendi l'accesso di rete: la conferma si può premere dopo 30 secondi.",
                    Picture = WizardPicture.PowerOn,
                    Tool = state.IsConnected ? WizardTool.None : WizardTool.Address,
                    NextProblem = state.IsConnected ? null : "Aspetto che la stampante risponda.",
                    IsWaiting = !state.IsConnected
                };

            case WizardStep.FreeBed:
                return new WizardPage(Step, "Libera il piatto",
                    "Togli stampe, residui e attrezzi: il piatto si muove avanti e indietro per tutta la sua corsa.")
                {
                    Hint = "Nessuna stampa deve essere in corso o in coda, nemmeno da altri programmi o dal telefono.",
                    Picture = WizardPicture.FreeBed
                };

            case WizardStep.TurnCameraOff:
                return new WizardPage(Step, "Spegni il controllo dei difetti",
                    "Sullo schermo della stampante, nelle impostazioni, disattiva il rilevamento dei difetti con la telecamera.")
                {
                    Hint = "Scambierebbe le linee per una stampa fallita: metterebbe in pausa il disegno e scalderebbe l'ugello accanto alla penna.",
                    Picture = WizardPicture.CameraOff
                };

            case WizardStep.CheckPrinter:
                return new WizardPage(Step, "Controlliamo la stampante",
                    "Premi «Prosegui»: il programma legge com'è configurata e dice se va bene per la penna.")
                {
                    Hint = "Legge soltanto: non muove e non cambia niente.",
                    Picture = WizardPicture.Report,
                    NextCommand = WizardCommand.CheckPrinter
                };

            case WizardStep.ReadReport:
                bool isRight = state.Report is { HasProblems: false };
                return new WizardPage(Step, isRight ? "Va bene per la penna" : "Così non si può andare avanti",
                    isRight ? "Ecco che cosa ha trovato il programma." : "Le righe con la ✕ vanno risolte prima.")
                {
                    Hint = isRight ? "La prima volta copia il rapporto e conservalo: dice com'è fatta la tua stampante."
                        : "Copia il rapporto: serve a chi ti aiuta per capire perché.",
                    Picture = WizardPicture.Report,
                    Tool = WizardTool.Report,
                    NextProblem = isRight ? null : "Risolvi le righe con la ✕ e ripeti il controllo.",
                    SecondText = "Ripeti",
                    SecondCommand = WizardCommand.CheckPrinter
                };

            default:
                bool isUpdate = state.Mode == PrinterHardwareMode.PenPlotterOutdated;
                bool isCustom = state.Mode == PrinterHardwareMode.Unknown && state.ConfigurationProblem == null;
                return new WizardPage(Step, isUpdate ? "Aggiorniamo la protezione" : "Proteggiamo la penna",
                    "Premi «Prosegui»: la Home Z non scenderà più a toccare il piatto, dove schiaccerebbe la penna.")
                {
                    Points = new[]
                    {
                        "Il sensore del filamento non fermerà i disegni.",
                        "La stampante rifiuterà stampe 3D, livellamento e Home chiesti da altri.",
                        "Una copia della configurazione resta sulla stampante: alla fine si rimette tutto com'era."
                    },
                    Hint = isCustom
                        ? "Questa stampante ha una Home Z personalizzata. Se sai che non tocca il piatto, puoi usarla com'è."
                        : "Si riavvia da sola: di solito bastano 10-15 secondi.",
                    Picture = WizardPicture.Protection,
                    NextCommand = WizardCommand.PreparePlotter,
                    SecondText = isCustom ? "La uso com'è" : "",
                    SecondCommand = isCustom ? WizardCommand.AcceptMode : WizardCommand.None
                };
        }
    }

    private WizardPage DescribeAxes(WizardState state)
    {
        switch (Step)
        {
            case WizardStep.KeepPen:
                bool isSame = AnswerTo(Step, WizardOption.SamePen) == WizardOption.SamePen;
                bool isAnyPen = state.ChosenPen == null || state.MountedPen == state.ChosenPen;
                return new WizardPage(Step, isAnyPen ? "La penna è ancora la stessa?" : $"La penna montata è questa: {state.ChosenPen}?",
                    "La stampante ricorda l'altezza del foglio registrata con la penna di prima.")
                {
                    Picture = WizardPicture.MountPen,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.SamePen, "Sì, non l'ho toccata", "L'altezza va ancora bene: si saltano parecchi passi.", isSame),
                        new(WizardOption.OtherPen, "No, la cambio o l'ho spostata", "Si azzerano gli assi e si registra di nuovo l'altezza.", !isSame)
                    },
                    NextCommand = isSame && state.ContactDoubt != null ? WizardCommand.ConfirmContact : WizardCommand.None
                };

            case WizardStep.StayClose:
                return new WizardPage(Step, "Mettiti vicino alla stampante", "Fra un momento si muove da sola per la prima volta.")
                {
                    Points = new[]
                    {
                        "La testina si alza, va in un angolo, si alza ancora e si ferma sopra il centro del piatto.",
                        "Non deve mai scendere: se scende premi «Arresto di emergenza», o togli la corrente."
                    },
                    Picture = WizardPicture.StayClose,
                    Checks = new[] { "Vedo la testina e arrivo all'interruttore" }
                };

            case WizardStep.HomeAxes when state.Mode == PrinterHardwareMode.Unknown: // Nobody knows what its Home does
                return new WizardPage(Step, "Azzera gli assi dal suo schermo",
                    "Con una configurazione personalizzata il programma non lo fa da solo: usa la schermata degli assi della stampante.")
                {
                    Hint = "Se non sei sicuro che Z non tocchi il piatto, fallo senza la penna.",
                    Picture = WizardPicture.HomeUp,
                    NextProblem = state.Status.IsHomed ? null : "Aspetto che gli assi siano azzerati.",
                    IsWaiting = !state.Status.IsHomed
                };

            case WizardStep.HomeAxes:
                return new WizardPage(Step, "Azzeriamo gli assi", IsHomeToJudge
                    ? "Premi «Prosegui» e guarda la testina: deve soltanto salire."
                    : "Premi «Prosegui»: la testina si alza, trova i bordi e va sopra il foglio, senza mai scendere.")
                {
                    Hint = News != null ? "" // It has already said what to do with the pen
                        : IsPenMounted || IsResuming ? "La penna può restare montata."
                        : "Se dice che non ha azzerato, aspetta qualche secondo e riprova: appena accesa la stampante ignora il comando.",
                    Picture = WizardPicture.HomeUp,
                    NextCommand = WizardCommand.HomeAxes
                };

            case WizardStep.JudgeHome when _isHomeStopped:
                return new WizardPage(Step, "Stava scendendo?",
                    "La stampante si è fermata prima di finire l'azzeramento. La testina doveva soltanto salire.")
                {
                    Picture = WizardPicture.HomeUp,
                    NextText = "No, riproviamo",
                    SecondText = "Sì, scendeva"
                };

            case WizardStep.JudgeHome:
                return new WizardPage(Step, "La testina è soltanto salita?",
                    "Doveva alzarsi, andare in un angolo, alzarsi ancora e fermarsi sopra il centro.")
                {
                    Picture = WizardPicture.HomeUp,
                    NextText = "Sì, soltanto salita",
                    SecondText = "No, è scesa"
                };

            default:
                return new WizardPage(Step, "Fermiamoci qui", "Non montare la penna: si romperebbe contro il piatto.")
                {
                    Points = new[]
                    {
                        "Spegni la stampante e riaccendila.",
                        "Premi «Prosegui»: si torna al controllo. Copia il rapporto: serve per capire com'è configurata."
                    },
                    Picture = WizardPicture.WentDown
                };
        }
    }

    #endregion

    #region Pen & Height

    private WizardPage DescribePen(WizardState state)
    {
        switch (Step)
        {
            case WizardStep.FixSheet when IsResuming:
                return new WizardPage(Step, "Il foglio è rimasto dov'era?",
                    "Il disegno riprende da dove si è fermato: se il foglio si è mosso, le linee non combaciano.")
                {
                    Picture = WizardPicture.FixSheet,
                    Checks = new[] { "Il foglio è ancora fermo allo stesso posto" }
                };

            case WizardStep.FixSheet when !NeedsContact(state):
                return new WizardPage(Step, "Metti un foglio nuovo",
                    "Allo stesso posto di quello di prima: l'altezza e la posizione sono già registrate.")
                {
                    Hint = "La squadra magnetica fa da riscontro. Fissalo bene agli angoli.",
                    Picture = WizardPicture.SwapSheet
                };

            case WizardStep.FixSheet when state.IsTray:
                return new WizardPage(Step, "Metti il vassoio", $"{state.PaperText}: al centro del piatto, con i bordi paralleli.")
                {
                    Points = new[]
                    {
                        "Infila un biglietto in ogni posto: deve stare piano.",
                        "Ferma il vassoio con nastro di carta o con i fermi magnetici, poi spingilo con un dito: non deve scivolare."
                    },
                    Hint = "Non serve un punto preciso: sarà la penna a dire al programma dov'è.",
                    Picture = WizardPicture.FixSheet
                };

            case WizardStep.FixSheet:
                return new WizardPage(Step, "Fissa il foglio", $"{state.PaperText}: al centro del piatto, con i bordi paralleli.")
                {
                    Points = new[]
                    {
                        "Fermalo agli angoli con nastro di carta o con i fermi magnetici.",
                        "Spingilo con un dito: il piatto si muove veloce, e il foglio non deve scivolare."
                    },
                    Hint = "Non serve un punto preciso: sarà la penna a dire al programma dov'è.",
                    Picture = WizardPicture.FixSheet
                };

            case WizardStep.MakeRoom:
                return new WizardPage(Step, "Fai posto alla penna", "C'è spazio fra la testina e il foglio per infilarla? Se è poco, alzala.")
                {
                    Hint = "La punta sporgerà circa 12 mm sotto l'ugello.",
                    Picture = WizardPicture.HeadUp,
                    Tool = WizardTool.Height,
                    JogStep = 10
                };

            case WizardStep.MountPen when IsResuming:
                return new WizardPage(Step, "La penna è al suo posto?",
                    "Se l'hai tolta rimettila com'era: la stessa, con la punta circa 12 mm più in basso dell'ugello.")
                {
                    Hint = "Per misurarli tieni la dima contro l'ugello: la punta arriva al suo lato in basso.",
                    Picture = WizardPicture.MountPen
                };

            case WizardStep.MountPen:
                return new WizardPage(Step, state.ChosenPen == null ? "Monta la penna" : $"Monta la penna: {state.ChosenPen}",
                    "Infilala nel portapenna, con la punta circa 12 mm più in basso dell'ugello.")
                {
                    Hint = "Per misurarli tieni la dima contro l'ugello: la punta arriva al suo lato in basso.",
                    Picture = WizardPicture.MountPen
                };

            case WizardStep.TightenPen:
                return new WizardPage(Step, "Stringi il pomello", "Poi prova a muovere la penna con due dita: non deve scivolare né girare.")
                {
                    Hint = "Spinta da sotto deve salire di qualche millimetro insieme al supporto: sono le lamine che la proteggono.",
                    Picture = WizardPicture.TightenPen
                };

            default:
                return new WizardPage(Step, "Togli il cappuccio", "La punta deve essere libera, e ancora sollevata dal foglio.")
                {
                    Picture = WizardPicture.CapOff
                };
        }
    }

    private static WizardChoice CreateCenter(WizardState state) => new(WizardOption.Center, "Al centro", state.CanTouchCenter
        ? state.MustMatchSheet ? "Altezza e posizione." : "Segnalo a matita, piano, incrociando le diagonali."
        : "Non adesso: al centro, fra una parte e l'altra, non c'è carta.", state.TouchPoint == TouchPoint.PaperCenter);

    private WizardPage DescribeContact(WizardState state)
    {
        bool isCorner = state.TouchPoint == TouchPoint.PaperCorner;
        switch (Step)
        {
            case WizardStep.ChoosePoint when state.MustMatchSheet:
                return new WizardPage(Step, "Dove tocca la penna nuova?",
                    "Se è fissata come quella di prima basta l'altezza. Premi «Prosegui» e, sollevata, va sopra il foglio.")
                {
                    Hint = "I colori devono combaciare al decimo? Falle toccare lo stesso punto preciso toccato dall'altra.",
                    Picture = isCorner ? WizardPicture.TouchCorner : WizardPicture.TouchCenter,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.Anywhere, "In un punto qualsiasi", "Si registra solo l'altezza.", state.TouchPoint == TouchPoint.Anywhere),
                        CreateCenter(state),
                        new(WizardOption.Corner, "Nell'angolo davanti a sinistra", "Altezza e posizione.", isCorner)
                    },
                    NextCommand = WizardCommand.GoAbovePoint
                };

            case WizardStep.ChoosePoint:
                return new WizardPage(Step, "Dove tocchiamo il foglio?",
                    "Da quel punto il programma capisce dov'è il foglio. Premi «Prosegui» e la penna, sollevata, ci va sopra.")
                {
                    Picture = isCorner ? WizardPicture.TouchCorner : WizardPicture.TouchCenter,
                    Choices = new WizardChoice[]
                    {
                        CreateCenter(state),
                        new(WizardOption.Corner, "Nell'angolo davanti a sinistra", "Il più facile da vedere bene.", isCorner),
                        new(WizardOption.Anywhere, "In un punto qualsiasi", "Solo l'altezza: il foglio deve essere al centro del piatto.",
                            state.TouchPoint == TouchPoint.Anywhere)
                    },
                    NextCommand = WizardCommand.GoAbovePoint
                };

            case WizardStep.AlignTip:
                return new WizardPage(Step, isCorner ? "Porta la punta sull'angolo" : "Porta la punta sul centro",
                    "Con le frecce, guardando dall'alto. Resta sollevata: si abbassa dopo.")
                {
                    Hint = "Verso il fronte e verso il retro è il piatto a muoversi. Puoi anche spostare il foglio sotto la punta, " +
                        "e fissarlo di nuovo.",
                    Picture = isCorner ? WizardPicture.TouchCorner : WizardPicture.TouchCenter,
                    Tool = WizardTool.Flat,
                    JogStep = 1
                };

            case WizardStep.LowerFar:
                return new WizardPage(Step, "Scendi, ma resta lontano",
                    "10 mm alla volta. Fermati quando fra la punta e il foglio c'è ancora circa un dito.")
                {
                    Hint = "Se ne hai fatto uno di troppo, «Alza» torna su.",
                    Picture = WizardPicture.LowerFar,
                    Tool = WizardTool.Height,
                    JogStep = 10
                };

            case WizardStep.LowerNear:
                return new WizardPage(Step, "Adesso più piano", "1 mm alla volta, finché la punta è a un soffio dalla carta.")
                {
                    Picture = WizardPicture.LowerNear,
                    Tool = WizardTool.Height,
                    JogStep = 1
                };

            case WizardStep.LowerTouch:
                return new WizardPage(Step, "Gli ultimi decimi", "0,1 mm alla volta, finché la punta sfiora la carta.")
                {
                    Hint = "Un trucco: fai scorrere una striscia di carta sotto la punta, e fermati quando comincia a fare fatica.",
                    Picture = WizardPicture.LowerTouch,
                    Tool = WizardTool.Height,
                    JogStep = 0.1
                };

            case WizardStep.PressMore:
                return new WizardPage(Step, "Un filo in più",
                    "Con il portapenna elastico conviene premere un po': il tratto resta uniforme anche dove il foglio è più basso.")
                {
                    Hint = state.IsHolderElastic == null ? "Lo ricordo per le prossime volte." : "",
                    Picture = WizardPicture.PressMore,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.ElasticHolder, "Ho il portapenna elastico",
                            "La penna scende ancora di 0,3 mm e le lamine si piegano.", state.IsHolderElastic == true),
                        new(WizardOption.RigidHolder, "La penna è fissata rigida", "Resta dov'è: premere la rovinerebbe.",
                            state.IsHolderElastic == false)
                    },
                    NextCommand = state.IsHolderElastic == true ? WizardCommand.PressMore : WizardCommand.None,
                    NextProblem = state.IsHolderElastic == null ? "Scegli com'è fissata la penna." : null
                };

            default:
                return new WizardPage(Step, "Registriamo l'altezza", state.IsPenStillUp
                    ? "La penna è ancora dove l'ha portata il programma, sollevata dal foglio."
                    : "La punta tocca la carta? Premi «Prosegui»: il programma ricorda questa altezza e la penna si solleva da sola.")
                {
                    Hint = state.IsPenStillUp ? "" : "Resta valida finché la stampante è accesa, anche quando spegne i motori.",
                    Picture = WizardPicture.Contact,
                    NextCommand = WizardCommand.RegisterContact,
                    NextProblem = state.IsPenStillUp ? "Torna indietro e abbassala fino al foglio." : null,
                    SecondText = state.IsPenStillUp ? "Tocca già" : "",
                    SecondCommand = state.IsPenStillUp ? WizardCommand.RegisterContact : WizardCommand.None
                };
        }
    }

    #endregion

    #region Trials & Paper

    private WizardPage DescribeTrials(WizardState state)
    {
        string? preparing = state.IsPreparing ? "Preparazione del disegno…" : null;
        switch (Step)
        {
            case WizardStep.TryPen:
                return new WizardPage(Step, "Una lineetta di prova",
                    "Premi «Prosegui»: la penna traccia una linea corta nel margine, davanti a sinistra, poi si mette da parte.")
                {
                    Hint = "Così vedi come scrive prima di cominciare.",
                    Picture = WizardPicture.Trial,
                    NextCommand = WizardCommand.TryPen,
                    NextProblem = preparing
                };

            case WizardStep.JudgeTrial:
                return new WizardPage(Step, "Com'è venuta la lineetta?", "Guardala da vicino.")
                {
                    Picture = WizardPicture.TrialLook,
                    NextText = "Va bene",
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.TooLight, "È chiara o interrotta", "La penna preme un po' di più, e riprova lì accanto."),
                        new(WizardOption.TooHeavy, "È troppo marcata", "La penna preme un po' meno, e riprova lì accanto."),
                        new(WizardOption.NoInk, "Non ha scritto niente", "Si torna ad abbassare la penna.")
                    }
                };

            case WizardStep.RunOutline:
                return new WizardPage(Step, "Dove andrà il disegno",
                    "Premi «Prosegui»: la penna, sollevata di 5 mm, gira attorno a tutta la zona del disegno.")
                {
                    Hint = "Guarda che resti sopra il foglio, lontana da nastro e fermi.",
                    Picture = WizardPicture.Preview,
                    NextCommand = WizardCommand.RunOutline,
                    NextProblem = preparing
                };

            case WizardStep.WatchOutline:
                return new WizardPage(Step, "Sta girando attorno al disegno", "Segui la punta: non tocca la carta.")
                {
                    Picture = WizardPicture.Preview,
                    Tool = WizardTool.Job,
                    NextProblem = "Appena finisce si va avanti."
                };

            case WizardStep.JudgeOutline:
                return new WizardPage(Step, "È rimasta sopra il foglio?",
                    "Tutto il giro deve stare dentro la carta, senza passare su nastro e fermi.")
                {
                    Picture = WizardPicture.Preview,
                    NextText = "Sì, tutto dentro",
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.OffPlace, "È spostata rispetto al foglio", "Si fa toccare di nuovo alla punta un punto preciso."),
                        new(WizardOption.TooLarge, "Passa sul nastro o sui fermi", "Si sposta o si riduce il disegno.")
                    }
                };

            case WizardStep.OfferDryRun:
                bool isWanted = AnswerTo(Step, WizardOption.SkipDryRun) == WizardOption.DryRun;
                return new WizardPage(Step, "Vuoi vederlo tutto in aria?", "È il disegno vero, 5 mm sopra il foglio: la carta resta bianca.")
                {
                    Picture = WizardPicture.Preview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.SkipDryRun, "No, passiamo alla carta", "Per un disegno semplice basta il contorno.", !isWanted),
                        new(WizardOption.DryRun, "Sì, proviamolo", $"Ci mette quanto il disegno: {state.Duration}.", isWanted)
                    },
                    NextCommand = isWanted ? WizardCommand.RunDryRun : WizardCommand.None,
                    NextProblem = preparing
                };

            default:
                return new WizardPage(Step, "Sta provando in aria", "Guarda che la penna resti sopra il foglio e che niente si impigli.")
                {
                    Picture = WizardPicture.Preview,
                    Tool = WizardTool.Job,
                    NextProblem = "Appena finisce si va avanti."
                };
        }
    }

    private WizardPage DescribePaper(WizardState state)
    {
        switch (Step)
        {
            case WizardStep.LastLook:
                string pen = state.ChosenPen == null
                    ? "La penna è senza cappuccio"
                    : $"La penna è quella giusta ({state.ChosenPen}), senza cappuccio";
                return new WizardPage(Step, IsResuming ? "Pronti a riprendere" : "Ultimo sguardo", IsResuming
                    ? "Premi «Prosegui»: la penna torna dove si era fermata e continua."
                    : $"Premi «Prosegui» e la penna comincia. Durata: {state.Duration}.")
                {
                    Points = state.Warnings,
                    Picture = WizardPicture.Preview,
                    Checks = new[] { "Il foglio è fermo", pen, "Sul piatto non c'è altro" },
                    NextCommand = IsResuming ? WizardCommand.ResumeDrawing : WizardCommand.Draw,
                    NextProblem = state.IsPreparing ? "Preparazione del disegno…" : null
                };

            case WizardStep.WatchFirstLines:
                return new WizardPage(Step, "Guarda le prime linee", "Sono chiare o interrotte? Premi «Più». Calcano troppo? Premi «Meno».")
                {
                    Hint = "Se qualcosa non va, «Interrompi» ferma il disegno e solleva la penna: poi si può riprendere.",
                    Picture = WizardPicture.Preview,
                    Tool = WizardTool.Job,
                    NextText = "Vanno bene"
                };

            case WizardStep.WatchDrawing:
                bool isPaused = state.JobState == PlotRunState.Paused;
                return new WizardPage(Step, isPaused ? "Il disegno è in pausa" : "Sta disegnando", isPaused
                    ? "La penna è sollevata. Quando vuoi premi «Riprendi»."
                    : "Puoi allontanarti, o chiudere il programma: la stampante continua da sola, e quando riapri la ritrovi qui.")
                {
                    Picture = WizardPicture.Preview,
                    Tool = WizardTool.Job,
                    NextProblem = "Quando il disegno è finito si va avanti da soli."
                };

            default:
                return DescribeStop(state);
        }
    }

    private WizardPage DescribeStop(WizardState state)
    {
        WizardOption usual = state.HalfDone != null ? WizardOption.Resume : WizardOption.StartAgain;
        WizardOption answer = AnswerTo(Step, usual);
        if (answer == WizardOption.Resume && state.HalfDone == null) answer = WizardOption.StartAgain;

        var choices = new List<WizardChoice>();
        if (state.IsJobEndUnknown)
        {
            choices.Add(new WizardChoice(WizardOption.ItIsComplete, "C'è tutto", "Sul foglio non manca niente."));
        }
        if (state.HalfDone != null)
        {
            choices.Add(new WizardChoice(
                WizardOption.Resume, "Riprendi da dove si è fermato", "Il foglio deve essere rimasto dov'è.", answer == WizardOption.Resume));
        }
        choices.Add(new WizardChoice(WizardOption.StartAgain, "Ricomincia da capo", "Su un foglio nuovo.", answer == WizardOption.StartAgain));
        choices.Add(new WizardChoice(WizardOption.OtherDrawing, "Cambia disegno", "Si torna a scegliere.", answer == WizardOption.OtherDrawing));
        return new WizardPage(Step, state.IsJobEndUnknown ? "Com'è finito il disegno?" : "Il disegno si è fermato",
            state.IsJobEndUnknown ? "La stampante non lo ricorda più: guarda il foglio."
            : state.JobProblem != "" ? state.JobProblem
            : "L'hai interrotto tu: la penna è sollevata.")
        {
            Hint = state.HalfDone is string stop ? $"{stop}." : "",
            Picture = WizardPicture.Preview,
            Choices = choices
        };
    }

    #endregion

    #region End

    private WizardPage DescribeEnd(WizardState state)
    {
        switch (Step)
        {
            case WizardStep.Finished:
                bool isPenNext = state.NextPen != null && !state.IsSheetComplete;
                bool isSeriesOver = state is { IsSeries: true, SheetCount: > 1, HasNextSheet: false };
                string title = isPenNext ? "Questo colore è fatto"
                    : state.HasNextSheet ? $"Foglio {state.SheetNumber} di {state.SheetCount} completato"
                    : isSeriesOver ? "Serie completata!"
                    : "Disegno completato!";
                string text = isPenNext ? $"Lascia il foglio dov'è: adesso tocca alla penna {state.NextPen}."
                    : state.HasNextSheet ? $"Il prossimo: {state.NextTexts}."
                    : isSeriesOver ? $"Tutti i {state.SheetCount} fogli sono fatti. La penna è sollevata e si è messa da parte."
                    : "La penna è sollevata e si è messa da parte.";
                return new WizardPage(Step, title, text)
                {
                    Picture = isPenNext || state.HasNextSheet ? WizardPicture.Preview : WizardPicture.Finished
                };

            case WizardStep.ParkForPen:
                return new WizardPage(Step, "Cambiamo penna", "Premi «Prosegui»: la testina si alza e si mette da parte, così la cambi comodamente.")
                {
                    Picture = WizardPicture.HeadUp,
                    NextCommand = WizardCommand.ParkForPen
                };

            case WizardStep.SwapPen:
                return new WizardPage(Step, $"Monta la penna: {state.NextPen}",
                    "Fissala alla stessa altezza di quella di prima, con la punta sollevata dal foglio.")
                {
                    Points = new[]
                    {
                        "Il foglio deve restare fermo, o i colori non combaciano.",
                        "Togli il cappuccio alla penna nuova, e rimettilo a quella di prima."
                    },
                    Picture = WizardPicture.SwapPen,
                    Checks = new[] { $"Ho montato la penna: {state.NextPen}" },
                    NextCommand = WizardCommand.UseNextPen
                };

            case WizardStep.SwapSheet:
                return new WizardPage(Step, "Cambia il foglio", "Togli quello finito e metti il nuovo esattamente allo stesso posto.")
                {
                    Hint = "La squadra magnetica fa da riscontro. L'altezza non va registrata di nuovo.",
                    Picture = WizardPicture.SwapSheet,
                    Checks = new[] { "Il foglio nuovo è al suo posto" },
                    NextCommand = WizardCommand.UseNextSheet
                };

            case WizardStep.TakeSheet:
                return new WizardPage(Step, "Prendi il foglio", "Togli nastro o fermi e sfilalo.")
                {
                    Hint = "Aspetta qualche secondo: l'inchiostro fresco macchia.",
                    Picture = WizardPicture.TakeSheet
                };

            case WizardStep.WhatNext:
                WizardOption answer = AnswerTo(Step, WizardOption.Enough);
                return new WizardPage(Step, "E adesso?", "Penna e stampante sono pronte anche per un altro disegno.")
                {
                    Picture = WizardPicture.Overview,
                    Choices = new WizardChoice[]
                    {
                        new(WizardOption.AnotherCopy, "Un'altra copia", "Lo stesso disegno su un foglio nuovo.", answer == WizardOption.AnotherCopy),
                        new(WizardOption.NewDrawing, "Un altro disegno", "Si ricomincia da che cosa disegnare.", answer == WizardOption.NewDrawing),
                        new(WizardOption.BackToPrinting, "Torno a stampare in 3D", "Si rimette la configurazione di prima.",
                            answer == WizardOption.BackToPrinting),
                        new(WizardOption.Enough, "Per oggi basta", "La stampante resta pronta per la penna.", answer == WizardOption.Enough)
                    }
                };

            case WizardStep.PutPenAway:
                return new WizardPage(Step, "Togli la penna", "E rimettile il cappuccio. Il portapenna può restare: è più in alto dell'ugello.")
                {
                    Picture = WizardPicture.CapOn
                };

            case WizardStep.RestorePrinting:
                return new WizardPage(Step, "Rimettiamo la stampa 3D",
                    "Premi «Prosegui»: torna la Home Z che tocca il piatto, e il sensore del filamento ricomincia a fermare le stampe.")
                {
                    Hint = "La stampante si riavvia da sola: di solito bastano 10-15 secondi.",
                    Picture = WizardPicture.Printing,
                    Checks = new[] { "La penna non è più sulla testina" },
                    NextCommand = WizardCommand.RestorePrinting
                };

            default:
                bool isRestored = IsPassed(WizardStep.RestorePrinting);
                return new WizardPage(Step, "Tutto fatto", isRestored
                    ? "La stampante è di nuovo pronta per stampare in 3D."
                    : "La stampante resta pronta per la penna, e rifiuta le stampe 3D.")
                {
                    Hint = isRestored ? "" : "Prima della prossima stampa premi «Ripristina stampa 3D», nella scheda «Stampante».",
                    Picture = WizardPicture.Finished,
                    NextText = "Chiudi",
                    NextCommand = WizardCommand.Leave
                };
        }
    }

    #endregion
}
