using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

public enum PlotRunState
{
    Running,
    Paused,
    Completed,
    Cancelled,
    Failed
}

/// <summary>What has to be remembered of a run to go on following it after the app has been closed.</summary>
/// <param name="DoneSeconds">How much of the job is done, in seconds of its estimated duration.</param>
/// <param name="DrawingSeconds">Real time passed while drawing, without the pauses and brought back to the usual speed.</param>
/// <param name="Speed">Of the printer at the last reading, compared with the one written in the file.</param>
public sealed record PlotRunRecord(
    DateTime StartedAt, DateTime SeenAt, PlotRunState State, double DoneSeconds, double DrawingSeconds,
    bool IsStoppedByUser = false, bool IsEndUnknown = false, string Problem = "", double Speed = 1);

/// <summary>
/// A job started by this app, followed through the readings of the printer. They only tell which line of the file has
/// been reached, and a line can take long: between one and the next the progress is estimated from the time passed.
/// </summary>
public sealed class PlotRun
{
    private const double MissingSeconds = 4; // The last moves read from the file may still have to be made
    private const double LongestGap = 15;    // Seconds between two readings: after more than these anything may have happened
    private const double StartTolerance = 60; // Seconds

    private double _drawingSeconds; // Real time passed while drawing, without the pauses and brought back to the usual speed
    private double _doneSeconds;    // How much of the job is done, in seconds of its estimated duration
    private double _speed = 1;      // Of the printer, compared with the one written in the file

    public PlotJob Job { get; }
    public PlotRunState State { get; private set; } = PlotRunState.Running;
    public string Problem { get; private set; } = ""; // Why it has failed
    public DateTime StartedAt { get; }
    public DateTime SeenAt { get; private set; } // When the printer has told for the last time how far it had got

    /// <summary>It was the user who stopped it from here: he knows where the sheet is and what has happened.</summary>
    public bool IsStoppedByUser { get; private set; }

    /// <summary>
    /// The printer has forgotten the job while nobody was looking. It may have gone further than the last point seen, or even
    /// have completed the drawing: only the sheet can tell.
    /// </summary>
    public bool IsEndUnknown { get; private set; }

    public bool IsActive => State is PlotRunState.Running or PlotRunState.Paused;
    public double Progress => _doneSeconds / Job.Seconds * 100; // In this order the end is exactly 100
    public PlotPosition Position => Job.PositionAt(_doneSeconds);
    public TimeSpan Remaining => TimeSpan.FromSeconds((Job.Seconds - _doneSeconds) * Pace / _speed);

    public PlotRunRecord Record =>
        new(StartedAt, SeenAt, State, _doneSeconds, _drawingSeconds, IsStoppedByUser, IsEndUnknown, Problem, _speed);

    /// <summary>How much slower the printer is than the estimate. Known only after having seen it draw for a while.</summary>
    private double Pace => _drawingSeconds > 10 && _doneSeconds > 0 ? Math.Clamp(_drawingSeconds / _doneSeconds, 0.5, 5) : 1;

    /// <summary>The faster the printer goes, the more drawing there is in the moves it has read and still has to make.</summary>
    private double Missing => MissingSeconds * Math.Max(1, _speed);

    /// <summary>
    /// Where an interrupted drawing can go on from, a little before the last point drawn. Null when there is nothing to
    /// go on with.
    /// </summary>
    public PlotPosition? ResumeFrom
    {
        get
        {
            if (Job.Kind != PlotJobKind.Drawing || State is not (PlotRunState.Cancelled or PlotRunState.Failed)) return null;

            bool isNothingDrawn = CertainPosition == default && !IsEndUnknown;
            return isNothingDrawn || IsAllDrawn ? null : CertainPosition;
        }
    }

    /// <summary>What is on the paper for sure, whatever the printer was doing when it stopped.</summary>
    private PlotPosition CertainPosition => Job.Drawing.FindNext(Job.PositionAt(_doneSeconds - Missing));

    private bool IsAllDrawn => CertainPosition.Stroke >= Job.Drawing.Strokes.Count;

    public PlotRun(PlotJob job, DateTime now)
    {
        Job = job;
        StartedAt = now;
        SeenAt = now;
    }

