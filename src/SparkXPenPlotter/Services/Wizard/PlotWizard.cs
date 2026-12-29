using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>
/// The guided procedure, from the choice of the drawing to the sheet taken off the bed. It decides which step comes next and,
/// when the printer loses something in the meantime, which ones have to be made again: it looks at what the printer says, not at
/// what the user has pressed. It moves nothing by itself: each command goes through the session, which has the last word.
/// </summary>
public sealed partial class PlotWizard
{
    /// <summary>What a step needs to make sense. Each one also needs those before it.</summary>
    private enum Need
    {
        Nothing,
        Drawing,
        Printer,    // It answers, and it is doing nothing
        Protection, // Its Home Z does not touch the bed
        Axes,       // Its motors are on, and it knows where the nozzle is
        Contact     // It knows the height of the paper: the motors are turned on again when something starts
    }

    private static readonly WizardStep[] Order = Enum.GetValues<WizardStep>();

    private readonly HashSet<WizardStep> _passed = new();
    private readonly HashSet<WizardStep> _seen = new(); // Only for the list: some are passed without being shown
    private readonly List<WizardStep> _history = new(); // Where the user comes from, the last step at the end
    private readonly Dictionary<WizardStep, WizardOption> _answers = new();

    private bool _isContactToRedo; // The pen is another one, or the user does not trust the height of before
    private bool _isHomeStopped;   // The printer has stopped at its first movements: perhaps the head was going down
    private WizardPage? _pageAtWork; // A command has been given from it, and its end is waited for

    public WizardStep Step { get; private set; }

    /// <summary>With this printer nothing has been tried yet: the procedure has all the checks.</summary>
    public bool IsFirstTime { get; private set; } = true;

    /// <summary>The drawing to make is one left half way.</summary>
    public bool IsResuming { get; private set; }

    /// <summary>Why the procedure has gone back by itself. Null when it has not.</summary>
    public string? News { get; private set; }

    /// <summary>The first movements without a pen have gone well: from now on this printer is known.</summary>
    public bool IsPrinterTried { get; private set; }

    /// <summary>As far as it is known here: the first time it is mounted only after the axes have been homed.</summary>
    public bool HasPen => IsPenMounted || !IsFirstTime;

    public WizardMemory Memory => new(
        Step, _passed.ToList(), new Dictionary<WizardStep, WizardOption>(_answers), IsFirstTime, IsResuming, _isContactToRedo,
        _isHomeStopped, DateTime.Now);

    #region Beginning

    public void Begin(bool isFirstTime)
    {
        _passed.Clear();
        _seen.Clear();
        _history.Clear();
        _answers.Clear();
        _isContactToRedo = false;
        _isHomeStopped = false;
        _pageAtWork = null;
        News = null;
        Step = WizardStep.Welcome;
        IsFirstTime = isFirstTime;
        IsResuming = false;
        IsPrinterTried = false;
    }

    /// <summary>Goes on from where it was when the program has been closed. What is no longer true is found out by itself.</summary>
    public void Restore(WizardMemory memory)
    {
        Begin(memory.IsFirstTime);
        foreach (WizardStep step in memory.Passed.Where(Enum.IsDefined)) _passed.Add(step);
        LookBack();
        foreach ((WizardStep step, WizardOption answer) in memory.Answers) _answers[step] = answer;
        if (Enum.IsDefined(memory.Step)) Step = memory.Step;
        IsResuming = memory.IsResuming;
        _isContactToRedo = memory.IsContactToRedo;
        _isHomeStopped = memory.IsHomeStopped;
    }

    #endregion

    #region Which step

    /// <summary>The printer is doing something, and the page only shows how far it has got.</summary>
    private bool IsWatching => Step is WizardStep.WatchOutline or WizardStep.WatchDryRun or WizardStep.WatchFirstLines or WizardStep.WatchDrawing;

    private bool IsPassed(WizardStep step) => _passed.Contains(step);

    private bool IsPenMounted => IsPassed(WizardStep.TakeCapOff);

