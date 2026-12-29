using System.Windows;
using System.Windows.Media;
using SparkXPenPlotter.Controls;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;
using TouchPoint = SparkXPenPlotter.Models.TouchPoint;

namespace SparkXPenPlotter;

// The guided procedure: one thing at a time on the whole window, from the choice of the drawing to the sheet taken off the bed.
// It asks the same things to the same methods as the rest of the window: only who asks is different
public partial class MainWindow : IWizardHost
{
    private const double TrialCorrection = 0.1; // mm, between a trial line and the next: with less they would look the same
    private const double HolderFlexion = 0.3;   // mm: how much lower the elastic holder goes when the tip is already on the paper

    // Thresholds for the edges of an image: between them there are those suggested for each tip
    private const int FewDetails = 80;
    private const int ManyDetails = 20;

    private readonly PlotWizard _wizard = new();
    private bool _isWizardOpen;
    private bool _startsWithWizard;
    private bool _isWizardBegun;     // Otherwise it goes on from where it was the last time, or from its first page
    private bool _isWizardOutOfDate; // The drawing is not the one of the last time
    private WizardStep? _seenStep;
    private bool _isSimulationDue;   // As soon as the lines are ready
    private bool _isPaperTyped;      // The sizes are being written: for a moment they can be those of one of the formats
    private (int Size, Point2D Shift)? _singleCopy; // Before the sheet has been filled
    private double _descent;         // mm the pen has been lowered by hand since this page, or the one before, was reached
    private string? _knownPrinter;
    private bool? _isHolderElastic;

    #region Opening & Closing

    /// <summary>When the window begins with it, nothing else is seen until it is ready.</summary>
    private void PrepareWizard()
    {
        Wizard.Host = this;
        _startsWithWizard = _saved.StartsWithWizard;
        _knownPrinter = _saved.KnownPrinter;
        _isHolderElastic = _saved.IsHolderElastic;
        if (!_startsWithWizard) return;

        foreach (FrameworkElement part in new FrameworkElement[] { Workspace, BottomBar, BtnWizard }) Show(part, false);
    }

    private void ShowWizard(bool isOpen)
    {
        _isWizardOpen = isOpen;
        Show(Wizard, isOpen);
        Show(Workspace, !isOpen);
        Show(BottomBar, !isOpen);
        Show(BtnWizard, !isOpen);
    }

    private void OpenWizard()
    {
        if (_isWizardOpen) return;

        if (!_isWizardBegun) BeginWizard(_isWizardOutOfDate ? null : WizardStore.Load());
        if (_settingsProblem != null) ForgetWrongNumbers();
        StopSimulation();
        Preview.CancelMove();
        ShowWizard(isOpen: true);
        if (!_startsWithWizard)
        {
            _startsWithWizard = true;
            SavePreferences();
        }
        UpdateUi();
        Wizard.TakeFocus();
    }

    /// <summary>The fields they are written in are not on the pages: the numbers of before come back.</summary>
    private void ForgetWrongNumbers()
    {
        ChangeControls(ShowSettings);
        ReadSettings();
        UpdateDrawing();
    }

    private void BeginWizard(WizardMemory? memory)
    {
        if (memory != null) _wizard.Restore(memory);
        else _wizard.Begin(isFirstTime: _knownPrinter == null || _knownPrinter != _session.Address?.Host);
        _isWizardBegun = true;
        _seenStep = null;
        _isPaperTyped = false;
        _singleCopy = null;
    }

    /// <summary>The app has opened with another drawing: what had been done the last time was for the one of before.</summary>
    private void BeginWizardAgain()
    {
        _isWizardOutOfDate = true;
        if (_isWizardBegun) BeginWizard(memory: null);
    }

    /// <summary>The rest of the window comes back. The procedure can go on later from where it is, unless it is over.</summary>
    private void LeaveWizard()
    {
        if (!_isWizardOpen) return;

        bool isOver = _wizard.Step == WizardStep.Goodbye;
        KeepWizard();
        if (isOver)
        {
            _isWizardBegun = false;
            WizardStore.Forget();
        }
        if (ActiveRun == null) ShowPlan(); // It may have been showing a drawing left half way
        Wizard.Preview.CancelMove();
        HideMessage();
        ShowWizard(isOpen: false);
        _startsWithWizard = isOver; // Who leaves it half way does not want to be guided
        SavePreferences();
        UpdateUi();
        BtnWizard.Focus();
        if (!isOver) ShowMessage(MessageKind.Info, "Per riprendere da dove eri premi «Procedura guidata», in alto.");
    }

