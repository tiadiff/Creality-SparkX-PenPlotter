using System.IO;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

// The guided procedure: a user who does what it says, and a printer to which anything can happen
public static partial class UnitTests
{
    /// <summary>What there is on the desk, besides what the printer says of itself.</summary>
    private sealed class WizardWorld
    {
        private readonly Random _random;
        private readonly bool _turnsMotorsOff; // At the end of every job, as the SparkX i7 does

        public WizardWorld(int seed, bool isQuiet)
        {
            _random = new Random(seed);
            IsQuiet = isQuiet;
            ColorCount = _random.Next(3) == 0 ? _random.Next(2, 4) : 0;
            SheetCount = ColorCount == 0 && _random.Next(4) == 0 ? _random.Next(2, 4) : 1;
            HasPenForEachColor = ColorCount > 0 && _random.Next(2) == 0;
            Mode = _random.Next(5) switch
            {
                0 => PrinterHardwareMode.PenPlotter,
                1 => PrinterHardwareMode.PenPlotterOutdated,
                2 => PrinterHardwareMode.Unknown,
                _ => PrinterHardwareMode.ThreeDPrinting
            };
            HasPen = _random.Next(2) == 0; // Left there the last time
            HasCap = !HasPen;
            Height = _random.Next(1, 60);
            Link = _random.Next(3) == 0 ? PrinterLink.Unreachable : PrinterLink.Ready;
            LinkTicks = 3;
            CopiesLeft = _random.Next(0, 3);
            CopiesInSheet = _random.Next(1, 7);
            IsImage = _random.Next(3) == 0;
            HasHalfDone = !HasPenForEachColor && _random.Next(6) == 0;
            IsText = !IsImage && ColorCount == 0 && (SheetCount > 1 || _random.Next(4) == 0);
            RowCount = _random.Next(1, 4);
            IsConnecting = Link != PrinterLink.Ready && _random.Next(2) == 0; // It has never answered yet
            _turnsMotorsOff = _random.Next(2) == 0;
        }

        public bool IsQuiet { get; set; }
        public List<string> Mistakes { get; } = new();

        // The printer
        public PrinterLink Link { get; private set; }
        public int LinkTicks { get; private set; }
        public PrinterHardwareMode Mode { get; private set; }
        public bool IsModeAccepted { get; private set; }
        public bool IsHomed { get; private set; }
        public bool HasContact { get; private set; }
        public string? Doubt { get; private set; }
        public int OthersTicks { get; private set; }
        public PrinterReport? Report { get; private set; }

        // The pen and the sheet
        public bool HasPen { get; private set; }
        public bool HasCap { get; private set; }
        public string? MountedPen { get; private set; }
        public string? KnownPen { get; private set; } // The one the program believes to be there
        private int _mounted;     // Grows every time a pen is mounted
        private int _contactWith; // The one the height has been registered with
        public double Height { get; private set; } // mm above the paper
        public bool HasFreshSheet { get; private set; }
        public bool IsHomeTried { get; private set; }

        // The drawing
        public int ColorCount { get; }
        public bool HasPenForEachColor { get; private set; }
        public int SheetCount { get; }
        public int SheetNumber { get; private set; } = 1;
        public HashSet<int> DrawnColors { get; } = new();
        public int ChosenColor { get; private set; }
        public bool IsImage { get; }
        public bool IsText { get; private set; }
        public bool HasWindowsLetters { get; private set; }
        public int RowCount { get; }
        public bool IsConnecting { get; private set; }
        public int CopiesLeft { get; private set; }
        public int CopiesInSheet { get; }
        public TouchPoint TouchPoint { get; private set; }
        public bool? IsHolderElastic { get; private set; }
        public int DrawingsDone { get; private set; }

        // The job
        public PlotJobKind? JobKind { get; private set; }
        public PlotRunState? JobState { get; private set; }
        public int JobTicks { get; private set; }
        public bool IsEndUnknown { get; private set; }
        public bool HasHalfDone { get; private set; }

        private static string PenName(int color) => new[] { "giallo", "rosso", "blu" }[color];

        private bool IsActive => JobState is PlotRunState.Running or PlotRunState.Paused;
        private bool IsSheetComplete => HasPenForEachColor && DrawnColors.Count == ColorCount;