    /// <summary>With this printer nobody knows yet whether homing the axes makes the head go down.</summary>
    private bool IsHomeToJudge => IsFirstTime && !IsPassed(WizardStep.JudgeHome);

    private WizardOption AnswerTo(WizardStep step, WizardOption usual) => _answers.GetValueOrDefault(step, usual);

    /// <summary>The printer does not know where the nozzle is, and has no height of the paper to find it again.</summary>
    private static bool IsLost(WizardState state) => !state.Status.IsHomed && !state.IsAsleep;

    /// <summary>The height of the paper has to be registered now, even if the printer has one.</summary>
    private bool NeedsContact(WizardState state) =>
        !state.HasContact || _isContactToRedo || state.IsPenWrong || (IsFirstTime && !IsPassed(WizardStep.RegisterContact));

    private bool IsWanted(WizardStep step, WizardState state)
    {
        bool isNew = !IsPassed(step);
        bool needsContact = NeedsContact(state);
        bool isPenDue = state.NextPen != null && !state.IsPenWrong && !state.IsSheetComplete; // The color chosen is already on the sheet
        return step switch
        {
            // Reached only on purpose
            WizardStep.Welcome or WizardStep.ChooseSample or WizardStep.StopHere or WizardStep.Stopped => false,

            WizardStep.LeftHalfway => isNew && state.HalfDone != null,

            // Of a drawing left half way everything has already been chosen
            >= WizardStep.ChooseDrawing and <= WizardStep.WatchSimulation when IsResuming => false,
            WizardStep.WriteText or WizardStep.ChooseLetters => state.IsText,
            WizardStep.ChooseSeries => state.IsText && (state.RowCount > 1 || state.IsSeries),
            WizardStep.AlignRows => state.IsText && state.RowCount > 1 && !state.IsSeries,
            WizardStep.ChoosePens => state.Pens.Count > 1,
            WizardStep.ChooseStyle or WizardStep.ChooseDetail => state.IsImage,
            WizardStep.ChooseFill => state.HasShapes,
            WizardStep.TurnPaper => state.CanBeTurned,
            WizardStep.PlaceDrawing => state.CanBeMoved,
            WizardStep.ChooseCopies => !state.IsTray && (state.CopyCount > 1 || state.CopiesInSheet > 1),

            WizardStep.MountHolder or WizardStep.MoveByHand or WizardStep.TakePenOff or WizardStep.TurnCameraOff
                or WizardStep.CheckPrinter or WizardStep.ReadReport or WizardStep.StayClose or WizardStep.JudgeHome => isNew && IsFirstTime,
            WizardStep.TurnOn => isNew && (IsFirstTime || !state.IsConnected),
            WizardStep.FreeBed => isNew && needsContact,
            WizardStep.PreparePlotter => !state.IsProtected,

            WizardStep.KeepPen => isNew && !needsContact && !IsResuming && !IsPassed(WizardStep.RegisterContact),
            WizardStep.HomeAxes => needsContact && (isNew || IsLost(state)),
            >= WizardStep.FixSheet and <= WizardStep.Finished when isPenDue => false, // First the other pen
            WizardStep.FixSheet => isNew,
            >= WizardStep.MakeRoom and <= WizardStep.TakeCapOff => needsContact && (!IsPenMounted || state.IsPenWrong),
            WizardStep.ChoosePoint => needsContact && !IsResuming, // Whoever only finishes a drawing has the pen of before
            WizardStep.AlignTip => needsContact && state.TouchPoint != TouchPoint.Anywhere,
            >= WizardStep.LowerFar and <= WizardStep.RegisterContact => needsContact,

            WizardStep.TryPen or WizardStep.JudgeTrial =>
                (needsContact || IsPassed(WizardStep.RegisterContact)) && !IsPassed(WizardStep.JudgeTrial),
            >= WizardStep.RunOutline and <= WizardStep.JudgeOutline => !IsResuming && !IsPassed(WizardStep.JudgeOutline),
            WizardStep.OfferDryRun => !IsResuming && isNew,
            WizardStep.WatchDryRun =>
                !IsResuming && isNew && AnswerTo(WizardStep.OfferDryRun, WizardOption.SkipDryRun) == WizardOption.DryRun,

            WizardStep.ParkForPen or WizardStep.SwapPen => isPenDue,
            WizardStep.SwapSheet => state.HasNextSheet,
            WizardStep.RestorePrinting => AnswerTo(WizardStep.WhatNext, WizardOption.Enough) == WizardOption.BackToPrinting,
            _ => true
        };
    }

