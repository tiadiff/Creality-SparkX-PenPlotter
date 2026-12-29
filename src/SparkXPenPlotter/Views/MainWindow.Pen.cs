using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;
using TouchPoint = SparkXPenPlotter.Models.TouchPoint;

namespace SparkXPenPlotter;

// The pen: how it is moved and how the printer learns the height of the paper
public partial class MainWindow
{
    private const double PressureStep = 0.05; // mm
    private const double TrialLength = 12;    // mm, of the line that shows how the pen writes
    private const double TrialDistance = 16;  // mm, from the beginning of one to that of the next

    private TouchPoint _touchPoint;                           // On a new sheet
    private TouchPoint _nextTouchPoint = TouchPoint.Anywhere; // On a sheet that already has some ink of this drawing
    private int _trials; // Lines already made to see how the pen writes

    /// <summary>The drawing left half way that is about to be finished.</summary>
    private PaperDrawing? ToBeFinished => _isWizardOpen && _wizard.IsResuming ? Interrupted : Unfinished;

    /// <summary>The pen has to go back where it was, or what is still to be drawn would not match the ink on the sheet.</summary>
    private bool HasToMatchSheet => HasColorsOnSheet || ToBeFinished != null;

    /// <summary>The point of the sheet the tip will touch.</summary>
    private TouchPoint UsedTouchPoint
    {
        get
        {
            TouchPoint chosen = HasToMatchSheet ? _nextTouchPoint : _touchPoint;
            return chosen == TouchPoint.PaperCenter && !IsPaperInCenter ? TouchPoint.PaperCorner : chosen;
        }
    }

    /// <summary>In the middle of a tray there is its frame: a contact registered there would be too high for the paper.</summary>
    private bool IsPaperInCenter => DrawingLayout.IsOnPaper(_settings.PaperCenter, _options, _settings);

    private double JogStep => RdoStep10.IsChecked == true ? 10 : RdoStep1.IsChecked == true ? 1 : 0.1;

    /// <summary>How far the tip is from the paper (mm). Null when the height of the paper is not known.</summary>
    private double? FindHeightAbovePaper() => _session.Contact is PenContact contact
        ? _session.Status.Z - contact.OffsetZ - PlotterSettings.ContactZ
        : null;

    /// <summary>
    /// Where the tip is brought to touch the sheet. When any point is good, it is where the pen will begin to draw: the ink
    /// will cover the mark of the contact.
    /// </summary>
    private Point2D FindTouchTarget() => _settings.FindTouchPoint(UsedTouchPoint)
        ?? (ToBeFinished is { Drawing: PlotDrawing half, Run.ResumeFrom: PlotPosition stop } ? half.Strokes[stop.Stroke][stop.Point]
            : Drawing.IsEmpty ? _settings.PaperCenter
            : Drawing.Strokes[0][0]);

