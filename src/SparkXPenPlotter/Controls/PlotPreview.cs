using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

namespace SparkXPenPlotter.Controls;

/// <summary>
/// The bed seen from above, with the sheet, the drawing and the pen. Everything is drawn in bed coordinates (mm) on
/// separate layers: following the pen during a job does not draw again a drawing that can have thousands of lines.
/// </summary>
public sealed class PlotPreview : FrameworkElement
{
    private const double Surroundings = 24; // Pixels around the bed, for the rulers and the name of its front side
    private const double RulerWidth = 18;   // Pixels
    private const double LabelSpace = 32;   // Pixels: how far the numbers of a ruler are, at least
    private const double Roundness = 9;     // Pixels, at the corners
    private const double GridStep = 20;     // mm
    private const double MaxZoom = 30;
    private const int PointsPerPart = 1000; // Only the parts of a drawing touched by a change are drawn again
    private const double Reach = 6;         // Pixels: how near things have to be to be taken, or to attract each other

    private static readonly double[] RulerSteps = { 1, 2, 5, 10, 20, 50, 100, 200 }; // mm

    private readonly ContainerVisual _plane = new(); // In bed coordinates
    private readonly DrawingVisual _bed = new();
    private readonly ContainerVisual _others = new(); // The lines left for the other pens
    private readonly DrawingVisual _travels = new();
    private readonly ContainerVisual _strokes = new();
    private readonly ContainerVisual _dryInk = new(); // The lines made with other pens
    private readonly ContainerVisual _ink = new();    // The part of the strokes already on the paper
    private readonly ContainerVisual _wetInk = new(); // The part of the line being drawn
    private readonly DrawingVisual _guides = new();
    private readonly DrawingVisual _pen = new();
    private readonly DrawingVisual _frame = new();    // In window coordinates
    private readonly VisualCollection _children;

    private PlotterSettings _settings = new();
    private PlotDrawing _drawing = PlotDrawing.Empty;
    private IReadOnlyList<PlotDrawing> _onSheet = Array.Empty<PlotDrawing>();
    private IReadOnlyList<Rect> _parts = Array.Empty<Rect>();
    private double _penWidth = 1;
    private PlotPosition _drawn; // What the ink layer shows
    private Point2D? _drawnTip;
    private Point2D? _tip;
    private bool _isPenUp;

    private double _scale = 1; // Pixels per mm
    private double _zoom = 1;
    private Point2D _center;   // Point of the bed at the center of the view
    private Point? _panned;    // Last position of the mouse while the view is being moved

    private readonly TranslateTransform _move = new(); // What is still to be drawn follows the mouse
    private bool _canMoveDrawing;
    private Point? _taken; // Where the mouse has taken the drawing

    public PlotPreview()
    {
        var layers = new Visual[] { _bed, _others, _travels, _strokes, _dryInk, _ink, _wetInk, _guides, _pen };
        foreach (Visual layer in layers) _plane.Children.Add(layer);
        foreach (ContainerVisual layer in new[] { _others, _travels, _strokes }) layer.Transform = _move;
        _children = new VisualCollection(this) { _plane, _frame };
        IsVisibleChanged += (_, _) => UpdateView(); // As long as it is hidden it has no size: what has changed is not drawn
        ResetView();
    }

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    #region What is shown

    /// <summary>Shows a drawing, all of it still to be made, on the sheet described by the settings.</summary>
    /// <param name="onSheet">What is already on the same sheet, made with other pens.</param>
    /// <param name="parts">Those the sheet is divided in, if it is.</param>
    public void ShowDrawing(
        PlotDrawing drawing, PlotterSettings settings, double penWidth, IReadOnlyList<PlotDrawing> onSheet, IReadOnlyList<Rect> parts)
    {
        bool isSameSheet = settings == _settings && parts.SequenceEqual(_parts);
        if (!isSameSheet)
        {
            bool isSameBed = settings.BedWidth == _settings.BedWidth && settings.BedHeight == _settings.BedHeight;
            _settings = settings;
            _parts = parts;
            if (isSameBed) DrawBed();
            else ResetView();
        }

        bool isSameDrawing = ReferenceEquals(drawing, _drawing) && penWidth == _penWidth && onSheet.SequenceEqual(_onSheet);
        if (!isSameDrawing)
        {
            _drawing = drawing;
            _onSheet = onSheet;
            _penWidth = penWidth;
            DrawDrawing();
            ClearProgress();
        }
        if (!isSameSheet || !isSameDrawing) DrawFrame();
    }