        /// <summary>As in the window: the color that is missing or, with all of them on the sheet, the first one for another copy.</summary>
        private string? FindNextPen()
        {
            if (!HasPenForEachColor) return null;
            int next = DrawnColors.Contains(ChosenColor)
                ? Enumerable.Range(0, ColorCount).FirstOrDefault(color => !DrawnColors.Contains(color))
                : ChosenColor;
            bool isMounted = next == ChosenColor && (KnownPen == null || KnownPen == PenName(next));
            return isMounted ? null : PenName(next);
        }

        public WizardState Look() => new()
        {
            HasDrawing = true,
            IsText = IsText,
            RowCount = RowCount,
            HasWindowsLetters = HasWindowsLetters,
            LettersHeight = "Alte 12 mm.",
            IsImage = IsImage,
            HasShapes = IsText ? HasWindowsLetters : !IsImage,
            DrawingName = "disegno.svg",
            DrawingSummary = "16 tratti",
            Duration = "circa 2 min",
            Pens = Enumerable.Range(0, ColorCount).Select(color => new PenColor(color, PenName(color))).ToList(),
            ChosenPen = HasPenForEachColor ? PenName(ChosenColor) : null,
            NextPen = FindNextPen(),
            MountedPen = KnownPen,
            IsSheetComplete = IsSheetComplete,
            Papers = new PaperName[] { new("A5", "210 × 148 mm"), new("Un'altra misura", "La scrivi tu.") },
            PaperText = "A5, 210 × 148 mm",
            CanBeMoved = CopiesInSheet > 2,
            CopiesInSheet = CopiesInSheet,
            IsSeries = SheetCount > 1,
            SheetNumber = SheetNumber,
            SheetCount = SheetCount,
            NextTexts = "Anna",
            Samples = Sample.All,
            HalfDone = HasHalfDone ? "disegno.svg: riprende dal tratto 4 di 16" : null,
            Address = "192.168.1.50",
            Status = new PrinterStateInfo
            {
                Link = IsConnecting && Link == PrinterLink.Unreachable ? PrinterLink.Connecting : Link,
                State = OthersTicks > 0 ? "printing" : IsActive ? "printing" : "standby",
                Filename = OthersTicks > 0 ? "pezzo.gcode" : IsActive ? "plotter_draw.gcode" : "",
                HomedAxes = IsHomed ? "xyz" : ""
            },
            Mode = Link == PrinterLink.Ready ? Mode : null,
            IsModeAccepted = IsModeAccepted,
            HasContact = HasContact,
            IsAsleep = HasContact && !IsHomed,
            ContactDoubt = Doubt,
            TouchPoint = MustMatchSheet ? TouchPoint.Anywhere : TouchPoint,
            MustMatchSheet = MustMatchSheet,
            IsHolderElastic = IsHolderElastic,
            Report = Report,
            JobKind = JobKind,
            JobState = JobState,
            IsJobEndUnknown = JobState == null || IsEndUnknown,
            JobProblem = JobState == PlotRunState.Failed ? "Klipper si è fermato." : "",
            Warnings = new[] { "Il foglio deve stare al centro." }
        };

        private bool MustMatchSheet => HasHalfDone || (DrawnColors.Count > 0 && !IsSheetComplete);

        #region What the user does with his hands

        /// <summary>Does what the page says, no more and no less.</summary>
        public void Obey(WizardPage page, PlotWizard wizard)
        {
            if (page.IsObstacle) return;

            switch (page.Step)
            {
                case WizardStep.KeepPen when !HasPen || (HasPenForEachColor && MountedPen != PenName(ChosenColor)):
                    wizard.Choose(WizardOption.OtherPen, Look()); // He looks at it before answering
                    break;
                case WizardStep.TakePenOff or WizardStep.PutPenAway:
                    HasPen = false;
                    HasCap = true;
                    break;
                case WizardStep.MoveByHand: // The printer is off
                    HasPen = true;
                    break;
                case WizardStep.FixSheet when !wizard.IsResuming:
                case WizardStep.SwapSheet:
                    HasFreshSheet = true;
                    break;
                case WizardStep.SwapPen:
                    HasPen = true;
                    HasCap = false;
                    _mounted++;
                    MountedPen = FindNextPen();
                    Height = Math.Max(Height, 15);
                    break;
                case WizardStep.MountPen:
                    HasPen = true;
                    HasCap = true;
                    _mounted++;
                    MountedPen = HasPenForEachColor ? PenName(ChosenColor) : null;
                    break;
                case WizardStep.TakeCapOff:
                    HasCap = false;
                    break;
                case WizardStep.HomeAxes when Mode == PrinterHardwareMode.Unknown: // From the screen of the printer
                    HomeAxes(wizard);
                    break;
                case WizardStep.LowerFar:
                    Height = Math.Min(Height, 12);
                    break;
                case WizardStep.LowerNear:
                    Height = Math.Min(Height, 1);
                    break;
                case WizardStep.LowerTouch:
                    Height = 0;
                    break;
                case WizardStep.PressMore:
                    IsHolderElastic ??= _random.Next(2) == 0;
                    break;
            }
        }

