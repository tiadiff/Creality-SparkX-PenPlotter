using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter;

// The simulation: on the preview the pen makes the whole drawing in a few seconds, while the printer stays still
public partial class MainWindow
{
    private const double SimulationEnd = 1.5; // Seconds the finished drawing is shown for

    private readonly DispatcherTimer _simulationTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly Stopwatch _simulationClock = new(); // Since the last step
    private double? _simulatedSeconds; // The moment of the plan on the preview. Null when it shows what is on the paper

    private bool IsSimulationEnded => _simulatedSeconds >= _plan?.Seconds;

    /// <summary>The moment the drawing chosen has stopped at, when it can be resumed. Otherwise the beginning.</summary>
    private double RestingSeconds =>
        _plan != null && _shownDrawing == Drawing && FindShownRun()?.ResumeFrom is PlotPosition stop ? _plan.SecondsAt(stop) : 0;

    private void UpdateSimulation()
    {
        // When the printer does something the preview has to show the real pen
        if (_session.Activity != null || ActiveRun != null) StopSimulation();
        else if (_isPreparingJob) _simulationTimer.Stop();

        double total = _plan?.Seconds ?? 0;
        double seconds = Math.Min(_simulatedSeconds ?? RestingSeconds, total);
        bool isPlaying = _simulationTimer.IsEnabled && !IsSimulationEnded;
        Show(SimulationPanel, !Drawing.IsEmpty && ActiveRun == null);
        Enable(BtnSimulate, BusyProblem);
        BtnSimulate.Content = isPlaying ? "Pausa" : "Simula";
        BtnSimulate.Tag = isPlaying ? "\uE769" : "\uE768";
        Enable(SliderSimulation, BusyProblem);
        SliderSimulation.Maximum = total;
        SliderSimulation.SmallChange = total / Math.Max(100, Drawing.Strokes.Count);
        SliderSimulation.LargeChange = total / 10;
        SliderSimulation.Value = seconds;
        TxtSimulation.Text = $"{FormatTime(seconds)} / {FormatTime(total)}";
        Enable(BtnDrawFromHere, FindChosenStart() == null
            ? "Porta il cursore nel punto da cui cominciare."
            : BusyProblem ?? FindJobProblem(Drawing, _settings));
    }

    private static string FormatTime(double seconds)
    {
        TimeSpan time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours < 1 ? $"{time:m\\:ss}" : $"{(int)time.TotalHours}:{time:mm\\:ss}";
    }

    private void ShowSimulation() => ChangeControls(() =>
    {
        UpdateSimulation();
        UpdatePreview();
    });

    private void StopSimulation()
    {
        _simulationTimer.Stop();
        _simulatedSeconds = null;
    }

    private void BtnSimulate_Click(object sender, RoutedEventArgs e)
    {
        if (_simulationTimer.IsEnabled && !IsSimulationEnded)
        {
            _simulationTimer.Stop();
            ShowSimulation();
        }
        else
        {
            PlaySimulation(IsSimulationEnded ? 0 : _simulatedSeconds ?? RestingSeconds);
        }
    }

    private void PlaySimulation(double from)
    {
        _simulatedSeconds = from;
        _simulationClock.Restart();
        _simulationTimer.Start();
        ShowSimulation();
    }

    /// <summary>A long drawing goes faster than a short one, or it would take too long to look at.</summary>
    private void SimulationTimer_Tick(object? sender, EventArgs e)
    {
        double elapsed = _simulationClock.Elapsed.TotalSeconds;
        _simulationClock.Restart();
        if (SliderSimulation.IsMouseCaptureWithin) return; // It is the user who is choosing the moment

        double total = _plan!.Seconds;
        double speed = Math.Max(1, total / Math.Clamp(total / 30, 5, 30));
        _simulatedSeconds += elapsed * speed;
        if (_simulatedSeconds > total + SimulationEnd * speed) StopSimulation();
        ShowSimulation();
    }

    private void SliderSimulation_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingUi) return;

        _simulatedSeconds = e.NewValue;
        if (e.NewValue == RestingSeconds) StopSimulation();
        ShowSimulation();
    }

    /// <summary>The first point that has not been drawn yet at the moment chosen. Null at the beginning and at the end.</summary>
    private PlotPosition? FindChosenStart()
    {
        if (_simulatedSeconds is not double seconds || _plan == null || _isPreparing || _simulationTimer.IsEnabled) return null;

        PlotPosition start = Drawing.FindNext(_plan.PositionAt(seconds));
        return start == default || start.Stroke >= Drawing.Strokes.Count ? null : start;
    }

    private async void BtnDrawFromHere_Click(object sender, RoutedEventArgs e)
    {
        if (FindChosenStart() is PlotPosition start) await StartAsync(PlotJobKind.Drawing, PrepareForPaper(start));
    }
}
