using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

// The pen: how it is moved and how the printer learns the height of the paper
public sealed partial class PlotterSession
{
    /// <summary>
    /// Added to the contact height. The offset it leaves on the printer cannot be the one left by a Home Z or by a file
    /// started by hand, which would otherwise be taken for this contact.
    /// </summary>
    private const double ContactMark = 0.003;

    // Machine height given to a pen whose real one is not known, as the plotter Home Z does: from here it can go down
    private const double UnknownZ = 30;

    // Machine X and Y given to the nozzle just before homing them (mm): if they are still these, nothing has moved
    private const double UnhomedXY = 1.23;

    // Below this machine height (mm) the firmware of the SparkX i7 stops by itself, whatever its configuration allows, and says nothing.
    // Under the paper there has to be room for the corrections, and for a pen a little shorter than the one of before
    private const double LowestZ = -2;
    private const double RoomUnderPaper = 3;

    private const double LeastIdleTimeout = 7200; // s: after this time without moves the motors can be turned off
    private static readonly TimeSpan HomingLimit = TimeSpan.FromSeconds(150);

    // Limits of the fine correction (mm): beyond them something else is wrong
    private const double MinAdjustment = -0.5;
    private const double MaxAdjustment = 1;

    private const double MaxPenOffset = 200;

    // With the motors off (mm): how much the pen is lifted at least before homing X and Y, so that the motor of Z holds it,
    // and how much more the macros of the printer may lift it
    private const double MinWakingLift = 2;
    private const double MaxMacroLift = 20;

    // The macros that home X and Y may load the shape of the bed: until it is thrown away again, the height read depends on the place (mm)
    private const double BedUnevenness = 0.5;
    private const string WakingActivity = "Azzeramento di X e Y";

    // Steps asked while the pen is moving are added up. Going down they have to be few: it could hit the bed
    private const double SmallStep = 1;
    private const double MaxPendingStep = 10;
    private const double MaxPendingDescent = 3;

    private readonly record struct Shift(double X, double Y, double Z);

    private PenContact? _contact;

    // A contact that the next readings have to confirm, with the doubt to show if they do
    private PenContact? _expectedContact;
    private string? _expectedDoubt;

    // Since the contact was registered, or confirmed by the user
    private string? _doubt; // Something has happened that can have changed the height of the paper
    private bool _hasSlept; // The motors have been turned off: only a hand can have moved the pen

    // With the motors off: the heights the pen can have when the printer knows again where it is. With any other one the
    // printer has been told a height that is not the real one
    private (double Min, double Max)? _wakingZ;

    private Shift? _pendingShift;
    private bool _canAddSteps; // To the move in progress

    /// <summary>The height of the paper registered on this printer. Null when it has to be registered.</summary>
    public PenContact? Contact => _contact;

    /// <summary>The contact to restore when the app is opened again: the printer may keep it in the meantime.</summary>
    public PenContact? ContactToKeep => _contact ?? _expectedContact;

    /// <summary>
    /// The printer has turned the motors off, as the SparkX i7 does at the end of a job. It no longer knows where the pen is,
    /// but it still has the height of the paper: only X and Y have to be homed again.
    /// </summary>
    public bool IsAsleep => Contact != null && !Status.IsHomed;

    /// <summary>Why the contact may no longer be right, although the printer still has it. The user has to confirm it.</summary>
    public string? ContactDoubt => _doubt ?? (_hasSlept ? DescribeSleep(Contact!) : null);

    /// <summary>The only doubt is that the motors have been turned off, and nothing says that the pen has been moved.</summary>
    public bool HasOnlySlept => _hasSlept && _doubt == null;

    #region What can be done

    /// <summary>What does not go with a pen in a customized configuration, even if the user wants to use it as it is.</summary>
    public string? ConfigurationProblem => Mode == PrinterHardwareMode.Unknown && Features.HasForcedLeveling
        ? "La stampante tocca il piatto prima di eseguire un file (forced_leveling, in printer.cfg): con la penna montata la schiaccerebbe. " +
            "Premi «Prepara plotter» per impedirlo."
        : null;