        #endregion

        #region What the program does

        private void Blame(string mistake) => Mistakes.Add(mistake);

        /// <summary>Does what the procedure asks, as the session would: also refusing what cannot be done now.</summary>
        public bool Do(WizardCommand command, PlotWizard wizard)
        {
            if (command == WizardCommand.RestartKlipper)
            {
                if (Link != PrinterLink.KlipperStopped) Blame("riavvio senza motivo");
                Link = PrinterLink.Ready;
                Forget();
                return true;
            }
            if (command == WizardCommand.UseNextSheet) // Only the program does something
            {
                SheetNumber = SheetNumber % SheetCount + 1;
                return true;
            }
            if (command == WizardCommand.ClearSheet)
            {
                DrawnColors.Clear();
                ChosenColor = 0;
                SheetNumber = 1;
                HasHalfDone = false;
                return true;
            }
            if (command == WizardCommand.CompleteDrawing)
            {
                HasHalfDone = false;
                FinishDrawing();
                return true;
            }
            if (Link != PrinterLink.Ready || OthersTicks > 0) return Refuse(command);
            if (!IsQuiet && _random.Next(12) == 0) return false; // It can always go wrong

            bool isProtected = Mode == PrinterHardwareMode.PenPlotter || (Mode == PrinterHardwareMode.Unknown && IsModeAccepted);
            switch (command)
            {
                case WizardCommand.CheckPrinter:
                    Report = new PrinterReport(new[] { new Finding(FindingKind.Good, "Risponde.") }, "");
                    return true;

                case WizardCommand.PreparePlotter:
                    Mode = PrinterHardwareMode.PenPlotter;
                    Forget();
                    return true;

                case WizardCommand.AcceptMode:
                    IsModeAccepted = true;
                    return true;

                case WizardCommand.HomeAxes:
                    if (!isProtected) Blame("assi azzerati con la Home Z che tocca il piatto");
                    if (Mode == PrinterHardwareMode.Unknown) Blame("assi azzerati senza sapere che cosa fa la Home Z");
                    HomeAxes(wizard);
                    return true;

                case WizardCommand.WakeMotors:
                    if (!HasContact) return Refuse(command);
                    IsHomed = true;
                    Height = 20;
                    return true;

                case WizardCommand.GoAbovePoint:
                    if (!IsHomed) return Refuse(command);
                    Height = Math.Max(Height, 5);
                    return true;

                case WizardCommand.PressMore:
                    if (!IsHomed) return Refuse(command);
                    Height -= 0.3;
                    return true;

                case WizardCommand.RegisterContact:
                    if (!IsHomed) return Refuse(command);
                    if (Height > 0.05) Blame($"altezza registrata con la penna a {Height} mm dal foglio");
                    if (!HasPen || HasCap) Blame("altezza registrata senza la penna o con il cappuccio");
                    HasContact = true;
                    _contactWith = _mounted;
                    Doubt = null;
                    Height = 18;
                    KnownPen = HasPenForEachColor ? PenName(ChosenColor) : null;
                    return true;

                case WizardCommand.ConfirmContact:
                    Doubt = null;
                    return true;

                case WizardCommand.TryPen or WizardCommand.PressHarder or WizardCommand.PressLess:
                    CheckReady("lineetta");
                    IsHomed = true;
                    return true;

                case WizardCommand.RunOutline or WizardCommand.RunDryRun:
                    CheckReady("prova");
                    Begin(command == WizardCommand.RunOutline ? PlotJobKind.Outline : PlotJobKind.DryRun);
                    return true;

                case WizardCommand.Draw or WizardCommand.ResumeDrawing:
                    CheckReady("disegno");
                    bool isOnSameSheet = DrawnColors.Count > 0; // The other colors
                    if (command == WizardCommand.Draw && !HasFreshSheet && !isOnSameSheet) Blame("disegno su un foglio già usato");
                    if (command == WizardCommand.ResumeDrawing && !HasHalfDone) Blame("ripresa senza niente da riprendere");
                    if (HasPenForEachColor && MountedPen != PenName(ChosenColor)) Blame($"penna {MountedPen} per il colore {PenName(ChosenColor)}");
                    if (HasPenForEachColor && DrawnColors.Contains(ChosenColor)) Blame("colore ripassato");
                    HasFreshSheet = false;
                    HasHalfDone = false;
                    Begin(PlotJobKind.Drawing);
                    return true;

                case WizardCommand.ParkForPen:
                    if (!IsHomed && !HasContact) return true; // The pen is changed where it is
                    IsHomed = true;
                    Height = 25;
                    return true;

                case WizardCommand.UseNextPen:
                    string next = FindNextPen()!;
                    ChosenColor = Enumerable.Range(0, ColorCount).First(color => PenName(color) == next);
                    KnownPen = next;
                    HasContact = false;
                    Doubt = null;
                    if (!IsHomed) return true;
                    Height = Math.Max(Height, 15);
                    return true;

                case WizardCommand.RestorePrinting:
                    if (HasPen) Blame("stampa 3D rimessa con la penna montata");
                    Mode = PrinterHardwareMode.ThreeDPrinting;
                    Forget();
                    return true;

                default:
                    Blame($"comando inatteso: {command}");
                    return false;
            }
        }

