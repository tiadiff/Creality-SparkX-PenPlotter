using System.Text.RegularExpressions;

namespace SparkXPenPlotter.Models;

/// <summary>Network address of the printer.</summary>
public readonly record struct PrinterAddress(string Host, int Port)
{
    public const int DefaultPort = 7125; // Moonraker
    public const int FluiddPort = 4408;  // The page of the printer, as the SparkX i7 has it from the factory

    private static readonly Regex Format = new(@"^(?:https?://)?([A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?)(?::(\d{1,5}))?/?$");
    private static readonly Regex OnlyNumbers = new(@"^[\d.]+$");
    private static readonly Regex IpAddress = new(@"^(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)(?:\.(?!$)|$)){4}$");

    /// <summary>Reads an IP address or a host name, with or without port. Returns null when it is not complete.</summary>
    public static PrinterAddress? Parse(string? text)
    {
        Match match = Format.Match(text?.Trim() ?? "");
        if (!match.Success) return null;

        // "192.168.1" would be accepted by the network functions and sent to a different device
        string host = match.Groups[1].Value;
        if (OnlyNumbers.IsMatch(host) && !IpAddress.IsMatch(host)) return null;

        int port = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : DefaultPort;
        return port is > 0 and <= 65535 ? new PrinterAddress(host, port) : null;
    }

    /// <summary>Where a file saved by this app can be started from.</summary>
    public string FluiddPage => $"http://{Host}:{FluiddPort}";

    public override string ToString() => Port == DefaultPort ? Host : $"{Host}:{Port}";
}

public enum PrinterHardwareMode
{
    Unknown, // Customized configuration: nothing is known about its Home Z
    ThreeDPrinting,
    PenPlotter,
    PenPlotterOutdated // Plotter Home Z written by an older version of this app
}

public enum PrinterLink
{
    Connecting,      // No answer yet from this address
    Unreachable,
    KlipperStopped,  // The printer answers, but its firmware is not running or has stopped with an error
    KlipperStarting,
    Ready
}

/// <summary>Positions the nozzle can reach, in machine coordinates.</summary>
public record AxisLimits(double MinX, double MaxX, double MinY, double MaxY, double MinZ, double MaxZ)
{
    /// <summary>The nearest place the nozzle can go to.</summary>
    public Point2D Nearest(Point2D nozzle) => new(Math.Clamp(nozzle.X, MinX, MaxX), Math.Clamp(nozzle.Y, MinY, MaxY));

    /// <summary>
    /// Only what is over the bed. Beyond it there is what serves a 3D print: on the SparkX i7 the lever that cuts the filament, on the
    /// left, and the place where the nozzle is cleaned, on the right.
    /// </summary>
    public AxisLimits Over(PlotterSettings bed)
    {
        AxisLimits inside = this with
        {
            MinX = Math.Max(MinX, 0),
            MaxX = Math.Min(MaxX, bed.BedWidth),
            MinY = Math.Max(MinY, 0),
            MaxY = Math.Min(MaxY, bed.BedHeight)
        };
        return inside.MinX < inside.MaxX && inside.MinY < inside.MaxY ? inside : this;
    }
}

/// <summary>What the printer has answered to one reading.</summary>
public record PrinterStateInfo
{
    public PrinterLink Link { get; init; } = PrinterLink.Connecting;
    public string LinkProblem { get; init; } = ""; // What the printer says when Klipper is stopped

    // Job
    public string State { get; init; } = ""; // standby, printing, paused, complete, cancelled, error
    public string ErrorMessage { get; init; } = "";
    public string Filename { get; init; } = "";
    public double Progress { get; init; }          // 0-100
    public long FilePosition { get; init; }        // Bytes of the file already read
    public long FileSize { get; init; }            // Bytes. 0 when the printer does not tell it
    public double JobSeconds { get; init; }        // Since the job was started, pauses included
    public bool IsPausedByMacro { get; init; }     // Paused by the printer's PAUSE macro, not by M25
    public double ExtruderTarget { get; init; }    // °C: a drawing never heats the nozzle, a 3D print does
    public double BedTarget { get; init; }
    public double SpeedPercent { get; init; } = 100; // Compared with the one written in the file

    // Nozzle, in machine coordinates
    public double X { get; init; }
    public double Y { get; init; }
    public double Z { get; init; }
    public double? OffsetZ { get; init; }          // Machine Z minus G-code Z, as left by G92
    public double? CorrectionZ { get; init; }      // The part of OffsetZ due to SET_GCODE_OFFSET
    public string HomedAxes { get; init; } = "";
    public AxisLimits? Limits { get; init; }

