using System.Runtime.CompilerServices;
using System.Windows;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

namespace SparkXPenPlotter;

// The jobs: what is sent to the printer and how the one in progress is controlled
public partial class MainWindow
{
    private bool _isPreparingJob; // Several operations, one after the other
    private bool _isCancelling;

    // What has been sent to the printer, until it says that it has begun
    private readonly ConditionalWeakTable<PlotJob, PaperDrawing> _sentPapers = new();

    /// <summary>The job started from here, as long as it is in progress.</summary>
    private PlotRun? ActiveRun => _session.Run is { IsActive: true } run ? run : null;

    private static string GetJobName(PlotJobKind kind) => kind switch
    {
        PlotJobKind.DryRun => "Prova in aria",
        PlotJobKind.Outline => "Contorno",
        _ => "Disegno"
    };

    private void UpdateDrawCard()
    {
        string? jobProblem = BusyProblem ?? FindJobProblem(Drawing, _settings);
        Enable(BtnOutline, jobProblem);
        Enable(BtnDryRun, jobProblem);
        Enable(BtnSave, FindDrawingProblem(Drawing, _settings));

        PaperDrawing? interrupted = Interrupted;
        Show(ResumePanel, interrupted != null);
        if (interrupted != null) UpdateResumePanel(interrupted);

        PenColor? pen = ChosenPen;
        bool isDrawn = IsOnSheet(pen);
        CardDraw.IsDone = isDrawn;
        CardDraw.Summary =
            ActiveRun is PlotRun active ? $"{GetJobName(active.Job.Kind)} · {active.Progress:0}%" :
            isDrawn ? (pen == null || IsSheetComplete ? "Completato" : $"{Capitalize(pen.Name)} completato") :
            interrupted != null ? (interrupted.Run!.IsEndUnknown ? "Da controllare" : "Disegno interrotto") :
            jobProblem == null ? "Pronto" : "";
    }

    private void UpdateResumePanel(PaperDrawing interrupted)
    {
        PlotRun run = interrupted.Run!;
        PlotDrawing drawing = interrupted.Drawing;
        string name = interrupted.Name == DrawingName ? "" : $" di {interrupted.Name}";
        BtnResumeDrawing.Content = $"Riprendi dal tratto {run.ResumeFrom!.Value.Stroke + 1} di {drawing.Strokes.Count}{name}";
        Enable(BtnResumeDrawing, BusyProblem ?? FindJobProblem(drawing, _settings.WithSizesOf(interrupted.Settings)));

        TxtResumeHint.Text = run.IsEndUnknown
            ? $"La stampante non ricorda com'è finito: questo è l'ultimo punto visto, {DescribeTime(run.SeenAt)}. " +
                "Se il foglio è più avanti, porta il cursore della simulazione dove manca l'inchiostro e premi «Disegna da qui»."
            : "Lascia il foglio dov'è. Se devi registrare di nuovo il contatto, scegli «altrove»: la posizione resta la stessa.";
        BtnForgetDrawing.Content = run.IsEndUnknown ? "È completo" : "Non serve più";
        Enable(BtnForgetDrawing, BusyProblem);
    }

    private static string DescribeTime(DateTime utc)
    {
        DateTime time = utc.ToLocalTime();
        return time.Date == DateTime.Today ? $"alle {time:HH:mm}" : $"il {time:dd/MM} alle {time:HH:mm}";
    }

    #region Start

    private string? FindJobProblem(PlotDrawing drawing, PlotterSettings settings) =>
        _settingsProblem ?? _session.StartProblem ?? FindDrawingProblem(drawing, settings);

    /// <summary>The drawing chosen, or only what comes after a point of it.</summary>
    private PaperDrawing PrepareForPaper(PlotPosition from = default) =>
        new(DrawingName, Drawing, _settings, ChosenPen, FindPlacement()) { From = from };

