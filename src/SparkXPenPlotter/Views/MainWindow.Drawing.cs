using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;
using TouchPoint = SparkXPenPlotter.Models.TouchPoint;

namespace SparkXPenPlotter;

// The drawing: where it comes from, the settings and the lines that come out of them
public partial class MainWindow
{
    private const double DetailRange = 140; // The threshold for the edges of an image is this minus the detail chosen
    private const int MaxRecentFiles = 8;
    private const string FormerSample = "sample_calibration.svg"; // The name of the first of the samples until version 1.1

    private const string SaveFilter =
        "G-Code per la stampante (*.gcode)|*.gcode|" +
        "Disegno a misure reali (*.svg)|*.svg|" +
        "Immagine (*.png)|*.png";

    private static readonly string[] SaveExtensions = { ".gcode", ".svg", ".png" }; // In the order of the filter

    private static readonly string OpenFilter = string.Join("|",
        "Disegni e immagini", ToPattern(DrawingSource.VectorExtensions.Concat(DrawingSource.ImageExtensions)),
        "Disegni (SVG, DXF)", ToPattern(DrawingSource.VectorExtensions),
        "Immagini (PNG, JPG, BMP, GIF, TIF…)", ToPattern(DrawingSource.ImageExtensions));

    private static string ToPattern(IEnumerable<string> extensions) => string.Join(";", extensions.Select(extension => $"*{extension}"));

    private sealed record PaperFormat(string Name, double LongSide = 0, double ShortSide = 0)
    {
        // Of a tray for more than one sheet, all with the same size
        public int Columns { get; init; }
        public int Rows { get; init; }
        public double Gap { get; init; }

        public bool IsTray => Columns > 0;

        public override string ToString() => LongSide == 0 ? Name : $"{Name} · {LongSide:0} × {ShortSide:0} mm";
    }

    private static readonly PaperFormat CustomFormat = new("Personalizzato");
    private static readonly PaperFormat[] PaperFormats =
    {
        new("Predefinito", 200, 150),
        new("A5", 210, 148),
        new("A6", 148, 105),
        new("B5", 250, 176),
        new("Foto grande", 180, 130),
        new("Foto piccola", 150, 100),
        new("Vassoio, 4 biglietti", 178, 118) { Columns = 2, Rows = 2, Gap = 8 }, // Printed in 3D: see the hardware folder
        CustomFormat
    };

    private PlotterSettings _settings = new();
    private string? _settingsProblem; // The first number that cannot be used: until it is corrected the settings do not change
    private TextBox? _wrongField;
    private DrawingOptions _options = new();

    private readonly List<string> _recentFiles = new(); // The last one opened at the beginning
    private DrawingSource? _source;
    private bool _isLoading = true; // A file is being read
    private int _loadRequest;

    // The file may be saved again by another program
    private readonly DispatcherTimer _fileTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _isCheckingFile;
    private DateTime? _seenFileTime;    // At the last check
    private DateTime? _refusedFileTime; // Of a version that cannot be drawn

    private PlotJob? _plan; // The real drawing as it would be made now
    private PlotterSettings _planSettings = new();
    private string _drawingSummary = "";
    private string? _drawingWarning; // What the drawing on the preview is missing
    private MotionLimits _usedMotion = new();
    private Task _preparation = Task.CompletedTask;
    private bool _isPlanStale;
    private bool _isPreparing; // The plan does not have the last changes yet
    private int _slowWorks;
    private bool _isSaving;

    // What the preview shows: the plan, or the drawing being resumed
    private PlotDrawing _shownDrawing = PlotDrawing.Empty;
    private PlotterSettings _shownSettings = new();

    private PlotDrawing Drawing => _plan?.Drawing ?? PlotDrawing.Empty;

    private bool IsProcessing => _slowWorks > 0;

    /// <summary>Different texts in place of the copies.</summary>
    private bool IsSeries => _source is WrittenText { IsSeries: true };

    private TextBox[] DrawingFields => new[] { TxtPaperW, TxtPaperH, TxtMargin, TxtColumns, TxtRows, TxtCopyGap };

    private bool IsAdvancedProblem => _wrongField != null && !DrawingFields.Contains(_wrongField);

    private void UpdateDrawingCard()
    {
        CardDrawing.Summary = _source == null ? "Nessun file" : DrawingName;
        CardDrawing.IsDone = !Drawing.IsEmpty && _settingsProblem == null;
        Show(FillPanel, _source is { HasShapes: true });
        TxtFillLabel.Text = _source is WrittenText ? "Interno delle lettere" : "Interno delle forme";
        Show(ChkHideCovered, _source is VectorFile file && file.CanShowCovered(_options));
        ChkHideCovered.IsChecked = !_options.HasCoveredLines;
        Show(ImagePanel, _source is ImageFile);
        Show(MinStrokePanel, _options.Style == ImageStyle.Edges);
        Show(ChkRealSize, _source is VectorFile);
        ChkRealSize.IsChecked = _options.IsRealSize;
        if (_source is VectorFile { RealSize: (double width, double height) })
        {
            ChkRealSize.Content = $"Misure reali del file · {width:0.#} × {height:0.#} mm";
        }
        UpdateCopiesPanel();
        UpdateTextPanel();
        UpdateColorPanel();
        UpdatePositionPanel();
        TxtShortLifts.Text = DescribeShortLifts();
        TxtDrawingWarning.Text = _drawingWarning;
        Show(TxtDrawingWarning, _drawingWarning != null);
    }

