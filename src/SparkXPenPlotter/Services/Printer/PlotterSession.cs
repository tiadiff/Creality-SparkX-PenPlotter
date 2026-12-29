using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>
/// What is known about the printer and everything that can be asked to it. The operations run one at a time and check
/// the state of the printer first, which can also be used from its own screen or by other programs.
/// To be used from a single thread.
/// </summary>
public sealed partial class PlotterSession
{
    private const int MissedReadingsAllowed = 2; // Normal with a weak Wi-Fi signal
    private static readonly TimeSpan ModeLifetime = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MacroLimit = TimeSpan.FromSeconds(60);

    private MoonrakerClient? _client;
    private DateTime _lastModeReading;
    private int _missedReadings;

    private CancellationTokenSource? _interruption;
    private TaskCompletionSource? _activityEnd;

    // Grows with every operation and connection: what was being read before is out of date
    private int _epoch;
    private int _pollingEpoch = -1;
    private bool _isCooling;

    /// <summary>Raised after every reading and when an operation begins, goes on or ends.</summary>
    public event Action? Changed;

    public PrinterAddress? Address => _client?.Address;
    public PrinterStateInfo Status { get; private set; } = new();
    public PrinterHardwareMode? Mode { get; private set; } // null until it has been read
    public MotionLimits Motion { get; private set; } = new();
    public PrinterFeatures Features { get; private set; } = new();

    /// <summary>The operation in progress, as text to show. Null when a new one can start.</summary>
    public string? Activity { get; private set; }

    /// <summary>The operation in progress is only a small move of the pen: what is asked now is done right after it.</summary>
    public bool IsStepping { get; private set; }

    public bool IsChangingMode { get; private set; }

    /// <summary>How many times the printer has heated the nozzle during a drawing, and it has been turned off from here.</summary>
    public int CooledNozzles { get; private set; }

    /// <summary>The 3D print that the printer has stopped by itself, because it is set up for the pen. Null when there is none.</summary>
    public string? RefusedPrint => Status is { Link: PrinterLink.Ready, State: "error" } && Status.ErrorMessage.Contains(KlipperConfig.PrintRefusal)
        ? Status.Filename
        : null;

    /// <summary>The user knows what the customized configuration of the printer does and wants to use it.</summary>
    public bool IsUnknownModeAccepted { get; private set; }

    /// <summary>A job of somebody else needs all the attention of the printer, and nothing is shown of it but its progress.</summary>
    public TimeSpan PollInterval => TimeSpan.FromSeconds(Status.IsBusy && Run?.IsActive != true ? 5 : 1.5);

    #region Connection & Readings

    /// <summary>Changes printer. Nothing is known about the new one until it answers.</summary>
    /// <param name="isSamePrinter">Only its address has changed: it may still have the contact registered.</param>
    public void Connect(PrinterAddress address, bool isSamePrinter = false)
    {
        if (address == Address || Activity != null) return;

        _client = new MoonrakerClient(address);
        _epoch++;
        _missedReadings = 0;
        Status = new PrinterStateInfo();
        Mode = null;
        Motion = new MotionLimits();
        Features = new PrinterFeatures();
        IsUnknownModeAccepted = false;
        Run = null;
        _expectedRun = null;
        _unconfirmedRun = null;
        _restPlace = null;
        if (ContactToKeep is PenContact contact)
        {
            RestoreContact(isSamePrinter ? contact with { PrinterHost = address.Host } : contact); // Good for its printer only
        }
        Changed?.Invoke();
    }

    /// <summary>Reads the printer, unless an operation is running: that one already does it.</summary>
    public async Task PollAsync()
    {
        if (_client is not MoonrakerClient client || Activity != null || _pollingEpoch == _epoch) return;

        int epoch = _epoch;
        _pollingEpoch = epoch;
        try
        {
            PrinterStateInfo status = await client.GetStatusAsync();
            RunningConfig? config = null;
            bool isModeDue = epoch == _epoch && IsModeReadingDue(status);
            if (isModeDue) config = await client.GetRunningConfigAsync();
            if (epoch != _epoch) return;

            Take(status);
            if (isModeDue) Take(config);
            if (IsHeatedByMistake(status) && !_isCooling) _ = CoolDownAsync(client, isDrawing: status.IsBusy);
            Changed?.Invoke();
        }
        finally
        {
            if (_pollingEpoch == epoch) _pollingEpoch = -1;
        }
    }

    /// <summary>
    /// A file for the pen never heats the nozzle: it has been a macro of the printer, which can also pause a drawing by itself,
    /// for example because its camera has mistaken the lines for a print gone wrong. A 3D print has heated the bed, and maybe the
    /// nozzle, just before being refused: nobody else would turn them off.
    /// </summary>
    private bool IsHeatedByMistake(PrinterStateInfo status) => status.Link == PrinterLink.Ready && (RefusedPrint != null
        ? status.ExtruderTarget > 0 || status.BedTarget > 0
        : status.ExtruderTarget > 0 && status.IsBusy && PlotJob.IsPlotFile(status.Filename));