    /// <summary>Why this printer cannot be used with the pen now, or null when it can.</summary>
    public string? PenProblem => Status.BlockingReason ?? ConfigurationProblem ?? Mode switch
    {
        PrinterHardwareMode.PenPlotter => null,
        PrinterHardwareMode.Unknown when IsUnknownModeAccepted => null,
        PrinterHardwareMode.Unknown => "La stampante ha una configurazione personalizzata: premi «Prepara plotter», " +
            "oppure «Usa la configurazione attuale» se sai che la sua Home Z non tocca il piatto.",
        PrinterHardwareMode.PenPlotterOutdated => "La protezione della penna presente sulla stampante non è completa: " +
            "premi «Prepara plotter» per aggiornarla.",
        PrinterHardwareMode.ThreeDPrinting => "La stampante è in modalità stampa 3D: la sua Home Z schiaccerebbe la penna " +
            "contro il piatto. Premi «Prepara plotter».",
        _ => "Lettura della configurazione della stampante: attendi qualche secondo."
    };

    /// <summary>Home Z is asked only when it is certain that it does not touch the bed.</summary>
    public string? HomeProblem => PenProblem ?? (Mode == PrinterHardwareMode.PenPlotter
        ? null
        : "La stampante ha una configurazione personalizzata: azzera gli assi dal suo schermo.");

    public string? MoveProblem => PenProblem ?? (
        Status.IsHomed ? null
        : IsAsleep ? "La stampante ha spento i motori, ma ricorda l'altezza del foglio. Per muovere la penna premi «Riaccendi motori»; " +
            "per disegnare non serve."
        : "La stampante non conosce la sua posizione: azzera prima gli assi.");

    /// <summary>Why the pen cannot be brought aside, or null when it can. The motors are turned on again when needed.</summary>
    public string? ParkProblem => IsAsleep ? PenProblem : MoveProblem;

    /// <summary>Why nothing can be drawn now, or null when it can. The motors are turned on again when needed.</summary>
    public string? StartProblem => ParkProblem ?? (Contact != null
        ? null
        : "La stampante non conosce l'altezza del foglio: abbassa la penna finché la punta lo sfiora, poi registra il contatto.");

    public string? AdjustProblem
    {
        get
        {
            if (Contact == null) return "Registra prima il contatto con il foglio.";
            if (Mode != PrinterHardwareMode.PenPlotter) return "La regolazione fine è disponibile solo in modalità plotter.";
            if (Status.Link != PrinterLink.Ready || !Status.IsBusy) return ParkProblem;
            if (!IsPlotterJob(Status)) return Status.BlockingReason;
            return Status.State == "paused" && Status.IsPausedByMacro
                ? "Riprendi il disegno per regolare l'altezza: la pausa è stata chiesta alla stampante, che poi rimette quella di prima."
                : null;
        }
    }

    /// <summary>
    /// The pen is still as high as Home Z or the change of pen have left it: it cannot be touching the paper, unless it was
    /// lowered by hand.
    /// </summary>
    public bool IsPenStillUp => Mode == PrinterHardwareMode.PenPlotter && Contact == null && Status.Z > UnknownZ - 0.05;

    #endregion

    #region Contact

    /// <summary>Takes a contact registered some time ago. It is used only if the printer still has it.</summary>
    public void RestoreContact(PenContact contact)
    {
        ForgetContact();
        _expectedContact = contact;
        _expectedDoubt = $"Il contatto con il foglio è stato registrato {DescribeTime(contact)}: " +
            "se da allora hai cambiato la penna o il foglio, registralo di nuovo.";
    }

    private static string DescribeTime(PenContact contact)
    {
        string day = contact.RegisteredAt.Date == DateTime.Today ? "oggi" : $"il {contact.RegisteredAt:dd/MM}";
        return $"{day} alle {contact.RegisteredAt:HH:mm}";
    }

    private string DescribeSleep(PenContact contact) => IsAsleep
        ? "La stampante ha spento i motori: prima di cominciare azzera X e Y da sola e usa l'altezza del foglio registrata " +
            $"{DescribeTime(contact)}. " +
            "Se hai cambiato la penna o il foglio, o spostato la penna in altezza, azzera gli assi e registra di nuovo il contatto."
        : $"Dopo la registrazione del contatto, {DescribeTime(contact)}, la stampante ha spento i motori. " +
            "Se hai cambiato la penna o il foglio, o spostato la penna in altezza, registralo di nuovo.";

    /// <summary>The user has checked that the contact is still right.</summary>
    public void ConfirmContact()
    {
        _doubt = null;
        _hasSlept = false;
        Changed?.Invoke();
    }