    private WizardStep FindNext(WizardStep from, WizardState state) =>
        Order.SkipWhile(step => step != from).Skip(1).FirstOrDefault(step => IsWanted(step, state), WizardStep.Goodbye);

    private static Need FindNeed(WizardStep step) => step switch
    {
        <= WizardStep.WatchSimulation => Need.Nothing,
        <= WizardStep.TurnOn => Need.Nothing,
        WizardStep.TurnCameraOff or WizardStep.StopHere => Need.Nothing,
        WizardStep.FreeBed or WizardStep.CheckPrinter or WizardStep.ReadReport or WizardStep.PreparePlotter => Need.Printer,
        WizardStep.KeepPen => Need.Contact,
        WizardStep.StayClose or WizardStep.HomeAxes or WizardStep.JudgeHome => Need.Protection,
        WizardStep.MakeRoom => Need.Axes,
        >= WizardStep.FixSheet and <= WizardStep.TakeCapOff => Need.Protection, // Nothing moves
        >= WizardStep.ChoosePoint and <= WizardStep.RegisterContact => Need.Axes,
        WizardStep.WatchOutline or WizardStep.WatchDryRun or WizardStep.WatchFirstLines or WizardStep.WatchDrawing => Need.Nothing,
        WizardStep.JudgeOutline => Need.Nothing, // Only the user knows: at the end of a job the printer may have forgotten everything
        >= WizardStep.TryPen and <= WizardStep.LastLook => Need.Contact,
        WizardStep.ParkForPen or WizardStep.SwapPen => Need.Protection,
        WizardStep.RestorePrinting => Need.Printer,
        _ => Need.Nothing
    };

    /// <summary>The steps of this procedure as they are known now: those already made and those that are expected.</summary>
    public IReadOnlyList<WizardPlace> FindPath(WizardState state)
    {
        var path = new List<WizardPlace>();
        foreach (WizardStep step in Order)
        {
            bool isExpected = step > Step && IsWanted(step, state); // Also again
            if (step != Step && !isExpected && !_seen.Contains(step)) continue;

            WizardMark mark = step == Step ? WizardMark.Current : isExpected ? WizardMark.Next : WizardMark.Done;
            path.Add(new WizardPlace(step, GetName(step), mark));
        }
        return path;
    }

    #endregion

    #region Moving

    /// <summary>The step is made: the next one is the first that is needed after it.</summary>
    private void GoOn(WizardState state)
    {
        if (Step == WizardStep.HomeAxes) _isHomeStopped = false;
        _passed.Add(Step);
        _seen.Add(Step);
        if (!IsPassing(Step)) _history.Add(Step);
        News = null;
        Step = FindNext(Step, state);
        if (Step == WizardStep.Finished) _history.Clear(); // What is on the paper cannot be taken back
    }

    /// <summary>Another step, not the next one in order.</summary>
    private void GoTo(WizardStep step)
    {
        if (!IsPassing(Step)) _history.Add(Step);
        News = null;
        Step = step;
    }

    /// <summary>What has been chosen has a page of its own: the one where it has been chosen is made.</summary>
    private void Follow(WizardStep step)
    {
        _passed.Add(Step);
        _seen.Add(Step);
        GoTo(step);
    }

    /// <summary>The list begins again from what is known to have been made.</summary>
    private void LookBack()
    {
        _seen.Clear();
        _seen.UnionWith(_passed.Where(step => step != WizardStep.LeftHalfway)); // That one is often passed without a question
    }