    /// <param name="chosen">The drawing to go on with, in place of the one that is prepared now.</param>
    /// <param name="isAsked">The guided procedure has already asked what there is to ask.</param>
    /// <returns>Whether the printer has begun.</returns>
    private async Task<bool> StartAsync(PlotJobKind kind, PaperDrawing? chosen = null, bool isAsked = false)
    {
        if (chosen is not { Run: null }) StopSimulation(); // Otherwise it shows from where to begin
        _isPreparingJob = true;
        UpdateUi();
        try
        {
            await _session.WaitForStepAsync();
            await _preparation; // The last change may have been made a moment ago

            PaperDrawing paper = chosen == null ? PrepareForPaper() : chosen with { Settings = _settings.WithSizesOf(chosen.Settings) };
            if (FindJobProblem(paper.Drawing, paper.Settings) is string problem)
            {
                ShowMessage(MessageKind.Warning, problem);
                return false;
            }

            // An outline and a dry run stay above the paper: that the motors have been turned off is not worth a question
            string? doubt = kind != PlotJobKind.Drawing && _session.HasOnlySlept ? null : _session.ContactDoubt;
            bool isConfirmed =
                isAsked ? doubt == null || _session.HasOnlySlept // About any other doubt it asks before going on
                : kind == PlotJobKind.Drawing ? await ConfirmDrawingAsync(paper)
                : doubt == null || await ConfirmAsync("Il contatto con il foglio è ancora giusto?", doubt, "Sì, continua");
            if (!isConfirmed) return false;
            if (doubt != null && doubt == _session.ContactDoubt) _session.ConfirmContact();

            MotionLimits motion = _session.Motion with { Axes = _session.Status.Limits };
            PlotJob job = await Task.Run(() => GCodeGenerator.Generate(paper.Drawing, paper.Settings, motion, kind, paper.From));
            _sentPapers.Add(job, paper);
            if (!await RunAsync(() => _session.StartAsync(job, paper.Settings))) return false;

            TakeSentJob();
            SavePreferences();
            return true;
        }
        finally
        {
            _isPreparingJob = false;
            AnnounceNews(); // A short job may have already ended
            UpdateUi();
        }
    }

    /// <summary>The job sent has begun, at once or after having seemed lost: from now on its ink is on the sheet.</summary>
    private void TakeSentJob()
    {
        if (_session.Run is not PlotRun run || !_sentPapers.TryGetValue(run.Job, out PaperDrawing? paper)) return;

        _sentPapers.Remove(run.Job);
        if (run.Job.Kind == PlotJobKind.Drawing)
        {
            PutOnSheet(paper with { Run = run });
            KeepSheet();
        }
        if (run.Job.Kind != PlotJobKind.Outline) ShowOnPreview(paper);
        if (!_isPreparingJob) ShowMessage(MessageKind.Info, "Il lavoro era partito: ora lo vedi qui.");
    }

    /// <summary>Goes on with the drawing left half way.</summary>
    private async Task<bool> ResumeDrawingAsync(bool isAsked = false) =>
        Interrupted is { Run.ResumeFrom: PlotPosition stop } paper
        && await StartAsync(PlotJobKind.Drawing, paper with { From = stop }, isAsked);

    /// <summary>The ink cannot be taken back: everything to be checked is asked once, before using the paper.</summary>
    private Task<bool> ConfirmDrawingAsync(PaperDrawing paper)
    {
        var lines = new List<string>();
        (string title, string confirmText) = ("Disegnare su carta?", "Disegna");
        if (paper.Run != null)
        {
            (title, confirmText) = ("Riprendere il disegno?", "Riprendi");
        }
        else if (paper.From != default)
        {
            (title, confirmText) = ("Disegnare da qui?", "Disegna da qui");
        }
        else if (SheetCount > 1)
        {
            title = $"Disegnare il foglio {SheetIndex + 1} di {SheetCount}?";
            lines.Add($"{Capitalize(DescribeSheet(SheetIndex))}: {_drawingSummary}.");
        }
        else
        {
            lines.Add($"{paper.Name}: {_drawingSummary}.");
        }

        lines.AddRange(FindWarnings(paper));
        if (paper.Pen is PenColor pen && pen.Name != _mountedPen)
        {
            lines.Add($"Controlla che la penna montata sia: {pen.Name}. Se l'hai cambiata dopo aver registrato il contatto, registralo di nuovo.");
        }
        if (_session.ContactDoubt is string doubt) lines.Add(doubt);

        return ConfirmAsync(title, string.Join("\n\n", lines), confirmText);
    }

