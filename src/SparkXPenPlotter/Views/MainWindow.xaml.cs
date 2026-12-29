using System.ComponentModel;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using SparkXPenPlotter.Controls;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;
using SparkXPenPlotter.Themes;
using TouchPoint = SparkXPenPlotter.Models.TouchPoint;

namespace SparkXPenPlotter;

/// <summary>
/// The window shows what the session and the drawing say: whatever changes, <see cref="UpdateUi"/> updates all of it. The guided
/// procedure is another way to see the same things, one at a time.
/// In this file there is what the steps have in common: preview, bar at the bottom, messages and questions.
/// </summary>
public partial class MainWindow : Window
{
    private enum MessageKind { Info, Success, Warning, Error }

    private readonly string? _requestedFile; // The one the app has been opened with
    private readonly Preferences _saved = PreferencesStore.Load();
    private readonly PlotterSession _session = new();
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _messageTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Dictionary<FrameworkElement, object?> _usualToolTips = new();

    private bool _isUpdatingUi = true; // The controls raise their events also when it is the app that changes them
    private Guide _guide;
    private StepCard? _guidedCard;     // The last one the guide has brought the user to
    private StepCard? _cardOpenedByGuide;

    private PlotRun? _followedRun;
    private PlotRun? _announcedRun;
    private bool _hadContact;
    private bool _wasIdle;
    private int _seenCooledNozzles;
    private string? _seenRefusedPrint;

    private Action? _messageAction;
    private TaskCompletionSource<bool>? _question;
    private IInputElement? _focusBeforeQuestion;
    private bool _isClosingConfirmed;
    private bool _isAbandoned;

    public MainWindow(string? file = null)
    {
        _requestedFile = file;
        AppTheme.Apply(_saved.Theme);
        InitializeComponent();
        RestorePlacement(_saved.Window);
        ShowSavedChoices();
        _isUpdatingUi = false;

        _session.Changed += Session_Changed;
        _pollTimer.Tick += PollTimer_Tick;
        _fileTimer.Tick += FileTimer_Tick;
        _simulationTimer.Tick += SimulationTimer_Tick;
        _messageTimer.Tick += (_, _) => HideMessage();
        foreach (PlotPreview preview in new[] { Preview, Wizard.Preview })
        {
            preview.Dragged += Preview_Dragged;
            preview.Moved += Preview_Moved;
        }
        AppTheme.Changed += AppTheme_Changed;
        PrepareWizard();
        UpdateUi();
    }