    /// <summary>What has to be found again if the app is closed. To be called whenever a step or an answer changes.</summary>
    private void KeepWizard()
    {
        if (_isWizardBegun) WizardStore.Save(_wizard.Memory);
    }

    private async void BtnWizard_Click(object sender, RoutedEventArgs e)
    {
        await _session.WaitForStepAsync();
        OpenWizard();
    }

    #endregion

    #region What is shown

    /// <summary>
    /// The step can change by itself, following what the printer does. To be called before anything is shown: the preview depends
    /// on it.
    /// </summary>
    private void TurnWizardPage()
    {
        if (!_isWizardOpen) return;

        const int mostTurns = 8; // One can lead to another: a job has ended, and in the meantime something has been lost
        for (int i = 0; i < mostTurns; i++)
        {
            WizardStep before = _wizard.Step;
            _wizard.Show(FindWizardState());
            if (_wizard.Step == before) break;
        }
        if (_wizard.Step != _seenStep) ArriveAt(_wizard.Step);

        // What is left half way can be another drawing than the one chosen
        bool isAboutHalfDone = _wizard.IsResuming || _wizard.Step is WizardStep.LeftHalfway or WizardStep.Stopped;
        if (ActiveRun == null)
        {
            if (isAboutHalfDone && Interrupted is PaperDrawing half) ShowOnPreview(half);
            else if (_shownDrawing != Drawing) ShowPlan();
        }

        if (_wizard.Step != WizardStep.WatchSimulation) return;
        if (_isPreparing || _isLoading || Drawing.IsEmpty)
        {
            _isSimulationDue = true;
        }
        else if (_isSimulationDue)
        {
            _isSimulationDue = false;
            PlaySimulation(from: 0);
        }
    }

    private void ArriveAt(WizardStep step)
    {
        _seenStep = step;
        StopSimulation();
        ShownPreview.CancelMove();
        _isSimulationDue = step == WizardStep.WatchSimulation;
        if (step is WizardStep.LeftHalfway or WizardStep.Stopped) _nextTouchPoint = TouchPoint.Anywhere; // Only the height can be lost
        if (step is not (WizardStep.LowerNear or WizardStep.LowerTouch)) _descent = 0;
        if (_wizard.IsPrinterTried) RememberPrinter();
        KeepWizard();
    }

    /// <summary>Its axes do not lower the pen: the checks of the first time are no longer needed.</summary>
    private void RememberPrinter()
    {
        if (_session.Address is not PrinterAddress address || address.Host == _knownPrinter) return;

        _knownPrinter = address.Host;
        SavePreferences();
    }

    private void UpdateWizard()
    {
        if (!_isWizardOpen) return;

        WizardState state = FindWizardState();
        Wizard.Show(CreateWizardView(_wizard.Show(state), state));
    }

    /// <summary>The last job started from here. Until the printer answers it is the one that was in progress the last time.</summary>
    private PlotRun? LastRun => _session.Run ?? _sheet.Find(paper => paper.Run is { IsActive: true })?.Run;

