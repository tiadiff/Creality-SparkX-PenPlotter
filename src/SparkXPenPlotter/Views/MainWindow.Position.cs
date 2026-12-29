using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

namespace SparkXPenPlotter;

// The place of the drawing on the sheet: dragged on the preview, or written as the distance from the edges
public partial class MainWindow
{
    private Point2D? _typedShift; // While the drawing is there, the fields keep what the user is writing

    /// <summary>How far the center of the drawing is from the one of the sheet, also while the mouse is moving it.</summary>
    private Point2D ShownShift => ShownPreview.DraggedTo ?? KeepInside(_options.Shift);

    /// <summary>What is left on the left of the drawing, and above it, when it is in the middle of the sheet.</summary>
    private Point2D MiddleSpace => new((_settings.PaperWidth - Drawing.Width) / 2, (_settings.PaperHeight - Drawing.Height) / 2);

    private Point2D KeepInside(Point2D shift) => DrawingLayout.KeepInside(shift, Drawing.Width, Drawing.Height, _settings);

    private (double Left, double Top) FindShownPosition() => (MiddleSpace.X + ShownShift.X, MiddleSpace.Y - ShownShift.Y);

    private string DescribePosition()
    {
        (double left, double top) = FindShownPosition();
        return $"A {left:0.#} mm da sinistra e {top:0.#} mm dall'alto";
    }

    private void UpdatePositionPanel()
    {
        Show(PositionPanel, !Drawing.IsEmpty);
        if (Drawing.IsEmpty) return;

        string? problem = HasColorsOnSheet
            ? "Gli altri colori sono già sul foglio: il disegno deve restare dov'è. Per spostarlo premi «Foglio nuovo»."
            : null;
        (double roomX, double roomY) = DrawingLayout.FindRoom(Drawing.Width, Drawing.Height, _settings);
        Enable(TxtLeft, problem ?? (roomX > 0.05 ? null : "Il disegno occupa tutta la larghezza tra i margini: riducilo per spostarlo."));
        Enable(TxtTop, problem ?? (roomY > 0.05 ? null : "Il disegno occupa tutta l'altezza tra i margini: riducilo per spostarlo."));
        Show(BtnCenter, problem == null && ShownShift.DistanceTo(default) > 0.01);

        bool isTyping = ShownPreview.DraggedTo == null && _typedShift == _options.Shift;
        if (isTyping) return;

        (double left, double top) = FindShownPosition();
        TxtLeft.Text = $"{left:0.#}";
        TxtTop.Text = $"{top:0.#}";
    }

    private void MoveDrawing(Point2D shift, bool isTyped = false)
    {
        shift = KeepInside(shift);
        _options = _options with { Shift = new Point2D(Math.Round(shift.X, 2), Math.Round(shift.Y, 2)) };
        _typedShift = isTyped ? _options.Shift : null;
        UpdateDrawing();
    }

    private void BtnCenter_Click(object sender, RoutedEventArgs e) => MoveDrawing(default);

    #region Fields

    /// <summary>The drawing moves while the distance is being written. What is not a number yet does nothing.</summary>
    private void Position_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingUi) return;

        if (ParseNumber(((TextBox)sender).Text) is not double distance)
        {
            _typedShift = _options.Shift;
            return;
        }

        Point2D shift = KeepInside(_options.Shift);
        shift = sender == TxtLeft
            ? shift with { X = distance - MiddleSpace.X }
            : shift with { Y = MiddleSpace.Y - distance };
        MoveDrawing(shift, isTyped: true);
    }

    /// <summary>A drawing that cannot go where it has been asked stops at the margins: the fields say where it is.</summary>
    private void ShowPosition()
    {
        _typedShift = null;
        ChangeControls(UpdatePositionPanel);
    }

    private void Position_LostFocus(object sender, RoutedEventArgs e) => ShowPosition();

    private void Position_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        ShowPosition();
        ((TextBox)sender).SelectAll();
    }

    #endregion

    #region Mouse

    private void Preview_Dragged()
    {
        StopSimulation();
        (double roomX, double roomY) = DrawingLayout.FindRoom(Drawing.Width, Drawing.Height, _settings);
        if (ShownPreview.DraggedTo != null && roomX == 0 && roomY == 0)
        {
            ShowMessage(MessageKind.Info, "Il disegno riempie lo spazio tra i margini: riducilo per spostarlo.");
        }
        ChangeControls(() =>
        {
            UpdateSimulation();
            UpdatePositionPanel();
            UpdatePreview();
            UpdateWizard();
        });
    }

    private void Preview_Moved(Point2D shift) => MoveDrawing(shift);

    #endregion
}