    /// <summary>Checks what a reading says about the contact: it can be lost, or no longer certain.</summary>
    private void CheckContact(PrinterStateInfo status)
    {
        if (_expectedContact is PenContact expected && expected.PrinterHost == Address?.Host && expected.IsKeptBy(status))
        {
            if (_contact?.RegisteredAt != expected.RegisteredAt) _hasSlept = false; // Otherwise only its height has been corrected
            _contact = expected;
            _doubt = Run?.IsActive == true ? null : _expectedDoubt; // While a job of this app is in progress nobody changes the pen
            _expectedContact = null;
        }
        if (_contact?.IsKeptBy(status) != true || !IsHeightKept(status)) LoseContact();

        DateTime now = DateTime.UtcNow;
        if (status.IsBusy)
        {
            if (!PlotJob.IsPlotFile(status.Filename)) Doubt($"Dopo la registrazione del contatto la stampante ha eseguito {status.Filename}");
            _restPlace = null;
            _settledAt = now + SettlingTime; // At the end of a job the printer may still move
            return;
        }

        var place = new Shift(status.X, status.Y, status.Z);
        if (_restPlace is Shift before && now > _settledAt && IsMoved(before, place))
        {
            Doubt("Dopo la registrazione del contatto la stampante è stata mossa da un altro comando");
        }
        _restPlace = place;
    }

    /// <summary>
    /// Follows the motors when they are turned off and on again, with a contact registered. Returns false if the printer may
    /// have a height of the pen that is not the real one.
    /// </summary>
    private bool IsHeightKept(PrinterStateInfo status)
    {
        if (_wakingZ is (double min, double max) && status.HomedAxes.Contains('z') && (status.Z < min || status.Z > max)) return false;
        if (status.IsHomed)
        {
            _wakingZ = null;
            return true;
        }

        // With a customized configuration nobody knows what homing X and Y does to the pen
        if (Mode is not (null or PrinterHardwareMode.PenPlotter)) return false;

        if (_wakingZ == null)
        {
            _wakingZ = (status.Z - BedUnevenness, status.Z + MaxMacroLift);
            _hasSlept = true;
        }
        return true;
    }

    private void Doubt(string reason)
    {
        if (_contact == null || _doubt != null) return;
        _doubt = $"{reason}: se hai azzerato gli assi o cambiato la penna o il foglio, registralo di nuovo.";
    }

    private static bool IsMoved(Shift from, Shift to) =>
        Math.Abs(to.X - from.X) > 0.05 || Math.Abs(to.Y - from.Y) > 0.05 || Math.Abs(to.Z - from.Z) > 0.05;

    /// <summary>
    /// Registers the current position of the pen, which has to be touching the paper, and lifts it.
    /// </summary>
    /// <param name="onRegistered">
    /// Called before anything else can be asked, so that no job starts from the pen of before. If the tip is on a known point
    /// of the sheet it receives its position relative to the nozzle: drawings will be placed starting from there.
    /// </param>
    public Task<OperationResult> RegisterContactAsync(
        PlotterSettings settings, TouchPoint point, Action<Point2D?> onRegistered) => RunAsync("Registrazione del contatto", async (client, ct) =>
    {
        await ReadAsync(client, ct, withMode: true);
        if (MoveProblem is string problem) return OperationResult.Failed(problem);

        await client.SendGCodeAsync(KlipperConfig.FlatBedCommand, ct: ct); // The jobs do the same: nothing moves, only the height read changes
        PrinterStateInfo status = await ReadAsync(client, ct);
        if (MoveProblem is string trouble) return OperationResult.Failed(trouble);

        Point2D? penOffset = null;
        if (settings.FindTouchPoint(point) is Point2D tip)
        {
            penOffset = new Point2D(Math.Round(tip.X - status.X, 2), Math.Round(tip.Y - status.Y, 2));
            if (Math.Max(Math.Abs(penOffset.Value.X), Math.Abs(penOffset.Value.Y)) > MaxPenOffset)
            {
                return OperationResult.Failed("La penna è troppo lontana dal foglio: controlla le misure del piatto e del foglio.");
            }
        }

        var commands = new List<string>(Realign(status));
        double height = status.Z;
        bool isPlotter = Mode == PrinterHardwareMode.PenPlotter;
        if (isPlotter)
        {
            if (height < FindLowestZ(status) + RoomUnderPaper)
            {
                commands.AddRange(DeclareUnknownHeight());
                height = UnknownZ;
            }
            commands.Add("SET_GCODE_OFFSET Z=0"); // The correction of the previous contact
        }
        double contactZ = PlotterSettings.ContactZ + ContactMark;
        commands.Add("G90");
        commands.Add(FormattableString.Invariant($"G92 Z{contactZ:F3}"));
        commands.Add(FormattableString.Invariant($"G1 Z{settings.TravelZ:F2} F800"));
        commands.Add("M400");

        OperationResult change;
        try
        {
            var contact = new PenContact(client.Address.Host, height - contactZ, DateTime.Now) { Point = point };
            change = await ChangeContactAsync(client, commands, contact, doubt: null, ct);
        }
        catch (MoonrakerException)
        {
            _expectedContact = null; // Confirmed later, it would come without the position of the pen
            throw;
        }
        if (!change.Success) return change;
        onRegistered(penOffset);

        if (isPlotter && Features.IdleTimeout < LeastIdleTimeout)
        {
            try
            {
                // Klipper turns the motors off after ten minutes, unless told otherwise. The SparkX i7 already waits much longer
                await client.SendGCodeAsync(FormattableString.Invariant($"SET_IDLE_TIMEOUT TIMEOUT={LeastIdleTimeout:0}"), ct: ct);
            }
            catch (MoonrakerException)
            {
                // The contact is good anyway, only for less time
            }
        }
        return OperationResult.Done("Contatto registrato: la penna è stata sollevata.");
    });