    private WizardState FindWizardState()
    {
        PlotRun? run = LastRun;
        PaperDrawing? half = Interrupted;
        (double roomX, double roomY) = DrawingLayout.FindRoom(Drawing.Width, Drawing.Height, _settings);
        return new WizardState
        {
            HasDrawing = !Drawing.IsEmpty,
            IsPreparing = _isLoading || _isPreparing,
            IsText = _source is WrittenText,
            HasWindowsLetters = _text.Font != null,
            Align = _text.Align,
            RowCount = _text.Content.Split('\n').Count(row => !string.IsNullOrWhiteSpace(row)),
            LettersHeight = _source is WrittenText && !Drawing.IsEmpty ? DescribeLetters() : "",
            IsImage = _source is ImageFile,
            HasShapes = _source is { HasShapes: true },
            DrawingName = _source?.Path is string path && Sample.Find(path) is Sample sample ? sample.Name : _source?.Name ?? "",
            DrawingSummary = _drawingSummary,
            Duration = DescribeDuration(TimeSpan.FromSeconds(_plan?.Seconds ?? 0)),
            DrawingProblem = FindPlanProblem(),
            ReachProblem = DrawingLayout.FindReachProblem(Drawing, _settings, _session.Status.Limits),
            DrawingWarning = _drawingWarning ?? "",
            Tip = _options.Tip,
            Style = _options.Style,
            Detail = FindDetail(),
            Fill = _options.Fill,

            Pens = Pens,
            ChosenPen = ChosenPen?.Name,
            NextPen = FindNextPen()?.Name,
            MountedPen = _mountedPen,
            IsSheetComplete = IsSheetComplete,

            Papers = PaperFormats.Select(DescribeFormat).ToList(),
            Paper = FindPaper(),
            IsTray = IsTray,
            CanBeTurned = _settings.PaperWidth != _settings.PaperHeight,
            IsTall = IsPaperUpright,
            PaperText = DescribePaper(),
            CanBeMoved = !Drawing.IsEmpty && !HasColorsOnSheet && Math.Max(roomX, roomY) > 0.05,
            CopyCount = _options.CopyCount,
            CopiesInSheet = CountCopies(),
            IsSeries = IsSeries,
            SheetNumber = SheetIndex + 1,
            SheetCount = SheetCount,
            NextTexts = DescribeSheet(SheetIndex + 1),
            Samples = Sample.All,
            HalfDone = half?.Run!.ResumeFrom is PlotPosition stop
                ? $"{half.Name}: riprende dal tratto {stop.Stroke + 1} di {half.Drawing.Strokes.Count}"
                : null,

            Address = _addressProblem == null ? _session.Address?.ToString() : null,
            Status = _session.Status,
            Mode = _session.Mode,
            IsModeAccepted = _session.IsUnknownModeAccepted,
            ConfigurationProblem = _session.ConfigurationProblem,
            HasContact = _session.Contact != null,
            IsAsleep = _session.IsAsleep,
            IsPenStillUp = _session.IsPenStillUp,
            ContactDoubt = _session.HasOnlySlept ? null : _session.ContactDoubt,
            TouchPoint = UsedTouchPoint,
            MustMatchSheet = HasToMatchSheet,
            CanTouchCenter = IsPaperInCenter,
            IsHolderElastic = _isHolderElastic,
            Report = _report,

            JobKind = run?.Job.Kind,
            JobState = run?.State,
            JobProblem = run?.Problem ?? "",
            IsJobEndUnknown = run is null or { IsEndUnknown: true },
            Warnings = FindWizardWarnings(half),
            Activity = _session.IsStepping ? null : _session.Activity
        };
    }

    /// <summary>What is wrong with the drawing chosen, wherever the pen can go.</summary>
    private string? FindPlanProblem()
    {
        if (_settingsProblem != null) return _settingsProblem;
        if (!Drawing.IsEmpty) return DrawingLayout.FindSizeProblem(Drawing, _settings, _options.CopyCount);

        return _source is null or WrittenText ? null : $"Non c'è niente da disegnare. {_source.GetEmptyAdvice(_options)}";
    }

    private string DescribeLetters()
    {
        (double height, bool isSmall) = MeasureLetters();
        return isSmall
            ? $"Le lettere sono alte {height:0.#} mm, poche per questa punta: accorcia le righe, o vai a capo più spesso."
            : $"Le lettere sono alte {height:0} mm.";
    }

    private IReadOnlyList<string> FindWizardWarnings(PaperDrawing? half)
    {
        if (_wizard.Step != WizardStep.LastLook || _isPreparing || _source == null) return Array.Empty<string>();
        if (!_wizard.IsResuming) return FindWarnings(PrepareForPaper());

        return half is { Run.ResumeFrom: PlotPosition stop } ? FindWarnings(half with { From = stop }) : Array.Empty<string>();
    }

    private WizardOption FindDetail()
    {
        int usual = _options.For(_options.Tip).Threshold;
        return _options.Threshold > (usual + FewDetails) / 2.0 ? WizardOption.FewDetails
            : _options.Threshold < (usual + ManyDetails) / 2.0 ? WizardOption.ManyDetails
            : WizardOption.UsualDetails;
    }

