using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Controls;

/// <summary>
/// The little scene beside the words of the guided procedure: what has to be done, seen from the front of the printer, from near or
/// from above. It moves slowly and goes on repeating, unless Windows has been asked not to show animations.
/// </summary>
public sealed class WizardScene : FrameworkElement
{
    private const double Width0 = 400; // Every scene is drawn on this sheet, then enlarged to the space there is
    private const double Height0 = 300;
    private const double Seconds = 3.6;
    private const double SketchSize = 900; // Pixels of the longest side of the sheet, in the picture of the drawing

    // Seen from near: pixels of the scene for each millimeter, and where the parts are
    private const double Near = 4;
    private const double NozzleTip = 150;
    private const double PenX = 252;

    public static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        nameof(Phase), typeof(double), typeof(WizardScene),
        new FrameworkPropertyMetadata(0.8, FrameworkPropertyMetadataOptions.AffectsRender));

    private WizardPicture _picture;
    private Size _bed = new(260, 260);
    private Size _sheet = new(200, 150);
    private bool _hasPen = true;
    private Color? _penColor;
    private WizardSketch? _sketch;
    private ImageSource? _sketchPicture; // Made once: thousands of lines are too many for every moment of a scene
    private DrawingContext _dc = null!;  // Only while drawing

    public WizardScene()
    {
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); // The lines of the drawing become much smaller
        IsVisibleChanged += (_, _) => Animate();
    }

    /// <summary>Where the scene is, from 0 to 1.</summary>
    public double Phase
    {
        get => (double)GetValue(PhaseProperty);
        set => SetValue(PhaseProperty, value);
    }

    /// <param name="bed">Its size (mm), and the one of the sheet: from above they are seen as they are.</param>
    /// <param name="hasPen">Whether the pen is already on the printer.</param>
    /// <param name="penColor">Null when it is not known: any color will do.</param>
    /// <param name="sketch">The drawing of the user, for the scenes where it is already on the sheet. Null when there is none.</param>
    public void Show(WizardPicture picture, Size bed, Size sheet, bool hasPen, Color? penColor, WizardSketch? sketch)
    {
        bool isSame = picture == _picture && bed == _bed && sheet == _sheet && hasPen == _hasPen && penColor == _penColor && sketch == _sketch;
        if (isSame) return;

        bool isAnother = picture != _picture;
        if (sketch != _sketch || penColor != _penColor) _sketchPicture = null;
        (_picture, _bed, _sheet, _hasPen, _penColor, _sketch) = (picture, bed, sheet, hasPen, penColor, sketch);
        if (isAnother) Animate();
        InvalidateVisual();
    }

    /// <summary>Draws everything again with the colors of the theme in use.</summary>
    public void ChangeColors()
    {
        _sketchPicture = null;
        InvalidateVisual();
    }

    /// <summary>From the beginning, and only as long as somebody can see it.</summary>
    private void Animate()
    {
        if (!IsVisible || !SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(PhaseProperty, null);
            Phase = FindStillPhase(_picture);
            return;
        }
        var motion = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(Seconds)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(motion, 30);
        BeginAnimation(PhaseProperty, motion);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        double scale = Math.Min(ActualWidth / Width0, ActualHeight / Height0);
        if (scale <= 0) return;

        _dc = drawingContext;
        _dc.PushTransform(new MatrixTransform(
            scale, 0, 0, scale, (ActualWidth - Width0 * scale) / 2, (ActualHeight - Height0 * scale) / 2));
        DrawScene();
        _dc.Pop();
    }

    private void DrawScene()
    {
        switch (_picture)
        {
            case WizardPicture.Holder: DrawHolder(); break;
            case WizardPicture.HandMoves: DrawHandMoves(); break;
            case WizardPicture.PenOff: DrawPenOff(); break;
            case WizardPicture.PowerOn: DrawPowerOn(); break;
            case WizardPicture.FreeBed: DrawFreeBed(); break;
            case WizardPicture.CameraOff: DrawCameraOff(); break;
            case WizardPicture.Report: DrawReport(); break;
            case WizardPicture.Protection: DrawProtection(); break;
            case WizardPicture.StayClose: DrawStayClose(); break;
            case WizardPicture.HomeUp: DrawHome(); break;
            case WizardPicture.WentDown: DrawWentDown(); break;
            case WizardPicture.FixSheet: DrawFixSheet(); break;
            case WizardPicture.HeadUp: DrawHeadUp(); break;
            case WizardPicture.MountPen: DrawMountPen(); break;
            case WizardPicture.TightenPen: DrawTightenPen(); break;
            case WizardPicture.CapOff: DrawCap(isLeaving: true); break;
            case WizardPicture.CapOn: DrawCap(isLeaving: false); break;
            case WizardPicture.TouchCenter: DrawTouchPoint(isCorner: false); break;
            case WizardPicture.TouchCorner: DrawTouchPoint(isCorner: true); break;
            case WizardPicture.LowerFar: DrawLowering(from: 34, to: 12, steps: 2, "circa un dito"); break;
            case WizardPicture.LowerNear: DrawLowering(from: 12, to: 2, steps: 5, "un soffio"); break;
            case WizardPicture.LowerTouch: DrawLowering(from: 2, to: 0, steps: 6, "sfiora"); break;
            case WizardPicture.PressMore: DrawPressMore(); break;
            case WizardPicture.Contact: DrawContact(); break;
            case WizardPicture.Trial: DrawTrial(); break;
            case WizardPicture.TrialLook: DrawTrialLook(); break;
            case WizardPicture.Finished: DrawFinished(); break;
            case WizardPicture.SwapPen: DrawSwapPen(); break;
            case WizardPicture.SwapSheet: DrawSwapSheet(); break;
            case WizardPicture.TakeSheet: DrawTakeSheet(); break;
            case WizardPicture.Printing: DrawPrinting(); break;
            case WizardPicture.Trouble: DrawTrouble(); break;
            case WizardPicture.Waiting: DrawWaiting(); break;
            case WizardPicture.Overview: DrawOverview(); break;
        }
    }

    #region Time

    /// <summary>Without animations: the moment that says the most.</summary>
    private static double FindStillPhase(WizardPicture picture) => picture switch
    {
        WizardPicture.TouchCenter or WizardPicture.TouchCorner => 0.35, // Before the pen covers the place
        WizardPicture.PenOff => 0.5,
        WizardPicture.Trial or WizardPicture.Overview => 0.6,
        WizardPicture.TakeSheet or WizardPicture.SwapSheet => 0.65,
        _ => 0.8
    };

    /// <summary>How much of a part of the scene has passed, from 0 to 1, starting and stopping gently.</summary>
    private double Part(double from, double to)
    {
        double x = Math.Clamp((Phase - from) / (to - from), 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>Goes from 0 to 1 and back, the given number of times in the whole scene.</summary>
    private double Swing(int times = 1) => (1 - Math.Cos(2 * Math.PI * times * Phase)) / 2;

    #endregion

    #region Tools

    private Brush Find(string name) => (Brush)FindResource(name);

    private Brush PenBrush => _penColor is Color color ? new SolidColorBrush(color) : Find("TravelBrush");

    private static Pen CreatePen(Brush brush, double width, bool isDashed = false) => new(brush, width)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round,
        LineJoin = PenLineJoin.Round,
        DashStyle = isDashed ? new DashStyle(new double[] { 2, 3 }, 0) : DashStyles.Solid
    };

    private void Box(string brush, double x, double y, double width, double height, double radius = 0, string? edge = "LineBrush") =>
        _dc.DrawRoundedRectangle(Find(brush), edge == null ? null : CreatePen(Find(edge), 1.2), new Rect(x, y, width, height), radius, radius);

    private void Shape(Brush? fill, Brush? edge, double width, bool isClosed, params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(points[0], fill != null, isClosed);
            context.PolyLineTo(points.Skip(1).ToList(), isStroked: true, isSmoothJoin: true);
        }
        _dc.DrawGeometry(fill, edge == null ? null : CreatePen(edge, width), geometry);
    }

    private void Line(Brush brush, double width, params Point[] points) => Shape(null, brush, width, isClosed: false, points);

    private void Dashes(Brush brush, double width, Point from, Point to) => _dc.DrawLine(CreatePen(brush, width, isDashed: true), from, to);

    /// <summary>An arrow whose point swings a little: it says that something has to be moved.</summary>
    private void Arrow(Point from, Point to, string brush = "AccentBrush", double width = 5)
    {
        Vector way = to - from;
        double length = way.Length;
        way.Normalize();
        Vector side = new(-way.Y, way.X);
        Point end = from + way * (length - 5 + 5 * Swing(2));
        double head = width * 2.2;
        Brush fill = Find(brush);
        Line(fill, width, from, end - way * head);
        Shape(fill, fill, 1, isClosed: true, end, end - way * head * 1.3 + side * head * 0.8, end - way * head * 1.3 - side * head * 0.8);
    }

    private void Symbol(string glyph, double x, double y, double size, string brush) => Write(glyph, x, y, size, Find(brush), "Segoe MDL2 Assets");

    private void Caption(string text, double x, double y, double size = 13, string brush = "SoftTextBrush") =>
        Write(text, x, y, size, Find(brush), "Segoe UI Semibold");

    /// <param name="x">Of its middle, as for the height.</param>
    private void Write(string text, double x, double y, double size, Brush brush, string font)
    {
        var words = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(font), size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        _dc.DrawText(words, new Point(x - words.Width / 2, y - words.Height / 2));
    }

    private void Tick(double x, double y, double size, double opacity = 1)
    {
        _dc.PushOpacity(opacity);
        _dc.DrawEllipse(Find("PrintingModeBrush"), null, new Point(x, y), size, size);
        Line(Find("OnColorBrush"), size / 4.5,
            new(x - size * 0.42, y + size * 0.02), new(x - size * 0.1, y + size * 0.34), new(x + size * 0.45, y - size * 0.3));
        _dc.Pop();
    }

    private void Cross(double x, double y, double size)
    {
        _dc.DrawEllipse(Find("DangerBrush"), null, new Point(x, y), size, size);
        double arm = size * 0.38;
        Line(Find("OnColorBrush"), size / 4.5, new(x - arm, y - arm), new(x + arm, y + arm));
        Line(Find("OnColorBrush"), size / 4.5, new(x + arm, y - arm), new(x - arm, y + arm));
    }

    /// <summary>A distance between two heights, with its name.</summary>
    private void Measure(double x, double top, double bottom, string text)
    {
        Brush brush = Find("AttentionBrush");
        Line(brush, 1.6, new(x, top), new(x, bottom));
        Line(brush, 1.6, new(x - 6, top), new(x + 6, top));
        Line(brush, 1.6, new(x - 6, bottom), new(x + 6, bottom));
        double middle = Math.Min((top + bottom) / 2, bottom - 13); // A short distance is lower than its name, which must not be on the line
        Write(text, x + 14 + text.Length * 3.6, middle, 14, brush, "Segoe UI Semibold");
    }

    #endregion

    #region The printer from the front

    /// <param name="x">Of the head: 0 on the left, 1 on the right.</param>
    /// <param name="height">Of the nozzle over the bed: 1 is the top.</param>
    private void DrawPrinter(double x, double height, bool hasPen, bool hasHolder = true, bool hasSheet = true)
    {
        Box("SideBrush", 84, 26, 232, 10, 4, "EdgeBrush");
        Box("SideBrush", 84, 30, 12, 214, 3, "EdgeBrush");
        Box("SideBrush", 304, 30, 12, 214, 3, "EdgeBrush");
        Box("PanelBrush", 66, 244, 268, 26, 7, "EdgeBrush");

        double beam = 172 - height * 112; // The nozzle is 46 below it
        Box("ButtonBrush", 90, beam, 220, 11, 3, "EdgeBrush");
        Box("ButtonHoverBrush", 116, 232, 168, 7, 2, "EdgeBrush");
        if (hasSheet) Box("PaperBrush", 146, 229, 108, 3, 1, null);

        double head = 128 + x * 136;
        Box("PanelBrush", head - 23, beam - 17, 46, 50, 6, "MutedTextBrush");
        Box("SideBrush", head - 14, beam - 8, 28, 14, 7, "EdgeBrush");
        Shape(Find("AttentionBrush"), null, 0, isClosed: true,
            new(head - 6, beam + 33), new(head + 6, beam + 33), new(head + 2, beam + 43), new(head - 2, beam + 43));
        if (hasHolder) Box("PrimaryBrush", head + 8, beam + 9, 20, 20, 3, null);
        if (hasPen) DrawPen(head + 18, beam - 14, beam + 53, 7);
    }

    /// <summary>A pen standing up, with its tip down.</summary>
    private void DrawPen(double x, double top, double tip, double width, Brush? color = null)
    {
        Brush brush = color ?? PenBrush;
        double cone = width * 1.5;
        Pen edge = CreatePen(Find("WindowBrush"), 0.8);
        _dc.DrawRoundedRectangle(brush, edge, new Rect(x - width / 2, top, width, tip - cone - top), width / 3, width / 3);
        Shape(Find("SoftTextBrush"), Find("WindowBrush"), 0.8, isClosed: true,
            new(x - width / 2, tip - cone), new(x + width / 2, tip - cone), new(x + width / 12, tip), new(x - width / 12, tip));
    }

    private void DrawHandMoves()
    {
        double x = Swing();
        DrawPrinter(x, 0.42, hasPen: true, hasSheet: false);
        Arrow(new(170, 60), new(112, 60));
        Arrow(new(230, 60), new(288, 60));
        Caption("a mano, piano, fino in fondo", 200, 284);
    }

    private void DrawPowerOn()
    {
        DrawPrinter(0.5, 0.3, _hasPen);
        _dc.PushOpacity(0.35 + 0.65 * Swing(2));
        _dc.DrawEllipse(Find("PrintingModeBrush"), null, new Point(316, 257), 8, 8);
        _dc.Pop();
        Symbol("\uE7E8", 200, 90, 58, "GoodBrush");
        for (int i = 0; i < 3; i++)
        {
            _dc.PushOpacity(Part(0.15 + i * 0.18, 0.3 + i * 0.18));
            double size = 15 + i * 12;
            var arc = new PathGeometry(new[]
            {
                new PathFigure(new Point(352 - size * 0.7, 66 - size * 0.7), new PathSegment[]
                {
                    new ArcSegment(new Point(352 + size * 0.7, 66 - size * 0.7), new Size(size, size), 90, false, SweepDirection.Clockwise, true)
                }, false)
            });
            _dc.DrawGeometry(null, CreatePen(Find("AccentBrush"), 4), arc);
            _dc.Pop();
        }
        _dc.DrawEllipse(Find("AccentBrush"), null, new Point(352, 66), 5, 5);
    }

    private void DrawProtection()
    {
        double safe = 0.35 + 0.1 * Swing();
        DrawPrinter(0.5, safe, _hasPen);
        Dashes(Find("GoodBrush"), 2.5, new(112, 216), new(288, 216));
        _dc.PushOpacity(0.94);
        Symbol("\uE83D", 344, 150, 64, "GoodBrush");
        _dc.Pop();
        Tick(344, 148, 15, Part(0.2, 0.45));
        Caption("la testina non scende più da sola", 200, 286);
    }

    private void DrawStayClose()
    {
        DrawPrinter(0.5, 0.25 + 0.4 * Swing(), hasPen: false);
        double size = 24 + 3 * Swing(2);
        _dc.DrawEllipse(Find("DangerBrush"), CreatePen(Find("OnColorBrush"), 2), new Point(364, 184), size, size);
        Symbol("\uE7BA", 364, 182, 22, "OnColorBrush");
        Caption("a portata", 364, 222, 12);
        Caption("di mano", 364, 236, 12);
        Symbol("\uE7B3", 42, 92, 34, "AccentBrush");
        Caption("guardala", 42, 124, 12);
    }

    /// <summary>Up, to a corner, up again and over the middle.</summary>
    private void DrawHome()
    {
        double height = 0.12 + 0.2 * Part(0.05, 0.25) + 0.22 * Part(0.55, 0.72);
        double x = 0.62 - 0.6 * Part(0.28, 0.5) + 0.48 * Part(0.75, 0.95);
        DrawPrinter(x, height, _hasPen);
        Arrow(new(360, 200), new(360, 92), "GoodBrush", 7);
        Caption("solo verso l'alto", 200, 286);
    }

    private void DrawWentDown()
    {
        DrawPrinter(0.5, 0.5 - 0.46 * Part(0.2, 0.7), hasPen: false);
        Arrow(new(360, 92), new(360, 200), "BadBrush", 7);
        Cross(52, 128, 24);
    }

    private void DrawHeadUp()
    {
        DrawPrinter(0.5, 0.2 + 0.45 * Part(0.1, 0.75), hasPen: false);
        Arrow(new(360, 200), new(360, 92), "AccentBrush", 7);
    }

    private void DrawPrinting()
    {
        DrawPrinter(0.38 + 0.24 * Swing(2), 0.26, hasPen: false, hasSheet: false);
        double grown = 26 + 6 * Phase;
        for (double y = 0; y < grown; y += 4) Box("AccentBrush", 178, 228 - y, 44, 3.4, 1, null);
    }

    #endregion

    #region The head from near

    /// <param name="lift">How much everything is higher than usual (pixels).</param>
    private void DrawHead(double lift = 0, bool hasHolder = true, double holderShift = 0, double knobTurn = 0)
    {
        _dc.PushTransform(new TranslateTransform(0, -lift));
        Box("PanelBrush", 84, -30, 172, 140, 12, "MutedTextBrush");
        Box("SideBrush", 112, 14, 80, 34, 17, "EdgeBrush");
        Box("ButtonHoverBrush", 134, 110, 36, 18, 3, "MutedTextBrush");
        Shape(Find("AttentionBrush"), Find("WindowBrush"), 0.8, isClosed: true,
            new(140, 128), new(164, 128), new(156, NozzleTip), new(148, NozzleTip));
        if (hasHolder)
        {
            _dc.PushTransform(new TranslateTransform(holderShift, 0));
            Box("PrimaryBrush", 224, 34, 56, 62, 7, "WindowBrush");
            Line(Find("AccentBrush"), 3, new(192, 46), new(226, 46)); // The two leaves
            Line(Find("AccentBrush"), 3, new(192, 84), new(226, 84));
            var knob = new Point(300, 64);
            Line(Find("MutedTextBrush"), 6, new(280, 64), knob);
            _dc.DrawEllipse(Find("PenBrush"), CreatePen(Find("WindowBrush"), 1), knob, 17, 17);
            for (int i = 0; i < 6; i++)
            {
                double angle = knobTurn + i * Math.PI / 3;
                var way = new Vector(Math.Cos(angle), Math.Sin(angle));
                Line(Find("WindowBrush"), 2, knob + way * 10, knob + way * 15);
            }
            _dc.Pop();
        }
        _dc.Pop();
    }

    private void DrawPaperEdge(double y)
    {
        Box("PaperBrush", 40, y, 320, 5, 1, null);
        Box("ButtonHoverBrush", 24, y + 5, 352, 14, 3, "EdgeBrush");
    }

    private void DrawHolder()
    {
        double shift = 70 * (1 - Part(0.05, 0.5));
        DrawHead(0, hasHolder: true, holderShift: shift);
        if (shift > 4) Arrow(new(372, 150), new(306, 150));
        Tick(150, 190, 17, Part(0.55, 0.7));
        Caption("sotto la finestrella, 2-3 mm sopra il bordo", 200, 244);
    }

    private void DrawPenOff()
    {
        DrawHead();
        double out_ = 170 * Part(0.15, 0.75);
        _dc.PushOpacity(1 - Part(0.6, 0.8));
        DrawPen(PenX, 2 - out_, NozzleTip + 12 * Near - out_, 22);
        _dc.Pop();
        Arrow(new(330, 190), new(330, 110));
        DrawPaperEdge(262);
    }

    private void DrawMountPen()
    {
        double tip = NozzleTip + 12 * Near;
        double above = 150 * (1 - Part(0.05, 0.5));
        DrawHead();
        DrawPen(PenX, 2 - above, tip - above, 22);
        DrawPaperEdge(262);
        _dc.PushOpacity(Part(0.5, 0.65));
        Dashes(Find("AttentionBrush"), 1.4, new(160, NozzleTip), new(312, NozzleTip));
        Dashes(Find("AttentionBrush"), 1.4, new(262, tip), new(312, tip));
        Measure(312, NozzleTip, tip, "12 mm");
        _dc.Pop();
        if (above > 6) Arrow(new(330, 30), new(330, 104));
    }

    private void DrawTightenPen()
    {
        DrawHead(knobTurn: 4 * Part(0.05, 0.6));
        DrawPen(PenX, 2, NozzleTip + 12 * Near, 22);
        DrawPaperEdge(262);
        var arc = new PathGeometry(new[]
        {
            new PathFigure(new Point(274, 40), new PathSegment[]
            {
                new ArcSegment(new Point(326, 46), new Size(34, 34), 0, false, SweepDirection.Clockwise, true)
            }, false)
        });
        _dc.DrawGeometry(null, CreatePen(Find("AccentBrush"), 5), arc);
        Shape(Find("AccentBrush"), Find("AccentBrush"), 1, isClosed: true, new(332, 58), new(316, 47), new(334, 41));
        Tick(150, 200, 17, Part(0.62, 0.75));
    }

    private void DrawCap(bool isLeaving)
    {
        double away = 86 * (isLeaving ? Part(0.12, 0.6) : 1 - Part(0.12, 0.6));
        DrawPen(200, 20, 196, 34);
        double y = 134 + away;
        Box("ButtonHoverBrush", 178, y, 44, 78, 10, "MutedTextBrush");
        Box("MutedTextBrush", 222, y + 8, 6, 44, 3, null); // Its clip
        if (isLeaving) Arrow(new(276, 160), new(276, 226));
        else Arrow(new(276, 226), new(276, 160));
        if (isLeaving) Tick(124, 188, 17, Part(0.62, 0.75));
    }

    /// <param name="from">How far the tip is from the paper (mm), at the beginning and at the end.</param>
    private void DrawLowering(double from, double to, int steps, string text)
    {
        double step = Math.Floor(Part(0.05, 0.75) * steps + 0.001) / steps; // As the buttons do
        double paper = 262;
        double scale = from > 20 ? 2.6 : from > 5 ? 5 : 14; // The nearer, the larger
        double tip = paper - (from + (to - from) * step) * scale;
        DrawHeadOver(tip);
        DrawPaperEdge(paper);
        if (tip < paper - 9) Measure(PenX + 26, tip, paper, text);
        else Caption(text, PenX + 58, paper - 16, 14, to == 0 ? "GoodBrush" : "AttentionBrush");
        Arrow(new(46, 120), new(46, 204));
    }

    /// <summary>The head and its pen, with the tip at a height of the scene.</summary>
    private void DrawHeadOver(double tip)
    {
        double lift = NozzleTip + 12 * Near - tip;
        DrawHead(lift);
        DrawPen(PenX, 2 - lift, tip, 22);
    }

    private void DrawPressMore()
    {
        const double paper = 262;
        double down = 12 * Part(0.2, 0.6); // The holder goes on, the pen stays where the paper is
        double lift = NozzleTip + 12 * Near - paper;
        DrawHead(lift - down);
        DrawPen(PenX, 2 - lift, paper, 22);
        DrawPaperEdge(paper);
        Arrow(new(46, 120), new(46, 204));
        Caption("0,3 mm", 330, 214, 15, "AttentionBrush");
    }

    private void DrawContact()
    {
        const double paper = 262;
        double up = 70 * Part(0.5, 0.85);
        DrawHeadOver(paper - up);
        DrawPaperEdge(paper);
        double shown = Part(0.12, 0.3);
        _dc.PushOpacity(shown);
        Dashes(Find("GoodBrush"), 2, new(60, paper - 1), new(340, paper - 1));
        _dc.Pop();
        Tick(66, 200, 19, shown);
        if (up > 4) Arrow(new(344, 206), new(344, 130), "GoodBrush");
    }

    #endregion

    #region The bed from above

    /// <summary>The place of the bed in the scene, and the one of the sheet on it.</summary>
    private (Rect Bed, Rect Sheet) FindPlaces()
    {
        double scale = Math.Min(250 / _bed.Width, 232 / _bed.Height);
        var bed = new Rect(200 - _bed.Width * scale / 2, 22, _bed.Width * scale, _bed.Height * scale);
        double width = Math.Min(_sheet.Width, _bed.Width) * scale;
        double height = Math.Min(_sheet.Height, _bed.Height) * scale;
        return (bed, new Rect(bed.X + (bed.Width - width) / 2, bed.Y + (bed.Height - height) / 2, width, height));
    }

    private void DrawBed(Rect bed)
    {
        Box("BedBrush", bed.X, bed.Y, bed.Width, bed.Height, 8, "EdgeBrush");
        Pen grid = CreatePen(Find("BedGridBrush"), 0.8);
        for (int i = 1; i < 6; i++)
        {
            _dc.DrawLine(grid, new(bed.X + bed.Width * i / 6, bed.Y + 4), new(bed.X + bed.Width * i / 6, bed.Bottom - 4));
            _dc.DrawLine(grid, new(bed.X + 4, bed.Y + bed.Height * i / 6), new(bed.Right - 4, bed.Y + bed.Height * i / 6));
        }
        Caption("fronte", bed.X + bed.Width / 2, bed.Bottom + 14, 12, "MutedTextBrush");
    }

    private void DrawSheet(Rect sheet) => Box("PaperBrush", sheet.X, sheet.Y, sheet.Width, sheet.Height, 1, "EdgeBrush");

    /// <summary>Seen from above a pen is a ring, filled when it touches the paper.</summary>
    private void DrawTip(Point tip, bool isDown) =>
        _dc.DrawEllipse(isDown ? PenBrush : null, CreatePen(PenBrush, 3), tip, isDown ? 6 : 10, isDown ? 6 : 10);

    private void DrawFreeBed()
    {
        (Rect bed, _) = FindPlaces();
        DrawBed(bed);
        double gone = Part(0.25, 0.6);
        _dc.PushOpacity(1 - gone);
        _dc.PushTransform(new TranslateTransform(0, -30 * gone));
        Box("AccentBrush", 146, 78, 44, 44, 4, "WindowBrush");
        Box("AttentionBrush", 222, 128, 38, 26, 4, "WindowBrush");
        Line(Find("MutedTextBrush"), 6, new(164, 190), new(226, 206));
        _dc.Pop();
        _dc.Pop();
        Tick(bed.X + bed.Width / 2, bed.Y + bed.Height / 2, 30, Part(0.62, 0.78));
    }

    private void DrawFixSheet()
    {
        (Rect bed, Rect sheet) = FindPlaces();
        DrawBed(bed);
        double down = Part(0.02, 0.25);
        _dc.PushOpacity(down);
        DrawSheet(new Rect(sheet.X, sheet.Y - 26 * (1 - down), sheet.Width, sheet.Height));
        _dc.Pop();

        Point[] corners = { sheet.TopLeft, sheet.TopRight, sheet.BottomRight, sheet.BottomLeft };
        for (int i = 0; i < corners.Length; i++)
        {
            _dc.PushOpacity(0.85 * Part(0.28 + i * 0.1, 0.36 + i * 0.1));
            _dc.PushTransform(new RotateTransform(i % 2 == 0 ? -45 : 45, corners[i].X, corners[i].Y));
            Box("AttentionBrush", corners[i].X - 20, corners[i].Y - 7, 40, 14, 1, null);
            _dc.Pop();
            _dc.Pop();
        }
    }

    private void DrawTouchPoint(bool isCorner)
    {
        (Rect bed, Rect sheet) = FindPlaces();
        DrawBed(bed);
        DrawSheet(sheet);
        Point target = isCorner ? sheet.BottomLeft : new Point(sheet.X + sheet.Width / 2, sheet.Y + sheet.Height / 2);
        if (!isCorner)
        {
            Brush pencil = Find("OtherInkBrush");
            Dashes(pencil, 1.4, sheet.TopLeft, sheet.BottomRight);
            Dashes(pencil, 1.4, sheet.TopRight, sheet.BottomLeft);
        }
        _dc.DrawEllipse(null, CreatePen(Find("CenterBrush"), 3), target, 16 + 5 * Swing(2), 16 + 5 * Swing(2));
        Line(Find("CenterBrush"), 2.5, new(target.X - 9, target.Y), new(target.X + 9, target.Y));
        Line(Find("CenterBrush"), 2.5, new(target.X, target.Y - 9), new(target.X, target.Y + 9));

        double arrived = Part(0.1, 0.6);
        var start = new Point(target.X + (isCorner ? 96 : 84), target.Y - 74);
        DrawTip(start + (target - start) * arrived, isDown: false);
    }

    private void DrawTrial()
    {
        (Rect bed, Rect sheet) = FindPlaces();
        DrawBed(bed);
        DrawSheet(sheet);
        var from = new Point(sheet.X + sheet.Width * 0.1, sheet.Bottom - sheet.Height * 0.07);
        var to = from + new Vector(sheet.Width * 0.2, 0);
        Point tip = from + (to - from) * Part(0.15, 0.6);
        Line(PenBrush, 4, from, tip);
        double away = Part(0.7, 0.95);
        DrawTip(tip + new Vector(30, -60) * away, isDown: away < 0.02);
    }

    private void DrawSwapSheet()
    {
        (Rect bed, Rect sheet) = FindPlaces();
        DrawBed(bed);
        double left = Part(0.05, 0.4);
        double come = Part(0.45, 0.85);
        _dc.PushOpacity(1 - left);
        _dc.PushTransform(new TranslateTransform(-120 * left, 0));
        DrawSheet(sheet);
        DrawInk(sheet);
        _dc.Pop();
        _dc.Pop();
        _dc.PushOpacity(come);
        _dc.PushTransform(new TranslateTransform(120 * (1 - come), 0));
        DrawSheet(sheet);
        _dc.Pop();
        _dc.Pop();
        Line(Find("GoodBrush"), 5, // The square that stays there, to put the next one in the same place
            new(sheet.X - 4, sheet.Bottom - 46), new(sheet.X - 4, sheet.Bottom + 4), new(sheet.X + 56, sheet.Bottom + 4));
    }

    private void DrawTakeSheet()
    {
        (Rect bed, Rect sheet) = FindPlaces();
        DrawBed(bed);
        double gone = Part(0.2, 0.8);
        _dc.PushTransform(new TranslateTransform(60 * gone, -16 * gone));
        _dc.PushTransform(new RotateTransform(-7 * gone, 200, 140));
        DrawSheet(sheet);
        DrawInk(sheet);
        _dc.Pop();
        _dc.Pop();
        Arrow(new(326, 250), new(376, 214));
    }

    #endregion

    #region Drawings

    /// <summary>What the pen has drawn on the sheet: the drawing of the user or, as long as there is none, the one of the example.</summary>
    private void DrawInk(Rect sheet)
    {
        if (_sketch == null) DrawBoat(sheet, 1);
        else _dc.DrawImage(_sketchPicture ??= CreatePicture(_sketch), sheet);
    }

    private ImageSource CreatePicture(WizardSketch sketch)
    {
        Rect sheet = sketch.Sheet;
        double scale = SketchSize / Math.Max(sheet.Width, sheet.Height);
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, -scale, -sheet.X * scale, sheet.Bottom * scale)); // On the bed Y goes up
            if (sketch.HasColors)
            {
                foreach (IGrouping<int, VectorPath> pen in sketch.Drawing.Strokes.Concat(sketch.Drawing.Others).GroupBy(line => line.Color))
                {
                    int rgb = pen.Key;
                    DrawLines(dc, pen, new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)), sketch.TipWidth);
                }
            }
            else
            {
                DrawLines(dc, sketch.Drawing.Strokes, PenBrush, sketch.TipWidth);
            }
        }

        var picture = new RenderTargetBitmap(
            Math.Max(1, (int)(sheet.Width * scale)), Math.Max(1, (int)(sheet.Height * scale)), 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    private static void DrawLines(DrawingContext dc, IEnumerable<VectorPath> lines, Brush brush, double width)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            foreach (VectorPath line in lines.Where(line => line.Count > 0))
            {
                context.BeginFigure(new Point(line[0].X, line[0].Y), isFilled: false, isClosed: false);
                context.PolyLineTo(line.Skip(1).Select(pt => new Point(pt.X, pt.Y)).ToList(), isStroked: true, isSmoothJoin: true);
            }
        }
        dc.DrawGeometry(null, CreatePen(brush, width), geometry);
    }

    /// <summary>A little boat, as in one of the samples: only a part of its lines, up to the whole of it.</summary>
    private Point? DrawBoat(Rect sheet, double part)
    {
        double size = Math.Min(sheet.Width, sheet.Height * 1.3) * 0.74;
        Point At(double x, double y) => new(sheet.X + sheet.Width / 2 + (x - 0.5) * size, sheet.Y + sheet.Height / 2 + (y - 0.42) * size);
        Point[][] lines =
        {
            new[] { At(0.12, 0.55), At(0.88, 0.55), At(0.74, 0.74), At(0.24, 0.74), At(0.12, 0.55) },
            new[] { At(0.47, 0.55), At(0.47, 0.02) },
            new[] { At(0.5, 0.06), At(0.82, 0.48), At(0.5, 0.48), At(0.5, 0.06) },
            new[] { At(0.43, 0.14), At(0.2, 0.48), At(0.43, 0.48), At(0.43, 0.14) },
            Enumerable.Range(0, 25).Select(i => At(i / 24.0, 0.84 + 0.025 * Math.Sin(i * Math.PI / 3))).ToArray()
        };
        double total = lines.Sum(line => line.Zip(line.Skip(1), (a, b) => (b - a).Length).Sum());
        double left = total * part;
        Point? tip = null;
        foreach (Point[] line in lines)
        {
            var drawn = new List<Point> { line[0] };
            for (int i = 1; i < line.Length && left > 0; i++)
            {
                Vector way = line[i] - line[i - 1];
                double done = Math.Min(1, left / way.Length);
                drawn.Add(line[i - 1] + way * done);
                left -= way.Length;
            }
            if (drawn.Count > 1)
            {
                Line(PenBrush, 3, drawn.ToArray());
                tip = drawn[^1];
            }
            if (left <= 0) break;
        }
        return tip;
    }

    private void DrawOverview()
    {
        var sheet = new Rect(62, 40, 276, 206);
        Box("BedBrush", 34, 18, 332, 252, 12, "EdgeBrush");
        DrawSheet(sheet);
        Point? tip = DrawBoat(sheet, Part(0.02, 0.82));
        if (tip is not Point pen) return;

        double lift = 16 * Part(0.84, 0.94);
        _dc.PushTransform(new RotateTransform(28, pen.X, pen.Y - lift));
        DrawPen(pen.X, pen.Y - lift - 112, pen.Y - lift, 17);
        _dc.Pop();
    }

    private void DrawFinished()
    {
        string[] colors = { "AccentBrush", "AttentionBrush", "TravelBrush", "GoodBrush", "PenBrush" };
        for (int i = 0; i < 26; i++)
        {
            // Each piece falls in its own way, always the same
            double x = 20 + i * 73 % 360;
            double y = (i * 47 % 300 + Phase * 300) % 320 - 10;
            _dc.PushTransform(new RotateTransform(i * 40 + Phase * 360, x, y));
            Box(colors[i % colors.Length], x - 4, y - 2.5, 8, 5, 1, null);
            _dc.Pop();
        }
        double scale = Math.Min(256 / _sheet.Width, 206 / _sheet.Height);
        var size = new Size(_sheet.Width * scale, _sheet.Height * scale);
        var sheet = new Rect(200 - size.Width / 2, 140 - size.Height / 2, size.Width, size.Height);
        _dc.PushTransform(new RotateTransform(-3, 200, 140));
        DrawSheet(sheet);
        DrawInk(sheet);
        _dc.Pop();
        Tick(sheet.Right - 4, sheet.Bottom - 2, 28);
    }

    private void DrawTrialLook()
    {
        Box("PaperBrush", 40, 34, 320, 226, 4, "EdgeBrush");
        Brush ink = PenBrush;
        Dashes(ink, 1.6, new(70, 86), new(230, 86));
        Line(ink, 4.5, new(70, 146), new(230, 146));
        Line(ink, 13, new(70, 206), new(230, 206));
        double shown = 0.55 + 0.45 * Swing();
        _dc.PushOpacity(shown);
        Tick(292, 146, 16);
        _dc.Pop();
        Write("chiara", 292, 86, 15, Find("OtherModeBrush"), "Segoe UI Semibold");
        Write("marcata", 292, 206, 15, Find("OtherModeBrush"), "Segoe UI Semibold");
    }

    private void DrawSwapPen()
    {
        double left = Part(0.05, 0.45);
        double come = Part(0.4, 0.8);
        Box("PrimaryBrush", 166, 120, 68, 58, 9, "WindowBrush");
        _dc.PushOpacity(1 - left);
        DrawPen(200, 40 - 90 * left, 236 - 90 * left, 28, Find("MutedTextBrush"));
        _dc.Pop();
        _dc.PushOpacity(come);
        DrawPen(200, 40 - 90 * (1 - come), 236 - 90 * (1 - come), 28);
        _dc.Pop();
        DrawPaperEdge(262);
        Arrow(new(104, 160), new(104, 84), "MutedTextBrush");
        Arrow(new(296, 84), new(296, 160));
    }

    private void DrawCameraOff()
    {
        Box("PanelBrush", 90, 40, 220, 160, 14, "EdgeBrush");
        Box("SideBrush", 104, 54, 192, 132, 6, "EdgeBrush");
        Symbol("\uE722", 200, 112, 62, "MutedTextBrush");
        double cut = Part(0.15, 0.5);
        Line(Find("BadBrush"), 8, new(158, 72), new Point(158, 72) + new Vector(84, 82) * cut);
        Box("ButtonBrush", 160, 200, 80, 14, 3, "EdgeBrush");
        // A switch that goes off
        double knob = 1 - Part(0.55, 0.7);
        Box(knob > 0.5 ? "PrintingModeBrush" : "OtherModeBrush", 170, 236, 60, 28, 14, null);
        _dc.DrawEllipse(Find("KnobBrush"), null, new Point(184 + 32 * knob, 250), 11, 11);
    }

    private void DrawReport()
    {
        Box("PaperBrush", 108, 26, 184, 236, 8, "EdgeBrush");
        Box("ButtonHoverBrush", 164, 16, 72, 20, 6, "EdgeBrush");
        for (int i = 0; i < 5; i++)
        {
            double y = 68 + i * 38;
            Box("OtherInkBrush", 162, y - 4, 104 - i % 3 * 16, 8, 4, null);
            Tick(138, y, 11, Part(0.08 + i * 0.13, 0.18 + i * 0.13));
        }
    }

    private void DrawTrouble()
    {
        Brush brush = Find("AttentionBrush");
        _dc.PushOpacity(0.65 + 0.35 * Swing(2));
        Shape(null, brush, 12, isClosed: true, new(200, 48), new(306, 226), new(94, 226));
        _dc.Pop();
        Line(brush, 13, new(200, 110), new(200, 164));
        _dc.DrawEllipse(brush, null, new Point(200, 194), 8, 8);
    }

    private void DrawWaiting()
    {
        for (int i = 0; i < 12; i++)
        {
            double angle = i * Math.PI / 6;
            double age = (i / 12.0 - Phase * 3 % 1 + 1) % 1;
            _dc.PushOpacity(0.15 + 0.85 * age * age);
            _dc.DrawEllipse(Find("AccentBrush"), null, new Point(200 + 52 * Math.Cos(angle), 146 + 52 * Math.Sin(angle)), 8, 8);
            _dc.Pop();
        }
    }

    #endregion
}
