using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

// The jobs: how they are sent to the printer, and how the one in progress is controlled
public sealed partial class PlotterSession
{
    private const string PausedState = "plotter_pause"; // Name the printer gives to the position it was paused at
    private static readonly TimeSpan SettlingTime = TimeSpan.FromSeconds(15);

    // Speed of a job, compared with the one written in its file (%). Slower than this the ink spreads, faster the printer
    // shakes the pen
    private const int MinSpeed = 30;
    private const int MaxSpeed = 200;
    private const int SpeedStep = 10;

    private Shift? _restPlace;      // Where the printer was in the last reading, if it was at rest
    private DateTime _settledAt;    // Until then the moves of the printer are due to this app or to the end of a job
    private PlotRun? _expectedRun;  // Started before the app was closed: the next reading tells what has become of it

    // Asked to the printer, which has not said whether it has begun, and what the printer was doing before
    private PlotRun? _unconfirmedRun;
    private PrinterStateInfo _beforeUnconfirmed = new();

    /// <summary>The last job started by this app, even if it has ended. Null when there has been none.</summary>
    public PlotRun? Run { get; private set; }

    /// <summary>A job is being sent: it can still be given up with <see cref="CancelAsync"/>.</summary>
    public bool IsStarting { get; private set; }

    /// <summary>
    /// The macros of the printer are made for 3D prints: pausing with them heats the nozzle, next to the pen. They are
    /// not used for a drawing, even if it was not started by this app.
    /// </summary>
    private bool IsPlotterJob(PrinterStateInfo status) => PlotJob.IsPlotFile(status.Filename) ||
        (Mode is PrinterHardwareMode.PenPlotter or PrinterHardwareMode.PenPlotterOutdated && status.ExtruderTarget == 0);

    /// <summary>Goes on following a job that was in progress when the app was closed, or connected to another printer.</summary>
    public void RestoreRun(PlotRun run) => _expectedRun = run;

    /// <summary>Until the printer answers nothing can be said of the job: it may have ended days ago.</summary>
    private void FindExpectedRun(PrinterStateInfo status)
    {
        bool isJobKnown = status.Link == PrinterLink.Ready || (status.Link == PrinterLink.KlipperStopped && status.Filename != "");
        if (_expectedRun == null || !isJobKnown) return;

        Run = _expectedRun;
        _expectedRun = null;
    }

    /// <summary>A job that seemed not to have started is followed as soon as the printer shows that it has.</summary>
    private void FindUnconfirmedRun(PrinterStateInfo status)
    {
        if (_unconfirmedRun is not PlotRun run || status.Link != PrinterLink.Ready) return;

        // The files sent by this app always have the same names: it could still be the job of before
        PrinterStateInfo before = _beforeUnconfirmed;
        bool isItsFile = status.Filename == run.Job.FileName && (status.FileSize == 0 || status.FileSize == run.Job.GCode.Length);
        bool isStarted = status.IsBusy || status.State != before.State || status.Filename != before.Filename
            || Math.Abs(status.JobSeconds - before.JobSeconds) > 0.5;
        if (!isItsFile || !isStarted) return;

        Run = run;
        _unconfirmedRun = null;
    }

    /// <summary>
    /// Sends a job and starts it. It is done only when the printer says that it is executing it. If it says so later,
    /// <see cref="Run"/> changes then.
    /// </summary>
    /// <param name="settings">The ones the job has been made with.</param>
    public async Task<OperationResult> StartAsync(PlotJob job, PlotterSettings settings)
    {
        OperationResult result = await RunAsync("Controllo della stampante", async (client, ct) =>
        {
            IsStarting = true;
            try
            {
                return await SendAsync(client, job, settings, ct);
            }
            finally
            {
                IsStarting = false;
            }
        });
        return Run?.Job == job ? OperationResult.Done() : result; // The last reading may have found it
    }