    /// <summary>Corrects the height of the pen while drawing or between two drawings. Negative values press more on the paper.</summary>
    public Task<OperationResult> AdjustHeightAsync(double delta) => RunAsync("Regolazione dell'altezza", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct);
        if (AdjustProblem is string problem) return OperationResult.Failed(problem);

        PenContact contact = Contact!;
        double adjustment = Math.Round(contact.Adjustment + delta, 3);
        if (adjustment is < MinAdjustment or > MaxAdjustment)
        {
            return OperationResult.Failed("La correzione è già al limite: registra di nuovo il contatto con il foglio.");
        }

        string move = status.IsHomed ? " MOVE=1 MOVE_SPEED=5" : ""; // With the motors off the pen will go there at the next drawing
        return await ChangeContactAsync(
            client,
            Realign(status).Append(FormattableString.Invariant($"SET_GCODE_OFFSET Z_ADJUST={delta:F3}{move}")),
            contact with { OffsetZ = contact.OffsetZ + delta, Adjustment = adjustment },
            _doubt, ct);
    }, isStep: true);

    /// <summary>Runs commands that change the height of the paper, and checks that the printer has the expected one.</summary>
    private async Task<OperationResult> ChangeContactAsync(
        MoonrakerClient client, IEnumerable<string> commands, PenContact contact, string? doubt, CancellationToken ct)
    {
        _expectedContact = contact;
        _expectedDoubt = doubt;
        MoonrakerException? missingAnswer = null;
        try
        {
            await SendMovesAsync(client, commands, ct);
        }
        catch (MoonrakerException ex) when (ex.IsUncertain)
        {
            missingAnswer = ex; // The height the printer has now tells whether the commands have arrived
        }
        catch (MoonrakerException)
        {
            _expectedContact = null;
            throw;
        }

        await ReadAsync(client, ct);
        if (_contact == contact) return OperationResult.Done();
        if (missingAnswer != null) throw missingAnswer;
        return OperationResult.Failed("La stampante non ha confermato l'altezza del foglio: registra di nuovo il contatto.");
    }

    #endregion

    #region Moves

    /// <summary>Homes the axes, which in plotter mode never lowers the pen, and brings its tip above a point of the sheet.</summary>
    public Task<OperationResult> HomeAsync(PlotterSettings settings, Point2D tip) => RunAsync("Azzeramento degli assi", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct, withMode: true);
        if (HomeProblem is string problem) return OperationResult.Failed(problem);

        // A 3D print may have left the heaters on: next to the pen they are not needed. The tip may be on the paper: it is lifted
        // before any horizontal move. The offset of the contact is removed, because the macros of the printer may contain heights
        // written without thinking of it
        var commands = new List<string> { "M104 S0", "M140 S0", KlipperConfig.FlatBedCommand };
        if (status.HomedAxes.Contains('z'))
        {
            commands.AddRange(Realign(status));
            commands.Add("SET_GCODE_OFFSET Z=0");
            commands.Add(FormattableString.Invariant($"G92 Z{status.Z:F3}"));
            commands.AddRange(Lift(status, settings.RestZ, 10));
        }
        else
        {
            commands.Add("SET_KINEMATIC_POSITION Z=25 SET_HOMED=Z");
            commands.Add("SET_GCODE_OFFSET Z=0");
            commands.Add("G92 Z25");
            commands.AddRange(MoveBy(new Shift(0, 0, 5)));
        }
        commands.AddRange(ForgetXY());
        commands.Add(KlipperConfig.PlotterHomeCommand);
        commands.Add(KlipperConfig.FlatBedCommand); // Some macros load the shape of the bed after homing
        commands.Add("M400");

        ForgetContact();
        await SendMovesAsync(client, commands, ct, HomingLimit);
        if (!await AreAxesHomedAsync(client, ct)) return await GiveUpHomingAsync(client, ct);

        Point2D nozzle = Reach(settings.NozzleFor(tip), settings, status);
        await SendMovesAsync(client, new[] { "G90", MoveTo(nozzle), "M400" }, ct);
        return OperationResult.Done("Assi azzerati: la penna è sollevata sopra il foglio.");
    });

    /// <summary>
    /// The macros of the printer remember which axes they have homed, but not that the motors have been turned off: with an old
    /// memory they would move an axis before homing it, which Klipper refuses, or lift the pen without telling it to anyone.
    /// Only what this printer has is changed.
    /// </summary>
    private IEnumerable<string> SetAxisFlags(int value, params string[] names) => names.Where(name => Features.AxisFlags.Contains(name))
        .Select(name => $"SET_GCODE_VARIABLE MACRO={KlipperConfig.AxisFlagsMacro} VARIABLE={name} VALUE={value}");

    /// <summary>What is known about X and Y is thrown away, so that homing them leaves a sign.</summary>
    private IEnumerable<string> ForgetXY() =>
        SetAxisFlags(0, "x_ready", "y_ready").Append(FormattableString.Invariant($"SET_KINEMATIC_POSITION X={UnhomedXY} Y={UnhomedXY} SET_HOMED=Z"));

    /// <summary>
    /// Whether X and Y have really been homed. While its motors are starting the printer takes the command, does nothing and does
    /// not say it: the nozzle is still where it has been told to be, and the macros that remember it do not have those axes.
    /// </summary>
    private async Task<bool> AreAxesHomedAsync(MoonrakerClient client, CancellationToken ct)
    {
        PrinterStateInfo status = await ReadAsync(client, ct);
        bool isStill = Math.Abs(status.X - UnhomedXY) < 0.001 && Math.Abs(status.Y - UnhomedXY) < 0.001;
        if (!status.IsHomed || isStill) return false;

        string[] flags = new[] { "x_ready", "y_ready" }.Where(name => Features.AxisFlags.Contains(name)).ToArray();
        if (flags.Length == 0) return true;

        IReadOnlyDictionary<string, double> values = await client.ReadAxisFlagsAsync(ct);
        return flags.All(flag => values.GetValueOrDefault(flag) == 1);
    }

    /// <summary>
    /// The printer has been told where the pen is, and may believe that the other axes are homed too: with the motors off it knows
    /// again that they are not.
    /// </summary>
    private async Task<OperationResult> GiveUpHomingAsync(MoonrakerClient client, CancellationToken ct)
    {
        await SendMovesAsync(client, new[] { "M84" }, ct);
        return OperationResult.Failed("La stampante non ha azzerato gli assi. Se l'hai appena accesa, o se Klipper è appena ripartito, attendi " +
            "qualche secondo e riprova.");
    }

    /// <summary>
    /// Another pen has been mounted: the height of the paper registered with the one of before is no longer good, whatever the
    /// printer answers. Brings the new tip above the point of the sheet where it will be lowered.
    /// </summary>
    public Task<OperationResult> ChangePenAsync(PlotterSettings settings, Point2D tip) => RunAsync("Spostamento della penna", async (client, ct) =>
    {
        PrinterStateInfo status;
        try
        {
            status = await ReadAsync(client, ct);
            if (IsAsleep && PenProblem == null)
            {
                await WakeAsync(client, status, settings, nozzle: null, ct);
                status = Status;
            }
        }
        finally
        {
            ForgetContact();
        }
        if (MoveProblem != null) return OperationResult.Done(); // The next step says what to do

        // The new pen may stick out more than the other
        var commands = new List<string>(Lift(status, settings.RestZ, 5));
        if (Mode == PrinterHardwareMode.PenPlotter)
        {
            commands.Add("SET_GCODE_OFFSET Z=0");
            commands.AddRange(DeclareUnknownHeight());
        }
        commands.Add("G90");
        commands.Add(MoveTo(Reach(settings.NozzleFor(tip), settings, status)));
        commands.Add("M400");
        await SendMovesAsync(client, commands, ct);
        return OperationResult.Done();
    });

    private void ForgetContact()
    {
        LoseContact();
        _expectedContact = null;
    }

    private void LoseContact()
    {
        _contact = null;
        _doubt = null;
        _hasSlept = false;
        _wakingZ = null;
    }

    /// <summary>
    /// Turns the motors on again without losing the height of the paper, and brings the tip above a point of the sheet.
    /// </summary>
    public Task<OperationResult> WakeAsync(PlotterSettings settings, Point2D tip) => RunAsync(WakingActivity, async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct, withMode: true);
        if (StartProblem is string problem) return OperationResult.Failed(problem);
        if (!IsAsleep) return OperationResult.Done();

        OperationResult waking = await WakeAsync(client, status, settings, Reach(settings.NozzleFor(tip), settings, status), ct);
        return waking.Success
            ? OperationResult.Done("Motori accesi: l'altezza del foglio è rimasta quella registrata.")
            : waking;
    });

    /// <summary>
    /// With the motors off: homes X and Y again. The height is the one the printer had before, as nothing has moved the pen,
    /// which may still be on the paper: it is lifted first.
    /// </summary>
    /// <param name="nozzle">Where the nozzle has to go at the end, if anywhere.</param>
    private async Task<OperationResult> WakeAsync(
        MoonrakerClient client, PrinterStateInfo status, PlotterSettings settings, Point2D? nozzle, CancellationToken ct)
    {
        double height = Math.Max(Contact!.OffsetZ + settings.RestZ, status.Z + MinWakingLift);
        double rise = Math.Max(0, Math.Min(height, status.Limits?.MaxZ ?? height) - status.Z);

        var commands = new List<string>();
        commands.Add("SET_KINEMATIC_POSITION SET_HOMED=Z"); // At the height it already has
        if (rise > 0.005) commands.AddRange(MoveBy(new Shift(0, 0, rise)));
        commands.AddRange(SetAxisFlags(1, "z_ready", "z_moved"));
        commands.AddRange(ForgetXY());
        commands.Add("G28 X Y");
        commands.Add(KlipperConfig.FlatBedCommand);
        commands.Add("M400");

        double lifted = status.Z + rise;
        _wakingZ = (status.Z - BedUnevenness, lifted + MaxMacroLift); // Wherever it stops, if something goes wrong
        await SendMovesAsync(client, commands, ct, HomingLimit);

        _wakingZ = (lifted - BedUnevenness, lifted + MaxMacroLift);
        bool isHomed = await AreAxesHomedAsync(client, ct);
        if (Contact == null) return OperationResult.Failed("La stampante non ha confermato l'altezza del foglio: registra di nuovo il contatto.");
        if (!isHomed) return await GiveUpHomingAsync(client, ct); // The height of the paper is still good
        if (nozzle is not Point2D place) return OperationResult.Done();

        await SendMovesAsync(client, new[] { "G90", MoveTo(place), "M400" }, ct);
        await ReadAsync(client, ct);
        return OperationResult.Done();
    }

    /// <summary>Moves the pen by a step. The steps asked while it is moving are added up and made together.</summary>
    public async Task<OperationResult> JogAsync(PlotterSettings settings, double dx, double dy, double dz)
    {
        var step = new Shift(dx, dy, dz);
        if (_canAddSteps) return AddPendingStep(step);

        return await RunAsync("Movimento", async (client, ct) =>
        {
            _canAddSteps = true;
            _pendingShift = step;
            try
            {
                while (_pendingShift is Shift shift)
                {
                    _pendingShift = null;
                    PrinterStateInfo status = await ReadAsync(client, ct);
                    if (MoveProblem is string problem) return OperationResult.Failed(problem);

                    OperationResult result = await MoveWithinLimitsAsync(client, status, settings, shift, ct);
                    if (!result.Success) return result;
                }
                return OperationResult.Done();
            }
            finally
            {
                _canAddSteps = false;
                _pendingShift = null;
            }
        }, isStep: true);
    }

    private OperationResult AddPendingStep(Shift step)
    {
        if (step.Z < -SmallStep) return OperationResult.Failed("Prima di scendere ancora così tanto attendi che la penna si fermi.");

        static double Add(double pending, double more, double lowest = -MaxPendingStep) =>
            Math.Clamp(pending + more, lowest, MaxPendingStep);
        Shift pending = _pendingShift ?? default;
        _pendingShift = new Shift(Add(pending.X, step.X), Add(pending.Y, step.Y), Add(pending.Z, step.Z, -MaxPendingDescent));
        return OperationResult.Done();
    }

    private async Task<OperationResult> MoveWithinLimitsAsync(
        MoonrakerClient client, PrinterStateInfo status, PlotterSettings settings, Shift shift, CancellationToken ct)
    {
        AxisLimits limits = status.Limits?.Over(settings) ?? throw new MoonrakerException("La stampante non ha comunicato i limiti degli assi.");
        var commands = new List<string>(Realign(status));
        double z = status.Z;
        double minZ = FindLowestZ(status);
        if (Contact is PenContact contact && shift.Z < 0)
        {
            // A step stops where the paper is. A new pen may have to go lower than the previous one, but only a little at a time
            double paperZ = contact.OffsetZ + PlotterSettings.ContactZ;
            if (z > paperZ + 0.01)
            {
                minZ = Math.Max(minZ, paperZ);
            }
            else if (shift.Z < -SmallStep)
            {
                return OperationResult.Failed("La punta è già all'altezza registrata per il foglio: per scendere ancora usa passi brevi.");
            }
        }
        else if (Mode == PrinterHardwareMode.PenPlotter && z + shift.Z < minZ)
        {
            // The height given by Home Z is only a number: the paper can be further down
            commands.AddRange(DeclareUnknownHeight());
            z = UnknownZ;
        }

        var allowed = new Shift(
            Limit(status.X, shift.X, limits.MinX, limits.MaxX),
            Limit(status.Y, shift.Y, limits.MinY, limits.MaxY),
            Limit(z, shift.Z, minZ, limits.MaxZ));
        if (allowed == default)
        {
            return OperationResult.Failed("Fine corsa: la stampante non può andare oltre in questa direzione." +
                (shift.Z < 0 ? " Per abbassare ancora la penna azzera di nuovo gli assi." : ""));
        }

        commands.AddRange(MoveBy(allowed));
        commands.Add("M400");
        await SendMovesAsync(client, commands, ct);
        return OperationResult.Done();
    }

    /// <summary>The part of a step that stays within the limits: nothing when the axis is already beyond them.</summary>
    private static double Limit(double position, double step, double min, double max)
    {
        double allowed = step > 0
            ? Math.Clamp(step, 0, Math.Max(0, max - position))
            : Math.Clamp(step, Math.Min(0, min - position), 0);
        return Math.Abs(allowed) < 0.005 ? 0 : allowed;
    }

    /// <summary>Brings the tip above a point of the sheet. If it is already there, the pen does not move.</summary>
    public Task<OperationResult> MoveAboveAsync(PlotterSettings settings, Point2D tip) => RunAsync("Spostamento della penna", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct);
        if (MoveProblem is string problem) return OperationResult.Failed(problem);

        Point2D nozzle = Reach(settings.NozzleFor(tip), settings, status);
        if (!IsAt(nozzle, status))
        {
            await MoveLiftedAsync(client, status, nozzle, settings.TravelZ + 5, 5, ct);
        }
        return OperationResult.Done();
    });

    /// <summary>Lifts the pen and leaves it out of the way, to change the sheet or the pen.</summary>
    public Task<OperationResult> ParkAsync(PlotterSettings settings) => RunAsync("Parcheggio della penna", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct);
        if (ParkProblem is string problem) return OperationResult.Failed(problem);

        Point2D nozzle = Reach(settings.ParkingPlace, settings, status);
        if (IsAsleep) return await WakeAsync(client, status, settings, nozzle, ct);
        await MoveLiftedAsync(client, status, nozzle, settings.RestZ, IsAt(nozzle, status) ? 0 : 10, ct);
        return OperationResult.Done();
    });

    /// <summary>Draws a line on the sheet, to see how the pen writes, and leaves it out of the way.</summary>
    public Task<OperationResult> TryPenAsync(
        PlotterSettings settings, Point2D from, Point2D to) => RunAsync("Prova della penna", async (client, ct) =>
    {
        PrinterStateInfo status = await ReadAsync(client, ct, withMode: true);
        if ((StartProblem ?? _doubt) is string problem) return OperationResult.Failed(problem);

        Point2D start = settings.NozzleFor(from);
        Point2D end = settings.NozzleFor(to);
        bool isReached = new[] { start, end }.All(nozzle => nozzle.DistanceTo(Reach(nozzle, settings, status)) < 0.01);
        if (!isReached)
        {
            return OperationResult.Failed("La penna non arriva nel margine davanti del foglio: non si può provare lì.");
        }
        if (IsAsleep)
        {
            OperationResult waking = await WakeAsync(client, status, settings, nozzle: null, ct);
            if (!waking.Success) return waking;
            status = Status;
        }

        var commands = new List<string>(Lift(status, settings.TravelZ, 5));
        commands.Add(KlipperConfig.FlatBedCommand);
        commands.Add(SetSpeed(100));
        commands.Add(SetAcceleration(Math.Min(settings.Acceleration, Motion.Accel)));
        commands.Add("G90");
        commands.Add(MoveTo(start));
        commands.Add(FormattableString.Invariant($"G1 Z{PlotterSettings.ContactZ:F2} F600"));
        commands.Add(FormattableString.Invariant($"G1 X{end.X:F2} Y{end.Y:F2} F{settings.DrawSpeed}"));
        commands.Add(FormattableString.Invariant($"G1 Z{settings.RestZ:F2} F800"));
        commands.Add(MoveTo(Reach(settings.ParkingPlace, settings, status)));
        commands.Add(SetAcceleration(Motion.Accel));
        commands.Add("M400");
        await SendMovesAsync(client, commands, ct, TimeSpan.FromSeconds(60));
        return OperationResult.Done();
    });

    private Task MoveLiftedAsync(
        MoonrakerClient client, PrinterStateInfo status, Point2D nozzle, double height, double step, CancellationToken ct)
    {
        var commands = new List<string>(Lift(status, height, step)) { "G90", MoveTo(nozzle), "M400" };
        return SendMovesAsync(client, commands, ct);
    }

    /// <summary>
    /// Commands that lift the pen, and never lower it. With the contact it goes to the given height above the paper; without
    /// it nobody knows where the paper is, and the pen goes up by a step if it has been lowered.
    /// </summary>
    private IEnumerable<string> Lift(PrinterStateInfo status, double height, double step)
    {
        double target = Contact is PenContact contact ? contact.OffsetZ + height
            : IsPenStillUp ? status.Z
            : status.Z + step;
        double rise = Math.Min(target, status.Limits?.MaxZ ?? target) - status.Z;
        return Realign(status).Concat(rise > 0.005 ? MoveBy(new Shift(0, 0, rise)) : Array.Empty<string>());
    }

    /// <summary>
    /// After a move that has been skipped, the printer goes on counting from where the nozzle would have arrived: lifting the pen by
    /// some millimeters could lower it. Told where it already is, it counts from there again.
    /// </summary>
    private static IEnumerable<string> Realign(PrinterStateInfo status) => status.HasSkippedMove && status.HomedAxes != ""
        ? new[] { $"SET_KINEMATIC_POSITION SET_HOMED={status.HomedAxes.ToUpperInvariant()}" }
        : Array.Empty<string>();

    private static double FindLowestZ(PrinterStateInfo status) => Math.Max(status.Limits?.MinZ ?? LowestZ, LowestZ);

    private static string[] MoveBy(Shift shift)
    {
        string Axis(char name, double distance) => distance == 0 ? "" : FormattableString.Invariant($" {name}{distance:F3}");
        string axes = Axis('X', shift.X) + Axis('Y', shift.Y) + Axis('Z', shift.Z);
        return new[] { "G91", $"G1{axes} F{(shift.Z != 0 ? 600 : 3000)}", "G90" };
    }

    private static string MoveTo(Point2D nozzle) => FormattableString.Invariant($"G1 X{nozzle.X:F2} Y{nozzle.Y:F2} F3000");

    /// <summary>The nearest place over the bed the nozzle can go to.</summary>
    private static Point2D Reach(Point2D nozzle, PlotterSettings settings, PrinterStateInfo status) =>
        status.Limits?.Over(settings).Nearest(nozzle) ?? nozzle;

    private static bool IsAt(Point2D nozzle, PrinterStateInfo status) => nozzle.DistanceTo(new Point2D(status.X, status.Y)) < 0.02;

    private static string[] DeclareUnknownHeight() => new[]
    {
        FormattableString.Invariant($"SET_KINEMATIC_POSITION Z={UnknownZ:0} SET_HOMED=Z"),
        FormattableString.Invariant($"G92 Z{UnknownZ:0}")
    };

    #endregion
}