    private int FindPaper()
    {
        int known = _isPaperTyped ? -1 : Array.FindIndex(PaperFormats, IsPaperFormat);
        return known >= 0 ? known : Array.IndexOf(PaperFormats, CustomFormat);
    }

    private static PaperName DescribeFormat(PaperFormat format) => format switch
    {
        { IsTray: true } => new PaperName("Vassoio", $"{format.Columns * format.Rows} biglietti"),
        _ when format == CustomFormat => new PaperName("Altra misura", "La scrivi tu"),
        _ => new PaperName(format.Name, $"{format.LongSide:0} × {format.ShortSide:0} mm")
    };

    private string DescribePaper()
    {
        string size = $"{FormatNumber(_settings.PaperWidth)} × {FormatNumber(_settings.PaperHeight)} mm";
        PaperFormat? format = Array.Find(PaperFormats, IsPaperFormat);
        return format == null || format == PaperFormats[0] ? $"Un foglio di {size}" : $"{format.Name}, {size}";
    }

    /// <summary>How many there would be with the sheet full of them, as large as they are now.</summary>
    private int CountCopies()
    {
        if (Drawing.IsEmpty) return 1;

        (double width, double height) = DrawingLayout.FindCopySize(Drawing, _options, _settings);
        (int columns, int rows) = DrawingLayout.FindCopies(width, height, _options.Gap, _settings, _options.IsInParts);
        return columns * rows;
    }

    private WizardView CreateWizardView(WizardPage page, WizardState state)
    {
        PrinterStateInfo status = _session.Status;
        bool isBusy = status.Link == PrinterLink.Ready && status.IsBusy;
        PlotJobKind? kind = isBusy ? PlotJob.FindKind(status.Filename) : null;
        (string Title, string Details, double? Progress) job = DescribeWizardJob(isBusy);

        // The file is still being sent: it can be given up
        if (_session.IsStarting) page = page with { SecondText = "Annulla" };
        return new WizardView(page)
        {
            Path = _wizard.FindPath(state),
            CanReturnTo = step => _wizard.CanReturnTo(step, state),
            CanGoBack = _wizard.CanGoBack(state),
            CanBeginAgain = _wizard.CanBeginAgain(state),
            News = page.IsObstacle ? null : _wizard.News,
            Facts = FindFacts(),

            Bed = new Size(_settings.BedWidth, _settings.BedHeight),
            Sheet = new Size(_settings.PaperWidth, _settings.PaperHeight),
            HasPen = _wizard.HasPen,
            PenColor = FindPenColor(),
            Sketch = FindSketch(),

            Text = _text.Content,
            Fonts = _windowsFonts,
            Font = _text.Font,
            PaperWidth = TxtPaperW.Text,
            PaperHeight = TxtPaperH.Text,
            SizePercent = _options.SizePercent,
            RealSize = _source is VectorFile ? ChkRealSize.Content as string : null,
            IsRealSize = _options.IsRealSize,
            Position = DescribePosition(),
            IsCentered = ShownShift.DistanceTo(default) <= 0.01,

            Address = TxtAddress.Text,
            AddressProblem = _addressProblem,
            IsSearching = _search != null,
            Found = FoundPanel.ItemsSource as IReadOnlyList<FoundPrinter> ?? Array.Empty<FoundPrinter>(),
            Findings = _report?.Findings ?? Array.Empty<Finding>(),
            MoveProblem = BusyProblem ?? _session.MoveProblem,
            Height = DescribeHeight(),

            JobTitle = job.Title,
            JobDetails = job.Details,
            JobProgress = job.Progress ?? 0,
            IsPaused = status.State == "paused",
            CanPause = isBusy && BusyProblem == null,
            CanStop = isBusy && !_isCancelling,
            HasPressure = kind == PlotJobKind.Drawing,
            PressureProblem = BusyProblem ?? _session.AdjustProblem,
            Speed = $"Velocità {status.SpeedPercent:0}%",
            HasSpeed = kind is PlotJobKind.Drawing or PlotJobKind.DryRun,
            SlowerProblem = BusyProblem ?? _session.FindSpeedProblem(isFaster: false),
            FasterProblem = BusyProblem ?? _session.FindSpeedProblem(isFaster: true)
        };
    }