        private void HomeAxes(PlotWizard wizard)
        {
            if (wizard.IsFirstTime && !IsHomeTried && HasPen) Blame("la prima volta gli assi si azzerano senza penna");
            IsHomeTried = true;
            IsHomed = true;
            HasContact = false;
            Doubt = null;
            Height = 30;
        }

        private bool Refuse(WizardCommand command)
        {
            // Between a reading and the next the printer can always change: it only must not be the rule
            _refused++;
            if (_refused > 60) Blame($"chiede sempre quello che non si può fare: {command}");
            return false;
        }

        private int _refused;

        private void CheckReady(string what)
        {
            bool isProtected = Mode == PrinterHardwareMode.PenPlotter || (Mode == PrinterHardwareMode.Unknown && IsModeAccepted);
            if (!HasContact) Blame($"{what} senza l'altezza del foglio");
            if (Doubt != null) Blame($"{what} con un'altezza dubbia");
            if (!isProtected) Blame($"{what} con la stampante in modalità stampa 3D");
            if (!HasPen || HasCap) Blame($"{what} senza la penna o con il cappuccio");
            if (HasContact && _contactWith != _mounted) Blame($"{what} con l'altezza registrata con un'altra penna");
        }

        private void Begin(PlotJobKind kind)
        {
            IsHomed = true;
            JobKind = kind;
            JobState = PlotRunState.Running;
            JobTicks = _random.Next(0, 4);
            IsEndUnknown = false;
        }

        /// <summary>The program is closed: when it is opened again it remembers only a drawing in progress.</summary>
        public void Close()
        {
            if (JobKind == PlotJobKind.Drawing && IsActive) return;

            if (IsActive) OthersTicks = JobTicks + 1; // The printer goes on with it anyway
            JobKind = null;
            JobState = null;
        }

        private void Forget()
        {
            IsHomed = false;
            HasContact = false;
            Doubt = null;
        }

        /// <summary>With a configuration nobody knows, the height of the paper is lost with them.</summary>
        private void TurnMotorsOff()
        {
            IsHomed = false;
            if (Mode == PrinterHardwareMode.Unknown) HasContact = false;
        }

        private void FinishDrawing()
        {
            JobKind = PlotJobKind.Drawing;
            JobState = PlotRunState.Completed;
            DrawingsDone++;
            if (HasPenForEachColor) DrawnColors.Add(ChosenColor);
            Height = 18;
        }

        #endregion

        #region What happens by itself

        public void Wait()
        {
            if (LinkTicks > 0 && --LinkTicks == 0 && Link is PrinterLink.Unreachable or PrinterLink.KlipperStarting) Link = PrinterLink.Ready;
            if (OthersTicks > 0) OthersTicks--;
            if (JobState == PlotRunState.Running && Link == PrinterLink.Ready && --JobTicks < 0)
            {
                if (JobKind == PlotJobKind.Drawing) FinishDrawing();
                else JobState = PlotRunState.Completed;
                if (_turnsMotorsOff) TurnMotorsOff();
            }
            if (!IsQuiet && _random.Next(9) == 0) Happen();
        }