    private void UpdatePenCard()
    {
        // With all the colors on the sheet, the next pen is only for another copy
        PenColor? next = ActiveRun == null && !IsSheetComplete ? FindNextPen() : null;
        CardPen.Summary = SummarizePen(next);
        CardPen.IsDone = ActiveRun != null || (_session.StartProblem == null && !IsContactDoubtful && next == null);

        string? moveProblem = BusyProblem ?? _session.MoveProblem;
        Enable(BtnHome, BusyProblem ?? _session.HomeProblem);
        Show(BtnPark, !_session.IsAsleep);
        Enable(BtnPark, moveProblem);
        Show(BtnWake, _session.IsAsleep);
        Enable(BtnWake, BusyProblem ?? _session.StartProblem);
        Enable(JogPanel, moveProblem);
        Enable(BtnRegisterContact, moveProblem);
        TxtPenPosition.Text = _session.MoveProblem ?? DescribePenPosition();

        TouchPoint point = UsedTouchPoint;
        RdoTouchCenter.IsChecked = point == TouchPoint.PaperCenter;
        RdoTouchCorner.IsChecked = point == TouchPoint.PaperCorner;
        RdoTouchAnywhere.IsChecked = point == TouchPoint.Anywhere;
        Enable(RdoTouchCenter, IsPaperInCenter ? null : "Al centro, fra una parte e l'altra, non c'è carta: tocca l'angolo.");
        string place = point switch
        {
            TouchPoint.PaperCorner => "l'angolo del foglio davanti a sinistra",
            TouchPoint.Anywhere when Unfinished != null => "il punto in cui il disegno si è fermato",
            TouchPoint.Anywhere when !Drawing.IsEmpty => "l'inizio del primo tratto, che coprirà il segno del contatto",
            _ => "il centro del foglio"
        };
        BtnMoveAbove.ToolTip = $"Porta la punta, sollevata, sopra {place}.";
        TxtTouchHint.Text = point switch
        {
            TouchPoint.PaperCenter => "Il punto toccato sarà il centro del foglio.",
            TouchPoint.PaperCorner when !IsPaperInCenter =>
                "Il punto toccato sarà l'angolo davanti a sinistra, sulla carta: al centro, fra una parte e l'altra, non ce n'è.",
            TouchPoint.PaperCorner => "Il punto toccato sarà l'angolo del foglio davanti a sinistra.",
            _ when Unfinished != null => "Registra solo l'altezza, nel punto in cui il disegno si è fermato: il foglio deve essere " +
                "rimasto dov'era.",
            _ when HasColorsOnSheet => "Registra solo l'altezza: va bene se la penna nuova è nello stesso punto di quella di prima. " +
                "Altrimenti falle toccare di nuovo il centro o l'angolo.",
            _ when _settings.OffsetPoint == TouchPoint.Anywhere => "Registra solo l'altezza: il foglio deve stare al centro del piatto.",
            _ => "Registra solo l'altezza: il foglio deve essere rimasto dov'era."
        };

        Show(AdjustPanel, _session.Contact != null);
        string? adjustProblem = BusyProblem ?? _session.AdjustProblem;
        Enable(BtnLighter, adjustProblem);
        Enable(BtnHeavier, adjustProblem);
        Enable(BtnTryPen, TrialProblem);
        double adjustment = _session.Contact?.Adjustment ?? 0;
        TxtAdjustment.Text =
            Math.Abs(adjustment) < 0.005 ? "come registrata" :
            adjustment < 0 ? $"{-adjustment:0.00} mm più in basso" : $"{adjustment:0.00} mm più in alto";
    }

    /// <summary>Something has happened to the height of the paper. That the motors have been turned off is normal.</summary>
    private bool IsContactDoubtful => _session.ContactDoubt != null && !_session.HasOnlySlept;

    /// <param name="next">The pen to mount before going on.</param>
    private string SummarizePen(PenColor? next)
    {
        PrinterStateInfo status = _session.Status;
        bool isPenKnown = status.Link == PrinterLink.Ready
            && _session.Mode is PrinterHardwareMode.PenPlotter or PrinterHardwareMode.Unknown;
        if (!isPenKnown) return "";
        if (next != null) return $"Da cambiare: {next.Name}";
        if (IsContactDoubtful) return "Contatto da controllare";
        if (_session.IsAsleep) return "Motori spenti, altezza ricordata";
        if (_session.Contact is PenContact contact) return $"Contatto registrato alle {contact.RegisteredAt:HH:mm}";
        return status.IsHomed ? "Contatto da registrare" : "Assi da azzerare";
    }

    private string DescribePenPosition()
    {
        PrinterStateInfo status = _session.Status;
        string height = FindHeightAbovePaper() switch
        {
            null => "l'altezza del foglio non è ancora registrata",
            > 0.02 and double above => $"punta a {above:0.0#} mm dal foglio",
            < -0.02 and double below => $"punta {-below:0.0#} mm sotto l'altezza registrata",
            _ => "punta sul foglio"
        };
        return $"Ugello a X {status.X:0.0} · Y {status.Y:0.0} mm, {height}.";
    }

