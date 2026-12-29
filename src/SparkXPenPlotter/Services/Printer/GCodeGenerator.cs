using System.Text;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>Writes the G-code of a drawing and estimates how long the printer takes to execute it.</summary>
public sealed class GCodeGenerator
{
    private const double AirGap = 5;        // mm added under the pen when it must not touch the paper
    private const double LongestMove = 0.5; // s: see WriteMoveTo
    private const int LiftSpeed = 800;      // mm/min
    private const int LowerSpeed = 600;

    private readonly PlotterSettings _settings;
    private readonly MotionLimits _motion; // With the acceleration of the pen
    private readonly double _usualAccel;   // Of the printer, to put back at the end
    private readonly StringBuilder _text = new();
    private readonly List<PlotMove> _moves = new();

    private double _seconds;
    private double _shortLiftSeconds;
    private Point2D _tip;
    private double _z;
    private PlotPosition _position; // What has been drawn so far

    /// <param name="from">Where an interrupted drawing goes on from.</param>
    /// <param name="registerContact">
    /// True for a file started by hand: it takes the position of the pen as contact with the paper, so the tip
    /// must touch the sheet at every start. False when the app has already registered the contact on the printer.
    /// </param>
    public static PlotJob Generate(
        PlotDrawing drawing, PlotterSettings settings, MotionLimits motion,
        PlotJobKind kind = PlotJobKind.Drawing, PlotPosition from = default, bool registerContact = false)
    {
        if (kind == PlotJobKind.Outline) drawing = drawing.GetOutline();

        var generator = new GCodeGenerator(settings, motion);
        generator.Write(drawing, kind, from, registerContact);
        return new PlotJob(kind, drawing, generator._text.ToString(), generator._seconds, generator._moves)
        {
            From = from,
            Motion = motion,
            ShortLiftSeconds = generator._shortLiftSeconds
        };
    }

    private GCodeGenerator(PlotterSettings settings, MotionLimits motion)
    {
        _settings = settings;
        _motion = motion with { Accel = Math.Min(motion.Accel, settings.Acceleration) };
        _usualAccel = motion.Accel;
        _tip = settings.PaperCenter;
        _z = settings.TravelZ;
    }