    /// <summary>Draws everything again with the colors of the theme in use.</summary>
    public void ChangeColors()
    {
        (PlotPosition position, Point2D? tip) = (_drawn, _drawnTip);
        DrawDrawing();
        ClearProgress();
        ShowProgress(position, tip);
        UpdateView();
        DrawGuides();
    }

    /// <summary>Shows what has been drawn up to a position. Only what is new is added.</summary>
    /// <param name="tip">How far the pen has got on the line that begins there, when it is known.</param>
    public void ShowProgress(PlotPosition position, Point2D? tip = null)
    {
        if (IsBefore(position, _drawn)) ClearProgress();
        if (position != _drawn)
        {
            DrawLines(_ink, GetLines(_drawn, position), "InkBrush", keepOthers: true);
            _drawn = position;
        }

        _drawnTip = tip;
        _wetInk.Children.Clear();
        if (tip is Point2D end) DrawLines(_wetInk, new[] { new[] { _drawing.Strokes[position.Stroke][position.Point], end } }, "InkBrush");
    }

    public void ClearProgress()
    {
        _ink.Children.Clear();
        _wetInk.Children.Clear();
        _drawn = default;
        _drawnTip = null;
    }

    /// <summary>Shows where the tip of the pen is, or nothing when it is not known.</summary>
    public void ShowPen(Point2D? tip, bool isUp)
    {
        if (tip == _tip && isUp == _isPenUp) return;

        _tip = tip;
        _isPenUp = isUp;
        DrawPen();
    }

    private static bool IsBefore(PlotPosition a, PlotPosition b) =>
        a.Stroke < b.Stroke || (a.Stroke == b.Stroke && a.Point < b.Point);

    private IEnumerable<List<Point2D>> GetLines(PlotPosition from, PlotPosition to)
    {
        for (int i = from.Stroke; i <= to.Stroke && i < _drawing.Strokes.Count; i++)
        {
            VectorPath stroke = _drawing.Strokes[i];
            int first = i == from.Stroke ? from.Point : 0;
            int last = i == to.Stroke ? to.Point : stroke.Count - 1;
            if (last > first) yield return stroke.GetRange(first, last - first + 1);
        }
    }

    #endregion

    #region Layers

    private void DrawBed()
    {
        Point2D corner = _settings.PaperCorner;
        double margin = _settings.SafetyMargin;
        Point2D center = _settings.PaperCenter;

        using DrawingContext dc = _bed.RenderOpen();
        dc.DrawRectangle(FindBrush("BedBrush"), CreateThinPen("BedEdgeBrush", 1.5), new Rect(0, 0, _settings.BedWidth, _settings.BedHeight));

        Pen gridPen = CreateThinPen("BedGridBrush");
        for (double x = GridStep; x < _settings.BedWidth; x += GridStep) dc.DrawLine(gridPen, new(x, 0), new(x, _settings.BedHeight));
        for (double y = GridStep; y < _settings.BedHeight; y += GridStep) dc.DrawLine(gridPen, new(0, y), new(_settings.BedWidth, y));

        dc.DrawRectangle(FindBrush("PaperBrush"), null, new Rect(corner.X, corner.Y, _settings.PaperWidth, _settings.PaperHeight));

        // Each part of the sheet has its own margins
        var sheet = new Rect(corner.X, corner.Y, _settings.PaperWidth, _settings.PaperHeight);
        foreach (Rect part in _parts) dc.DrawRectangle(null, CreateThinPen("OtherInkBrush"), part);
        foreach (Rect part in _parts.DefaultIfEmpty(sheet))
        {
            bool isRoomLeft = part.Width > 2 * margin && part.Height > 2 * margin;
            if (isRoomLeft) dc.DrawRectangle(null, CreateThinPen("MarginBrush"), Rect.Inflate(part, -margin, -margin));
        }
        dc.DrawEllipse(FindBrush("CenterBrush"), null, new(center.X, center.Y), 4 / _scale, 4 / _scale);
    }

    private void DrawDrawing()
    {
        DrawLines(_others, _drawing.Others, "OtherInkBrush");
        DrawLines(_strokes, _drawing.Strokes, "StrokeBrush");
        DrawLines(_dryInk, _onSheet.SelectMany(other => other.Strokes), "InkBrush");
        DrawTravels();
    }

    private void DrawTravels()
    {
        using DrawingContext dc = _travels.RenderOpen();
        IReadOnlyList<VectorPath> strokes = _drawing.Strokes;
        dc.DrawGeometry(null, CreateThinPen("TravelBrush", 0.8),
            CreateGeometry(strokes.Zip(strokes.Skip(1), (from, to) => new[] { from[^1], to[0] })));
    }