    #region Moves

    private Task<bool> HomeAsync() => RunAsync(() => _session.HomeAsync(_settings, FindTouchTarget()));

    private async void BtnHome_Click(object sender, RoutedEventArgs e) => await HomeAsync();

    private Task<bool> ParkAsync() => RunAsync(() => _session.ParkAsync(_settings));

    private async void BtnPark_Click(object sender, RoutedEventArgs e) => await ParkAsync();

    private Task<bool> WakeAsync() => RunAsync(() => _session.WakeAsync(_settings, FindTouchTarget()));

    private async void BtnWake_Click(object sender, RoutedEventArgs e) => await WakeAsync();

    private Task<bool> MoveAboveAsync() => RunAsync(() => _session.MoveAboveAsync(_settings, FindTouchTarget()));

    private async void BtnMoveAbove_Click(object sender, RoutedEventArgs e) => await MoveAboveAsync();

    private Task<bool> JogAsync(double dx, double dy, double dz) => RunAsync(() => _session.JogAsync(_settings, dx, dy, dz));

    private async void BtnMove_Click(object sender, RoutedEventArgs e)
    {
        string[] direction = ((string)((Button)sender).CommandParameter).Split(',');
        await JogAsync(int.Parse(direction[0]) * JogStep, int.Parse(direction[1]) * JogStep, 0);
    }

    private async void BtnMoveZ_Click(object sender, RoutedEventArgs e)
    {
        string distance = (string)((Button)sender).CommandParameter;
        await JogAsync(0, 0, double.Parse(distance, CultureInfo.InvariantCulture));
    }

    private void JogPanel_MouseDown(object sender, MouseButtonEventArgs e) => JogPanel.Focus();

    private async void JogPanel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        double step = JogStep;
        double heightStep = Math.Min(step, 1); // The paper may be closer than it seems
        (double X, double Y, double Z)? move = e.Key switch
        {
            Key.Left => (-step, 0, 0),
            Key.Right => (step, 0, 0),
            Key.Up => (0, step, 0),
            Key.Down => (0, -step, 0),
            Key.PageUp => (0, 0, heightStep),
            Key.PageDown => (0, 0, -heightStep),
            _ => null
        };
        if (move is not (double dx, double dy, double dz)) return;