    #region Settings

    private void ShowSavedChoices()
    {
        CmbPaper.ItemsSource = PaperFormats;
        _settings = _saved.Settings;
        _options = _saved.Options;
        ShowSettings();
        ReadSettings();
        if (_settingsProblem != null)
        {
            // Saved by hand with numbers that make no sense
            var usual = new DrawingOptions();
            _settings = new PlotterSettings();
            _options = _options with { Columns = usual.Columns, Rows = usual.Rows, CopyGap = usual.CopyGap };
            ShowSettings();
            ReadSettings();
        }
        ShowOptions();
        ReadOptions();
        _text = _saved.Text;
        ShowText();

        _recentFiles.AddRange(_saved.RecentFiles);
        _touchPoint = _saved.TouchPoint;
        TxtAddress.Text = _saved.PrinterAddress;
    }

    private void ShowSettings()
    {
        TxtBedW.Text = FormatNumber(_settings.BedWidth);
        TxtBedH.Text = FormatNumber(_settings.BedHeight);
        TxtPaperW.Text = FormatNumber(_settings.PaperWidth);
        TxtPaperH.Text = FormatNumber(_settings.PaperHeight);
        TxtMargin.Text = FormatNumber(_settings.SafetyMargin);
        TxtDrawSpeed.Text = FormatNumber(_settings.DrawSpeed);
        TxtTravelSpeed.Text = FormatNumber(_settings.TravelSpeed);
        TxtAcceleration.Text = FormatNumber(_settings.Acceleration);
        TxtPenLift.Text = FormatNumber(_settings.PenLift);
        ChkShortLifts.IsChecked = _settings.HasShortLifts;
        ShowPenOffset();
        ShowCopies();
    }

    private void ShowCopies()
    {
        TxtColumns.Text = FormatNumber(_options.Columns);
        TxtRows.Text = FormatNumber(_options.Rows);
        TxtCopyGap.Text = FormatNumber(_options.Gap);
        ChkParts.IsChecked = _options.IsInParts;
    }

    private static string FormatNumber(double value) => value.ToString("0.##");

    /// <summary>Reads the numbers written by the user. They are used only when all of them are valid.</summary>
    private void ReadSettings()
    {
        _settingsProblem = null;
        _wrongField = null;

        double bedWidth = ReadNumber(TxtBedW, "Larghezza del piatto", _settings.BedWidth, 50, 1000);
        double bedHeight = ReadNumber(TxtBedH, "Profondità del piatto", _settings.BedHeight, 50, 1000);
        double paperWidth = ReadNumber(TxtPaperW, "Larghezza del foglio", _settings.PaperWidth, 30, bedWidth);
        double paperHeight = ReadNumber(TxtPaperH, "Altezza del foglio", _settings.PaperHeight, 30, bedHeight);
        double maxMargin = (Math.Min(paperWidth, paperHeight) - 10) / 2; // At least 10 mm are left to draw on
        double margin = ReadNumber(TxtMargin, "Margine", _settings.SafetyMargin, 10, maxMargin);
        double drawSpeed = ReadNumber(TxtDrawSpeed, "Velocità di disegno", _settings.DrawSpeed, 60, 30000);
        double travelSpeed = ReadNumber(TxtTravelSpeed, "Velocità degli spostamenti", _settings.TravelSpeed, 60, 30000);
        double acceleration = ReadNumber(TxtAcceleration, "Accelerazione", _settings.Acceleration, 200, 20000);
        double penLift = ReadNumber(TxtPenLift, "Sollevamento della penna", _settings.PenLift, 0.5, 100);
        double penOffsetX = ReadNumber(TxtPenOffsetX, "Posizione della punta (X)", _settings.PenOffsetX, -200, 200);
        double penOffsetY = ReadNumber(TxtPenOffsetY, "Posizione della punta (Y)", _settings.PenOffsetY, -200, 200);
        double columns = ReadNumber(TxtColumns, "Copie affiancate", _options.Columns, 1, DrawingLayout.MaxCopies, isWhole: true);
        double rows = ReadNumber(TxtRows, "File di copie", _options.Rows, 1, DrawingLayout.MaxCopies, isWhole: true);
        double gap = ReadNumber(TxtCopyGap, "Distanza fra le copie", _options.Gap, 0, 50);
        DrawingOptions options = _options with { Columns = (int)columns, Rows = (int)rows };
        options = options.IsInParts ? options with { PartGap = gap } : options with { CopyGap = gap };
        CheckParts(options, new PlotterSettings { PaperWidth = paperWidth, PaperHeight = paperHeight, SafetyMargin = margin });
        if (_settingsProblem != null) return;

        _options = options;

        PlotterSettings settings = _settings;
        bool isOffsetTyped = Math.Abs(penOffsetX - settings.PenOffsetX) > 0.005 || Math.Abs(penOffsetY - settings.PenOffsetY) > 0.005;
        if (isOffsetTyped)
        {
            settings = settings with { PenOffsetX = penOffsetX, PenOffsetY = penOffsetY, OffsetPoint = TouchPoint.Anywhere };
        }

        // First the sizes, because the position of the pen can change with them
        var sizes = new PlotterSettings
        {
            BedWidth = bedWidth,
            BedHeight = bedHeight,
            PaperWidth = paperWidth,
            PaperHeight = paperHeight
        };
        _settings = settings.WithSizesOf(sizes) with
        {
            SafetyMargin = margin,
            DrawSpeed = (int)drawSpeed,
            TravelSpeed = (int)travelSpeed,
            Acceleration = (int)acceleration,
            PenLift = penLift
        };
        ChangeControls(() =>
        {
            if (!isOffsetTyped) ShowPenOffset();
            CmbPaper.SelectedItem = PaperFormats.FirstOrDefault(IsPaperFormat) ?? CustomFormat;
        });
    }