    private async Task<OperationResult> SendAsync(
        MoonrakerClient client, PlotJob job, PlotterSettings settings, CancellationToken ct)
    {
        await ReadAsync(client, ct, withMode: true);
        if ((StartProblem ?? _doubt) is string problem) return OperationResult.Failed(problem);

        Report("Invio del disegno");
        await client.UploadJobAsync(job.FileName, job.GCode, ct);

        // The copy can take some time: in the meanwhile the printer may have been used
        PrinterStateInfo before = await ReadAsync(client, ct);
        if ((StartProblem ?? _doubt) is string change) return OperationResult.Failed(change);
        if (IsAsleep)
        {
            Report(WakingActivity);
            OperationResult waking = await WakeAsync(client, before, settings, nozzle: null, ct);
            if (!waking.Success) return waking;
            before = Status;
        }
        if (before.HasSkippedMove) await SendMovesAsync(client, Realign(before), ct);

        // From here on it cannot be interrupted: what the printer has done must be known
        Report("Avvio del disegno");
        _unconfirmedRun = null;
        bool isAccepted = false;
        try
        {
            await client.StartJobAsync(job.FileName);
            isAccepted = true;
        }
        catch (MoonrakerException ex) when (ex.IsUncertain)
        {
            // The answer was lost: the state of the printer tells whether the job has started
        }

        for (DateTime end = DateTime.UtcNow + TimeSpan.FromSeconds(6); DateTime.UtcNow < end;)
        {
            await Task.Delay(300);
            PrinterStateInfo status = await client.GetStatusAsync();
            bool isStarted = status.Filename == job.FileName &&
                (status.IsBusy || (isAccepted && status.State is "complete" or "error"));
            if (!isStarted) continue;

            Run = new PlotRun(job, DateTime.UtcNow);
            Take(status);
            return OperationResult.Done();
        }
        _unconfirmedRun = new PlotRun(job, DateTime.UtcNow);
        _beforeUnconfirmed = before;
        return new OperationResult(false,
            "La stampante non ha confermato l'avvio. Se il lavoro è partito lo vedrai qui appena risponde, altrimenti puoi riprovare.", true);
    }

    /// <summary>
    /// Stops the drawing and lifts the pen, until <see cref="ResumeAsync"/>. The moves already read from the file are made
    /// anyway: it is done only when the pen is still.
    /// </summary>
    public Task<OperationResult> PauseAsync() => RunAsync("Pausa", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct);
        if (status.State != "printing") return OperationResult.Failed("La stampante non sta eseguendo nessun lavoro.");

        if (!IsPlotterJob(status))
        {
            await client.PauseJobAsync(ct);
            return OperationResult.Done();
        }