    /// <summary>Something is no longer there: the procedure goes back to where it is made again, and says why.</summary>
    private void FallBack(WizardStep step, string? why)
    {
        Forget(step);
        _history.Clear(); // What was before needed what has been lost
        Step = step;
        News = why;
    }

    /// <summary>Steps nobody goes back to: they only last as long as something is going on.</summary>
    private static bool IsPassing(WizardStep step) => step is WizardStep.LeftHalfway or WizardStep.PreparePlotter or WizardStep.StopHere
        or WizardStep.PressMore or WizardStep.JudgeTrial or WizardStep.WatchOutline or WizardStep.WatchDryRun
        or WizardStep.WatchFirstLines or WizardStep.WatchDrawing or WizardStep.Stopped;

    /// <summary>A step has to be made again, with all those that depend on it. What is still true is not asked twice.</summary>
    private void Forget(WizardStep first)
    {
        void Remove(WizardStep from, WizardStep to) => _passed.RemoveWhere(step => step >= from && step <= to);

        Remove(first, first);
        switch (first)
        {
            case <= WizardStep.WatchSimulation:
                Remove(first, WizardStep.WatchSimulation);
                Remove(WizardStep.RunOutline, WizardStep.WatchDryRun); // The drawing may go somewhere else
                break;

            case <= WizardStep.PreparePlotter:
                break;

            case WizardStep.FixSheet: // The sheet is no longer where the pen has touched it
                _isContactToRedo = true;
                Remove(WizardStep.ChoosePoint, WizardStep.WatchDryRun);
                break;

            case <= WizardStep.JudgeHome:
                _isContactToRedo |= first != WizardStep.KeepPen;
                Remove(WizardStep.HomeAxes, WizardStep.HomeAxes);
                Remove(WizardStep.ChoosePoint, WizardStep.JudgeTrial);
                break;

            case <= WizardStep.TakeCapOff:
                _isContactToRedo = true;
                Remove(first, WizardStep.TakeCapOff);
                Remove(WizardStep.ChoosePoint, WizardStep.JudgeTrial);
                break;

            case <= WizardStep.RegisterContact:
                _isContactToRedo = true;
                Remove(first, WizardStep.JudgeTrial);
                break;

            case <= WizardStep.WatchDryRun:
                Remove(first, WizardStep.WatchDryRun);
                break;
        }
        Remove(WizardStep.LastLook, WizardStep.Goodbye);
    }

    public bool CanGoBack(WizardState state) => _pageAtWork == null && !state.IsJobActive && _history.Count > 0;

    /// <summary>Whether it can begin again from the first page: not while something is going on.</summary>
    public bool CanBeginAgain(WizardState state) => _pageAtWork == null && !state.IsJobActive && Step != WizardStep.Welcome;

    public void GoBack(WizardState state)
    {
        if (!CanGoBack(state)) return;

        WizardStep before = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        if (Step == WizardStep.PutPenAway) // Is the pen still there?
        {
            _passed.RemoveWhere(step => step is WizardStep.KeepPen or WizardStep.RegisterContact);
        }
        Forget(before);
        News = null;
        Step = before;
    }

    /// <summary>Whether the user can go directly to a step already made, by pressing its name.</summary>
    public bool CanReturnTo(WizardStep step, WizardState state) =>
        CanGoBack(state) && _history.Contains(step);

    public void ReturnTo(WizardStep step, WizardState state)
    {
        if (!CanReturnTo(step, state)) return;

        int place = _history.LastIndexOf(step);
        _history.RemoveRange(place, _history.Count - place);
        Forget(step);
        News = null;
        Step = step;
    }

    #endregion

    #region What happens by itself

    /// <summary>The page to show now.</summary>
    public WizardPage Show(WizardState state)
    {
        if (_pageAtWork != null) return DescribeWork(_pageAtWork, state);

        Settle(state);
        return DescribeObstacle(state) ?? Describe(state);
    }

