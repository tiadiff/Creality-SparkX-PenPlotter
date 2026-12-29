using System.Windows;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

namespace SparkXPenPlotter;

// The sheet: what is already on it, remembered also after the app has been closed
public partial class MainWindow
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(5);

    // What has been drawn on the sheet in use, the last one at the end. They are more than one only when they are colors of
    // the same drawing
    private readonly List<PaperDrawing> _sheet = new();

    private Task<SavedSheet?> _savedSheet = Task.Run(SheetStore.Load); // What is on the disk
    private PlotRunRecord? _keptProgress;

    private PaperDrawing? LastDrawing => _sheet.LastOrDefault();

    /// <summary>The drawing that can be resumed: the one chosen, or the last of those left half way.</summary>
    private PaperDrawing? Interrupted => _sheet.Find(paper => paper.IsInterrupted && paper.Drawing == Drawing)
        ?? _sheet.FindLast(paper => paper.IsInterrupted);

    /// <summary>The drawing chosen, when it was not the user who stopped it: what he wants is to finish it.</summary>
    private PaperDrawing? Unfinished =>
        Interrupted is { Run.IsStoppedByUser: false } paper && paper.Drawing == Drawing ? paper : null;

    private static PlotterSettings FindSizes(PlotterSettings settings) => new PlotterSettings().WithSizesOf(settings);

    /// <summary>Where the lines of the drawing chosen are on the sheet.</summary>
    private SheetPlacement FindPlacement() => new(
        _source?.Path, _source?.FileTime, _source is WrittenText ? _text : null,
        new DrawingOptions
        {
            SizePercent = _options.SizePercent,
            IsRealSize = _options.IsRealSize,
            QuarterTurns = _options.QuarterTurns,
            Shift = _options.Shift,
            Columns = _options.Columns,
            Rows = _options.Rows,
            CopyGap = _options.CopyGap,
            IsInParts = _options.IsInParts,
            PartGap = _options.PartGap
        },
        FindSizes(_settings));

    /// <summary>The parts of the sheet for the drawing on the preview: the one chosen, or the one in progress.</summary>
    private IReadOnlyList<Rect> FindShownParts()
    {
        PaperDrawing? paper = _shownDrawing == Drawing ? null : _sheet.Find(other => other.Drawing == _shownDrawing);
        return DrawingLayout.FindParts(paper?.Placement.Options ?? _options, _shownSettings);
    }

    private bool IsSheetOfThisDrawing => LastDrawing?.Placement == FindPlacement();

    /// <summary>A color of this drawing is already on the sheet, at least in part: the others have to match it.</summary>
    private bool HasColorsOnSheet =>
        ChosenPen != null && IsSheetOfThisDrawing && _sheet.Exists(paper => paper.Pen != null && paper.HasInk);

    private bool IsSheetComplete => HasColorsOnSheet && NeededPens.All(IsOnSheet);

    /// <summary>Whether all the lines for a pen are on the sheet. Null for a drawing made with only one.</summary>
    private bool IsOnSheet(PenColor? pen) => _sheet.Exists(paper => paper.IsCompleted
        && (pen == null ? paper.Drawing == Drawing : paper.Pen == pen && paper.Placement == FindPlacement()));

    /// <summary>A color is added to the others. Any other drawing, or a color made again from the beginning, is for a new sheet.</summary>
    private bool IsForSameSheet(PaperDrawing paper) => paper.Pen != null && _sheet.TrueForAll(other =>
        other.Pen != null && other.Placement == paper.Placement
        && !(other.Pen == paper.Pen && other.IsCompleted && paper.From == default));

    private void PutOnSheet(PaperDrawing paper)
    {
        if (!IsForSameSheet(paper)) _sheet.Clear();
        _sheet.RemoveAll(other => other.Pen == paper.Pen); // Interrupted before this one
        _sheet.Add(paper);
        _mountedPen = paper.Pen?.Name;
    }

    /// <summary>What is seen on the sheet besides the lines of the drawing shown: the colors made with other pens.</summary>
    private List<PlotDrawing> FindOtherInk()
    {
        bool isSheetShown = LastDrawing?.Drawing == _shownDrawing || (ChosenPen != null && IsSheetOfThisDrawing);
        bool isSimulated = _simulatedSeconds != null; // The lines of the color chosen are being made again
        return _sheet
            .Where(paper => isSheetShown && paper.IsCompleted && paper.Drawing != _shownDrawing && !(isSimulated && paper.Pen == ChosenPen))
            .Select(paper => paper.Drawing)
            .ToList();
    }

    private string DescribeCompletion()
    {
        if (IsSeriesSheetDrawn)
        {
            return SheetIndex == SheetCount - 1
                ? $"Serie completata: tutti i {SheetCount} fogli sono fatti."
                : $"Foglio {SheetIndex + 1} di {SheetCount} completato: la penna è sollevata, puoi mettere il prossimo.";
        }
        if (LastDrawing?.Pen is not PenColor pen || !IsSheetOfThisDrawing)
        {
            return "Disegno completato: la penna è sollevata, puoi prendere il foglio.";
        }

        int missing = NeededPens.Count(other => !IsOnSheet(other));
        if (missing == 0) return "Disegno completato con tutti i colori: puoi prendere il foglio.";
        return $"{Capitalize(pen.Name)} è sul foglio, che deve restare dov'è: " +
            (missing == 1 ? "manca ancora un colore." : $"mancano ancora {missing} colori.");
    }

    #region Memory

    /// <summary>Finds again the sheet left on this printer. If a drawing was in progress, it goes on being followed.</summary>
    private async Task RestoreSheetAsync(PrinterAddress address)
    {
        SavedSheet? saved = await _savedSheet;
        if (_session.Address != address || _sheet.Count > 0) return; // In the meantime something else has been done
        if (saved?.PrinterAddress != address.ToString()) return;

        _sheet.AddRange(saved.Drawings);
        _mountedPen = saved.MountedPen;
        if (saved.Drawings.FirstOrDefault(paper => paper.Run!.IsActive) is { Run: PlotRun run }) _session.RestoreRun(run);
        UpdateDrawing(); // If it is one of these, it is recognized
    }

    /// <summary>To be called whenever something changes on the sheet. The one of another printer is kept until this one is used.</summary>
    private void KeepSheet()
    {
        if (_session.Address is not PrinterAddress address) return;

        var sheet = new SavedSheet(address.ToString(), _mountedPen, _sheet.ToList());
        bool isKnown = _savedSheet.IsCompletedSuccessfully && _savedSheet.Result?.PrinterAddress == sheet.PrinterAddress;
        if (!sheet.IsInUse && !isKnown) return;

        _savedSheet = Task.FromResult<SavedSheet?>(sheet);
        SheetStore.Save(sheet);
    }

    /// <summary>How far the drawing has got is written every now and then, and at once when something happens.</summary>
    private void KeepProgress(bool isClosing = false)
    {
        if (ActiveRun is not { Job.Kind: PlotJobKind.Drawing } run) return;

        PlotRunRecord progress = run.Record;
        bool isRecent = _keptProgress is PlotRunRecord kept && kept.StartedAt == progress.StartedAt && kept.State == progress.State
            && progress.SeenAt - kept.SeenAt < ProgressInterval;
        if (isRecent && !isClosing) return;

        _keptProgress = progress;
        SheetStore.SaveProgress(progress);
    }

    #endregion

    #region Drawing left half way

    /// <summary>The user has looked at the sheet: nothing is missing.</summary>
    private void CompleteDrawing(PlotRun run)
    {
        run.Complete();
        HideMessage();
        KeepSheet();
        UpdateUi();
    }

    private async void BtnForgetDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (Interrupted is not { Run: PlotRun run } paper) return;

        if (run.IsEndUnknown)
        {
            CompleteDrawing(run);
            return;
        }

        bool isConfirmed = await ConfirmAsync("Rinunciare a finirlo?",
            $"{paper.Name}: non si potrà più riprendere da dove si è fermato. Quello che è sul foglio resta com'è.",
            "Non serve più");
        if (!isConfirmed) return;

        _sheet.Remove(paper);
        HideMessage();
        KeepSheet();
        UpdateUi();
    }

    /// <summary>What was on the sheet is forgotten: a drawing with more pens begins again from the first one.</summary>
    private void UseNewSheet()
    {
        _sheet.Clear();
        KeepSheet();
        ChooseColor((NeededPens.FirstOrDefault() ?? ChosenPen)?.Rgb);
    }

    private void BtnNewSheet_Click(object sender, RoutedEventArgs e) => UseNewSheet();

    #endregion
}