        private void Happen()
        {
            switch (_random.Next(8))
            {
                case 0:
                    Link = PrinterLink.Unreachable;
                    LinkTicks = _random.Next(1, 5);
                    break;
                case 1:
                    Link = PrinterLink.KlipperStopped;
                    Forget();
                    StopJob();
                    break;
                case 2:
                    if (!IsActive) TurnMotorsOff();
                    break;
                case 3:
                    if (!IsActive) HasContact = false;
                    break;
                case 4:
                    if (IsActive) break;
                    Mode = PrinterHardwareMode.ThreeDPrinting; // Somebody has restored it with another program
                    Forget();
                    break;
                case 5:
                    if (!IsActive) OthersTicks = _random.Next(1, 5);
                    break;
                case 6:
                    if (HasContact && !IsActive) Doubt = "Dopo la registrazione la stampante è stata mossa.";
                    break;
                case 7:
                    StopJob();
                    break;
            }
        }

        private void StopJob()
        {
            if (!IsActive) return;
            if (JobKind == PlotJobKind.Drawing) HasHalfDone = _random.Next(4) != 0;
            JobState = _random.Next(2) == 0 ? PlotRunState.Cancelled : PlotRunState.Failed;
            IsEndUnknown = JobState == PlotRunState.Cancelled && _random.Next(3) == 0;
        }

        #endregion

        #region What the user answers

        /// <summary>Sometimes he chooses something, among what the page offers.</summary>
        public void Pick(WizardPage page, PlotWizard wizard)
        {
            if (page.IsObstacle || page.Choices.Count == 0 || page.IsWaiting) return;

            WizardChoice choice = page.Choices[_random.Next(page.Choices.Count)];
            bool isRepeated = choice.Option is WizardOption.AnotherCopy or WizardOption.NewDrawing;
            if (isRepeated && CopiesLeft == 0) return; // Sooner or later he goes home
            if (choice.IsChosen == null && !IsQuiet && _random.Next(3) != 0) return;
            if (choice.IsChosen == null && IsQuiet && choice.Option != WizardOption.Sample) return; // Of the samples one is needed

            WizardCommand? command = wizard.Choose(choice.Option, Look());
            if (isRepeated)
            {
                CopiesLeft--;
            }
            if (command is WizardCommand asked && asked != WizardCommand.None)
            {
                wizard.Finish(asked, Do(asked, wizard), Look());
                return;
            }
            switch (choice.Option)
            {
                case WizardOption.OnePen when DrawnColors.Count == 0:
                    HasPenForEachColor = false;
                    break;
                case WizardOption.PenForEachColor when DrawnColors.Count == 0:
                    HasPenForEachColor = true;
                    ChosenColor = 0;
                    break;
                case WizardOption.Center:
                    TouchPoint = TouchPoint.PaperCenter;
                    break;
                case WizardOption.Corner:
                    TouchPoint = TouchPoint.PaperCorner;
                    break;
                case WizardOption.Anywhere:
                    TouchPoint = TouchPoint.Anywhere;
                    break;
                case WizardOption.Sample or WizardOption.OpenFile:
                    IsText = false;
                    wizard.TakeDrawing(isText: false);
                    break;
                case WizardOption.WriteText:
                    IsText = !IsImage;
                    wizard.TakeDrawing(IsText);
                    break;
                case WizardOption.ElasticHolder or WizardOption.RigidHolder:
                    IsHolderElastic = choice.Option == WizardOption.ElasticHolder;
                    break;
                case WizardOption.PenLetters or WizardOption.WindowsLetters:
                    HasWindowsLetters = choice.Option == WizardOption.WindowsLetters;
                    break;
            }
        }

        public bool Chance(int one) => _random.Next(one) == 0;

        #endregion
    }

    /// <summary>What happens in one of the uses, to find out why it goes wrong. Those from 10000 on have troubles.</summary>
    public static int TellWizard(int seed)
    {
        var mistakes = new List<string>();
        LiveWizard(seed, seed < 10_000, seed % 2 == 0, mistakes, new HashSet<WizardStep>(), Console.WriteLine);
        foreach (string mistake in mistakes) Console.WriteLine(mistake);
        return mistakes.Count;
    }

