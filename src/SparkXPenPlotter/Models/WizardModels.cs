namespace SparkXPenPlotter.Models;

/// <summary>The parts of the guided procedure, in the order they are seen.</summary>
public enum WizardChapter
{
    Drawing,
    Sheet,
    Printer,
    Axes,
    Pen,
    Contact,
    Trials,
    Paper,
    End
}

/// <summary>
/// The steps of the guided procedure: one thing to do in each. They are in the order they are made; those that are not needed
/// are left out, and some are made again for the next pen or the next sheet.
/// </summary>
public enum WizardStep
{
    Welcome,
    LeftHalfway,   // A drawing of another day can still be finished
    ChooseDrawing,
    ChooseSample,
    WriteText,
    ChooseLetters,
    ChooseSeries,
    AlignRows,
    ChoosePens,
    ChooseTip,
    ChooseStyle,
    ChooseDetail,
    ChooseFill,

    ChoosePaper,
    TurnPaper,
    ChooseSize,
    PlaceDrawing,
    ChooseCopies,
    WatchSimulation,

    MountHolder,
    MoveByHand,
    TakePenOff,
    TurnOn,
    FreeBed,
    TurnCameraOff,
    CheckPrinter,
    ReadReport,
    PreparePlotter,

    KeepPen,
    StayClose,
    HomeAxes,
    JudgeHome,
    StopHere,      // The nozzle has gone down: the pen must not be mounted

    FixSheet,
    MakeRoom,
    MountPen,
    TightenPen,
    TakeCapOff,

    ChoosePoint,
    AlignTip,
    LowerFar,
    LowerNear,
    LowerTouch,
    PressMore,
    RegisterContact,

    TryPen,
    JudgeTrial,
    RunOutline,
    WatchOutline,
    JudgeOutline,
    OfferDryRun,
    WatchDryRun,

    LastLook,
    WatchFirstLines,
    WatchDrawing,
    Stopped,       // The drawing has been interrupted, by the user or by itself

    Finished,
    ParkForPen,
    SwapPen,
    SwapSheet,
    TakeSheet,
    WhatNext,
    PutPenAway,
    RestorePrinting,
    Goodbye
}

/// <summary>What is seen beside the words. The preview is the one of the drawing; the others are little scenes.</summary>
public enum WizardPicture
{
    Preview,
    Overview,
    Holder,
    HandMoves,
    PenOff,
    PowerOn,
    FreeBed,
    CameraOff,
    Report,
    Protection,
    StayClose,
    HomeUp,
    WentDown,
    FixSheet,
    HeadUp,
    MountPen,
    TightenPen,
    CapOff,
    TouchCenter,
    TouchCorner,
    LowerFar,
    LowerNear,
    LowerTouch,
    PressMore,
    Contact,
    Trial,
    TrialLook,
    Finished,
    SwapPen,
    SwapSheet,
    TakeSheet,
    CapOn,
    Printing,
    Trouble,
    Waiting
}

/// <summary>What can be used on a page, besides going on.</summary>
public enum WizardTool
{
    None,
    Text,
    Font,    // One of those of Windows
    Paper,   // The sizes of a sheet that is not in the list
    Size,
    Place,
    Address,
    Report,
    Flat,    // Moves the pen along the bed
    Height,  // Lifts and lowers it
    Job
}

/// <summary>What the window has to do when the user goes on.</summary>
public enum WizardCommand
{
    None,
    CheckPrinter,
    PreparePlotter,
    AcceptMode,
    HomeAxes,
    GoAbovePoint,
    PressMore,
    RegisterContact,
    TryPen,
    PressHarder, // And draws another line beside the one of before
    PressLess,
    RunOutline,
    RunDryRun,
    Draw,
    ResumeDrawing,
    ParkForPen,
    UseNextPen,
    UseNextSheet,
    ClearSheet, // What was on it is forgotten: a new one takes its place
    CompleteDrawing, // The user has seen that nothing is missing
    RestorePrinting,
    RestartKlipper,
    WakeMotors,
    ConfirmContact,
    Replay, // The simulation
    Leave
}