    /// <summary>What to look at on the sheet before using it: it depends on what is already there.</summary>
    private List<string> FindWarnings(PaperDrawing paper)
    {
        var lines = new List<string>();
        string start = $"dal tratto {paper.From.Stroke + 1} di {paper.Drawing.Strokes.Count}";
        if (paper.Run is PlotRun run)
        {
            string stop = run.IsEndUnknown
                ? $"poco prima dell'ultimo punto visto {DescribeTime(run.SeenAt)}. Se era andato oltre, la penna ripasserà su quello che c'è già."
                : "poco prima del punto in cui si è fermato.";
            lines.Add($"{paper.Name}: riprende {start}, {stop} Il foglio deve essere rimasto dov'era.");
        }
        else if (paper.From != default)
        {
            lines.Add($"{paper.Name}: comincia {start}. Quello che viene prima non sarà disegnato.");
            lines.Add(DescribeSheetPlace(paper));
        }
        else
        {
            bool isNext = SheetCount > 1 && LastDrawing is { IsCompleted: true, Placement.Text.IsSeries: true } last
                && last.Drawing != paper.Drawing;
            lines.Add(isNext ? "Togli il foglio finito e mettine uno nuovo allo stesso posto." : DescribeSheetPlace(paper));
        }

        if (paper.Run == null && paper.From == default && IsOnSheet(paper.Pen))
        {
            lines.Add("Questo disegno è già sul foglio: mettine uno nuovo, o la penna ripasserà sulle stesse linee.");
        }

        bool isAnotherLost = paper.Run == null && Interrupted is PaperDrawing left
            && (left.Pen == paper.Pen || !IsForSameSheet(paper))
            && (paper.From == default || left.Drawing != paper.Drawing); // Otherwise it is the same one, from another point
        if (isAnotherLost)
        {
            lines.Add($"{Interrupted!.Name} è rimasto a metà e dopo non si potrà più continuare: per finirlo usa «Riprendi» nella scheda Disegna.");
        }
        return lines;
    }

    /// <summary>The drawing is placed starting from the point of the sheet touched by the pen, or from what is already on it.</summary>
    private string DescribeSheetPlace(PaperDrawing paper)
    {
        List<PaperDrawing> others = _sheet.FindAll(other => other.HasInk && other.Pen != paper.Pen);
        bool isContinued = paper.From != default && _sheet.Exists(other => other.Drawing == paper.Drawing && other.HasInk);
        if (isContinued || (IsForSameSheet(paper) && others.Count > 0))
        {
            List<string> colors = others.Where(other => other.IsCompleted).Select(other => other.Pen!.Name).ToList();
            string ink = colors.Count == 0 ? "" : $", con {JoinNames(colors)} già {(colors.Count == 1 ? "al suo posto" : "al loro posto")}";
            return $"Il foglio deve essere rimasto dov'era{ink}.";
        }

        PlotterSettings settings = paper.Settings;
        bool isTouchedNow = _session.Contact?.Point == settings.OffsetPoint;
        string sheet = $"Il foglio, di {FormatNumber(settings.PaperWidth)} × {FormatNumber(settings.PaperHeight)} mm, deve";
        return settings.OffsetPoint switch
        {
            TouchPoint.PaperCenter when isTouchedNow => $"{sheet} avere il centro nel punto toccato dalla penna.",
            TouchPoint.PaperCorner when isTouchedNow => $"{sheet} avere l'angolo davanti a sinistra nel punto toccato dalla penna.",
            TouchPoint.PaperCenter when !IsPaperInCenter => $"{sheet} avere il centro dove la penna ha toccato il foglio di prima. " +
                "Se hai appena messo un vassoio, annulla e registra di nuovo il contatto nell'angolo.",
            TouchPoint.PaperCenter => $"{sheet} stare dov'era quando la penna ne ha toccato il centro.",
            TouchPoint.PaperCorner => $"{sheet} stare dov'era quando la penna ne ha toccato l'angolo davanti a sinistra.",
            _ => $"{sheet} stare al centro del piatto."
        };
    }