    public static int TryWizards(int first, int last)
    {
        int count = 0;
        object gate = new();
        Parallel.For(first, last, seed =>
        {
            var mistakes = new List<string>();
            LiveWizard(seed, seed < 10_000, seed % 2 == 0, mistakes, new HashSet<WizardStep>());
            if (mistakes.Count == 0) return;
            lock (gate)
            {
                count++;
                if (count <= 20) Console.WriteLine(string.Join(" | ", mistakes.Distinct().Take(3)));
            }
        });
        Console.WriteLine($"{last - first} percorsi, {count} sbagliati");
        return count;
    }

    /// <summary>One use of the program, from the first page to the last one. Returns how many pages have been seen.</summary>
    private static int LiveWizard(
        int seed, bool isQuiet, bool isFirstTime, List<string> mistakes, HashSet<WizardStep> seen, Action<string>? tell = null)
    {
        var world = new WizardWorld(seed, isQuiet);
        var wizard = new PlotWizard();
        wizard.Begin(isFirstTime);
        int pages = 0;
        for (int turn = 0; turn < 3000; turn++)
        {
            if (turn == 400) world.IsQuiet = true; // From now on nothing goes wrong: it has to come to an end
            WizardState state = world.Look();
            WizardPage page = wizard.Show(state);
            seen.Add(page.Step);
            CheckPage(page, wizard, state, mistakes);
            tell?.Invoke($"{turn,4} {page.Step,-16} {page.Title} | {page.NextProblem ?? page.NextCommand.ToString()} | {wizard.News}");

            if (page.Step == WizardStep.Goodbye && world.DrawingsDone > 0)
            {
                if (wizard.Press(state) != WizardCommand.Leave) mistakes.Add($"{seed}: dall'ultima pagina non si esce");
                mistakes.AddRange(world.Mistakes.Select(mistake => $"{seed}: {mistake}"));
                return pages;
            }

            if (world.Chance(4))
            {
                WizardStep before = wizard.Step;
                world.Pick(page, wizard);
                if (wizard.Step != before) continue;
            }
            if (!world.IsQuiet && world.Chance(25))
            {
                wizard.GoBack(state);
                continue;
            }
            if (!world.IsQuiet && world.Chance(50)) // The program is closed and opened again
            {
                WizardMemory memory = wizard.Memory;
                world.Close();
                wizard = new PlotWizard();
                wizard.Restore(memory);
                continue;
            }

            world.Obey(page, wizard);
            WizardStep step = wizard.Step;
            bool isOther = !page.IsObstacle && page.SecondText != "" && !world.IsQuiet && world.Chance(10);
            WizardCommand command = isOther ? wizard.PressSecond(state) : wizard.Press(state);
            if (command == WizardCommand.Replay) continue;
            if (command != WizardCommand.None)
            {
                WizardPage waiting = wizard.Show(world.Look());
                if (waiting.NextProblem == null) mistakes.Add($"{seed}: {step}: mentre lavora si può andare avanti");
                if (wizard.Press(world.Look()) != WizardCommand.None) mistakes.Add($"{seed}: {step}: due comandi insieme");
                wizard.Finish(command, world.Do(command, wizard), world.Look());
            }
            if (wizard.Step != step) pages++;
            else world.Wait();
            if (world.Chance(6)) world.Wait();
        }
        mistakes.Add($"{seed}: non finisce mai, fermo a {wizard.Step} ({wizard.Show(world.Look()).Title}; {wizard.Show(world.Look()).NextProblem})");
        mistakes.AddRange(world.Mistakes.Select(mistake => $"{seed}: {mistake}"));
        return pages;
    }

    private static void CheckPage(WizardPage page, PlotWizard wizard, WizardState state, List<string> mistakes)
    {
        void Expect(bool isRight, string what)
        {
            if (!isRight) mistakes.Add($"{page.Step}: {what}");
        }
        Expect(page.Title != "" && page.Text != "" && page.NextText != "", "manca un testo");
        Expect(!page.IsWaiting || page.NextProblem != null, "aspetta ma si può andare avanti");
        Expect(page.Choices.Count(choice => choice.IsChosen == true) <= 1, "più di una scelta insieme");
        Expect((page.SecondCommand == WizardCommand.None) || page.SecondText != "", "un comando senza il suo pulsante");
        Expect(page.Tool is not (WizardTool.Flat or WizardTool.Height) || page.JogStep > 0, "un movimento senza misura");

        IReadOnlyList<WizardPlace> path = wizard.FindPath(state);
        Expect(path.Count(place => place.Mark == WizardMark.Current) == 1, "nell'elenco non si capisce dove si è");
        Expect(path.All(place => place.Name != ""), "un passo senza nome");
        Expect(path.Zip(path.Skip(1)).All(pair => pair.First.Step < pair.Second.Step), "elenco in disordine");
        Expect(path.TakeWhile(place => place.Step < page.Step).All(place => place.Mark == WizardMark.Done), "un passo saltato in mezzo agli altri");
    }