    private void Write(PlotDrawing drawing, PlotJobKind kind, PlotPosition from, bool registerContact)
    {
        double gap = kind == PlotJobKind.Drawing ? 0 : AirGap;
        double drawZ = PlotterSettings.ContactZ + gap;
        double travelZ = _settings.TravelZ + gap;
        int traceSpeed = kind == PlotJobKind.Outline ? _settings.TravelSpeed : _settings.DrawSpeed;

        string title = kind switch
        {
            PlotJobKind.DryRun => "DRY-RUN MODE: Drawing in air (+5mm above paper)",
            PlotJobKind.Outline => "OUTLINE CHECK: Rectangle around the drawing, in air (+5mm above paper)",
            _ => "REAL PLOTTING MODE"
        };

        Line($"; ==================================================================");
        Line($"; SparkX Pen Plotter Studio - G-Code Generator");
        Line($"; *** {title} ***");
        Line($"; Bed Size: {_settings.BedWidth:F1}x{_settings.BedHeight:F1} mm | Paper: {_settings.PaperWidth:F1}x{_settings.PaperHeight:F1} mm");
        Line($"; Draw Z: {drawZ:F2} mm | Travel Z: {travelZ:F2} mm");
        Line($"; Pen tip offset from nozzle: X={_settings.PenOffsetX:F2} Y={_settings.PenOffsetY:F2} mm");
        if (from != default) Line($"; Continues an interrupted drawing from stroke {from.Stroke + 1}");
        if (registerContact)
        {
            Line($"; !!! EVERY TIME YOU START THIS FILE THE PEN TIP MUST BE TOUCHING THE PAPER !!!");
            Line($"; Home the axes with the application (or {KlipperConfig.PlotterHomeCommand} in the console), and lower the pen to the paper.");
            Line($"; Then start it from Fluidd (port {PrinterAddress.FluiddPort} of the printer).");
            Line($"; NOT from the screen of the printer: it prepares a 3D print first, touching the bed and heating the nozzle.");
        }
        Line($"; ==================================================================");

        Line($"");
        Line($"; --- SAFETY INITIALIZATION ---");
        Line($"SET_FILAMENT_SENSOR SENSOR=filament_sensor ENABLE=0 ; Disable filament runout dynamically during plotting");
        Line($"M104 S0 ; Extruder heater OFF");
        Line($"M140 S0 ; Bed heater OFF");
        Line($"M106 S0 ; Fan OFF");
        Line($"{KlipperConfig.FlatBedCommand} ; The pen does not follow the bed as the nozzle has measured it");
        Line($"G90     ; Absolute Positioning");
        Line($"G21     ; Millimeter units");
        Line($"M220 S100 ; Speeds as written here, whatever the last print has left");
        Line($"M204 S{_motion.Accel:F0} ; Gentle starts and stops: the pen sticks out beside the nozzle");

        Line($"");
        Line($"; --- CRITICAL: LIFT PEN BEFORE ANY HORIZONTAL MOVE ---");
        _position = from;
        if (registerContact)
        {
            Line($"G92 Z{PlotterSettings.ContactZ:F2} ; Register current position as contact height");
            _z = PlotterSettings.ContactZ;
            MoveZ(travelZ, LiftSpeed, " ; LIFT PEN IMMEDIATELY!");
            Line($"G4 P500 ; Dwell 0.5s to ensure pen is safely in the air");
            _seconds += 0.5;
        }
        else
        {
            // No G92 here: the previous job has left the pen high above the sheet, not in contact with it
            MoveZ(_settings.RestZ, LiftSpeed, " ; Contact already registered: just move above the sheet");
        }

        Line($"");
        Line($"; --- BEGIN DRAWING STROKES ---");
        for (int i = from.Stroke; i < drawing.Strokes.Count; i++)
        {
            VectorPath stroke = drawing.Strokes[i];
            int start = i == from.Stroke ? from.Point : 0;
            if (stroke.Count - start < 2) continue;

            _position = new PlotPosition(i, start);
            Line($"; Stroke {i + 1}/{drawing.Strokes.Count}");
            MoveTo(stroke[start], _settings.TravelSpeed);
            MoveZ(drawZ, LowerSpeed, " ; Pen Down");
            Trace(stroke, i, start, traceSpeed);
            bool isNextNear = i + 1 < drawing.Strokes.Count &&
                stroke[^1].DistanceTo(drawing.Strokes[i + 1][0]) <= PlotterSettings.ShortLiftReach;
            if (isNextNear) _shortLiftSeconds += LiftSeconds(_settings.PenLift) - LiftSeconds(_settings.ShortLift);
            MoveZ(isNextNear && _settings.HasShortLifts ? drawZ + _settings.ShortLift : travelZ, LiftSpeed, " ; Pen Up");
        }
        _position = new PlotPosition(drawing.Strokes.Count, 0);

        Line($"");
        Line($"; --- FINISH & PRESENT DRAWING ---");
        MoveZ(_settings.RestZ, 1000, " ; Lift pen high away from sheet");
        // The bed written in the settings may be deeper than what the printer reaches: an error now would spoil a finished job
        Point2D parking = _motion.Axes?.Nearest(_settings.ParkingPlace) ?? _settings.ParkingPlace;
        MoveTo(new Point2D(parking.X + _settings.PenOffsetX, parking.Y + _settings.PenOffsetY), _settings.TravelSpeed);
        AddMove();
        Line($"M220 S100 ; Speed back to normal, if it was changed while drawing");
        Line($"M204 S{_usualAccel:F0} ; Acceleration back to the one of the printer");
        Line($"SET_FILAMENT_SENSOR SENSOR=filament_sensor ENABLE=1 ; Re-enable filament sensor for 3D printing");
        Line($"; No M84: the motors stay on, unless the screen of the printer turns them off");
        Line($"; === END OF PLOT ===");
    }

