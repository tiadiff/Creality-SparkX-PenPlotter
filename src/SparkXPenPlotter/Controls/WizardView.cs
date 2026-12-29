using System.Windows;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;
using Color = System.Windows.Media.Color;

namespace SparkXPenPlotter.Controls;

/// <summary>Something the program knows about the printer, always in sight during the procedure.</summary>
/// <param name="IsKnown">Whether it is as it has to be to draw.</param>
public sealed record WizardFact(string Name, string Value, bool IsKnown);

/// <summary>The drawing as it is on its sheet: some scenes show it in place of the one of the example.</summary>
/// <param name="Sheet">Its place on the bed (mm), in the same coordinates of the lines.</param>
/// <param name="HasColors">Each line has been made with the pen of its color.</param>
public sealed record WizardSketch(PlotDrawing Drawing, Rect Sheet, double TipWidth, bool HasColors);

/// <summary>A page of the guided procedure with everything its controls show.</summary>
public sealed record WizardView(WizardPage Page)
{
    public IReadOnlyList<WizardPlace> Path { get; init; } = Array.Empty<WizardPlace>();
    public Func<WizardStep, bool> CanReturnTo { get; init; } = _ => false;
    public bool CanGoBack { get; init; }
    public bool CanBeginAgain { get; init; }
    public string? News { get; init; }
    public IReadOnlyList<WizardFact> Facts { get; init; } = Array.Empty<WizardFact>();

    // The scene
    public Size Bed { get; init; } = new(260, 260);
    public Size Sheet { get; init; } = new(200, 150);
    public bool HasPen { get; init; }
    public Color? PenColor { get; init; }
    public WizardSketch? Sketch { get; init; }

    // The drawing
    public string Text { get; init; } = "";
    public IReadOnlyList<string> Fonts { get; init; } = Array.Empty<string>();
    public string? Font { get; init; }
    public string PaperWidth { get; init; } = "";
    public string PaperHeight { get; init; } = "";
    public double SizePercent { get; init; } = 100;
    public string? RealSize { get; init; } // Null when the file has none
    public bool IsRealSize { get; init; }
    public string Position { get; init; } = "";
    public bool IsCentered { get; init; } = true;

    // The printer
    public string Address { get; init; } = "";
    public string? AddressProblem { get; init; }
    public bool IsSearching { get; init; }
    public IReadOnlyList<FoundPrinter> Found { get; init; } = Array.Empty<FoundPrinter>();
    public IReadOnlyList<Finding> Findings { get; init; } = Array.Empty<Finding>();
    public string? MoveProblem { get; init; } // Why the pen cannot be moved now
    public string Height { get; init; } = "";

    // The job
    public string JobTitle { get; init; } = "";
    public string JobDetails { get; init; } = "";
    public double JobProgress { get; init; }
    public bool IsPaused { get; init; }
    public bool CanPause { get; init; }
    public bool CanStop { get; init; }
    public bool HasPressure { get; init; } // Not when the pen stays in the air
    public string? PressureProblem { get; init; }
    public string Speed { get; init; } = "";
    public bool HasSpeed { get; init; }
    public string? SlowerProblem { get; init; }
    public string? FasterProblem { get; init; }
}

/// <summary>Who does what the user asks on the pages: the window.</summary>
public interface IWizardHost
{
    Task GoOnAsync();
    Task GiveOtherAnswerAsync();
    void GoBack();
    void ReturnTo(WizardStep step);
    void LeaveWizard();
    void RestartWizard();
    Task ChooseAsync(WizardChoice choice);

    void ChangeText(string text);
    void ChangeFont(string font);
    void ChangePaper(string width, string height);
    void ChangeSize(double percent);
    void ChangeRealSize(bool isRealSize);
    void Rotate();
    void Center();

    Task ConnectAsync(string address);
    Task SearchAsync();
    Task UsePrinterAsync(FoundPrinter printer);
    void CopyReport();
    Task MoveAsync(double dx, double dy, double dz);

    Task ChangePressureAsync(bool isHarder);
    Task ChangeSpeedAsync(bool isFaster);
    Task PauseAsync();
    Task StopAsync();
    void RunMessageAction();
}