    /// <summary>Follows what has happened on the printer since the last time: a job that has ended, or something that has been lost.</summary>
    private void Settle(WizardState state)
    {
        if (state.IsJobActive || IsWatching)
        {
            FollowJob(state);
            return;
        }

        if (Step == WizardStep.HomeAxes && IsHomeToJudge) AskWhyStopped(state);

        Need need = FindNeed(Step);
        if ((need < Need.Printer && Step != WizardStep.TurnOn) || !state.IsConnected) return; // The page says what is missing
        if (state.Status.IsBusy)
        {
            bool isPlaced = Step is > WizardStep.ChoosePoint and <= WizardStep.RegisterContact;
            if (isPlaced) FallBack(WizardStep.ChoosePoint, "Un altro lavoro ha spostato la testina: va riportata sopra il foglio.");
            return;
        }

        // What it was waiting for has happened, or it was already so: there is nothing to do any more
        if ((Step == WizardStep.TurnOn && !IsFirstTime) || (Step == WizardStep.PreparePlotter && state.IsProtected))
        {
            Step = FindNext(Step, state);
            return;
        }

        if (need >= Need.Protection)
        {
            if (state.Mode == null) return; // It is being read
            if (!state.IsProtected)
            {
                FallBack(WizardStep.PreparePlotter,
                    "La stampante non è più pronta per la penna: la sua Home Z toccherebbe il piatto. Va preparata di nuovo.");
                return;
            }
        }

        if (need >= Need.Axes && IsLost(state))
        {
            FallBack(WizardStep.HomeAxes,
                "La stampante non sa più dov'è la testina: ha spento i motori, o si è riavviata. Gli assi vanno azzerati di nuovo." +
                (IsPenMounted || IsResuming ? " La penna può restare montata: si alza soltanto." : ""));
        }
        else if (need == Need.Contact && !state.HasContact)
        {
            const string why = "La stampante non ricorda più l'altezza del foglio: va registrata di nuovo.";
            FallBack(Step == WizardStep.KeepPen ? WizardStep.HomeAxes : WizardStep.ChoosePoint, why); // The pen may be anywhere
        }
        else if (need == Need.Contact && !state.IsPreparing && (state.DrawingProblem ?? state.ReachProblem) is string problem && !IsResuming)
        {
            FallBack(!state.HasDrawing ? WizardStep.ChooseDrawing : FindPlacing(state), problem);
        }
    }

    /// <summary>
    /// Whoever has pressed the emergency stop may have done it because the head was going down: the same movement is not proposed
    /// again, once the printer is back, before asking it.
    /// </summary>
    private void AskWhyStopped(WizardState state)
    {
        if (state.Status.Link == PrinterLink.KlipperStopped) _isHomeStopped = true;
        if (!_isHomeStopped || !state.IsConnected) return;

        _seen.Add(Step);
        News = null;
        Step = WizardStep.JudgeHome;
    }

    /// <summary>Where the drawing is made to fit: moved, if there is room, or made smaller.</summary>
    private static WizardStep FindPlacing(WizardState state) => state.CanBeMoved ? WizardStep.PlaceDrawing : WizardStep.ChooseSize;

    private void FollowJob(WizardState state)
    {
        if (state.IsJobActive)
        {
            WizardStep watched = state.JobKind switch
            {
                PlotJobKind.Outline => WizardStep.WatchOutline,
                PlotJobKind.DryRun => WizardStep.WatchDryRun,
                _ => WizardStep.WatchDrawing
            };
            bool isWatched = Step == watched || (Step == WizardStep.WatchFirstLines && watched == WizardStep.WatchDrawing);
            if (!isWatched) GoTo(watched); // It had seemed not to begin, or it was in progress before the program was opened
            return;
        }

        switch (Step)
        {
            case WizardStep.WatchOutline when state.IsJobOver(PlotJobKind.Outline):
            case WizardStep.WatchDryRun when state.IsJobOver(PlotJobKind.DryRun):
                GoOn(state);
                break;

            // Without a job the program has been closed in the meantime: of these nothing is remembered
            case WizardStep.WatchOutline:
                FallBack(WizardStep.RunOutline, DescribeBreak(state, "Il giro si è interrotto."));
                break;

            case WizardStep.WatchDryRun:
                FallBack(WizardStep.OfferDryRun, DescribeBreak(state, "La prova si è interrotta."));
                break;

            case WizardStep.WatchFirstLines or WizardStep.WatchDrawing when state.IsJobOver(PlotJobKind.Drawing):
                CompleteDrawing();
                break;

            case WizardStep.WatchFirstLines or WizardStep.WatchDrawing:
                _history.Clear();
                _answers.Remove(WizardStep.Stopped);
                News = null;
                Step = WizardStep.Stopped;
                break;
        }
    }