    /// <summary>With a user who does what is written and a printer that works, every procedure ends with a drawing.</summary>
    private static void WizardWithoutProblems()
    {
        var mistakes = new List<string>();
        var seen = new HashSet<WizardStep>();
        var lengths = new List<int>();
        for (int seed = 0; seed < 3000; seed++) lengths.Add(LiveWizard(seed, isQuiet: true, seed % 2 == 0, mistakes, seen));

        string report = string.Join(" | ", mistakes.Distinct().Take(8)) + $" ({mistakes.Count})";
        Check("procedura guidata: senza guasti finisce sempre", mistakes.Count == 0, report);
        bool isMany = lengths.Min() >= 20 && lengths.Max() >= 50;
        Check("procedura guidata: tanti piccoli passi", isMany, $"da {lengths.Min()} a {lengths.Max()}");
    }

    /// <summary>Whatever happens on the way, nothing dangerous is asked, and as soon as the troubles end the drawing gets done.</summary>
    private static void WizardWithProblems()
    {
        var mistakes = new List<string>();
        var seen = new HashSet<WizardStep>();
        for (int seed = 0; seed < 6000; seed++) LiveWizard(10_000 + seed, isQuiet: false, seed % 2 == 0, mistakes, seen);

        Check("procedura guidata: con i guasti", mistakes.Count == 0, string.Join(" | ", mistakes.Distinct().Take(8)) + $" ({mistakes.Count})");
        WizardStep[] unseen = Enum.GetValues<WizardStep>().Except(seen).ToArray();
        Check("procedura guidata: visti tutti i passi", unseen.Length == 0, string.Join(", ", unseen));
    }

    /// <summary>What is written on the disk is what is found again, as long as it is of today.</summary>
    private static void WizardOnDisk()
    {
        var wizard = new PlotWizard();
        wizard.Begin(isFirstTime: true);
        var world = new WizardWorld(1, isQuiet: true);
        for (int i = 0; i < 12; i++)
        {
            WizardPage page = wizard.Show(world.Look());
            world.Obey(page, wizard);
            if (wizard.Press(world.Look()) is var command and not WizardCommand.None) wizard.Finish(command, world.Do(command, wizard), world.Look());
            world.Wait();
        }
        wizard.Choose(WizardOption.DryRun, world.Look());
        WizardMemory memory = wizard.Memory;
        WizardStore.Save(memory);
        WizardMemory? found = WizardStore.Load();
        Check("procedura guidata: ritrovata dov'era", found != null && found.Step == memory.Step && found.Passed.SequenceEqual(memory.Passed)
            && found.Answers.Count == memory.Answers.Count && found.Answers.All(answer => memory.Answers[answer.Key] == answer.Value)
            && found.IsFirstTime, $"{found?.Step} invece di {memory.Step}");

        WizardStore.Save(memory with { SavedAt = DateTime.Now.AddDays(-1) });
        Check("procedura guidata: dopo un giorno si ricomincia", WizardStore.Load() == null);
        WizardStore.Save(memory with { SavedAt = DateTime.Now.AddHours(3) });
        Check("procedura guidata: l'orologio è tornato indietro", WizardStore.Load() == null);

        WizardStore.Forget();
        Check("procedura guidata: dimenticata", WizardStore.Load() == null);
        foreach (string damaged in new[] { "", "{", "null", "[]", "{\"Step\":\"Altro\"}", "{\"Step\":\"MountPen\",\"SavedAt\":\"2999-01-01\"}" })
        {
            Directory.CreateDirectory(DataFolder.Path);
            File.WriteAllText(Path.Combine(DataFolder.Path, "wizard.json"), damaged);
            Check($"procedura guidata: file danneggiato «{damaged}»", WizardStore.Load() == null);
        }
        WizardStore.Forget();
        DiskQueue.Finish();
    }