/// <summary>Something that can be chosen on a page.</summary>
public enum WizardOption
{
    FirstTime,
    Usual,
    Resume,
    StartAgain,
    OtherDrawing,
    ItIsComplete,

    KeepDrawing,
    OpenFile,
    WriteText,
    Samples,
    Sample, // With its place in the list
    PenLetters,
    WindowsLetters,
    SingleText,
    ManyTexts, // One in each row
    RowsLeft,
    RowsCenter,
    RowsRight,
    OnePen,
    PenForEachColor,
    Marker,
    Fine,
    Detailed,
    Edges,
    Hatching,
    Waves,
    FewDetails,
    UsualDetails,
    ManyDetails,
    FillNone,
    FillHatching,
    FillSolid,

    Paper, // With its place in the list
    Wide,
    Tall,
    OneCopy,
    FullSheet,

    SamePen,
    OtherPen,
    Center,
    Corner,
    Anywhere,
    ElasticHolder,
    RigidHolder,

    TooLight,
    TooHeavy,
    NoInk,
    OffPlace,
    TooLarge,
    SkipDryRun,
    DryRun,

    AnotherCopy,
    NewDrawing,
    BackToPrinting,
    Enough
}

/// <param name="Index">Among those of the same kind, when they come from a list.</param>
/// <param name="IsChosen">Null when pressing it does something at once, instead of only choosing it.</param>
public sealed record WizardChoice(WizardOption Option, string Name, string Text = "", bool? IsChosen = null, int Index = 0)
{
    public string Icon { get; init; } = "";
}

/// <summary>A page of the guided procedure: one thing to do, and what is needed to do it.</summary>
/// <param name="Text">What to do, in few words.</param>
public sealed record WizardPage(WizardStep Step, string Title, string Text)
{
    public IReadOnlyList<string> Points { get; init; } = Array.Empty<string>(); // One after the other
    public string Hint { get; init; } = "";                                      // Why, or what to do when it does not go as said
    public WizardPicture Picture { get; init; }
    public WizardTool Tool { get; init; }
    public double JogStep { get; init; }                                         // mm, for the tools that move the pen
    public IReadOnlyList<WizardChoice> Choices { get; init; } = Array.Empty<WizardChoice>();
    public IReadOnlyList<string> Checks { get; init; } = Array.Empty<string>();  // To be ticked before going on: nobody else can see them

    public string NextText { get; init; } = "Prosegui";
    public WizardCommand NextCommand { get; init; } // Done before going on
    public string? NextProblem { get; init; }       // Why it cannot go on yet

    // The other answer, when there is one
    public string SecondText { get; init; } = "";
    public WizardCommand SecondCommand { get; init; }

    /// <summary>It waits for something that ends by itself.</summary>
    public bool IsWaiting { get; init; }

    /// <summary>Something has to be put right before the step can be made: it takes its place until then.</summary>
    public bool IsObstacle { get; init; }
}

public enum WizardMark
{
    Done,
    Current,
    Next
}

/// <summary>A step as it is seen in the list of all of them.</summary>
public sealed record WizardPlace(WizardStep Step, string Name, WizardMark Mark);

/// <summary>What has to be found again when the program is opened another time in the middle of the procedure.</summary>
/// <param name="Passed">The steps already made.</param>
/// <param name="IsContactToRedo">The printer still has a height, but it is of another pen.</param>
/// <param name="IsHomeStopped">Whether the head was going down has still to be asked.</param>
public sealed record WizardMemory(
    WizardStep Step, IReadOnlyList<WizardStep> Passed, IReadOnlyDictionary<WizardStep, WizardOption> Answers,
    bool IsFirstTime, bool IsResuming, bool IsContactToRedo, bool IsHomeStopped, DateTime SavedAt);