        // One step each time it is pressed: held down, it would make many before the pen is seen moving
        e.Handled = true;
        if (!e.IsRepeat) await JogAsync(dx, dy, dz);
    }

    #endregion

    #region Contact

    private void Touch_Checked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;

        ChooseTouchPoint(
            sender == RdoTouchCenter ? TouchPoint.PaperCenter :
            sender == RdoTouchCorner ? TouchPoint.PaperCorner : TouchPoint.Anywhere);
    }

    private void ChooseTouchPoint(TouchPoint point)
    {
        if (HasToMatchSheet) _nextTouchPoint = point;
        else _touchPoint = point;
        UpdateUi();
    }

    private async void BtnRegisterContact_Click(object sender, RoutedEventArgs e) => await RegisterContactAsync();

    /// <param name="isTouching">The user has already said that the tip is on the paper.</param>
    private async Task<bool> RegisterContactAsync(bool isTouching = false)
    {
        await _session.WaitForStepAsync();
        if ((BusyProblem ?? _settingsProblem ?? _session.MoveProblem) is string problem)
        {
            ShowMessage(MessageKind.Warning, problem);
            return false;
        }
        if (_session.IsPenStillUp && !isTouching && !await ConfirmAsync(
            "La punta sta toccando il foglio?",
            "La penna non è ancora scesa da dove l'ha portata il programma, quindi dovrebbe essere sollevata. " +
            "Con un contatto sbagliato disegnerebbe in aria.",
            "Sì, lo tocca", declineText: "No, la abbasso"))
        {
            return false;
        }

        PlotterSettings settings = _settings;
        TouchPoint point = UsedTouchPoint;
        string? pen = ChosenPen?.Name;
        bool isRegistered = await RunAsync(() => _session.RegisterContactAsync(settings, point, penOffset =>
        {
            _mountedPen = pen; // The one for the color chosen, as asked
            if (penOffset is Point2D offset) UsePenOffset(offset, settings, point);
        }));
        SavePreferences();
        KeepSheet();
        return isRegistered;
    }

    /// <summary>Takes the position of the pen found with some settings. In the meantime the user may have changed them.</summary>
    private void UsePenOffset(Point2D offset, PlotterSettings settings, TouchPoint point)
    {
        PlotterSettings found = settings with { PenOffsetX = offset.X, PenOffsetY = offset.Y, OffsetPoint = point };
        found = found.WithSizesOf(_settings);
        _settings = _settings with { PenOffsetX = found.PenOffsetX, PenOffsetY = found.PenOffsetY, OffsetPoint = point };
        ChangeControls(ShowPenOffset);
        ReadSettings();
        UpdateDrawing();
    }

    private async Task<bool> AdjustPressureAsync(double delta)
    {
        bool isAdjusted = await RunAsync(() => _session.AdjustHeightAsync(delta));
        SavePreferences(); // The contact is recognized by its height, also after the app has been closed
        return isAdjusted;
    }

    private async void BtnLighter_Click(object sender, RoutedEventArgs e) => await AdjustPressureAsync(PressureStep);

    private async void BtnHeavier_Click(object sender, RoutedEventArgs e) => await AdjustPressureAsync(-PressureStep);

    private string? TrialProblem => BusyProblem ?? _settingsProblem ?? _session.StartProblem;

    /// <summary>Draws a short line where the drawing never goes, to see how the pen writes before using the sheet.</summary>
    /// <param name="isAsked">The guided procedure has already asked what there is to ask, and tells what to do next.</param>
    private async Task<bool> TryPenAsync(bool isAsked = false)
    {
        await _session.WaitForStepAsync();
        if (TrialProblem is string problem)
        {
            ShowMessage(MessageKind.Warning, problem);
            return false;
        }
        if (_session.ContactDoubt is string doubt)
        {
            bool isConfirmed = isAsked
                ? _session.HasOnlySlept
                : await ConfirmAsync("Il contatto con il foglio è ancora giusto?", doubt, "Sì, continua");
            if (!isConfirmed) return false;
            if (doubt == _session.ContactDoubt) _session.ConfirmContact();
        }

        (Point2D from, Point2D to) = FindTrialLine();
        if (!await RunAsync(() => _session.TryPenAsync(_settings, from, to))) return false;

        _trials++;
        if (isAsked) return true;

        string remedy = _session.AdjustProblem == null
            ? "se è chiara o interrotta premi «Più», se è troppo marcata «Meno», poi riprova."
            : "se non va bene, correggi l'altezza della penna e registra di nuovo il contatto.";
        ShowMessage(MessageKind.Info, $"Guarda la lineetta nel margine davanti, a sinistra: {remedy}", isLasting: true);
        return true;
    }

    /// <summary>In the front margin of the sheet, each time next to the one of before.</summary>
    private (Point2D From, Point2D To) FindTrialLine()
    {
        double margin = _settings.SafetyMargin;
        double width = _settings.PaperWidth - 2 * margin;
        double length = Math.Min(TrialLength, width);
        int places = 1 + (int)((width - length) / TrialDistance);

        double x = _settings.PaperCorner.X + margin + _trials % places * TrialDistance;
        double y = _settings.PaperCorner.Y + margin / 2;
        return (new Point2D(x, y), new Point2D(x + length, y));
    }

    private async void BtnTryPen_Click(object sender, RoutedEventArgs e) => await TryPenAsync();

    #endregion
}