    /// <summary>The printer stops while it homes its axes. The first time the same movement is made again only after a question.</summary>
    private static void WizardHomeStopped()
    {
        WizardState ready = new WizardWorld(1, isQuiet: true).Look() with
        {
            Mode = PrinterHardwareMode.PenPlotter, Status = new PrinterStateInfo { Link = PrinterLink.Ready }
        };
        WizardState stopped = ready with
        {
            Mode = null, Status = new PrinterStateInfo { Link = PrinterLink.KlipperStopped, LinkProblem = "Arresto di emergenza." }
        };
        WizardState homed = ready with { Status = new PrinterStateInfo { Link = PrinterLink.Ready, HomedAxes = "xyz" } };

        PlotWizard StopWhileHoming(bool isFirstTime, bool isRestartedByHand)
        {
            var wizard = new PlotWizard();
            var passed = new[] { WizardStep.Welcome, WizardStep.PreparePlotter, WizardStep.StayClose };
            var answers = new Dictionary<WizardStep, WizardOption>();
            wizard.Restore(new WizardMemory(WizardStep.HomeAxes, passed, answers, isFirstTime, false, false, false, DateTime.Now));
            Check("arresto durante l'azzeramento: il comando", wizard.Press(ready) == WizardCommand.HomeAxes);
            wizard.Finish(WizardCommand.HomeAxes, isDone: false, stopped);
            Check("arresto durante l'azzeramento: ferma", wizard.Show(stopped) is { IsObstacle: true, NextCommand: WizardCommand.RestartKlipper });
            if (isRestartedByHand) return wizard;

            wizard.Press(stopped);
            wizard.Finish(WizardCommand.RestartKlipper, isDone: true, ready);
            return wizard;
        }

        foreach (bool isRestartedByHand in new[] { false, true })
        {
            string way = isRestartedByHand ? "riavviata a mano" : "riavviata da qui";
            PlotWizard wizard = StopWhileHoming(isFirstTime: true, isRestartedByHand);
            WizardPage page = wizard.Show(ready);
            Check($"arresto durante l'azzeramento, {way}: chiede se scendeva",
                page is { Step: WizardStep.JudgeHome, Title: "Stava scendendo?", NextCommand: WizardCommand.None }, page.Title);

            var reopened = new PlotWizard();
            reopened.Restore(wizard.Memory);
            Check($"arresto durante l'azzeramento, {way}: lo chiede anche riaprendo", reopened.Show(ready).Title == page.Title);
            reopened.PressSecond(ready);
            Check($"arresto durante l'azzeramento, {way}: se scendeva ci si ferma", reopened.Step == WizardStep.StopHere);
            reopened.Press(ready);
            Check($"arresto durante l'azzeramento, {way}: e si torna al controllo",
                reopened is { Step: WizardStep.CheckPrinter, IsPrinterTried: false } && !reopened.CanGoBack(ready), $"{reopened.Step}");

            wizard.Press(ready);
            Check($"arresto durante l'azzeramento, {way}: se no si riprova", wizard is { Step: WizardStep.HomeAxes, IsPrinterTried: false });
            wizard.Finish(wizard.Press(ready), isDone: true, homed);
            Check($"arresto durante l'azzeramento, {way}: poi la domanda di sempre", wizard.Show(homed).Title == "La testina è soltanto salita?");
            wizard.Press(homed);
            Check($"arresto durante l'azzeramento, {way}: e si va avanti", wizard is { Step: WizardStep.FixSheet, IsPrinterTried: true });
        }

        PlotWizard known = StopWhileHoming(isFirstTime: false, isRestartedByHand: false);
        Check("arresto durante l'azzeramento: con una stampante conosciuta si riprova", known.Show(ready).Step == WizardStep.HomeAxes);
    }

    private static void WizardNames()
    {
        WizardStep[] steps = Enum.GetValues<WizardStep>();
        Check("procedura guidata: i capitoli sono in ordine", steps.Zip(steps.Skip(1)).All(pair =>
            PlotWizard.GetChapter(pair.First) <= PlotWizard.GetChapter(pair.Second)));
        Check("procedura guidata: ogni passo ha un nome breve", steps.All(step => PlotWizard.GetName(step).Length is > 3 and <= 18),
            string.Join(", ", steps.Where(step => PlotWizard.GetName(step).Length > 18)));
        Check("procedura guidata: nomi diversi nello stesso capitolo", steps.GroupBy(PlotWizard.GetChapter).All(chapter =>
            chapter.Select(PlotWizard.GetName).Distinct().Count() == chapter.Count()));
    }
}