    private async void BtnOutline_Click(object sender, RoutedEventArgs e) => await StartAsync(PlotJobKind.Outline);

    private async void BtnDryRun_Click(object sender, RoutedEventArgs e) => await StartAsync(PlotJobKind.DryRun);

    private async void BtnResumeDrawing_Click(object sender, RoutedEventArgs e) => await ResumeDrawingAsync();

    #endregion

    #region Job in progress

    /// <param name="run">Null for a job that has not been started from here, or was before closing the app.</param>
    private (string Title, string Details, double? Progress) DescribeJob(PrinterStateInfo status, PlotRun? run)
    {
        string phase = status.State == "paused" ? "in pausa" : "in corso";
        if (run == null)
        {
            PlotJobKind? kind = PlotJob.FindKind(status.Filename);
            string title = kind is PlotJobKind known ? GetJobName(known) : status.Filename;
            string elapsed = DescribeDuration(TimeSpan.FromSeconds(status.JobSeconds));
            return ($"{title} {phase}", $"{status.Progress:0}% · iniziato da {elapsed}", status.Progress);
        }

        int count = run.Job.Drawing.Strokes.Count;
        string stroke = run.Job.Kind == PlotJobKind.Outline ? "" : $"Tratto {Math.Min(run.Position.Stroke + 1, count)} di {count} · ";
        string pen = LastDrawing is { Pen: PenColor color } paper && paper.Run == run ? $": {color.Name}" : "";
        return ($"{GetJobName(run.Job.Kind)} {phase}{pen}", $"{stroke}ancora {DescribeDuration(run.Remaining)}{DescribeEnd(run)}", run.Progress);
    }

    /// <summary>When it will be ready, for whoever goes away in the meantime. Not when it is about to end, or paused.</summary>
    private static string DescribeEnd(PlotRun run)
    {
        TimeSpan remaining = run.Remaining;
        if (run.State != PlotRunState.Running || remaining < TimeSpan.FromMinutes(3)) return "";

        int step = remaining > TimeSpan.FromMinutes(20) ? 5 : 1; // Minutes: the estimate is not more exact than this
        DateTime end = (DateTime.Now + remaining).AddMinutes(step / 2.0);
        end = end.Date.AddMinutes(Math.Floor(end.TimeOfDay.TotalMinutes / step) * step);
        string day = end.Date == DateTime.Today ? "" : end.Date == DateTime.Today.AddDays(1) ? "domani " : $"il {end:dd/MM} ";
        return $" · fine {day}verso le {end:HH:mm}";
    }