    private static string? DescribeBreak(WizardState state, string what) =>
        state.JobState == null ? null : $"{what} {state.JobProblem}".TrimEnd();

    private void CompleteDrawing()
    {
        foreach (WizardStep step in new[] { WizardStep.LastLook, WizardStep.WatchFirstLines, WizardStep.WatchDrawing })
        {
            _passed.Add(step);
            _seen.Add(step);
        }
        _history.Clear();
        News = null;
        Step = WizardStep.Finished;
        IsFirstTime = false;
        IsResuming = false;
    }

    #endregion

    #region What the user does

    /// <summary>The user goes on.</summary>
    /// <returns>What has to be done before: <see cref="Finish"/> has to be called at its end.</returns>
    public WizardCommand Press(WizardState state)
    {
        WizardPage page = Show(state);
        if (page.NextProblem != null) return WizardCommand.None; // Also as long as something is being done
        if (page.NextCommand != WizardCommand.None) return Ask(page.NextCommand, page);

        return Answer(state);
    }

    /// <summary>The user gives the other answer.</summary>
    public WizardCommand PressSecond(WizardState state)
    {
        WizardPage page = Show(state);
        if (page.SecondText == "") return WizardCommand.None;
        if (page.SecondCommand != WizardCommand.None) return Ask(page.SecondCommand, page);

        if (page.IsObstacle)
        {
            FallBack(state.Status.IsHomed ? WizardStep.ChoosePoint : WizardStep.HomeAxes, "Registriamo di nuovo l'altezza del foglio.");
        }
        else if (Step == WizardStep.JudgeHome && _isHomeStopped)
        {
            _isHomeStopped = false;
            FallBack(WizardStep.StopHere, why: null);
        }
        else if (Step == WizardStep.JudgeHome)
        {
            GoTo(WizardStep.StopHere);
        }
        return WizardCommand.None;
    }

    /// <summary>Until it has ended, the page stays the same and waits.</summary>
    private WizardCommand Ask(WizardCommand command, WizardPage page)
    {
        if (command is not (WizardCommand.Leave or WizardCommand.Replay)) _pageAtWork = page;
        return command;
    }