    #region Beginning & End

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_saved.Contact is PenContact contact) _session.RestoreContact(contact);

        _fileTimer.Start();
        Task drawing = LoadFirstDrawingAsync();
        Task fonts = ReadFontsAsync();
        await _savedSheet; // What was on it is needed at once: by who looks at the printer, and by the guided procedure
        Task connection = ConnectAsync();
        if (_saved.StartsWithWizard) OpenWizard();
        await Task.WhenAll(connection, drawing, fonts);
    }

    /// <summary>Writes what has to be found again the next time. Also called when it is Windows that ends the app.</summary>
    public void KeepState()
    {
        SavePreferences();
        KeepProgress(isClosing: true);
        if (_isWizardOpen) KeepWizard(); // Otherwise it is on the disk as it was when it has been left
        DiskQueue.Finish();
    }

    /// <summary>The window has not managed to open and another one takes its place: it closes without writing anything.</summary>
    public void Abandon()
    {
        _isAbandoned = true;
        Close();
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isAbandoned) return;

        KeepState();
        if (_isClosingConfirmed) return;

        if (_session.IsChangingMode)
        {
            e.Cancel = true;
            ShowMessage(MessageKind.Warning, "La configurazione della stampante sta cambiando: attendi la fine prima di chiudere.");
            return;
        }

        PlotRun? run = ActiveRun;
        if (run == null && !_session.IsStarting) return;

        e.Cancel = true;
        bool isConfirmed = await ConfirmAsync(
            "Chiudere il programma?",
            run == null ? "Il lavoro non è ancora arrivato alla stampante: se chiudi adesso può non partire." :
            run.Job.Kind != PlotJobKind.Drawing ? "La stampante continua il lavoro da sola." :
            "La stampante continua il lavoro da sola. Quando riapri il programma lo ritrovi qui; se nel frattempo si interrompe, potrai riprenderlo.",
            "Chiudi");
        if (!isConfirmed) return;

        _isClosingConfirmed = true;
        Close();
    }

    private void SavePreferences() => PreferencesStore.Save(new Preferences
    {
        PrinterAddress = _session.Address?.ToString() ?? _saved.PrinterAddress,
        Settings = _settings,
        Options = _options,
        TouchPoint = _touchPoint,
        LastFile = _source == null ? _saved.LastFile : _source.Path,
        RecentFiles = _recentFiles.ToList(),
        Text = _text,
        Theme = AppTheme.Choice,
        StartsWithWizard = _startsWithWizard,
        KnownPrinter = _knownPrinter,
        IsHolderElastic = _isHolderElastic,
        Contact = _session.ContactToKeep,
        Window = RestoreBounds.IsEmpty
            ? _saved.Window
            : new WindowPlacement(RestoreBounds.Left, RestoreBounds.Top, RestoreBounds.Width, RestoreBounds.Height,
                WindowState == WindowState.Maximized)
    });

    /// <summary>Puts the window where it was, if that place still exists: a screen may have been disconnected.</summary>
    private void RestorePlacement(WindowPlacement? placement)
    {
        Rect desk = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, desk.Width);
        MinHeight = Math.Min(MinHeight, desk.Height);
        Width = Math.Min(Width, desk.Width);
        Height = Math.Min(Height, desk.Height);
        if (placement is not { Width: > 0, Height: > 0 }) return;

        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var titleBar = new Rect(placement.Left, placement.Top, placement.Width, 30);
        titleBar.Intersect(screens);
        if (titleBar.IsEmpty || titleBar.Width < 200 || titleBar.Height < 20) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = placement.Left;
        Top = placement.Top;
        Width = placement.Width;
        Height = placement.Height;
        if (placement.IsMaximized) WindowState = WindowState.Maximized;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        UpdateTitleBar();
    }

    private void AppTheme_Changed()
    {
        UpdateTitleBar();
        Preview.ChangeColors();
        Wizard.ChangeColors();
    }

    /// <summary>The title bar is dark when the window is. Older versions of Windows refuse it: it stays white.</summary>
    private void UpdateTitleBar()
    {
        const int darkModeAttribute = 20;
        int isDark = AppTheme.IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, darkModeAttribute, ref isDark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    #endregion

    #region Update

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        await _session.PollAsync();
        if (_pollTimer.Interval != _session.PollInterval) _pollTimer.Interval = _session.PollInterval;
    }

    private void Session_Changed()
    {
        if (_session.Motion != _usedMotion) UpdateDrawing(); // Another printer: the estimated time is different
        AnnounceNews();
        KeepProgress();
        UpdateUi();
    }

    private void UpdateUi() => ChangeControls(() =>
    {
        TurnWizardPage();
        _guide = FindNextStep();
        UpdateHeader();
        UpdateDrawingCard();
        UpdatePrinterCard();
        UpdatePenCard();
        UpdateDrawCard();
        UpdateSimulation();
        UpdatePreview();
        UpdateBottomBar();
        FollowGuide();
        UpdateWizard();
    });

    /// <summary>Changes the controls without being told of it by their events.</summary>
    private void ChangeControls(Action change)
    {
        bool wasUpdating = _isUpdatingUi;
        _isUpdatingUi = true;
        try
        {
            change();
        }
        finally
        {
            _isUpdatingUi = wasUpdating;
        }
    }

    private static void Show(UIElement element, bool isVisible) =>
        element.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A control that cannot be used says why in its tooltip.</summary>
    private void Enable(FrameworkElement element, string? problem)
    {
        element.IsEnabled = problem == null;
        Explain(element, problem);
    }

    /// <summary>The tooltip tells the problem, if any, in place of the usual text.</summary>
    private void Explain(FrameworkElement element, string? problem)
    {
        if (!_usualToolTips.TryGetValue(element, out object? usual))
        {
            usual = element.ToolTip;
            _usualToolTips.Add(element, usual);
        }
        element.ToolTip = problem ?? usual;
    }

    private static string DescribeDuration(TimeSpan duration)
    {
        int minutes = (int)Math.Round(duration.TotalMinutes);
        if (minutes < 1) return "meno di un minuto";
        return minutes < 60 ? $"circa {minutes} min" : $"circa {minutes / 60} h {minutes % 60:00} min";
    }

    /// <summary>The state of the printer in two words, with the brush of its light.</summary>
    private (string Text, string Brush) DescribeLink() => _session.Status.Link switch
    {
        _ when _session.Address == null => ("Non collegata", "MutedTextBrush"),
        PrinterLink.Connecting => ("Collegamento…", "AttentionBrush"),
        PrinterLink.Unreachable => ("Non raggiungibile", "BadBrush"),
        PrinterLink.KlipperStopped => ("Klipper fermo", "BadBrush"),
        PrinterLink.KlipperStarting => ("In avvio…", "AttentionBrush"),
        _ when _session.Status.State == "printing" => ("Al lavoro", "AccentBrush"),
        _ when _session.Status.State == "paused" => ("In pausa", "AttentionBrush"),
        _ => ("Pronta", "GoodBrush")
    };

    private void UpdateHeader()
    {
        (string text, string brush) = DescribeLink();
        TxtStatus.Text = text;
        StatusDot.SetResourceReference(Ellipse.FillProperty, brush);

        Show(ModeBadge, _session.Mode != null);
        (TxtMode.Text, string modeBrush) = _session.Mode switch
        {
            PrinterHardwareMode.PenPlotter => ("Plotter", "PlotterModeBrush"),
            PrinterHardwareMode.PenPlotterOutdated => ("Plotter · da aggiornare", "WarningBrush"),
            PrinterHardwareMode.ThreeDPrinting => ("Stampa 3D", "PrintingModeBrush"),
            _ => ("Personalizzata", "OtherModeBrush")
        };
        ModeBadge.SetResourceReference(Border.BackgroundProperty, modeBrush);
    }

    #endregion

    #region Preview

    /// <summary>The one in sight: the guided procedure has its own.</summary>
    private PlotPreview ShownPreview => _isWizardOpen ? Wizard.Preview : Preview;

    private void UpdatePreview()
    {
        PlotPreview preview = ShownPreview;
        preview.ShowDrawing(_shownDrawing, _shownSettings, _options.TipWidth, FindOtherInk(), FindShownParts());
        Show(OthersLegend, _shownDrawing.Others.Count > 0);
        if (_simulatedSeconds is double seconds) ShowPen(_plan!.PenAt(seconds));
        else ShowRealPen();

        preview.CanMoveDrawing = !Drawing.IsEmpty && _shownDrawing == Drawing && !_isPreparing
            && !_isPreparingJob && ActiveRun == null && !HasColorsOnSheet
            && (!_isWizardOpen || _wizard.Step == WizardStep.PlaceDrawing);
        TxtDrawingInfo.Text =
            preview.DraggedTo != null ? DescribePosition() :
            IsProcessing ? "Preparazione del disegno…" :
            _shownDrawing == Drawing ? _drawingSummary : "";
    }

    private static bool IsPenUp(double? heightAbovePaper) => heightAbovePaper is not <= 0.2; // mm

    private void ShowPen(PlotMove moment)
    {
        bool isUp = IsPenUp(moment.Z - PlotterSettings.ContactZ);
        ShownPreview.ShowProgress(moment.Position, isUp ? null : moment.Tip);
        ShownPreview.ShowPen(moment.Tip, isUp);
    }

    private void ShowRealPen()
    {
        if (FindShownRun() is PlotRun run) ShownPreview.ShowProgress(run.Position);
        else ShownPreview.ClearProgress();

        // In 3D printing mode there is no pen
        PrinterStateInfo status = _session.Status;
        bool isPenKnown = status.Link == PrinterLink.Ready && status.IsHomed
            && _session.Mode is not (null or PrinterHardwareMode.ThreeDPrinting);
        Point2D? tip = isPenKnown
            ? new Point2D(status.X + _shownSettings.PenOffsetX, status.Y + _shownSettings.PenOffsetY)
            : null;
        ShownPreview.ShowPen(tip, IsPenUp(FindHeightAbovePaper()));
    }

    /// <summary>The job whose progress is shown over the drawing: the one in progress, or the one that has left its ink on the paper.</summary>
    private PlotRun? FindShownRun()
    {
        PlotRun? current = _session.Run;
        if (current is { IsActive: true, Job.Kind: not PlotJobKind.Outline }) return current.Job.Drawing == _shownDrawing ? current : null;

        // What is started after a finished drawing is for a new sheet, unless the sheet is waiting for the other colors
        PaperDrawing? shown = _sheet.FindLast(paper => paper.Drawing == _shownDrawing);
        bool isInkOnPaper = shown != null && (shown.Run == current || shown.IsInterrupted || shown.Pen != null);
        return isInkOnPaper ? shown!.Run : null;
    }

    #endregion

    #region Bottom bar

    /// <summary>One thing at a time: the operation in progress, the job of the printer or what to do next.</summary>
    private void UpdateBottomBar()
    {
        PrinterStateInfo status = _session.Status;
        PlotRun? run = ActiveRun;
        bool isBusy = status.Link == PrinterLink.Ready && status.IsBusy;
        bool isWorking = _session.Activity != null && !_session.IsStepping;
        bool isSearching = _search != null && !isBusy;
        bool isWaiting = isWorking || isSearching;

        (string Title, string Details, double? Progress) content =
            isWorking ? ($"{_session.Activity}…", _session.IsChangingMode ? "La stampante si riavvia: può richiedere fino a un minuto." : "", null)
            : isBusy ? DescribeJob(status, run)
            : isSearching ? ("Ricerca della stampante nella rete…", "Di solito bastano pochi secondi.", null)
            : run != null ? DescribeLostJob(run)
            : (_guide.Title, _guide.Detail, null);

        TxtTitle.Text = content.Title;
        TxtDetails.Text = content.Details;
        Show(TxtDetails, content.Details != "");
        Show(Progress, isWaiting || content.Progress != null);
        Progress.IsIndeterminate = isWaiting;
        Progress.Value = content.Progress ?? 0;

        bool isGuiding = !isWaiting && !isBusy && run == null;
        Show(BtnMain, isGuiding && _guide.Action != GuideAction.None);
        BtnMain.Content = _guide.ActionText;
        BtnMain.Tag = _guide.Action switch
        {
            GuideAction.OpenFile => "\uE8E5",
            GuideAction.FindPrinter => "\uE721",
            GuideAction.RestartKlipper => "\uE72C",
            GuideAction.PreparePlotter => "\uE70F",
            GuideAction.ChangePen => "\uE790",
            GuideAction.Home => "\uE80F",
            GuideAction.RegisterContact => "\uE718",
            GuideAction.Resume => "\uE768",
            GuideAction.NextSheet => "\uE72A",
            _ => "\uE76D"
        };
        Enable(BtnMain, BusyProblem);
        UpdateJobButtons(status, isBusy);

        // A drawing that has stopped by itself stays red until it is decided what to do with it
        bool isStopped = _session.Run is { State: PlotRunState.Failed } last && Interrupted?.Run == last;
        TaskbarProgress.ProgressState =
            isWaiting ? TaskbarItemProgressState.Indeterminate
            : isStopped ? TaskbarItemProgressState.Error
            : run == null ? TaskbarItemProgressState.None
            : run.State == PlotRunState.Paused ? TaskbarItemProgressState.Paused
            : TaskbarItemProgressState.Normal;
        TaskbarProgress.ProgressValue = (_session.Run?.Progress ?? 0) / 100;
    }

    private static (string Title, string Details, double? Progress) DescribeLostJob(PlotRun run) =>
        ("Collegamento perso", "La stampante non risponde, ma continua il lavoro da sola.", run.Progress);

    /// <summary>The button of the app on the taskbar blinks, for whoever is doing something else in the meantime.</summary>
    private void CallUser()
    {
        if (IsActive) return;

        const uint taskbarButton = 2;
        const uint untilOpened = 12;
        var call = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = new WindowInteropHelper(this).Handle,
            Flags = taskbarButton | untilOpened,
            Count = uint.MaxValue
        };
        _ = FlashWindowEx(ref call);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    private async void BtnMain_Click(object sender, RoutedEventArgs e)
    {
        switch (_guide.Action)
        {
            case GuideAction.OpenFile:
                await OpenFileAsync();
                break;
            case GuideAction.FindPrinter:
                await FindPrinterAsync();
                break;
            case GuideAction.RestartKlipper:
                await RunAsync(_session.RestartKlipperAsync);
                break;
            case GuideAction.PreparePlotter:
                await PreparePlotterAsync();
                break;
            case GuideAction.ChangePen:
                await ChangePenAsync();
                break;
            case GuideAction.Home:
                await HomeAsync();
                break;
            case GuideAction.RegisterContact:
                await RegisterContactAsync();
                break;
            case GuideAction.Draw:
                await StartAsync(PlotJobKind.Drawing);
                break;
            case GuideAction.Resume:
                await ResumeDrawingAsync();
                break;
            case GuideAction.NextSheet:
                await DrawNextSheetAsync();
                break;
        }
    }

    private Guide FindNextStep() => PlotterGuide.FindNext(new GuideState
    {
        SettingsProblem = _settingsProblem,
        HasSource = _source != null || _isLoading,
        IsText = _source is WrittenText,
        IsProcessing = _isLoading || _isPreparing,
        Drawing = Drawing,
        EmptyAdvice = _source?.GetEmptyAdvice(_options) ?? "",
        SizeProblem = _isPreparing ? null : DrawingLayout.FindSizeProblem(Drawing, _settings, _options.CopyCount),
        DrawingSummary = _drawingSummary,
        Address = _addressProblem == null ? _session.Address : null,
        Status = _session.Status,
        Mode = _session.Mode,
        IsUnknownModeAccepted = _session.IsUnknownModeAccepted,
        ConfigurationProblem = _session.ConfigurationProblem,
        PenToCheck = ChosenPen?.Name == _mountedPen ? null : ChosenPen?.Name,
        PenToMount = FindNextPen()?.Name,
        IsColorDrawn = IsOnSheet(ChosenPen),
        IsSheetComplete = IsSheetComplete,
        SheetNumber = SheetIndex + 1,
        SheetCount = SheetCount,
        IsSheetDrawn = IsSeriesSheetDrawn,
        NextTexts = DescribeSheet(SheetIndex + 1),
        Interrupted = Interrupted is PaperDrawing paper && paper.Drawing == Drawing ? paper : null,
        TouchPoint = UsedTouchPoint,
        HasContact = _session.Contact != null,
        ContactDoubt = _session.ContactDoubt,
        HasOnlySlept = _session.HasOnlySlept,
        ReachProblem = DrawingLayout.FindReachProblem(Drawing, _settings, _session.Status.Limits)
    });

    /// <summary>
    /// Opens the card of the next step when it changes, and closes again the one opened for the previous step. The cards
    /// opened by the user, and the one he is using, are left as they are.
    /// </summary>
    private void FollowGuide()
    {
        StepCard card = _guide.Step switch
        {
            PlotterStep.Drawing => _settingsProblem != null && IsAdvancedProblem ? CardAdvanced : CardDrawing,
            PlotterStep.Printer => CardPrinter,
            PlotterStep.Pen => CardPen,
            _ => CardDraw
        };
        foreach (StepCard other in new[] { CardDrawing, CardPrinter, CardPen, CardDraw }) other.IsCurrent = other == card;

        bool isStateCertain = _session.Activity == null && !_session.Status.IsBusy
            && (_session.Address == null || _session.Status.Link != PrinterLink.Connecting);
        if (card == _guidedCard || !isStateCertain) return;

        _guidedCard = card;
        if (_cardOpenedByGuide is StepCard before && before != card && !before.IsMouseOver && !before.IsKeyboardFocusWithin)
        {
            before.IsExpanded = false;
        }
        _cardOpenedByGuide = card.IsExpanded ? null : card;
        card.IsExpanded = true;

        bool isSidebarInUse = Sidebar.IsMouseOver || Sidebar.IsKeyboardFocusWithin;
        if (!isSidebarInUse) ScrollTo(card);
    }

    /// <summary>Scrolls the cards as little as needed to show the whole element, as soon as it has its final size.</summary>
    private void ScrollTo(FrameworkElement element, double spaceBelow = 0) => Dispatcher.BeginInvoke(() =>
    {
        element.UpdateLayout();
        element.BringIntoView(new Rect(0, 0, element.ActualWidth, element.ActualHeight + spaceBelow));
    }, DispatcherPriority.Loaded);

    #endregion

    #region Messages

    private void ShowMessage(MessageKind kind, string text, bool isLasting = false, string? actionText = null, Action? action = null)
    {
        (string brush, string icon) = kind switch
        {
            MessageKind.Success => ("PrintingModeBrush", "\uE73E"),
            MessageKind.Warning => ("WarningBrush", "\uE7BA"),
            MessageKind.Error => ("DangerHoverBrush", "\uE783"),
            _ => ("PrimaryHoverBrush", "\uE946")
        };
        MessageBar.SetResourceReference(Border.BackgroundProperty, brush);
        MessageIcon.Text = icon;
        TxtMessage.Text = text;
        BtnMessageAction.Content = actionText;
        Show(BtnMessageAction, action != null);
        _messageAction = action;
        Show(MessageBar, true);
        Wizard.ShowMessage(brush, icon, text, action == null ? null : actionText);
        UIElementAutomationPeer.FromElement(TxtMessage)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        _messageTimer.Stop();
        bool isBrief = kind is (MessageKind.Info or MessageKind.Success) && !isLasting && action == null;
        if (isBrief) _messageTimer.Start();
    }

    /// <summary>There is one to read, in the guided procedure or in the rest of the window.</summary>
    private bool IsMessageShown => MessageBar.Visibility == Visibility.Visible;

    private void HideMessage()
    {
        _messageTimer.Stop();
        Show(MessageBar, false);
        Wizard.HideMessage();
    }

    private void BtnCloseMessage_Click(object sender, RoutedEventArgs e) => HideMessage();

    private void BtnMessageAction_Click(object sender, RoutedEventArgs e) => _messageAction?.Invoke();

    /// <summary>Tells what has happened on the printer without having been asked from here.</summary>
    private void AnnounceNews()
    {
        TakeSentJob();

        bool isIdle = _session.Activity == null;
        bool hasContact = _session.Contact != null;
        bool isLost = _hadContact && !hasContact && _wasIdle && isIdle;
        if (isLost && Unfinished == null && !_isWizardOpen) // Otherwise how to go on is already told, and the contact is asked for
        {
            string cause = _session.Mode == PrinterHardwareMode.PenPlotter ? "" : "ha spento i motori, ";
            ShowMessage(MessageKind.Warning, $"La stampante non ricorda più l'altezza del foglio: {cause}è stata azzerata o riavviata. " +
                "Prima di disegnare registra di nuovo il contatto.");
        }
        _hadContact = hasContact;
        _wasIdle = isIdle;

        if (_session.RefusedPrint != _seenRefusedPrint)
        {
            _seenRefusedPrint = _session.RefusedPrint;
            if (_seenRefusedPrint != null)
            {
                CallUser();
                string way = _isWizardOpen ? "togli la penna, esci da qui" : "togli la penna";
                ShowMessage(MessageKind.Warning,
                    $"La stampante ha fermato {_seenRefusedPrint} prima di muoversi, perché è ancora pronta per la penna. " +
                    $"Per stampare in 3D {way} e premi «Ripristina stampa 3D» nella scheda «Stampante».");
            }
        }

        if (_session.CooledNozzles != _seenCooledNozzles)
        {
            _seenCooledNozzles = _session.CooledNozzles;
            CallUser();
            ShowMessage(MessageKind.Warning,
                "La stampante ha acceso l'ugello accanto alla penna, e il programma lo ha spento. Lo fanno le sue macro quando " +
                "mettono in pausa: se non l'hai chiesto tu dal suo schermo, può essere stata la telecamera. Nelle impostazioni della stampante " +
                "disattiva il rilevamento dei difetti, poi premi «Riprendi».");
        }

        // What has happened to a job is told once it has been started, and while a drawing is being prepared it cannot be
        // compared with the one on the sheet
        bool isUncertain = _isPreparingJob || _isLoading || _isPreparing;
        if (isUncertain || _session.Run is not PlotRun run) return;

        if (run.IsActive)
        {
            Follow(run);
            return;
        }
        if (run == _announcedRun) return;

        _announcedRun = run;
        ShowPlan();
        if (Unfinished != null) _nextTouchPoint = TouchPoint.Anywhere; // The pen has not moved: only the height can have been lost
        AnnounceEnd(run);
        if (run.Job.Kind == PlotJobKind.Drawing) KeepSheet();
    }

    /// <summary>Shows on the preview the drawing in progress. If it was found again, another one may have been chosen before.</summary>
    private void Follow(PlotRun run)
    {
        if (run == _followedRun) return;

        _followedRun = run;
        if (_sheet.Find(paper => paper.Run == run) is PaperDrawing paper) ShowOnPreview(paper);
    }

    private void AnnounceEnd(PlotRun run)
    {
        if (!_isCancelling) CallUser();
        if (run.State == PlotRunState.Completed) SystemSounds.Asterisk.Play();
        else if (run.State == PlotRunState.Failed) SystemSounds.Hand.Play();
        if (run is { State: PlotRunState.Completed, Job.Kind: PlotJobKind.Drawing }) RememberPrinter();
        if (_isWizardOpen) return; // Its next page tells everything

        string name = GetJobName(run.Job.Kind);
        if (run.IsEndUnknown)
        {
            AnnounceUnknownEnd(run, name);
            return;
        }

        string resume = run.ResumeFrom == null ? "" : " Lascia il foglio dov'è: potrai riprenderlo da dove si è fermato.";
        switch (run.State)
        {
            case PlotRunState.Completed when run.Job.Kind == PlotJobKind.Drawing:
                ShowMessage(MessageKind.Success, DescribeCompletion(), isLasting: true);
                break;

            case PlotRunState.Completed:
                ShowMessage(MessageKind.Success, $"{name}: finito. Se la posizione è giusta, puoi disegnare su carta.");
                break;

            case PlotRunState.Failed:
                ShowMessage(MessageKind.Error, $"{name}: il lavoro si è interrotto. {run.Problem}{resume}");
                break;

            case PlotRunState.Cancelled when !_isCancelling:
                ShowMessage(MessageKind.Warning, $"{name}: il lavoro è stato annullato dalla stampante.{resume}");
                break;
        }
    }

    /// <summary>Only the user can tell how it has ended, by looking at the sheet.</summary>
    private void AnnounceUnknownEnd(PlotRun run, string name)
    {
        if (run.ResumeFrom is not PlotPosition seen)
        {
            ShowMessage(MessageKind.Warning, $"{name}: la stampante non ricorda più com'è finito il lavoro.");
            return;
        }

        ShowMessage(MessageKind.Warning,
            "Com'è finito il disegno? La stampante non lo ricorda più: è stata spenta o riavviata mentre il programma non la vedeva. " +
            $"Guarda il foglio: l'ultimo punto visto è il tratto {seen.Stroke + 1} di {run.Job.Drawing.Strokes.Count}, {DescribeTime(run.SeenAt)}. " +
            "Se manca qualcosa, riprendilo dalla scheda «Disegna».",
            actionText: "È completo", action: () => CompleteDrawing(run));
    }

    #endregion

    #region Questions

    /// <summary>
    /// Asks before doing something that cannot be undone. The rest of the window waits, except for the emergency stop.
    /// </summary>
    /// <param name="findings">What has been looked at, shown as a list below the text.</param>
    private async Task<bool> ConfirmAsync(
        string title, string text, string confirmText, bool isDangerous = false, string declineText = "Annulla",
        IReadOnlyList<Finding>? findings = null)
    {
        Answer(false); // One question at a time
        ShowHelp(false);
        var question = new TaskCompletionSource<bool>();
        _question = question;
        _focusBeforeQuestion = Keyboard.FocusedElement;

        TxtQuestionTitle.Text = title;
        TxtQuestion.Text = text;
        Show(TxtQuestion, text != "");
        QuestionFindings.ItemsSource = findings;
        QuestionScroll.ScrollToTop();
        BtnDecline.Content = declineText;
        BtnConfirm.Content = confirmText;
        BtnConfirm.Style = (Style)FindResource(isDangerous ? "DangerButton" : "PrimaryButton");
        Show(Question, true);

        // Enter pressed without reading must not do any harm
        (isDangerous ? BtnDecline : BtnConfirm).Focus();
        return await question.Task;
    }

    private void Answer(bool isConfirmed)
    {
        if (_question is not TaskCompletionSource<bool> question) return;

        _question = null;
        Show(Question, false);
        _focusBeforeQuestion?.Focus();
        question.SetResult(isConfirmed);
    }

    private void BtnDecline_Click(object sender, RoutedEventArgs e) => Answer(false);

    private void BtnConfirm_Click(object sender, RoutedEventArgs e) => Answer(true);

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_question != null)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Answer(false);
        }
        else if (e.Key == Key.F1 || (e.Key == Key.Escape && Help.IsVisible))
        {
            e.Handled = true;
            ShowHelp(!Help.IsVisible);
        }
        else if (e.Key == Key.Escape)
        {
            ShownPreview.CancelMove();
            HideMessage();
            StopSimulation();
            ShowSimulation();
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && !e.IsRepeat)
        {
            await RunShortcutAsync(e);
        }
    }

    private async Task RunShortcutAsync(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.G:
                e.Handled = true;
                if (_isWizardOpen) LeaveWizard();
                else OpenWizard();
                break;

            case Key.O when CanTakeDrawing:
                e.Handled = true;
                await OpenFileAsync();
                break;

            case Key.S when !_isWizardOpen:
                e.Handled = true;
                await SaveDrawingAsync();
                break;
        }
    }

    #endregion
}
