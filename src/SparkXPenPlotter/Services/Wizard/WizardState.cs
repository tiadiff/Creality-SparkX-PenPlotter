using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>A format as it is chosen from the list.</summary>
public sealed record PaperName(string Name, string Size);

/// <summary>Everything the pages of the guided procedure depend on, as it is now.</summary>
public sealed record WizardState
{
    // The drawing
    public bool HasDrawing { get; init; }
    public bool IsPreparing { get; init; } // Its lines are not ready yet
    public bool IsText { get; init; }
    public bool HasWindowsLetters { get; init; } // Of the text
    public TextAlign Align { get; init; } = TextAlign.Center;
    public int RowCount { get; init; } = 1; // Those with something written
    public string LettersHeight { get; init; } = ""; // Written for the user. Empty when it is not known
    public bool IsImage { get; init; }
    public bool HasShapes { get; init; }
    public string DrawingName { get; init; } = "";
    public string DrawingSummary { get; init; } = "";
    public string Duration { get; init; } = ""; // As it is estimated now
    public string? DrawingProblem { get; init; } // Why it cannot be made, whatever the printer is doing
    public string? ReachProblem { get; init; }   // The pen does not arrive everywhere
    public string DrawingWarning { get; init; } = ""; // What is missing from it. It can be made all the same
    public PenTip Tip { get; init; }
    public ImageStyle Style { get; init; }
    public WizardOption Detail { get; init; } = WizardOption.UsualDetails;
    public FillStyle Fill { get; init; }

    // Its pens
    public IReadOnlyList<PenColor> Pens { get; init; } = Array.Empty<PenColor>();
    public string? ChosenPen { get; init; } // Null when a single one draws everything
    public string? NextPen { get; init; }   // The one to mount in place of the other
    public string? MountedPen { get; init; } // Null when it is not known
    public bool IsSheetComplete { get; init; } // With all the colors

    // The sheet
    public IReadOnlyList<PaperName> Papers { get; init; } = Array.Empty<PaperName>(); // The formats, and the last one is any other size
    public int Paper { get; init; }
    public bool IsTray { get; init; }
    public bool CanBeTurned { get; init; } = true; // Not when it is as wide as it is tall
    public bool IsTall { get; init; }
    public string PaperText { get; init; } = ""; // What it is, with its size
    public bool CanBeMoved { get; init; } // There is room left on the sheet
    public int CopyCount { get; init; } = 1;
    public int CopiesInSheet { get; init; } = 1; // How many there could be, as large as they are now
    public bool IsSeries { get; init; }
    public int SheetNumber { get; init; } = 1;
    public int SheetCount { get; init; } = 1;
    public string NextTexts { get; init; } = ""; // Those of the next sheet
    public IReadOnlyList<Sample> Samples { get; init; } = Array.Empty<Sample>();

    /// <summary>The drawing left half way on the sheet, with the point it can go on from. Null when there is none.</summary>
    public string? HalfDone { get; init; }

    // The printer
    public string? Address { get; init; } // Null when it is not known
    public PrinterStateInfo Status { get; init; } = new();
    public PrinterHardwareMode? Mode { get; init; }
    public bool IsModeAccepted { get; init; }
    public string? ConfigurationProblem { get; init; }
    public bool HasContact { get; init; }
    public bool IsAsleep { get; init; } // The motors are off, the height of the paper is still there
    public bool IsPenStillUp { get; init; }
    public string? ContactDoubt { get; init; } // Only the user can tell whether the height is still the right one
    public TouchPoint TouchPoint { get; init; }
    public bool MustMatchSheet { get; init; } // Something is already on it: the pen goes back where it was, not where the user likes
    public bool CanTouchCenter { get; init; } = true;
    public bool? IsHolderElastic { get; init; } // Null until the user has said it: a pen held rigidly must not be pressed
    public PrinterReport? Report { get; init; }

    /// <summary>The last job started from here. Null when there has been none.</summary>
    public PlotJobKind? JobKind { get; init; }
    public PlotRunState? JobState { get; init; }
    public string JobProblem { get; init; } = "";
    public bool IsJobEndUnknown { get; init; }

    /// <summary>What to look at before using the paper: it depends on what is already on the sheet.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>What the printer is doing, asked by the user. Null when a page can ask for something else.</summary>
    public string? Activity { get; init; }

    /// <summary>The pen on the printer is not the one for the lines to draw now.</summary>
    public bool IsPenWrong => ChosenPen != null && MountedPen != null && MountedPen != ChosenPen;

    public bool IsConnected => Status.Link == PrinterLink.Ready;

    /// <summary>Home Z does not touch the bed any more.</summary>
    public bool IsProtected => ConfigurationProblem == null
        && (Mode == PrinterHardwareMode.PenPlotter || (Mode == PrinterHardwareMode.Unknown && IsModeAccepted));

    public bool IsJobActive => JobState is PlotRunState.Running or PlotRunState.Paused;
    public bool HasNextSheet => IsSeries && SheetNumber < SheetCount;

    public bool IsJobOver(PlotJobKind kind) => JobKind == kind && JobState == PlotRunState.Completed;
}