    /// <summary>The pen and the paper are next to it. The macro may still be moving: the answer comes when it has finished.</summary>
    private async Task CoolDownAsync(MoonrakerClient client, bool isDrawing)
    {
        _isCooling = true;
        try
        {
            await client.SendGCodeAsync("M104 S0\nM140 S0", MacroLimit);
            if (isDrawing) CooledNozzles++;
            Changed?.Invoke();
        }
        catch (MoonrakerException)
        {
            // It is asked again at the next reading, as long as it is needed
        }
        finally
        {
            _isCooling = false;
        }
    }

    /// <summary>
    /// The configuration changes only when Klipper restarts, but the restart itself may go unnoticed. It is a heavy
    /// reading: during a job it is made only if the mode is not known at all.
    /// </summary>
    private bool IsModeReadingDue(PrinterStateInfo status)
    {
        if (status.Link != PrinterLink.Ready) return false;
        if (Status.Link != PrinterLink.Ready) return true;

        TimeSpan age = DateTime.UtcNow - _lastModeReading;
        if (Mode == null) return age > TimeSpan.FromSeconds(10);
        return !status.IsBusy && (age > ModeLifetime || (Status.IsHomed && !status.IsHomed));
    }

    private void Take(PrinterStateInfo status)
    {
        if (status.Link == PrinterLink.Unreachable)
        {
            if (Status.Link == PrinterLink.Ready && ++_missedReadings <= MissedReadingsAllowed) return;
        }
        else
        {
            _missedReadings = 0;
        }

        // When it answers again, the printer may have been restarted with a different configuration
        if (status.Link == PrinterLink.Ready && Status.Link != PrinterLink.Ready) ForgetMode();

        Status = status;
        FindExpectedRun(status);
        FindUnconfirmedRun(status);
        Run?.Update(status, DateTime.UtcNow);
        if (status.Link != PrinterLink.Ready) return;

        CheckContact(status);
    }

    /// <summary>The mode has to be read again, at the first chance.</summary>
    private void ForgetMode()
    {
        Mode = null;
        _lastModeReading = default;
    }

    private void Take(RunningConfig? config)
    {
        _lastModeReading = DateTime.UtcNow;
        if (config == null) return;

        Mode = config.Mode;
        Motion = config.Motion;
        Features = config.Features;
        if (Status.Link == PrinterLink.Ready) CheckContact(Status); // What is said by the last reading depends on the mode
    }

    /// <summary>Reads the printer during an operation, which cannot go on without knowing its state.</summary>
    private async Task<PrinterStateInfo> ReadAsync(MoonrakerClient client, CancellationToken ct, bool withMode = false)
    {
        PrinterStateInfo status = await client.GetStatusAsync(ct);
        Take(status);
        if (status.Link == PrinterLink.Unreachable)
        {
            throw new MoonrakerException("La stampante non risponde: controlla che sia accesa e collegata alla rete.");
        }

        if (withMode && status.Link == PrinterLink.Ready)
        {
            RunningConfig? config = await client.GetRunningConfigAsync(ct);
            Take(config);
            if (config == null) throw new MoonrakerException("La stampante non ha comunicato la sua configurazione: riprova.");
        }
        return status;
    }

    #endregion

    #region Operations

    /// <summary>Runs an operation and reads the printer again at its end, whatever the outcome.</summary>
    /// <param name="isStep">What is asked in the meantime waits for its end, instead of being refused.</param>
    /// <param name="isInterrupting">The operation in progress is given up. The printer completes what it is already doing.</param>
    private async Task<OperationResult> RunAsync(
        string activity, Func<MoonrakerClient, CancellationToken, Task<OperationResult>> operation,
        bool isStep = false, bool isInterrupting = false)
    {
        // There can be many waiting for the same end: after it, each one has to look at what the others have started
        while (_activityEnd is TaskCompletionSource previous && (IsStepping || isInterrupting))
        {
            if (isInterrupting) _interruption?.Cancel();
            await previous.Task;
        }

        if (_client is not MoonrakerClient client) return OperationResult.Failed("Scrivi prima l'indirizzo della stampante.");
        if (Activity != null) return OperationResult.Failed("Attendi la fine dell'operazione in corso.");

        using var interruption = new CancellationTokenSource();
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _interruption = interruption;
        _activityEnd = end;
        _epoch++;
        IsStepping = isStep;
        Report(activity);
        try
        {
            OperationResult result = await RunSafelyAsync(client, operation, interruption.Token);
            if (!interruption.IsCancellationRequested) Take(await client.GetStatusAsync());
            return result;
        }
        finally
        {
            _interruption = null;
            _activityEnd = null;
            Activity = null;
            IsStepping = false;
            end.SetResult();
            Changed?.Invoke();
        }
    }