    private void DrawLines(ContainerVisual layer, IEnumerable<IReadOnlyList<Point2D>> lines, string brush, bool keepOthers = false)
    {
        if (!keepOthers) layer.Children.Clear();

        var pen = new Pen(FindBrush(brush), _penWidth)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        var part = new List<IReadOnlyList<Point2D>>();
        int points = 0;
        void AddPart()
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen()) dc.DrawGeometry(null, pen, CreateGeometry(part));
            layer.Children.Add(visual);
            part.Clear();
            points = 0;
        }

        foreach (IReadOnlyList<Point2D> line in lines)
        {
            part.Add(line);
            points += line.Count;
            if (points >= PointsPerPart) AddPart();
        }
        if (part.Count > 0) AddPart();
    }

    private void DrawPen()
    {
        using DrawingContext dc = _pen.RenderOpen();
        if (_tip is not Point2D tip) return;

        // A ring while it is up, filled when it touches the paper
        dc.DrawEllipse(_isPenUp ? null : FindBrush("PenBrush"), CreateThinPen("PenBrush", 2), new(tip.X, tip.Y), 6 / _scale, 6 / _scale);
        dc.DrawEllipse(FindBrush("PenBrush"), null, new(tip.X, tip.Y), 1.5 / _scale, 1.5 / _scale);
    }

    /// <summary>What stays along the sides of the window while the view moves.</summary>
    private void DrawFrame()
    {
        if (_plane.Transform == null) return; // Not arranged yet: it is drawn as soon as it is

        using DrawingContext dc = _frame.RenderOpen();
        FormattedText front = CreateText("FRONTE", 11);
        Point place = _plane.Transform.Transform(new Point(_settings.BedWidth / 2, 0));
        dc.DrawText(front, new Point(place.X - front.Width / 2, place.Y + 4));

        DrawRuler(dc, isVertical: false);
        DrawRuler(dc, isVertical: true);
        dc.DrawRectangle(FindBrush("SideBrush"), null, new Rect(0, 0, RulerWidth, RulerWidth));
    }

    /// <summary>
    /// Millimeters from the top left corner of the sheet, like the position written next to the drawing. A band shows how much
    /// of the sheet the drawing takes.
    /// </summary>
    private void DrawRuler(DrawingContext dc, bool isVertical)
    {
        Point2D corner = _settings.PaperCorner;
        Point origin = _plane.Transform.Transform(new Point(corner.X, corner.Y + _settings.PaperHeight));
        double zero = isVertical ? origin.Y : origin.X;
        double end = isVertical ? ActualHeight : ActualWidth;
        double size = isVertical ? _settings.PaperHeight : _settings.PaperWidth;

        void DrawBand(string brush, double from, double to)
        {
            from = Math.Clamp(from, 0, end);
            to = Math.Clamp(to, from, end);
            dc.DrawRectangle(FindBrush(brush), null,
                isVertical ? new Rect(0, from, RulerWidth, to - from) : new Rect(from, 0, to - from, RulerWidth));
        }

        DrawBand("SideBrush", 0, end);
        DrawBand("PanelBrush", zero, zero + size * _scale);
        if (!_drawing.IsEmpty)
        {
            double start = isVertical
                ? corner.Y + _settings.PaperHeight - _drawing.MaxY - _move.Y
                : _drawing.MinX + _move.X - corner.X;
            double length = isVertical ? _drawing.Height : _drawing.Width;
            dc.PushOpacity(0.3);
            DrawBand("AccentBrush", zero + start * _scale, zero + (start + length) * _scale);
            dc.Pop();
        }

        double step = RulerSteps.FirstOrDefault(value => value * _scale >= LabelSpace, RulerSteps[^1]);
        int parts = step is 2 or 20 or 200 ? 4 : 5;
        var pen = new Pen(FindBrush("BedEdgeBrush"), 1);
        pen.Freeze();
        for (int i = 0; i * step / parts <= size; i++)
        {
            double millimeters = i * step / parts;
            double along = Math.Floor(zero + millimeters * _scale) + 0.5; // In the middle of a pixel the line is sharp
            if (along < RulerWidth || along > end) continue;

            bool hasNumber = i % parts == 0;
            double from = hasNumber ? 2 : RulerWidth - 5;
            dc.DrawLine(pen,
                isVertical ? new Point(from, along) : new Point(along, from),
                isVertical ? new Point(RulerWidth, along) : new Point(along, RulerWidth));
            if (!hasNumber) continue;

            FormattedText number = CreateText($"{millimeters:0}", 9.5);
            if (isVertical)
            {
                var place = new Point(1, along + 3 + number.Width);
                dc.PushTransform(new RotateTransform(-90, place.X, place.Y));
                dc.DrawText(number, place);
                dc.Pop();
            }
            else
            {
                dc.DrawText(number, new Point(along + 3, 1));
            }
        }
    }

    private FormattedText CreateText(string text, double size) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), size, FindBrush("BedTextBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static StreamGeometry CreateGeometry(IEnumerable<IReadOnlyList<Point2D>> lines)
    {
        static Point ToPoint(Point2D pt) => new(pt.X, pt.Y);

        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            foreach (IReadOnlyList<Point2D> line in lines)
            {
                context.BeginFigure(ToPoint(line[0]), isFilled: false, isClosed: false);
                context.PolyLineTo(line.Skip(1).Select(ToPoint).ToList(), isStroked: true, isSmoothJoin: true);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>One of the colors of the theme in use.</summary>
    private Brush FindBrush(string name) => (Brush)FindResource(name);

    /// <summary>A pen with a width in pixels, which does not depend on how large the bed is shown.</summary>
    private Pen CreateThinPen(string brush, double pixels = 1)
    {
        var pen = new Pen(FindBrush(brush), pixels / _scale);
        pen.Freeze();
        return pen;
    }

    #endregion

    #region View

    /// <summary>The whole bed.</summary>
    public void ResetView()
    {
        _zoom = 1;
        _center = _settings.PaperCenter;
        UpdateView();
    }

    private void UpdateView()
    {
        double fit = Math.Min(
            (ActualWidth - 2 * Surroundings) / _settings.BedWidth, (ActualHeight - 2 * Surroundings) / _settings.BedHeight);
        if (fit <= 0) return; // Not arranged yet

        _scale = fit * _zoom;
        _center = new Point2D(Math.Clamp(_center.X, 0, _settings.BedWidth), Math.Clamp(_center.Y, 0, _settings.BedHeight));

        // On the bed Y goes towards the back, on the screen it goes down
        _plane.Transform = new MatrixTransform(
            _scale, 0, 0, -_scale, ActualWidth / 2 - _center.X * _scale, ActualHeight / 2 + _center.Y * _scale);
        DrawBed();
        DrawTravels();
        DrawPen();
        DrawFrame();
    }

    protected override void OnRender(DrawingContext drawingContext) =>
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // Without it the mouse is seen only over the lines

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Clip = new RectangleGeometry(new Rect(sizeInfo.NewSize), Roundness, Roundness);
        UpdateView();
    }

    /// <summary>Enlarges the point under the mouse, which stays where it is.</summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = true;
        if (_taken != null) return;

        Vector fromCenter = e.GetPosition(this) - new Point(ActualWidth / 2, ActualHeight / 2);
        var target = new Point2D(_center.X + fromCenter.X / _scale, _center.Y - fromCenter.Y / _scale);
        double zoom = Math.Clamp(_zoom * Math.Pow(1.25, e.Delta / 120.0), 1, MaxZoom);
        double scale = _scale * zoom / _zoom;

        _zoom = zoom;
        _center = zoom == 1 ? _settings.PaperCenter : new Point2D(target.X - fromCenter.X / scale, target.Y + fromCenter.Y / scale);
        UpdateView();
    }

    #endregion

    #region Mouse

    /// <summary>
    /// Whether the mouse can take the drawing to another place of the sheet. Not while it is being prepared again: until then
    /// it is seen where the mouse has left it.
    /// </summary>
    public bool CanMoveDrawing
    {
        get => _canMoveDrawing;
        set
        {
            _canMoveDrawing = value;
            if (!value && _taken != null) CancelMove();
        }
    }

    /// <summary>
    /// Where the drawing would stay if the mouse left it now: how far its center is from the one of the sheet (mm). Null when
    /// it is not being moved.
    /// </summary>
    public Point2D? DraggedTo { get; private set; }

    /// <summary><see cref="DraggedTo"/> has changed.</summary>
    public event Action? Dragged;

    /// <summary>The mouse has left the drawing in another place.</summary>
    public event Action<Point2D>? Moved;

    /// <summary>The drawing is seen where it really is, even if the mouse was holding it.</summary>
    public void CancelMove()
    {
        bool isTaken = _taken != null;
        _taken = null;
        if (DraggedTo != null || _move.X != 0 || _move.Y != 0) DragTo(null);
        if (isTaken) ReleaseMouseCapture();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2) ResetView();
        else Take(e.GetPosition(this));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Follow(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Leave();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _panned = null;
        if (_taken != null) CancelMove();
        ClearValue(CursorProperty);
    }

    /// <summary>With the whole bed in view the mouse moves the drawing, otherwise the view.</summary>
    private void Take(Point mouse)
    {
        if (_zoom > 1 && CaptureMouse())
        {
            _panned = mouse;
            Cursor = Cursors.SizeAll;
        }
        else if (IsOverDrawing(mouse) && CaptureMouse())
        {
            _taken = mouse;
        }
    }

    private void Follow(Point mouse)
    {
        if (_panned is Point before)
        {
            _panned = mouse;
            _center = new Point2D(_center.X - (mouse.X - before.X) / _scale, _center.Y + (mouse.Y - before.Y) / _scale);
            UpdateView();
        }
        else if (_taken is Point start)
        {
            Vector way = mouse - start;
            bool isClick = Math.Abs(way.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(way.Y) < SystemParameters.MinimumVerticalDragDistance;
            if (isClick && DraggedTo == null) return;

            Point2D place = FindPlace(way);
            if (place != DraggedTo) DragTo(place);
        }
        else if (IsOverDrawing(mouse))
        {
            Cursor = Cursors.SizeAll;
        }
        else
        {
            ClearValue(CursorProperty);
        }
    }

    private void Leave()
    {
        Point2D? place = DraggedTo;
        if (place is not Point2D end || end.DistanceTo(Place) < 0.01) // The points of the drawing are rounded
        {
            CancelMove();
        }
        else
        {
            // The lines stay there until the ones for the new place are ready
            _taken = null;
            DraggedTo = null;
            DrawGuides();
            Moved?.Invoke(end);
        }
        ReleaseMouseCapture();
    }

    private bool IsOverDrawing(Point mouse)
    {
        if (!CanMoveDrawing || _zoom > 1) return false;

        var area = new Rect(_drawing.MinX, _drawing.MinY, _drawing.Width, _drawing.Height);
        area.Inflate(Reach / _scale, Reach / _scale);
        return area.Contains(_plane.Transform.Inverse.Transform(mouse));
    }

    /// <summary>How far the center of the drawing is from the one of the sheet.</summary>
    private Point2D Place => new(
        (_drawing.MinX + _drawing.MaxX) / 2 - _settings.PaperCenter.X,
        (_drawing.MinY + _drawing.MaxY) / 2 - _settings.PaperCenter.Y);

    /// <summary>
    /// The place for a drawing taken so far by the mouse: inside the margins, a whole number of millimeters from the left and
    /// the top of the sheet, or in the middle when it is near.
    /// </summary>
    private Point2D FindPlace(Vector way)
    {
        double Settle(double shift, double space) =>
            Math.Abs(shift) <= Reach / _scale ? 0 : Math.Round(space + shift) - space;

        // On the screen Y goes down
        double x = Settle(Place.X + way.X / _scale, (_settings.PaperWidth - _drawing.Width) / 2);
        double y = -Settle(-Place.Y + way.Y / _scale, (_settings.PaperHeight - _drawing.Height) / 2);
        return DrawingLayout.KeepInside(new Point2D(x, y), _drawing.Width, _drawing.Height, _settings);
    }

    private void DragTo(Point2D? place)
    {
        DraggedTo = place;
        Point2D end = place ?? Place;
        _move.X = end.X - Place.X;
        _move.Y = end.Y - Place.Y;
        DrawGuides();
        DrawFrame();
        Dragged?.Invoke();
    }

    /// <summary>The lines in the middle of the sheet are seen when the drawing is there.</summary>
    private void DrawGuides()
    {
        using DrawingContext dc = _guides.RenderOpen();
        if (DraggedTo is not Point2D place) return;

        (double roomX, double roomY) = DrawingLayout.FindRoom(_drawing.Width, _drawing.Height, _settings);
        Point2D corner = _settings.PaperCorner;
        Point2D center = _settings.PaperCenter;
        Pen pen = CreateThinPen("CenterBrush");
        if (roomX > 0 && place.X == 0) dc.DrawLine(pen, new(center.X, corner.Y), new(center.X, corner.Y + _settings.PaperHeight));
        if (roomY > 0 && place.Y == 0) dc.DrawLine(pen, new(corner.X, center.Y), new(corner.X + _settings.PaperWidth, center.Y));
    }

    #endregion
}