    /// <summary>
    /// Takes only interpolated strings: an ordinary one would already contain the decimal separator of the Windows
    /// language, which the printer does not understand. ASCII only: the positions in the file are counted in characters.
    /// </summary>
    private void Line(FormattableString line) => _text.Append(FormattableString.Invariant(line)).Append('\n');

    private void MoveZ(double z, int speed, string comment)
    {
        AddMove();
        Line($"G1 Z{z:F2} F{speed}{comment}");
        _seconds += VerticalSeconds(z - _z, speed);
        _z = z;
    }

    /// <summary>To lift the pen between two strokes and lower it again.</summary>
    private double LiftSeconds(double height) => VerticalSeconds(height, LiftSpeed) + VerticalSeconds(height, LowerSpeed);

    private double VerticalSeconds(double distance, int speed) =>
        MoveSeconds(Math.Abs(distance), Math.Min(speed / 60.0, _motion.ZSpeed), _motion.ZAccel);

    private void MoveTo(Point2D tip, int speed) =>
        WriteMoveTo(tip, speed, MoveSeconds(_tip.DistanceTo(tip), speed / 60.0, _motion.Accel));

    private void Trace(VectorPath stroke, int index, int start, int speed)
    {
        double mmPerSecond = speed / 60.0;
        double rampSeconds = mmPerSecond / _motion.Accel;
        for (int i = start + 1; i < stroke.Count; i++)
        {
            // The pen stops at the end and slows down at the corners: the sharper they are, the more it slows
            double slowdown = i == stroke.Count - 1
                ? rampSeconds
                : rampSeconds * (1 - CosineOfTurn(_tip, stroke[i], stroke[i + 1])) / 2;

            WriteMoveTo(stroke[i], speed, _tip.DistanceTo(stroke[i]) / mmPerSecond + slowdown);
            _position = new PlotPosition(index, i);
        }
    }

    /// <summary>
    /// The drawing says where the tip has to go: the printer moves the nozzle, which is beside it. The printer never
    /// leaves a move halfway, and says how far it has got only between one and the next. The long ones are divided:
    /// a slow line across the sheet would keep a pause waiting for a minute, and nobody would know how much of it is drawn.
    /// </summary>
    private void WriteMoveTo(Point2D tip, int speed, double seconds)
    {
        Point2D startTip = _tip;
        double startSeconds = _seconds;
        int parts = Math.Max(1, (int)Math.Ceiling(seconds / LongestMove));
        for (int i = 1; i <= parts; i++)
        {
            AddMove();
            double done = (double)i / parts;
            _tip = i == parts ? tip : startTip.Towards(tip, done);
            _seconds = startSeconds + seconds * done;

            Point2D nozzle = _settings.NozzleFor(_tip);
            Line($"G1 X{nozzle.X:F2} Y{nozzle.Y:F2} F{speed}");
        }
    }

    private void AddMove() => _moves.Add(new PlotMove(_text.Length, _seconds, _position, _tip, _z));

    /// <summary>Speeds up, goes on and slows down. A short move never gets to its full speed.</summary>
    private static double MoveSeconds(double distance, double speed, double accel) =>
        distance >= speed * speed / accel ? distance / speed + speed / accel : 2 * Math.Sqrt(distance / accel);

    /// <summary>1 when the pen goes straight on, -1 when it goes back.</summary>
    private static double CosineOfTurn(Point2D before, Point2D corner, Point2D after)
    {
        double lengths = before.DistanceTo(corner) * corner.DistanceTo(after);
        if (lengths == 0) return 1;
        return ((corner.X - before.X) * (after.X - corner.X) + (corner.Y - before.Y) * (after.Y - corner.Y)) / lengths;
    }
}