    /// <summary>A run of before the app was closed, as it was the last time.</summary>
    public PlotRun(PlotJob job, PlotRunRecord record)
    {
        Job = job;
        StartedAt = record.StartedAt;
        SeenAt = record.SeenAt;
        State = record.State;
        IsStoppedByUser = record.IsStoppedByUser;
        IsEndUnknown = record.IsEndUnknown;
        Problem = record.Problem;
        _doneSeconds = Math.Clamp(record.DoneSeconds, 0, job.Seconds);
        _drawingSeconds = Math.Max(0, record.DrawingSeconds);
        if (record.Speed > 0) _speed = LimitSpeed(record.Speed);
    }

    public void Update(PrinterStateInfo status, DateTime now)
    {
        if (!IsActive || status.Link is PrinterLink.Connecting or PrinterLink.Unreachable) return;

        double elapsed = Math.Max(0, (now - SeenAt).TotalSeconds);
        bool isOutOfSight = elapsed > LongestGap; // The app was closed, or the printer could not be reached
        bool isThisJob = status.Filename == Job.FileName && (!isOutOfSight || IsSameFile(status, now));
        bool isPositionKnown = isThisJob && (status.IsBusy || status.FilePosition > 0);
        if (isOutOfSight && !isPositionKnown && !(isThisJob && status.State is "complete" or "error"))
        {
            Lose();
            return;
        }

        SeenAt = now;
        if (isPositionKnown) Advance(status.FilePosition, isOutOfSight ? null : elapsed);

        if (status.Link != PrinterLink.Ready)
        {
            Fail($"Klipper, il firmware della stampante, si è fermato. {status.LinkProblem}".TrimEnd());
        }
        else if (isThisJob && status.IsBusy)
        {
            State = status.State == "paused" ? PlotRunState.Paused : PlotRunState.Running;
            _speed = LimitSpeed(status.SpeedPercent / 100);
        }
        else if (isThisJob && status.State == "error")
        {
            Fail(status.ErrorMessage == "" ? "La stampante ha interrotto il lavoro." : status.ErrorMessage);
        }
        else if (status.State == "complete" || IsNearEnd(isPositionKnown ? 0 : elapsed))
        {
            Complete();
        }
        else
        {
            Stop();
        }
    }

    private static double LimitSpeed(double speed) => Math.Clamp(speed, 0.1, 10);

    /// <summary>
    /// The files sent by this app always have the same names: after a while it can be another one, started by hand or from
    /// another computer.
    /// </summary>
    private bool IsSameFile(PrinterStateInfo status, DateTime now) =>
        status.FileSize == 0 || status.FileSize == Job.GCode.Length
        || Math.Abs((now - StartedAt).TotalSeconds - status.JobSeconds) < StartTolerance;

    /// <summary>Some printers go back to standby as soon as a job ends: the last lines cannot have taken longer than this.</summary>
    private bool IsNearEnd(double elapsed) =>
        State == PlotRunState.Running && _doneSeconds + elapsed * _speed / Pace >= Job.Seconds - Missing;

    /// <param name="elapsed">Seconds since the reading of before. Null when nobody has seen what the printer did in the meantime.</param>
    private void Advance(long filePosition, double? elapsed)
    {
        double pace = Pace;
        if (State == PlotRunState.Running && elapsed is double seconds)
        {
            _drawingSeconds += seconds * _speed;
            _doneSeconds += seconds * _speed / pace;
        }
        (double start, double end) = Job.SecondsAt(filePosition);
        _doneSeconds = Math.Clamp(_doneSeconds, start, end);
        if (elapsed == null) _drawingSeconds = pace * _doneSeconds; // There may have been pauses: the pace is the one seen before
    }

    /// <summary>Of the job only what was seen the last time is known. If it was about to end, it has.</summary>
    private void Lose()
    {
        if (IsNearEnd(0))
        {
            Complete();
            return;
        }
        IsEndUnknown = State == PlotRunState.Running && !IsAllDrawn;
        Stop();
    }

    /// <summary>The job has been stopped by the user.</summary>
    public void Cancel()
    {
        if (!IsActive) return;
        IsStoppedByUser = true;
        Stop();
    }

    /// <summary>Stopped while the pen was going back to its place, the drawing is complete anyway.</summary>
    private void Stop()
    {
        if (IsAllDrawn) Complete();
        else State = PlotRunState.Cancelled;
    }

    /// <summary>The whole drawing is on the paper. When the printer cannot tell, it is the user who says so.</summary>
    public void Complete()
    {
        State = PlotRunState.Completed;
        IsEndUnknown = false;
        _doneSeconds = Job.Seconds;
    }

    private void Fail(string problem)
    {
        State = PlotRunState.Failed;
        Problem = problem;
    }
}