        await SendMovesAsync(
            client, new[] { "M25", $"SAVE_GCODE_STATE NAME={PausedState}", "G91", "G1 Z10 F800", "G90", "M400" }, ct);
        await ReadAsync(client, ct);
        return OperationResult.Done();
    });

    /// <summary>
    /// What may have changed while the drawing was paused with the motors off. Null when it can go on without asking.
    /// </summary>
    public string? ResumeDoubt => Status.State == "paused" && IsPlotterJob(Status) && IsAsleep ? ContactDoubt : null;

    /// <summary>Brings the pen back where it was and goes on.</summary>
    public Task<OperationResult> ResumeAsync(PlotterSettings settings) => RunAsync("Ripresa", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct);
        if (status.State != "paused") return OperationResult.Failed("La stampante non ha nessun lavoro in pausa.");

        if (IsPlotterJob(status) && !status.IsHomed)
        {
            if (Contact == null)
            {
                return OperationResult.Failed("Durante la pausa la stampante ha spento i motori e ha perso la posizione. Interrompi il lavoro, " +
                    "azzera gli assi e registra il contatto: poi potrai riprendere il disegno da dove si è fermato.");
            }
            if (_doubt is string doubt) return OperationResult.Failed(doubt);

            // It goes back above the point where it was: from there it can only go down
            Report(WakingActivity);
            OperationResult waking = await WakeAsync(client, status, settings, new Point2D(status.X, status.Y), ct);
            if (!waking.Success) return waking;
        }

        if (status.IsPausedByMacro || !IsPlotterJob(status))
        {
            await client.ResumeJobAsync(ct);
            // The pause made on the printer has heated the nozzle, which is next to the pen
            if (IsPlotterJob(status)) await client.SendGCodeAsync($"M104 S0\n{SetSpeed(status.SpeedPercent)}", ct: ct);
            return OperationResult.Done();
        }

        // Going back to the position of the pause also undoes the speed and the height chosen since then
        var commands = new List<string> { $"RESTORE_GCODE_STATE NAME={PausedState} MOVE=1 MOVE_SPEED=10", SetSpeed(status.SpeedPercent) };
        if (status.CorrectionZ is double correction)
        {
            commands.Add(FormattableString.Invariant($"SET_GCODE_OFFSET Z={correction:F6} MOVE=1 MOVE_SPEED=5"));
        }
        commands.Add("M24");
        await SendMovesAsync(client, commands, ct);
        return OperationResult.Done();
    });

    /// <summary>Why the speed of the job in progress cannot be changed, or null when it can.</summary>
    private string? SpeedProblem => Status.Link == PrinterLink.Ready && !Status.IsBusy
        ? "La stampante non sta eseguendo nessun lavoro."
        : Status.Link == PrinterLink.Ready && IsPlotterJob(Status) ? null : Status.BlockingReason;

    /// <summary>Why the job in progress cannot go faster, or slower. Null when it can.</summary>
    public string? FindSpeedProblem(bool isFaster) => SpeedProblem ?? (FindSpeed(Status, isFaster) != null ? null
        : isFaster ? "La velocità è già al massimo." : "La velocità è già al minimo.");

    /// <summary>The next speed, among the multiples of the step. Null when there are no others.</summary>
    private static int? FindSpeed(PrinterStateInfo status, bool isFaster)
    {
        int speed = (int)Math.Round(status.SpeedPercent); // On the screen of the printer it can be any number
        int next = isFaster ? (speed / SpeedStep + 1) * SpeedStep : (speed - 1) / SpeedStep * SpeedStep;
        next = Math.Clamp(next, MinSpeed, MaxSpeed);
        return (isFaster ? next > speed : next < speed) ? next : null;
    }

    private static string SetSpeed(double percent) => FormattableString.Invariant($"M220 S{percent:0}");

    private static string SetAcceleration(double acceleration) => FormattableString.Invariant($"M204 S{acceleration:0}");

    /// <summary>
    /// Changes by a step the speed of the job in progress, and only of that one. What the printer has already read from the
    /// file goes on as before: the change is seen after a few seconds.
    /// </summary>
    public Task<OperationResult> ChangeSpeedAsync(bool isFaster) => RunAsync("Regolazione della velocità", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct);
        if (FindSpeedProblem(isFaster) is string problem) return OperationResult.Failed(problem);

        await client.SendGCodeAsync(SetSpeed(FindSpeed(status, isFaster)!.Value), ct: ct);
        return OperationResult.Done();
    }, isStep: true);

    /// <summary>Stops the job of the printer for good, or gives up the one that is being sent.</summary>
    public Task<OperationResult> CancelAsync(PlotterSettings settings)
    {
        bool wasBusy = Activity != null;
        return RunAsync("Interruzione", async (client, ct) =>
        {
            PrinterStateInfo status = await ReadAsync(client, ct);
            if (status.Link != PrinterLink.Ready) return OperationResult.Failed(status.BlockingReason!);
            if (!status.IsBusy)
            {
                return OperationResult.Done(wasBusy ? "Operazione annullata." : "La stampante non sta eseguendo nessun lavoro.");
            }

            if (!IsPlotterJob(status))
            {
                await client.CancelJobAsync(ct);
                if ((await ReadAsync(client, ct)).IsBusy) await client.SendGCodeAsync("SDCARD_RESET_FILE", ct: ct);
                return OperationResult.Done("Lavoro interrotto.");
            }

            await client.SendGCodeAsync("SDCARD_RESET_FILE", ct: ct);
            Run?.Cancel();
            return await LeaveJobAsync(client, status.IsPausedByMacro, settings, ct);
        }, isInterrupting: true);
    }

    /// <summary>What the file of a drawing does at its end, and has not been able to do.</summary>
    private async Task<OperationResult> LeaveJobAsync(
        MoonrakerClient client, bool wasPausedByMacro, PlotterSettings settings, CancellationToken ct)
    {
        PrinterStateInfo status;
        try
        {
            status = await ReadAsync(client, ct);
            var commands = new List<string>();
            if (wasPausedByMacro) commands.AddRange(new[] { "CLEAR_PAUSE", "M104 S0" });
            commands.Add(SetSpeed(100));
            commands.Add(SetAcceleration(Motion.Accel));
            if (status.IsHomed) commands.AddRange(Lift(status, settings.RestZ, 10));
            commands.Add("M400");
            await SendMovesAsync(client, commands, ct);
        }
        catch (MoonrakerException ex)
        {
            return OperationResult.Failed($"Lavoro interrotto, ma la penna può essere ancora sul foglio. {ex.Message}");
        }

        try
        {
            await client.SendGCodeAsync("SET_FILAMENT_SENSOR SENSOR=filament_sensor ENABLE=1", ct: ct);
        }
        catch (MoonrakerException)
        {
            return OperationResult.Done("Lavoro interrotto. Il sensore del filamento è rimasto disattivato: torna attivo al prossimo riavvio.");
        }
        return OperationResult.Done(
            status.IsHomed ? "Lavoro interrotto: la penna è sollevata."
            : IsAsleep ? "Lavoro interrotto. La stampante ha spento i motori, ma ricorda l'altezza del foglio."
            : "Lavoro interrotto. La stampante ha spento i motori: prima di continuare azzera gli assi.");
    }
}