    /// <summary>Goes on from a step that asks nothing to the printer, following what has been answered.</summary>
    private WizardCommand Answer(WizardState state)
    {
        switch (Step)
        {
            case WizardStep.LeftHalfway or WizardStep.Stopped
                when AnswerTo(Step, WizardOption.Resume) == WizardOption.Resume && state.HalfDone != null:
                IsResuming = true;
                _passed.Add(WizardStep.LeftHalfway);
                _passed.Remove(WizardStep.FixSheet);
                News = null;
                Step = FindNext(WizardStep.WatchSimulation, state);
                break;

            // A new sheet: the colors begin again from the first pen, and a series from its first texts
            case WizardStep.LeftHalfway or WizardStep.Stopped:
            case WizardStep.WhatNext when AnswerTo(Step, WizardOption.Enough) is WizardOption.AnotherCopy or WizardOption.NewDrawing:
                return Ask(WizardCommand.ClearSheet, Describe(state));

            case WizardStep.JudgeHome when _isHomeStopped: // It has not come to an end: once more
                _isHomeStopped = false;
                News = null;
                Step = WizardStep.HomeAxes;
                break;

            case WizardStep.JudgeHome:
                IsPrinterTried = true;
                GoOn(state);
                break;

            case WizardStep.StopHere:
                Forget(WizardStep.CheckPrinter);
                _passed.Remove(WizardStep.ReadReport);
                _passed.Remove(WizardStep.StayClose);
                _passed.Remove(WizardStep.HomeAxes);
                GoTo(WizardStep.CheckPrinter);
                break;

            case WizardStep.KeepPen:
                bool isSame = AnswerTo(Step, WizardOption.SamePen) == WizardOption.SamePen;
                _isContactToRedo = !isSame;
                if (isSame) _passed.Add(WizardStep.TakeCapOff);
                else _passed.Remove(WizardStep.TakeCapOff);
                GoOn(state);
                break;

            case WizardStep.WatchFirstLines:
                _passed.Add(Step);
                _seen.Add(Step);
                Step = WizardStep.WatchDrawing;
                break;

            case WizardStep.PutPenAway: // If the user changes his mind, the pen has to be mounted again
                GoOn(state);
                _isContactToRedo = true;
                _passed.Remove(WizardStep.TakeCapOff);
                break;

            default:
                GoOn(state);
                break;
        }
        return WizardCommand.None;
    }

    /// <summary>What was on the sheet has been forgotten: the same drawing again, or another one.</summary>
    private void BeginSheet(WizardState state)
    {
        bool isSameDrawing = AnswerTo(Step, WizardOption.OtherDrawing) is WizardOption.StartAgain or WizardOption.AnotherCopy or WizardOption.Resume;
        IsResuming = false;
        _passed.Add(WizardStep.LeftHalfway); // Not asked again
        _passed.Remove(WizardStep.FixSheet);
        _passed.RemoveWhere(step => step >= WizardStep.LastLook);
        _answers.Remove(WizardStep.WhatNext); // Who only presses «Prosegui» does not want to go on forever
        _history.Clear();
        News = null;
        if (isSameDrawing) Step = FindNext(WizardStep.WatchSimulation, state);
        else BeginAnother();
    }

    /// <summary>What has been done for the printer is still good. Of the pen it is asked again.</summary>
    private void BeginAnother()
    {
        _passed.RemoveWhere(step => step >= WizardStep.LastLook || step <= WizardStep.WatchSimulation);
        _passed.RemoveWhere(step => step is WizardStep.KeepPen or (>= WizardStep.FixSheet and <= WizardStep.TakeCapOff)
            or WizardStep.RegisterContact or (>= WizardStep.TryPen and <= WizardStep.WatchDryRun));
        LookBack();
        _passed.Add(WizardStep.LeftHalfway);
        _answers.Remove(WizardStep.KeepPen);
        _answers.Remove(WizardStep.OfferDryRun);
        _history.Clear();
        News = null;
        Step = WizardStep.ChooseDrawing;
    }

    /// <summary>Something has been chosen on the page.</summary>
    /// <returns>What has to be done now. Null when the choice does not concern the procedure, but the drawing or the printer.</returns>
    public WizardCommand? Choose(WizardOption option, WizardState state)
    {
        if (_pageAtWork != null) return WizardCommand.None;

        switch (option)
        {
            case WizardOption.FirstTime or WizardOption.Usual:
                IsFirstTime = option == WizardOption.FirstTime;
                return WizardCommand.None;

            case WizardOption.Resume or WizardOption.StartAgain or WizardOption.OtherDrawing or WizardOption.SamePen or WizardOption.OtherPen
                or WizardOption.SkipDryRun or WizardOption.DryRun
                or WizardOption.AnotherCopy or WizardOption.NewDrawing or WizardOption.BackToPrinting or WizardOption.Enough:
                _answers[Step] = option;
                return WizardCommand.None;

            case WizardOption.ItIsComplete:
                return Ask(WizardCommand.CompleteDrawing, Describe(state));

            case WizardOption.Samples:
                Follow(WizardStep.ChooseSample);
                return WizardCommand.None;

            case WizardOption.TooLight:
                return Ask(WizardCommand.PressHarder, Describe(state));

            case WizardOption.TooHeavy:
                return Ask(WizardCommand.PressLess, Describe(state));

            case WizardOption.NoInk:
                FallBack(WizardStep.ChoosePoint, "La punta non arrivava alla carta: riportala sul foglio, abbassala e registra di nuovo l'altezza.");
                return WizardCommand.None;

            case WizardOption.OffPlace:
                FallBack(WizardStep.ChoosePoint, "Fai toccare di nuovo alla punta un punto preciso del foglio.");
                return WizardCommand.None;

            case WizardOption.TooLarge:
                FallBack(FindPlacing(state), "Sposta o riduci il disegno: poi si rifà il giro in aria.");
                return WizardCommand.None;

            default:
                return null;
        }
    }