    private void UpdateJobButtons(PrinterStateInfo status, bool isBusy)
    {
        Show(JobPanel, isBusy);
        PlotJobKind? kind = PlotJob.FindKind(status.Filename);
        Show(JobAdjustPanel, kind == PlotJobKind.Drawing);
        string? adjustProblem = BusyProblem ?? _session.AdjustProblem;
        Enable(BtnJobLighter, adjustProblem);
        Enable(BtnJobHeavier, adjustProblem);

        Show(JobSpeedPanel, kind is PlotJobKind.Drawing or PlotJobKind.DryRun);
        TxtJobSpeed.Text = $"Velocità {status.SpeedPercent:0}%";
        Enable(BtnJobSlower, BusyProblem ?? _session.FindSpeedProblem(isFaster: false));
        Enable(BtnJobFaster, BusyProblem ?? _session.FindSpeedProblem(isFaster: true));

        bool isPaused = status.State == "paused";
        BtnPause.Content = isPaused ? "Riprendi" : "Pausa";
        BtnPause.Tag = isPaused ? "\uE768" : "\uE769";
        Enable(BtnPause, BusyProblem);

        Show(BtnCancel, isBusy || _session.IsStarting);
        Enable(BtnCancel, _isCancelling ? "Interruzione in corso…" : null);
    }

    private async void BtnJobSlower_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(() => _session.ChangeSpeedAsync(isFaster: false));

    private async void BtnJobFaster_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(() => _session.ChangeSpeedAsync(isFaster: true));

    private async Task TogglePauseAsync()
    {
        if (_session.Status.State == "paused") await ResumeJobAsync();
        else await RunAsync(_session.PauseAsync);
    }

    private async void BtnPause_Click(object sender, RoutedEventArgs e) => await TogglePauseAsync();

    /// <summary>Goes on after a pause. A long one turns the motors off, and the pen may have been moved in the meantime.</summary>
    private async Task ResumeJobAsync()
    {
        if (_session.ResumeDoubt is string doubt)
        {
            bool isConfirmed = await ConfirmAsync("Riprendere il disegno?",
                "Durante la pausa la stampante ha spento i motori: ora solleva la penna, azzera X e Y da sola e riparte dal punto in cui " +
                "si era fermata.\n\nSe hai spostato il foglio o la penna, interrompi il lavoro e registra di nuovo il contatto: poi potrai " +
                "riprendere il disegno da dove si è fermato.",
                "Riprendi");
            if (!isConfirmed) return;
            if (doubt == _session.ContactDoubt) _session.ConfirmContact();
        }
        await RunAsync(() => _session.ResumeAsync(_settings));
    }

    private async void BtnCancel_Click(object sender, RoutedEventArgs e) => await StopJobAsync();

    private async Task StopJobAsync()
    {
        if (!_session.IsStarting && !await ConfirmCancelAsync()) return;

        _isCancelling = true;
        UpdateUi();
        try
        {
            await RunAsync(() => _session.CancelAsync(_settings));
        }
        finally
        {
            _isCancelling = false;
            UpdateUi();
        }
    }

    /// <summary>What does not touch the paper is stopped at once.</summary>
    private async Task<bool> ConfirmCancelAsync()
    {
        string file = _session.Status.Filename;
        PlotRun? run = ActiveRun;
        PlotJobKind? kind = PlotJob.FindKind(file);
        if (kind is PlotJobKind.DryRun or PlotJobKind.Outline) return true;

        string consequence =
            kind == null ? $"La stampante sta eseguendo {file}, che non è stato avviato da questo programma. Non si potrà riprendere." :
            run != null ? "Se lasci il foglio dov'è, potrai riprenderlo da dove si è fermato." :
            "Non è stato avviato da qui, o il programma non lo ricorda più: non si potrà riprendere da dove si è fermato.";
        bool isConfirmed = await ConfirmAsync(
            kind == null ? "Interrompere il lavoro della stampante?" : "Interrompere il disegno?",
            consequence, "Interrompi", isDangerous: true, declineText: "Continua");
        if (!isConfirmed) return false;

        // While the question was open it may have ended, and another one may have begun
        bool isSameJob = _session.Status.IsBusy && _session.Status.Filename == file && ActiveRun == run;
        if (!isSameJob) ShowMessage(MessageKind.Info, "Il lavoro è già finito.");
        return isSameJob;
    }

    #endregion
}