    private (string Title, string Details, double? Progress) DescribeWizardJob(bool isBusy)
    {
        if (isBusy) return DescribeJob(_session.Status, ActiveRun);
        if (ActiveRun is PlotRun run) return DescribeLostJob(run);
        return ("Collegamento alla stampante…", "Fra un momento si vede a che punto è.", LastRun?.Progress);
    }

    /// <summary>What the program knows, always in sight: it is what decides which steps are needed.</summary>
    private WizardFact[] FindFacts()
    {
        const string unknown = "–";
        PrinterStateInfo status = _session.Status;
        bool isReady = status.Link == PrinterLink.Ready;
        bool isProtected = _session.Mode == PrinterHardwareMode.PenPlotter;
        string protection = _session.Mode switch
        {
            null => unknown,
            PrinterHardwareMode.PenPlotter => "Attiva",
            PrinterHardwareMode.PenPlotterOutdated => "Da aggiornare",
            PrinterHardwareMode.Unknown when _session.IsUnknownModeAccepted => "Personalizzata",
            _ => "Da mettere"
        };
        string axes = status.IsHomed ? "Azzerati" : _session.IsAsleep ? "Motori spenti" : "Da azzerare";
        string height = _session.Contact is PenContact contact ? $"Presa alle {contact.RegisteredAt:HH:mm}" : "Da registrare";
        return new WizardFact[]
        {
            new("Stampante", DescribeLink().Text, isReady),
            new("Protezione", isReady ? protection : unknown, isReady && isProtected),
            new("Assi", isReady ? axes : unknown, isReady && status.IsHomed),
            new("Altezza", isReady ? height : unknown, isReady && _session.Contact != null)
        };
    }

    /// <summary>The one of the lines to draw now, or of those that come next while the pen is being changed.</summary>
    private Color? FindPenColor()
    {
        PenColor? pen = _wizard.Step is WizardStep.ParkForPen or WizardStep.SwapPen ? FindNextPen() : ChosenPen;
        return pen is { IsWhite: false, Rgb: int rgb } ? Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;
    }

    /// <summary>What has just been drawn or, before that, what is on the preview.</summary>
    private WizardSketch? FindSketch()
    {
        PaperDrawing? done = _wizard.Step >= WizardStep.Finished ? LastDrawing : null;
        PlotDrawing drawing = done?.Drawing ?? _shownDrawing;
        PlotterSettings settings = done?.Settings ?? _shownSettings;
        if (drawing.IsEmpty) return null;

        var sheet = new Rect(settings.PaperCorner.X, settings.PaperCorner.Y, settings.PaperWidth, settings.PaperHeight);
        return new WizardSketch(drawing, sheet, _options.TipWidth, HasColors: done == null ? ChosenPen != null : done.Pen != null);
    }

    /// <summary>Until the height of the paper is registered the numbers of the printer mean nothing: how much it has moved does.</summary>
    private string DescribeHeight() => FindHeightAbovePaper() switch
    {
        null when _descent > 0.05 => $"Finora è scesa di {_descent:0.0} mm.",
        null when _descent < -0.05 => $"Finora è salita di {-_descent:0.0} mm.",
        null => "Si muove di quanto è scritto, ogni volta che premi. Funzionano anche le frecce ↑ e ↓.",
        > 0.02 and double above => $"La punta è a {above:0.0#} mm dall'altezza registrata.",
        < -0.02 and double below => $"La punta è {-below:0.0#} mm sotto l'altezza registrata.",
        _ => "La punta è all'altezza registrata."
    };

    #endregion

    #region What the user asks

    async Task IWizardHost.GoOnAsync()
    {
        HideMessage();
        await ObeyAsync(_wizard.Press(FindWizardState()));
    }

    async Task IWizardHost.GiveOtherAnswerAsync()
    {
        if (_session.IsStarting)
        {
            await StopJobAsync();
            return;
        }
        HideMessage();
        await ObeyAsync(_wizard.PressSecond(FindWizardState()));
    }

    void IWizardHost.GoBack() => Turn(state => _wizard.GoBack(state));

    void IWizardHost.ReturnTo(WizardStep step) => Turn(state => _wizard.ReturnTo(step, state));

    void IWizardHost.RestartWizard() => Turn(state =>
    {
        if (_wizard.CanBeginAgain(state)) BeginWizard(memory: null);
    });

    void IWizardHost.LeaveWizard() => LeaveWizard();