    /// <summary>Whether the drawing can still be another one: later the sheet and the pen are already where this one needs them.</summary>
    public bool CanTakeDrawing => _pageAtWork == null && Step <= WizardStep.WatchSimulation && Step != WizardStep.LeftHalfway;

    /// <summary>A drawing has been chosen, whatever it was before: it is seen on the page that asks for it.</summary>
    public void TakeDrawing(bool isText)
    {
        if (!CanTakeDrawing || Step == WizardStep.Welcome) return; // That page comes soon

        _history.RemoveAll(step => step >= WizardStep.ChooseDrawing);
        Forget(WizardStep.ChooseDrawing);
        News = null;
        Step = WizardStep.ChooseDrawing;
        if (isText) Follow(WizardStep.WriteText);
    }

    /// <summary>What had been asked has ended.</summary>
    /// <param name="isDone">When it has not been done the step stays the same: the window says why.</param>
    public void Finish(WizardCommand command, bool isDone, WizardState state)
    {
        _pageAtWork = null;
        if (!isDone) return;

        switch (command)
        {
            case WizardCommand.ConfirmContact when Step == WizardStep.KeepPen: // It was the same question
                Answer(state);
                break;

            // They have lifted the pen: what had been lowered is no longer near the paper
            case WizardCommand.WakeMotors when Step is > WizardStep.LowerFar and <= WizardStep.RegisterContact:
                FallBack(WizardStep.LowerFar, "Riaccendendo i motori la penna si è sollevata: abbassala di nuovo.");
                break;

            // Only now the step can be made
            case WizardCommand.RestartKlipper or WizardCommand.WakeMotors or WizardCommand.ConfirmContact:
                break;

            case WizardCommand.CheckPrinter when Step == WizardStep.ReadReport:
                break;

            case WizardCommand.PressHarder or WizardCommand.PressLess:
                break; // Another line has been drawn: it is looked at again

            case WizardCommand.RegisterContact:
                _isContactToRedo = false;
                GoOn(state);
                // The pen has been lifted: registering again without lowering it would give a height in the air
                _history.RemoveAll(step => step is > WizardStep.ChoosePoint and <= WizardStep.RegisterContact);
                break;

            case WizardCommand.UseNextPen:
                _seen.Add(Step);
                Forget(WizardStep.ChoosePoint);
                _isContactToRedo = false; // The one of the other pen is already lost
                _passed.Add(WizardStep.TakeCapOff);
                _passed.Add(WizardStep.FixSheet);
                _history.Clear();
                News = null;
                Step = FindNext(WizardStep.TakeCapOff, state);
                break;

            case WizardCommand.UseNextSheet:
                _seen.Add(Step);
                _passed.RemoveWhere(step => step >= WizardStep.LastLook);
                News = null;
                Step = WizardStep.LastLook;
                break;

            case WizardCommand.ClearSheet:
                BeginSheet(state);
                break;

            case WizardCommand.CompleteDrawing:
                CompleteDrawing();
                break;

            default:
                GoOn(state);
                break;
        }
    }

    #endregion
}