    /// <summary>
    /// The printer has been asked to go out of its limits. The firmware of the SparkX i7 does not refuse such a move: it skips it, and
    /// counts the next ones from where the nozzle would have arrived. X, Y and Z are where it really is.
    /// </summary>
    public bool HasSkippedMove { get; init; }

    public bool IsHomed => HomedAxes.Contains('x') && HomedAxes.Contains('y') && HomedAxes.Contains('z');
    public bool IsBusy => State is "printing" or "paused";

    /// <summary>Why the printer cannot take a new operation now, or null when it can.</summary>
    public string? BlockingReason => Link switch
    {
        PrinterLink.Ready when IsBusy => $"La stampante sta già eseguendo un lavoro ({Filename}): attendi la fine o interrompilo.",
        PrinterLink.Ready => null,
        PrinterLink.KlipperStopped => $"Klipper, il firmware della stampante, è fermo. {LinkProblem}".TrimEnd(),
        PrinterLink.KlipperStarting => "La stampante si sta avviando: attendi qualche secondo.",
        _ => "Stampante non raggiungibile: controlla che sia accesa e che l'indirizzo sia corretto."
    };
}

/// <summary>
/// How fast the printer can move (mm/s and mm/s²): used to estimate how long a job takes. Until it is read from the printer
/// they are the limits the SparkX i7 is sold with.
/// </summary>
public record MotionLimits(double Accel = 10000, double ZSpeed = 20, double ZAccel = 100)
{
    /// <summary>How far it can go. Null when a job is prepared without knowing the printer.</summary>
    public AxisLimits? Axes { get; init; }
}

/// <summary>How the printer is configured, in what matters to a pen. Until it has been read nothing is known to be missing.</summary>
public record PrinterFeatures
{
    /// <summary>Klipper can be told where the nozzle is. Without this there is no way to protect the pen.</summary>
    public bool CanDeclarePosition { get; init; } = true;

    /// <summary>Before every file the nozzle feels the bed, whoever has started it.</summary>
    public bool HasForcedLeveling { get; init; }

    /// <summary>Without moves the motors are turned off after this time (s): ten minutes when the configuration says nothing.</summary>
    public double IdleTimeout { get; init; } = 600;

    /// <summary>
    /// What the macros of the printer remember about each axis, by name. Nobody tells them that the motors have been turned off:
    /// they go on believing that the axes are homed.
    /// </summary>
    public IReadOnlyCollection<string> AxisFlags { get; init; } = Array.Empty<string>();
}

/// <summary>The programs of the printer. A question mark for what it does not tell.</summary>
public record PrinterVersions(string Klipper = "?", string Moonraker = "?");

/// <summary>What Klipper has loaded: the files saved on the printer may be different until it restarts.</summary>
public record RunningConfig(PrinterHardwareMode Mode, MotionLimits Motion)
{
    public PrinterFeatures Features { get; init; } = new();
}

/// <summary>
/// Pen contact height registered on the printer with G92. It stays valid as long as the printer
/// keeps the same Z offset, so drawings can follow one another without touching the paper again.
/// It is still there after the motors have been turned off: the printer only forgets where the pen is.
/// </summary>
public record PenContact(string PrinterHost, double OffsetZ, DateTime RegisteredAt)
{
    /// <summary>What the tip was touching. Anywhere: the place of the drawing is the one found with an earlier contact.</summary>
    public TouchPoint Point { get; init; } = TouchPoint.Anywhere;

    /// <summary>Fine correction made after the registration, already included in OffsetZ (mm, negative = more pressure).</summary>
    public double Adjustment { get; init; }

    /// <summary>False when the height has been lost: Home Z, restart or another G92.</summary>
    public bool IsKeptBy(PrinterStateInfo status) => status.OffsetZ is double offsetZ && Math.Abs(offsetZ - OffsetZ) < 0.0005;
}

/// <summary>Point of the sheet the tip is touching while the contact is registered.</summary>
public enum TouchPoint
{
    PaperCenter,
    PaperCorner,
    Anywhere // Only the height is registered
}

/// <summary>Outcome of an operation on the printer, with the text to show.</summary>
/// <param name="IsUncertain">No answer was received: the printer may have done what was asked anyway.</param>
public readonly record struct OperationResult(bool Success, string Message = "", bool IsUncertain = false)
{
    public static OperationResult Done(string message = "") => new(true, message);
    public static OperationResult Failed(string message) => new(false, message);
}