    private void Turn(Action<WizardState> change)
    {
        HideMessage();
        change(FindWizardState());
        KeepWizard();
        UpdateUi();
    }

    /// <summary>Does what the procedure asks, and tells it how it has gone.</summary>
    private async Task ObeyAsync(WizardCommand command)
    {
        KeepWizard();
        UpdateUi(); // The page has changed, or from now on it waits
        switch (command)
        {
            case WizardCommand.None:
                return;
            case WizardCommand.Leave:
                LeaveWizard();
                return;
            case WizardCommand.Replay:
                PlaySimulation(from: 0);
                return;
        }

        bool isDone = false;
        try
        {
            isDone = await DoAsync(command);
        }
        finally
        {
            _wizard.Finish(command, isDone, FindWizardState());
            KeepWizard();
            UpdateUi();
        }
    }

    private async Task<bool> DoAsync(WizardCommand command)
    {
        switch (command)
        {
            case WizardCommand.CheckPrinter:
                return await ReadPrinterAsync();
            case WizardCommand.PreparePlotter:
                return await RunAsync(() => _session.SwitchModeAsync(PrinterHardwareMode.PenPlotter));
            case WizardCommand.RestorePrinting:
                return await RunAsync(() => _session.SwitchModeAsync(PrinterHardwareMode.ThreeDPrinting));
            case WizardCommand.AcceptMode:
                _session.AcceptUnknownMode();
                return true;
            case WizardCommand.RestartKlipper:
                return await RunAsync(_session.RestartKlipperAsync);
            case WizardCommand.HomeAxes:
                if (!await HomeAsync()) return false;
                HideMessage(); // The next page asks how it has gone: nobody has to suggest the answer
                return true;
            case WizardCommand.WakeMotors:
                return await WakeAsync();
            case WizardCommand.GoAbovePoint:
                return await MoveAboveAsync();
            case WizardCommand.PressMore:
                return await JogAsync(0, 0, -HolderFlexion);
            case WizardCommand.RegisterContact:
                return await RegisterContactAsync(isTouching: true);
            case WizardCommand.ConfirmContact:
                _session.ConfirmContact();
                return true;
            case WizardCommand.TryPen:
                return await TryPenAsync(isAsked: true);
            case WizardCommand.PressHarder:
                return await TryPenAgainAsync(-TrialCorrection, "più");
            case WizardCommand.PressLess:
                return await TryPenAgainAsync(TrialCorrection, "meno");
            case WizardCommand.RunOutline:
                return await StartAsync(PlotJobKind.Outline, isAsked: true);
            case WizardCommand.RunDryRun:
                return await StartAsync(PlotJobKind.DryRun, isAsked: true);
            case WizardCommand.Draw:
                return await StartAsync(PlotJobKind.Drawing, isAsked: true);
            case WizardCommand.ResumeDrawing:
                return await ResumeDrawingAsync(isAsked: true);
            case WizardCommand.ParkForPen:
                return _session.ParkProblem != null || await ParkAsync(); // Otherwise the pen is changed where it is
            case WizardCommand.UseNextPen:
                return await UseNextPenAsync();
            case WizardCommand.UseNextSheet:
                ShowSheet(SheetIndex == SheetCount - 1 ? 0 : SheetIndex + 1);
                return true;
            case WizardCommand.ClearSheet:
                UseNewSheet();
                if (SheetIndex > 0) ShowSheet(0);
                return true;
            case WizardCommand.CompleteDrawing:
                if (Interrupted is { Run: PlotRun run }) CompleteDrawing(run);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Corrects the height of the pen and draws another line, beside the one of before.</summary>
    private async Task<bool> TryPenAgainAsync(double correction, string how)
    {
        if (!await AdjustPressureAsync(correction) || !await TryPenAsync(isAsked: true)) return false;

        ShowMessage(MessageKind.Info, $"Ho premuto un po' di {how}: guarda la lineetta nuova, a destra di quella di prima.", isLasting: true);
        return true;
    }

    /// <summary>The pen for the lines that are missing has been mounted.</summary>
    private async Task<bool> UseNextPenAsync()
    {
        if (FindNextPen() is not PenColor pen) return true;

        (string? mounted, int? color) = (_mountedPen, _options.Color);
        _isPreparingJob = true;
        try
        {
            _mountedPen = pen.Name;
            ChooseColor(pen.Rgb);
            await _preparation; // The tip may have to go where the new lines begin
            if (await RunAsync(() => _session.ChangePenAsync(_settings, FindTouchTarget())))
            {
                SavePreferences();
                KeepSheet();
                return true;
            }
            _mountedPen = mounted;
            ChooseColor(color);
            return false;
        }
        finally
        {
            _isPreparingJob = false;
        }
    }

    #endregion

    #region Answers

    async Task IWizardHost.ChooseAsync(WizardChoice choice)
    {
        if (_wizard.Choose(choice.Option, FindWizardState()) is WizardCommand command)
        {
            HideMessage();
            await ObeyAsync(command);
            return;
        }

        if (choice.Option != WizardOption.KeepDrawing) HideMessage();
        await ChooseForDrawingAsync(choice);
        SavePreferences();
        UpdateUi();
    }

    /// <summary>What does not concern the procedure, but the drawing, its sheet or the pen.</summary>
    private async Task ChooseForDrawingAsync(WizardChoice choice)
    {
        switch (choice.Option)
        {
            case WizardOption.OpenFile:
                await OpenFileAsync();
                break;
            case WizardOption.WriteText:
                if (_source is not WrittenText) UseText();
                _wizard.TakeDrawing(isText: true);
                break;
            case WizardOption.Sample:
                if (await LoadFileAsync(Sample.All[choice.Index].Path) == null) TakeDrawing();
                break;

            case WizardOption.PenLetters:
                WriteAgain(_text with { Font = null });
                break;
            case WizardOption.WindowsLetters when _text.Font == null:
                WriteAgain(_text with { Font = FindUsualFont() });
                break;
            case WizardOption.SingleText or WizardOption.ManyTexts:
                WriteAgain(_text with { IsSeries = choice.Option == WizardOption.ManyTexts, Sheet = 0 });
                break;
            case WizardOption.RowsLeft or WizardOption.RowsCenter or WizardOption.RowsRight:
                WriteAgain(_text with
                {
                    Align = choice.Option switch
                    {
                        WizardOption.RowsLeft => TextAlign.Left,
                        WizardOption.RowsRight => TextAlign.Right,
                        _ => TextAlign.Center
                    }
                });
                break;

            case WizardOption.OnePen:
                ChooseColor(null);
                break;
            case WizardOption.PenForEachColor when ChosenPen == null:
                ChooseColor((NeededPens.FirstOrDefault() ?? Pens[0]).Rgb);
                break;
            case WizardOption.Marker or WizardOption.Fine or WizardOption.Detailed:
                ChooseTip(choice.Option switch
                {
                    WizardOption.Marker => PenTip.Marker,
                    WizardOption.Fine => PenTip.Fine,
                    _ => PenTip.Detailed
                });
                break;
            case WizardOption.Edges or WizardOption.Hatching or WizardOption.Waves:
                UseOptions(_options with
                {
                    Style = choice.Option switch
                    {
                        WizardOption.Edges => ImageStyle.Edges,
                        WizardOption.Hatching => ImageStyle.Hatching,
                        _ => ImageStyle.Waves
                    }
                });
                break;
            case WizardOption.FewDetails or WizardOption.UsualDetails or WizardOption.ManyDetails:
                ChooseDetail(choice.Option);
                break;
            case WizardOption.FillNone or WizardOption.FillHatching or WizardOption.FillSolid:
                UseOptions(_options with
                {
                    Fill = choice.Option switch
                    {
                        WizardOption.FillNone => FillStyle.None,
                        WizardOption.FillHatching => FillStyle.Hatching,
                        _ => FillStyle.Solid
                    }
                });
                break;

            case WizardOption.Paper:
                ChoosePaper(PaperFormats[choice.Index]);
                break;
            case WizardOption.Wide when IsPaperUpright:
            case WizardOption.Tall when !IsPaperUpright:
                TurnPaper();
                break;
            case WizardOption.OneCopy when _options.CopyCount > 1:
                UseSingleCopy();
                break;
            case WizardOption.FullSheet when _options.CopyCount == 1:
                _singleCopy = (_options.SizePercent, _options.Shift);
                await FillSheetAsync();
                break;

            case WizardOption.Center:
                ChooseTouchPoint(TouchPoint.PaperCenter);
                break;
            case WizardOption.Corner:
                ChooseTouchPoint(TouchPoint.PaperCorner);
                break;
            case WizardOption.Anywhere:
                ChooseTouchPoint(TouchPoint.Anywhere);
                break;
            case WizardOption.ElasticHolder or WizardOption.RigidHolder:
                _isHolderElastic = choice.Option == WizardOption.ElasticHolder;
                break;
        }
    }

    /// <summary>To begin with: the others are in the list below.</summary>
    private string? FindUsualFont() =>
        new[] { "Segoe Print", "Georgia", "Arial" }.FirstOrDefault(_windowsFonts.Contains) ?? _windowsFonts.FirstOrDefault();

    /// <summary>A file has taken the place of the drawing of before.</summary>
    private void TakeDrawing()
    {
        _singleCopy = null;
        if (!_isWizardOpen) return;

        _wizard.TakeDrawing(isText: false);
        KeepWizard();
        UpdateUi();
    }

    private void ChooseDetail(WizardOption detail)
    {
        DrawingOptions usual = _options.For(_options.Tip);
        UseOptions(detail switch
        {
            WizardOption.FewDetails => usual with { Threshold = FewDetails, MinStroke = usual.MinStroke * 1.5 },
            WizardOption.ManyDetails => usual with { Threshold = ManyDetails, MinStroke = Math.Max(1, usual.MinStroke / 2) },
            _ => usual
        });
    }

    private void ChoosePaper(PaperFormat format)
    {
        _isPaperTyped = format == CustomFormat;
        if (!_isPaperTyped)
        {
            UsePaper(format);
            return;
        }
        LeaveTray();
        SetPaper(TxtPaperW.Text, TxtPaperH.Text);
    }

    private void UseSingleCopy()
    {
        // Without having seen it alone, it stays about as large as it is now
        (double width, double height) = DrawingLayout.FindCopySize(Drawing, _options, _settings);
        double margins = 2 * _settings.SafetyMargin;
        double growth = Math.Min((_settings.PaperWidth - margins) / width, (_settings.PaperHeight - margins) / height);
        int percent = _options.IsRealSize || !double.IsFinite(growth) ? _options.SizePercent : (int)Math.Clamp(100 / growth, 10, 100);

        (int size, Point2D shift) = _singleCopy ?? (percent, default);
        _singleCopy = null;
        _options = _options with { Columns = 1, Rows = 1 };
        ChangeControls(ShowCopies);
        UseOptions(_options with { SizePercent = size, Shift = shift });
    }

    #endregion

    #region Tools

    void IWizardHost.ChangeText(string text) => TxtText.Text = text;

    void IWizardHost.ChangeFont(string font)
    {
        if (font != _text.Font) WriteAgain(_text with { Font = font });
    }

    void IWizardHost.ChangePaper(string width, string height) => SetPaper(width, height);

    void IWizardHost.ChangeSize(double percent) => SliderSize.Value = percent;

    void IWizardHost.ChangeRealSize(bool isRealSize) => UseRealSize(isRealSize);

    void IWizardHost.Rotate() => RotateDrawing();

    void IWizardHost.Center() => MoveDrawing(default);

    Task IWizardHost.ConnectAsync(string address)
    {
        TxtAddress.Text = address;
        return RetryConnectionAsync();
    }

    Task IWizardHost.SearchAsync() => FindPrinterAsync();

    Task IWizardHost.UsePrinterAsync(FoundPrinter printer) => UsePrinterAsync(printer);

    void IWizardHost.CopyReport() => CopyReport();

    async Task IWizardHost.MoveAsync(double dx, double dy, double dz)
    {
        if (!await JogAsync(dx, dy, dz)) return;

        _descent -= dz;
        UpdateUi();
    }

    Task IWizardHost.ChangePressureAsync(bool isHarder) => AdjustPressureAsync(isHarder ? -PressureStep : PressureStep);

    Task IWizardHost.ChangeSpeedAsync(bool isFaster) => RunAsync(() => _session.ChangeSpeedAsync(isFaster));

    Task IWizardHost.PauseAsync() => TogglePauseAsync();

    Task IWizardHost.StopAsync() => StopJobAsync();

    void IWizardHost.RunMessageAction() => _messageAction?.Invoke();

    #endregion
}