    private static async Task<OperationResult> RunSafelyAsync(
        MoonrakerClient client, Func<MoonrakerClient, CancellationToken, Task<OperationResult>> operation, CancellationToken ct)
    {
        try
        {
            return await operation(client, ct);
        }
        catch (OperationCanceledException)
        {
            return OperationResult.Failed(""); // Whoever has interrupted it already knows
        }
        catch (MoonrakerException ex)
        {
            return new OperationResult(false, ex.Message, ex.IsUncertain);
        }
    }

    private void Report(string activity)
    {
        Activity = activity;
        Changed?.Invoke();
    }

    /// <summary>Waits for the end of a small move of the pen, if there is one in progress.</summary>
    public async Task WaitForStepAsync()
    {
        while (IsStepping) await _activityEnd!.Task;
    }

    /// <summary>Runs commands that include relative moves. If one is refused, the absolute mode is restored anyway.</summary>
    private async Task SendMovesAsync(
        MoonrakerClient client, IEnumerable<string> commands, CancellationToken ct, TimeSpan? limit = null)
    {
        try
        {
            await client.SendGCodeAsync(string.Join('\n', commands), limit, ct);
        }
        catch (MoonrakerException)
        {
            try
            {
                await client.SendGCodeAsync("G90", ct: ct);
            }
            catch (MoonrakerException)
            {
                // The first failure is the one to show
            }
            throw;
        }
        finally
        {
            _settledAt = DateTime.UtcNow + SettlingTime;
        }
    }

    #endregion

    #region Printer

    public async Task<OperationResult> SwitchModeAsync(PrinterHardwareMode mode)
    {
        IsChangingMode = true;
        try
        {
            return await RunAsync("Preparazione della stampante", async (client, ct) =>
            {
                // A stopped Klipper is accepted: writing the configuration again can be the way to repair it
                PrinterStateInfo status = await ReadAsync(client, ct);
                if (status.Link != PrinterLink.KlipperStopped && status.BlockingReason is string problem)
                {
                    return OperationResult.Failed(problem);
                }

                ForgetMode(); // Whatever happens from here on
                var switcher = new HardwareModeSwitcher(client, Report, ct);
                OperationResult result = mode == PrinterHardwareMode.PenPlotter
                    ? await switcher.SetPenPlotterAsync()
                    : await switcher.Set3DPrintingAsync();

                Take(await client.GetStatusAsync(ct));
                Take(await client.GetRunningConfigAsync(ct));
                return result;
            });
        }
        finally
        {
            IsChangingMode = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Compares the printer with what the pen needs. It only reads: it can be done also while the printer is working.</summary>
    /// <param name="onFinished">Receives what has been found, if the printer has answered.</param>
    public Task<OperationResult> CheckPrinterAsync(PlotterSettings settings, Action<PrinterReport> onFinished) =>
        RunAsync("Controllo della stampante", async (client, ct) =>
        {
            await ReadAsync(client, ct);
            onFinished(await PrinterCheck.LookAsync(client, settings, ct));
            return OperationResult.Done();
        });

    public void AcceptUnknownMode()
    {
        IsUnknownModeAccepted = true;
        Changed?.Invoke();
    }

    public Task<OperationResult> RestartKlipperAsync() => RunAsync("Riavvio di Klipper", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct);
        if (status.Link == PrinterLink.Ready && status.IsBusy) return OperationResult.Failed(status.BlockingReason!);

        return await client.RestartKlipperAsync(ct: ct)
            ? OperationResult.Done("Klipper è di nuovo attivo.")
            : OperationResult.Failed("Klipper non è ripartito: spegni e riaccendi la stampante.");
    });

    /// <summary>Stops the printer at once, whatever it is doing and whatever this app was asking it.</summary>
    public async Task<OperationResult> EmergencyStopAsync()
    {
        if (_client is not MoonrakerClient client) return OperationResult.Failed("Nessuna stampante collegata.");

        Task stopping = client.EmergencyStopAsync();
        return await RunAsync("Arresto di emergenza", async (_, ct) =>
        {
            try
            {
                await stopping;
            }
            catch (MoonrakerException ex)
            {
                // A printer that has stopped at once may not be able to answer
                if ((await client.GetStatusAsync(ct)).Link != PrinterLink.KlipperStopped)
                {
                    return OperationResult.Failed($"Arresto NON confermato: usa l'interruttore della stampante! ({ex.Message})");
                }
            }
            return OperationResult.Done("Stampante arrestata: motori e riscaldatori sono spenti. Per riprendere riavvia Klipper.");
        }, isInterrupting: true);
    }

    #endregion
}