    private void ShowPenOffset()
    {
        TxtPenOffsetX.Text = FormatNumber(_settings.PenOffsetX);
        TxtPenOffsetY.Text = FormatNumber(_settings.PenOffsetY);
    }

    private bool IsPaperFormat(PaperFormat format) =>
        format.LongSide == Math.Max(_settings.PaperWidth, _settings.PaperHeight) &&
        format.ShortSide == Math.Min(_settings.PaperWidth, _settings.PaperHeight);

    /// <summary>Reads a number with decimal comma or point. Null when it is not one.</summary>
    private static double? ParseNumber(string text)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        return double.TryParse(text.Trim().Replace(',', '.'), style, CultureInfo.InvariantCulture, out double value) ? value : null;
    }

    /// <summary>If the number is not valid, marks the field and returns the current value.</summary>
    private double ReadNumber(TextBox field, string name, double current, double min, double max, bool isWhole = false)
    {
        if (ParseNumber(field.Text) is double value && value >= min && value <= max && (!isWhole || value == Math.Floor(value)))
        {
            field.ClearValue(BackgroundProperty);
            Explain(field, null);
            return value;
        }

        Reject(field, $"{name}: inserisci un numero {(isWhole ? "intero " : "")}da {FormatNumber(min)} a {FormatNumber(max)}.");
        return current;
    }

    private void Reject(TextBox field, string problem)
    {
        field.SetResourceReference(BackgroundProperty, "InvalidBrush");
        Explain(field, problem);
        _settingsProblem ??= problem;
        _wrongField ??= field;
    }

    /// <summary>In each part of the sheet, inside its margins, some room has to be left to draw.</summary>
    private void CheckParts(DrawingOptions options, PlotterSettings sizes)
    {
        const double least = 5; // mm
        if (!options.HasParts || _settingsProblem != null) return;

        Size part = DrawingLayout.GetPart(options, sizes);
        double needed = 2 * sizes.SafetyMargin + least;
        string Describe(double size, string side) =>
            $"Ogni parte sarebbe {side} {FormatNumber(size)} mm: con {FormatNumber(sizes.SafetyMargin)} mm di margine non resta spazio " +
            "per disegnare.";
        if (part.Width < needed) Reject(TxtColumns, Describe(part.Width, "larga"));
        if (part.Height < needed) Reject(TxtRows, Describe(part.Height, "alta"));
    }

    private void Setting_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingUi) return;

        ReadSettings();
        UpdateDrawing();
    }

    private void ChkShortLifts_Click(object sender, RoutedEventArgs e)
    {
        _settings = _settings with { HasShortLifts = ChkShortLifts.IsChecked == true };
        UpdateDrawing();
    }

    /// <summary>What they are worth depends on the drawing: with many small strokes a lot, with a few long ones nothing.</summary>
    private string DescribeShortLifts()
    {
        if (_plan == null || Drawing.IsEmpty) return "Con molti tratti piccoli accorciano il lavoro.";
        if (_plan.ShortLiftSeconds < 10) return "Con questo disegno la durata non cambia.";

        string saving = DescribeDuration(TimeSpan.FromSeconds(_plan.ShortLiftSeconds));
        return $"Con questo disegno {(_settings.HasShortLifts ? "fanno" : "farebbero")} risparmiare {saving}.";
    }

    private void SetPaper(string width, string height)
    {
        ChangeControls(() =>
        {
            TxtPaperW.Text = width;
            TxtPaperH.Text = height;
        });
        ReadSettings();
        UpdateDrawing();
    }

    private void CmbPaper_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi || CmbPaper.SelectedItem is not PaperFormat format) return;

        if (format == CustomFormat)
        {
            // Once the list has closed, or it takes the focus back
            Dispatcher.BeginInvoke(() =>
            {
                TxtPaperW.Focus();
                TxtPaperW.SelectAll();
            }, DispatcherPriority.Input);
            return;
        }
        UsePaper(format);
    }

    private bool IsPaperUpright => _settings.PaperHeight > _settings.PaperWidth;

    private bool IsTray => _options.IsInParts && PaperFormats.Any(format => format.IsTray && IsPaperFormat(format));

    private void UsePaper(PaperFormat format)
    {
        // A tray decides how many copies there are and where. With a sheet in its place there is only one again
        if (format.IsTray)
        {
            _options = _options with { Columns = format.Columns, Rows = format.Rows, IsInParts = true, PartGap = format.Gap };
            ChangeControls(ShowCopies);
        }
        else
        {
            LeaveTray();
        }

        string longSide = FormatNumber(format.LongSide);
        string shortSide = FormatNumber(format.ShortSide);
        if (IsPaperUpright) SetPaper(shortSide, longSide);
        else SetPaper(longSide, shortSide);
    }

    private void LeaveTray()
    {
        if (!IsTray) return;

        _options = _options with { Columns = 1, Rows = 1, IsInParts = false, PartGap = 0 };
        ChangeControls(ShowCopies);
    }

    /// <summary>Over the closed list the wheel scrolls the page, as everywhere else: it must not change the choice by accident.</summary>
    private void List_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (((ComboBox)sender).IsDropDownOpen) return;

        e.Handled = true;
        Sidebar.ScrollToVerticalOffset(Sidebar.VerticalOffset - e.Delta);
    }

    private void TurnPaper() => SetPaper(TxtPaperH.Text, TxtPaperW.Text);

    private void BtnSwapPaper_Click(object sender, RoutedEventArgs e) => TurnPaper();

    #endregion

    #region Options

    private void ShowOptions() => ChangeControls(() =>
    {
        RdoMarker.IsChecked = _options.Tip == PenTip.Marker;
        RdoFine.IsChecked = _options.Tip == PenTip.Fine;
        RdoDetailed.IsChecked = _options.Tip == PenTip.Detailed;
        RdoEdges.IsChecked = _options.Style == ImageStyle.Edges;
        RdoHatching.IsChecked = _options.Style == ImageStyle.Hatching;
        RdoWaves.IsChecked = _options.Style == ImageStyle.Waves;
        RdoFillNone.IsChecked = _options.Fill == FillStyle.None;
        RdoFillHatching.IsChecked = _options.Fill == FillStyle.Hatching;
        RdoFillSolid.IsChecked = _options.Fill == FillStyle.Solid;
        SliderDetail.Value = DetailRange - _options.Threshold;
        SliderMinStroke.Value = _options.MinStroke;
        SliderSize.Value = _options.SizePercent;
    });

    private void ReadOptions()
    {
        _options = _options with
        {
            Threshold = (int)(DetailRange - SliderDetail.Value),
            MinStroke = SliderMinStroke.Value,
            SizePercent = (int)SliderSize.Value
        };
        TxtDetail.Text = $"{100 * SliderDetail.Value / SliderDetail.Maximum:0}%";
        TxtMinStroke.Text = $"{SliderMinStroke.Value:0.0} mm";
        TxtSize.Text = $"{SliderSize.Value:0}%";
    }

    private void Tip_Checked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;

        ChooseTip(sender == RdoMarker ? PenTip.Marker : sender == RdoFine ? PenTip.Fine : PenTip.Detailed);
    }

    private void ChooseTip(PenTip tip) => UseOptions(_options.For(tip));

    /// <summary>The controls show them, and the drawing is prepared again.</summary>
    private void UseOptions(DrawingOptions options)
    {
        _options = options;
        ShowOptions();
        ReadOptions();
        UpdateDrawing();
    }

    private void ImageStyle_Checked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;

        ImageStyle style = sender == RdoEdges ? ImageStyle.Edges : sender == RdoHatching ? ImageStyle.Hatching : ImageStyle.Waves;
        UseOptions(_options with { Style = style });
    }

    private void FillStyle_Checked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;

        FillStyle style = sender == RdoFillNone ? FillStyle.None : sender == RdoFillHatching ? FillStyle.Hatching : FillStyle.Solid;
        UseOptions(_options with { Fill = style });
    }

    private void ChkHideCovered_Click(object sender, RoutedEventArgs e)
    {
        _options = _options with { HasCoveredLines = ChkHideCovered.IsChecked != true };
        UpdateDrawing();
    }

    private void Option_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingUi) return;

        ReadOptions();
        UpdateDrawing();
    }

    private void RotateDrawing()
    {
        _options = _options with { QuarterTurns = (_options.QuarterTurns + 1) % 4 };
        UpdateDrawing();
    }

    private void BtnRotate_Click(object sender, RoutedEventArgs e) => RotateDrawing();

    private void UseRealSize(bool isRealSize)
    {
        _options = _options with { IsRealSize = isRealSize };
        UpdateDrawing();
    }

    private void ChkRealSize_Click(object sender, RoutedEventArgs e) => UseRealSize(ChkRealSize.IsChecked == true);

    /// <summary>What has been chosen looking at one drawing makes no sense for another.</summary>
    private void ForgetChoices()
    {
        _options = _options.ForAnotherDrawing();
        ChangeControls(ShowCopies);
        ReadSettings();
    }

    /// <summary>The sizes of a technical drawing are those of something real: it starts with them, if the sheet can hold it.</summary>
    private void StartAtRealSize(VectorFile file)
    {
        (double width, double height) = file.RealSize;
        bool isInside = DrawingLayout.IsInside(width, height, _settings);
        if (!isInside && !DrawingLayout.IsInside(height, width, _settings))
        {
            ShowMessage(MessageKind.Info,
                $"A misure reali è di {width:0.#} × {height:0.#} mm e non sta sul foglio: è stato adattato, quindi non è più in scala 1:1.",
                isLasting: true);
            return;
        }

        _options = _options with { IsRealSize = true, SizePercent = 100, QuarterTurns = isInside ? 0 : 1 };
        ShowOptions();
        ReadOptions();
        if (!isInside) ShowMessage(MessageKind.Info, "Il disegno è stato ruotato: a misure reali sta sul foglio solo così.", isLasting: true);
    }

    #endregion

    #region Copies

    private void UpdateCopiesPanel()
    {
        TxtCopiesLabel.Text = IsSeries ? "Testi sul foglio" : "Copie";
        Enable(BtnFillSheet, _settingsProblem ?? (Drawing.IsEmpty ? "Prima serve un disegno." : null));

        Show(ChkParts, _options.CopyCount > 1);
        Show(TxtPartHint, _options.HasParts);
        Size part = DrawingLayout.GetPart(_options, _settings);
        TxtPartHint.Text = $"Parti da {part.Width:0.#} × {part.Height:0.#} mm" +
            (_options.Gap == 0 ? ", con i segni per tagliare." : ", già tagliate: senza segni.");
        TxtPositionLabel.Text = _options.HasParts ? "Posizione in ogni parte (mm)" : "Posizione sul foglio (mm)";
    }

    private void ChkParts_Click(object sender, RoutedEventArgs e)
    {
        _options = _options with { IsInParts = ChkParts.IsChecked == true, Shift = default };
        ChangeControls(ShowCopies); // Between the parts there is another distance
        ReadSettings();
        UpdateDrawing();
    }

    private async void BtnFillSheet_Click(object sender, RoutedEventArgs e) => await FillSheetAsync();

    private async Task FillSheetAsync()
    {
        await _preparation;
        if (Drawing.IsEmpty || _settingsProblem != null) return;

        (double width, double height) = DrawingLayout.FindCopySize(Drawing, _options, _settings);
        FillSheet(width, height);
    }

    /// <summary>Puts on the sheet as many copies as it can hold.</summary>
    /// <param name="width">Of a copy (mm). When the drawing is not at real size, the space left makes it a little larger.</param>
    /// <param name="height">Of a copy (mm).</param>
    private void FillSheet(double width, double height)
    {
        (int columns, int rows) = DrawingLayout.FindCopies(width, height, _options.Gap, _settings, _options.IsInParts);
        (int turnedColumns, int turnedRows) = DrawingLayout.FindCopies(height, width, _options.Gap, _settings, _options.IsInParts);
        int count = columns * rows;
        int turnedCount = turnedColumns * turnedRows;
        if (count > 1)
        {
            _options = _options with
            {
                Columns = columns,
                Rows = rows,
                SizePercent = _options.IsRealSize ? _options.SizePercent : 100,
                Shift = default
            };
            ShowOptions();
            ReadOptions();
            ChangeControls(ShowCopies);
            UpdateDrawing();
        }

        string result =
            count == 1 ? $"A questa dimensione ce ne sta {(IsSeries ? "uno solo" : "una sola")}"
            : IsSeries ? $"Sul foglio c'è posto per {count} testi"
            : $"Sul foglio ci sono {count} copie";
        if (turnedCount > count)
        {
            DrawingOptions options = _options;
            ShowMessage(MessageKind.Info, $"{result}. Ruotando il disegno ce ne stanno {turnedCount}.", actionText: "Ruota", action: () =>
            {
                HideMessage();
                if (_options != options) return; // Something else has been chosen in the meantime

                _options = options with { QuarterTurns = (options.QuarterTurns + 1) % 4 };
                FillSheet(height, width);
            });
        }
        else if (count == 1)
        {
            ShowMessage(MessageKind.Info, $"{result}: riduci la dimensione del disegno e premi di nuovo «Riempi il foglio».");
        }
        else ShowMessage(MessageKind.Info, $"{result}.");
    }

    #endregion

    #region File

    /// <summary>
    /// Starts from the file the app has been opened with, or from what was drawn the last time. The first time, or if the
    /// file no longer exists, from a sample.
    /// </summary>
    private async Task LoadFirstDrawingAsync()
    {
        string? problem = null;
        if (_requestedFile != null)
        {
            BeginWizardAgain();
            if (await LoadFileAsync(_requestedFile) == null) return;
        }

        if (_saved.LastFile is string last)
        {
            problem = await LoadFileAsync(last, isSilent: true);
            if (problem == null) return;
            if (Path.GetFileName(last) == FormerSample) problem = null; // The app has been moved or updated, not the file
        }
        else if (!string.IsNullOrWhiteSpace(_text.Content))
        {
            UseText();
            return;
        }

        BeginWizardAgain();
        ForgetChoices();
        string sample = Sample.All[0].Path;
        await LoadFileAsync(sample, isSilent: true);
        if (problem != null && _source?.Path == sample) ShowMessage(MessageKind.Warning, $"{problem} È aperto il disegno di prova.");
    }

    /// <summary>A file chosen outside this window: dragged here, or opened with this app.</summary>
    public async Task OpenFileAsync(string path)
    {
        if (_question != null) return;

        ShowHelp(false);
        if (!CanTakeDrawing)
        {
            ShowMessage(MessageKind.Warning, $"{Path.GetFileName(path)}: per cambiare disegno torna indietro fino alla scelta, oppure esci dalla " +
                "procedura guidata.");
            return;
        }
        if (await LoadFileAsync(path) == null) TakeDrawing();
    }

    /// <summary>In the middle of the guided procedure the sheet and the pen are already where the drawing needs them.</summary>
    private bool CanTakeDrawing => !_isWizardOpen || _wizard.CanTakeDrawing;

    /// <summary>Loads a drawing. If the file cannot be used, the current drawing stays in place.</summary>
    /// <returns>The problem. Null when it is loaded, or when another file has been chosen in the meantime.</returns>
    private async Task<string?> LoadFileAsync(string path, bool isSilent = false)
    {
        int request = ++_loadRequest;
        _isLoading = true;
        DrawingSource? source = null;
        string problem = "";
        try
        {
            source = await WorkAsync(() => DrawingSource.Load(path));
        }
        catch (DrawingException ex)
        {
            problem = ex.Message;
        }
        if (request != _loadRequest) return null;

        _isLoading = false;
        if (source == null)
        {
            if (!isSilent) ShowMessage(MessageKind.Error, problem);
            UpdateUi();
            return problem;
        }

        if (!isSilent) HideMessage();
        bool isAnother = _source == null ? !isSilent : _source.Path != source.Path;
        if (isAnother) ForgetChoices();
        _source = source;
        bool hasRealSize = source is VectorFile { IsTechnical: true } || Sample.Find(path) is { IsRealSize: true };
        if (isAnother && hasRealSize) StartAtRealSize((VectorFile)source);
        RememberFile(path);
        SavePreferences();
        UpdateDrawing();
        return null;
    }

    /// <summary>
    /// When another program saves the file again the drawing follows it, with the same options. Not while something is
    /// being asked or drawn: the change waits.
    /// </summary>
    private async void FileTimer_Tick(object? sender, EventArgs e)
    {
        if (_isCheckingFile || _source is not { Path: string path } source) return;

        bool CanBeReplaced() => _source == source && !_isLoading && _question == null && !_isPreparingJob && ActiveRun == null
            && CanTakeDrawing;

        _isCheckingFile = true;
        try
        {
            DateTime? time = await Task.Run(() => DrawingSource.FindFileTime(path));
            bool isStable = time == _seenFileTime; // Otherwise it may still be half written
            _seenFileTime = time;
            bool isNew = time != null && time != source.FileTime && time != _refusedFileTime;
            if (!isNew || !isStable || !CanBeReplaced()) return;

            DrawingSource saved = await Task.Run(() => DrawingSource.Load(path));
            if (!CanBeReplaced()) return;

            _source = saved;
            bool isMessageImportant = IsMessageShown && !_messageTimer.IsEnabled;
            if (!isMessageImportant) ShowMessage(MessageKind.Info, $"{saved.Name} è cambiato: il disegno è aggiornato.");
            UpdateDrawing();
        }
        catch (DrawingException ex) when (ex.InnerException is IOException)
        {
            // The other program is still using it: at the next check it is read again
        }
        catch (DrawingException ex)
        {
            if (_source != source) return; // Another drawing has been chosen in the meantime

            _refusedFileTime = _seenFileTime;
            ShowMessage(MessageKind.Warning, $"Il file è cambiato, ma resta il disegno di prima. {ex.Message}");
        }
        finally
        {
            _isCheckingFile = false;
        }
    }

    private async Task OpenFileAsync()
    {
        var dialog = new OpenFileDialog { Filter = OpenFilter };
        if (dialog.ShowDialog(this) == true && await LoadFileAsync(dialog.FileName) == null) TakeDrawing();
    }

    private async void BtnOpenFile_Click(object sender, RoutedEventArgs e) => await OpenFileAsync();

    private void RememberFile(string path)
    {
        if (Sample.Find(path) != null) return; // It is always in the list

        ForgetFile(path);
        _recentFiles.Insert(0, path);
        if (_recentFiles.Count > MaxRecentFiles) _recentFiles.RemoveRange(MaxRecentFiles, _recentFiles.Count - MaxRecentFiles);
    }

    private void ForgetFile(string path) => _recentFiles.RemoveAll(recent => IsSameFile(recent, path));

    private static bool IsSameFile(string path, string other) => string.Equals(path, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>The list is made when it is opened: it is always up to date.</summary>
    private void BtnRecentFiles_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BtnOpenFile, Placement = PlacementMode.Bottom };
        if (_recentFiles.Count > 0)
        {
            menu.Items.Add(CreateMenuTitle("Aperti di recente"));
            foreach (string path in _recentFiles)
            {
                string folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
                menu.Items.Add(CreateFileItem(path, Path.GetFileName(path), folder, path));
            }
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(CreateMenuTitle("Esempi"));
        foreach (Sample sample in Sample.All) menu.Items.Add(CreateFileItem(sample.Path, sample.Name, sample.Use, sample.Description));
        menu.IsOpen = true;
    }

    private MenuItem CreateMenuTitle(string name) => new() { Header = name, Style = (Style)FindResource("MenuTitle") };

    private MenuItem CreateFileItem(string path, string name, string note, string explanation)
    {
        var item = new MenuItem { Header = name, InputGestureText = note, ToolTip = explanation };
        item.Click += async (_, _) => await OpenRecentFileAsync(path);
        return item;
    }

    /// <summary>A file that no longer exists also leaves the list.</summary>
    private async Task OpenRecentFileAsync(string path)
    {
        string? problem = await LoadFileAsync(path);
        if (problem == null || await Task.Run(() => File.Exists(path))) return;

        ForgetFile(path);
        SavePreferences();
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return; // Text dragged into a field

        e.Effects = _question == null && CanTakeDrawing ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;

        e.Handled = true;
        await OpenFileAsync(files[0]);
    }

    /// <summary>Saves a file that can be started without this app, or the lines for another program.</summary>
    private async Task SaveDrawingAsync()
    {
        if (_isSaving) return; // Asked twice while the drawing was being prepared: one window is enough

        _isSaving = true;
        try
        {
            await _preparation;
            if (FindDrawingProblem(Drawing, _settings) is string problem) ShowMessage(MessageKind.Warning, problem);
            else await SaveDrawingAsync(Drawing, _settings, _usedMotion with { Axes = _session.Status.Limits });
        }
        finally
        {
            _isSaving = false;
        }
    }

    private async Task SaveDrawingAsync(PlotDrawing drawing, PlotterSettings settings, MotionLimits motion)
    {
        string? source = _source!.Path;
        string name = _source.FileName + (ChosenPen is PenColor pen ? $" ({pen.Name})" : "");
        double lineWidth = _options.TipWidth;
        int ink = ChosenPen is { IsWhite: false } colored ? colored.Rgb : SvgColor.Black; // White is not seen on the sheet
        var dialog = new SaveFileDialog { Filter = SaveFilter, FileName = $"{name}.gcode" };
        if (dialog.ShowDialog(this) != true) return;

        // When the name has no extension of its own, the kind of file is the one chosen in the list
        string path = dialog.FileName;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        bool isExtensionMissing = !SaveExtensions.Contains(extension);
        if (isExtensionMissing)
        {
            extension = SaveExtensions[dialog.FilterIndex - 1];
            path += extension;
        }

        string? problem =
            source != null && IsSameFile(path, source) ? "è il file da cui viene il disegno"
            : isExtensionMissing && File.Exists(path) ? "esiste già" // The window has asked only about the other name
            : null;
        if (problem != null)
        {
            ShowMessage(MessageKind.Warning, $"{Path.GetFileName(path)} {problem}: salva con un altro nome.");
            return;
        }

        try
        {
            await WorkAsync(() =>
            {
                File.WriteAllBytes(path, extension switch
                {
                    ".svg" => Encoding.UTF8.GetBytes(DrawingExport.ToSvg(drawing, settings, lineWidth, ink, name)),
                    ".png" => DrawingExport.ToPng(drawing, settings, lineWidth, ink),
                    _ => Encoding.UTF8.GetBytes(GCodeGenerator.Generate(drawing, settings, motion, registerContact: true).GCode)
                });
                return true;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessage(MessageKind.Error, $"Impossibile salvare il file. {ex.Message}");
            return;
        }

        string content = extension switch
        {
            ".svg" => "È il foglio intero a misure reali, con una linea per ogni tratto della penna.",
            ".png" => "È il foglio intero, come viene sulla carta.",
            _ => "Avvialo da Fluidd: dallo schermo la stampante prima prepara una stampa 3D, toccando il piatto e scaldando l'ugello. " +
                "Ogni volta gli assi devono essere azzerati e la punta deve toccare il foglio: il file registra quell'altezza come contatto."
        };
        ShowMessage(MessageKind.Success, $"Salvato {Path.GetFileName(path)}. {content}",
            isLasting: true, "Mostra file", () => Process.Start("explorer.exe", $"/select,\"{path}\""));
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e) => await SaveDrawingAsync();

    #endregion

    #region Preparation

    /// <summary>
    /// Prepares the lines again after a change. The changes made while they are being prepared are not lost, and the ones
    /// already replaced by others are skipped.
    /// </summary>
    private void UpdateDrawing()
    {
        if (_source != null && ChosenPen == null) _options = _options with { Color = null }; // It is no longer in the file
        _usedMotion = _session.Motion;
        _isPlanStale = true;
        _isPreparing = _source != null;
        if (_preparation.IsCompleted) _preparation = PrepareDrawingAsync();
        UpdateUi();
    }

    private async Task PrepareDrawingAsync()
    {
        while (_isPlanStale && _source is DrawingSource source)
        {
            _isPlanStale = false;
            DrawingOptions options = _options;
            PlotterSettings settings = _settings;
            MotionLimits motion = _usedMotion;
            PlotDrawing before = Drawing;
            List<PlotDrawing> known = FindKnownDrawings(settings);
            try
            {
                (_plan, _drawingSummary) = await WorkAsync(() =>
                {
                    PlotDrawing drawing = source.Place(options, settings);
                    drawing = known.Find(drawing.IsSameAs) ?? drawing; // The same instance: it is recognized by it
                    PlotJob plan = GCodeGenerator.Generate(drawing, settings, motion);
                    return (plan, Summarize(plan, source, options, settings));
                });
                _drawingWarning = source.Warning;
            }
            catch (Exception ex)
            {
                _plan = null;
                _drawingSummary = "";
                _drawingWarning = null;
                ShowMessage(MessageKind.Error, $"Impossibile preparare il disegno. {ex.Message}");
            }
            _planSettings = settings;
            _isPreparing = _isPlanStale;
            if (Drawing != before || !IsRunShown) ShowPlan();
            AnnounceNews(); // What had to wait for this drawing to be known
            UpdateUi();
        }
    }

    /// <summary>
    /// The drawings already on the sheet and the one chosen until now, if they have the same sizes: when the lines come out
    /// equal to those of one of them, it is still that one.
    /// </summary>
    private List<PlotDrawing> FindKnownDrawings(PlotterSettings settings)
    {
        PlotterSettings sizes = FindSizes(settings);
        List<PlotDrawing> known = _sheet.Where(paper => paper.Placement.Sizes == sizes).Select(paper => paper.Drawing).ToList();
        if (FindSizes(_planSettings) == sizes) known.Add(Drawing);
        return known;
    }

    private bool IsRunShown => ActiveRun is PlotRun run && run.Job.Drawing == _shownDrawing;

    private void ShowPlan()
    {
        StopSimulation();
        ShownPreview.CancelMove();
        _shownDrawing = Drawing;
        _shownSettings = _planSettings;
    }

    private void ShowOnPreview(PaperDrawing paper)
    {
        _shownDrawing = paper.Drawing;
        _shownSettings = paper.Settings;
    }

    private static string Summarize(PlotJob plan, DrawingSource source, DrawingOptions options, PlotterSettings settings)
    {
        PlotDrawing drawing = plan.Drawing;
        if (drawing.IsEmpty) return "";

        int count = drawing.Strokes.Count;
        double length = drawing.Strokes.Sum(stroke => stroke.TotalLength);
        string line = length < 995 ? $"{length / 10:0} cm" : $"{length / 1000:0.0} m"; // 99,5 cm would become 100
        (double width, double height) = DrawingLayout.FindCopySize(drawing, options, settings);
        string size = $"{width:0} × {height:0} mm";
        if (options.CopyCount > 1) size = $"{source.DescribeCopies(options)} da {size}";
        return $"{(count == 1 ? "1 tratto" : $"{count} tratti")} · {line} di linea · {size} · " +
            DescribeDuration(TimeSpan.FromSeconds(plan.Seconds));
    }

    /// <summary>Does something heavy without stopping the window, which says so when it takes long.</summary>
    private async Task<T> WorkAsync<T>(Func<T> work)
    {
        Task<T> task = Task.Run(work);
        bool isSlow = await Task.WhenAny(task, Task.Delay(200)) != task;
        if (!isSlow) return await task;

        _slowWorks++;
        UpdateUi();
        try
        {
            return await task;
        }
        finally
        {
            _slowWorks--;
            UpdateUi(); // Without a printer to be read, nobody else would do it
        }
    }

    /// <summary>Why a drawing cannot be made with these settings, whatever the printer is doing. Null when it can.</summary>
    private string? FindDrawingProblem(PlotDrawing drawing, PlotterSettings settings)
    {
        if (_settingsProblem != null) return _settingsProblem;
        if (_isLoading) return "Attendi il caricamento del disegno.";
        if (drawing.IsEmpty) return $"Non c'è niente da disegnare. {_source?.GetEmptyAdvice(_options) ?? "Apri un file."}";

        return DrawingLayout.FindSizeProblem(drawing, settings, _options.CopyCount)
            ?? DrawingLayout.FindReachProblem(drawing, settings, _session.Status.Limits);
    }

    #endregion
}
