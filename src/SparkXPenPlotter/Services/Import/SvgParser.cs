using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Xml.Linq;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>
/// Reads the visible shapes of an SVG as polylines. cli/pen_plotter.py contains the same parser, without the colors, the
/// texts and what is inside the shapes: keep them aligned.
/// </summary>
public sealed partial class SvgParser
{
    private const string Number = @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?";
    private const int MaxUseDepth = 32; // Stops an element that uses itself
    private const double ArcStep = 5;   // Degrees
    private const double DefaultFontSize = 16;
    private const double MinOpacity = 0.5; // Of a shape: under it, what is seen most is what there is below

    private static readonly Regex NumberRegex = new(Number);
    private static readonly Regex LengthRegex = new($@"^\s*({Number})\s*([a-zA-Z]*|%)\s*$");
    private static readonly Regex TransformRegex = new(@"(\w+)\s*\(([^)]*)\)");
    private static readonly Regex PathCommandRegex = new(@"\G[\s,]*([MmLlHhVvCcSsQqTtAaZz])");
    private static readonly Regex PathNumberRegex = new($@"\G[\s,]*({Number})");
    private static readonly Regex PathFlagRegex = new(@"\G[\s,]*([01])");
    private static readonly Regex UrlRegex = new(@"^url\([^#]*#([^""')]+)[""']?\s*\)(.*)$", RegexOptions.IgnoreCase);

    // Arguments of the path commands: n = number, f = flag (one digit, 0 or 1, even if joined to what follows)
    private static readonly Dictionary<char, string> PathArguments = new()
    {
        ['M'] = "nn", ['L'] = "nn", ['H'] = "n", ['V'] = "n", ['C'] = "nnnnnn", ['S'] = "nnnn",
        ['Q'] = "nnnn", ['T'] = "nn", ['A'] = "nnnffnn", ['Z'] = ""
    };

    /// <param name="Opacity">Of the color itself, from 0 to 1.</param>
    /// <param name="IsWritten">False for the black of the shapes the file says nothing about.</param>
    private readonly record struct Paint(int Color, double Opacity = 1, bool IsWritten = true);

    /// <summary>What an element inherits from its containers. Width and height are the base of the percentages.</summary>
    /// <param name="Fill">Null when the inside is not painted. The same for the stroke.</param>
    /// <param name="Color">The one that a fill or a stroke can use with the name currentColor.</param>
    /// <param name="Opacity">Of the element with everything inside it.</param>
    /// <param name="IsEvenOdd">How the inside of the shapes is found: see Shape.</param>
    private sealed record Context(
        Matrix Matrix, double Width, double Height, TextStyle Text, Paint? Fill, Paint? Stroke = null,
        int Color = SvgColor.Black, double Opacity = 1, double FillOpacity = 1, bool IsEvenOdd = false,
        bool IsVisible = true, int UseDepth = 0);

    private readonly List<VectorPath> _paths = new();
    private readonly List<Shape> _shapes = new();
    private int _textCount;
    private int _imageCount;
    private readonly Dictionary<string, XElement> _elementsById = new();
    private readonly SvgStyle _style;

    public static VectorContent ParseSvg(string svgContent)
    {
        XElement root = XDocument.Parse(svgContent).Root!;
        var parser = new SvgParser(root);

        double[] viewBox = ReadNumbers(root.Attribute("viewBox")?.Value);
        (double width, double height) = viewBox.Length == 4 ? (viewBox[2], viewBox[3]) : (300, 150); // Default size of an SVG
        parser.ReadElement(root, new Context(Matrix.Identity, width, height, new TextStyle(), Fill: new Paint(SvgColor.Black, IsWritten: false)));
        return new VectorContent(parser._paths, parser._shapes, parser._textCount, parser._imageCount, parser._missingFonts);
    }

    private SvgParser(XElement root)
    {
        _style = new SvgStyle(root);
        foreach (XElement element in root.DescendantsAndSelf())
        {
            if (element.Attribute("id") is XAttribute id) _elementsById.TryAdd(id.Value, element);
        }
    }

    #region Elements

    /// <summary>What the content of an element inherits, or null when the element is not shown.</summary>
    private Context? Enter(XElement element, Context parent)
    {
        Dictionary<string, string> style = _style.Read(element);
        if (_style.IsUnderstood && (style.GetValueOrDefault("display") == "none" || IsZero(style, "opacity"))) return null;

        int color = ReadPaint(style, "color", null, parent.Color)?.Color ?? parent.Color;
        return parent with
        {
            Matrix = ApplyTransform(parent.Matrix, style.GetValueOrDefault("transform")),
            Text = ReadTextStyle(element, style, parent.Text),
            Fill = ReadPaint(style, "fill", parent.Fill, color),
            Stroke = ReadPaint(style, "stroke", parent.Stroke, color),
            Color = color,
            Opacity = parent.Opacity * (ReadOpacity(style, "opacity") ?? 1),
            FillOpacity = ReadOpacity(style, "fill-opacity") ?? parent.FillOpacity,
            IsEvenOdd = style.GetValueOrDefault("fill-rule") switch
            {
                "evenodd" => true,
                "nonzero" => false,
                _ => parent.IsEvenOdd
            },
            IsVisible = style.GetValueOrDefault("visibility") switch
            {
                "visible" => true,
                "hidden" or "collapse" => false,
                _ => parent.IsVisible
            }
        };
    }

    /// <param name="use">The use element that shows this one, if any.</param>
    private void ReadElement(XElement element, Context parent, XElement? use = null)
    {
        if (Enter(element, parent) is not Context context) return;

        double X(string name) => ReadLength(element, name, context.Width) ?? 0;
        double Y(string name) => ReadLength(element, name, context.Height) ?? 0;
        double RadiusX() => ReadLength(element, "rx", context.Width) ?? Y("ry");
        double RadiusY() => ReadLength(element, "ry", context.Height) ?? X("rx");

        string name = element.Name.LocalName;
        switch (name)
        {
            case "g":
            case "a":
                foreach (XElement child in element.Elements()) ReadElement(child, context);
                break;

            case "switch":
                if (element.Elements().FirstOrDefault(IsKnown) is XElement chosen) ReadElement(chosen, context);
                break;

            case "svg":
            case "symbol" when use != null:
                ReadViewport(element, use, context, X("x"), Y("y"));
                break;

            case "use":
                if (context.UseDepth < MaxUseDepth && FindTarget(element) is XElement target)
                {
                    Matrix matrix = context.Matrix;
                    matrix.TranslatePrepend(X("x"), Y("y"));
                    ReadElement(target, context with { Matrix = matrix, UseDepth = context.UseDepth + 1 }, element);
                }
                break;

            case "path":
                AddShape(ParsePathData(element.Attribute("d")?.Value ?? ""), context);
                break;

            case "line":
                AddPath(new VectorPath { new(X("x1"), Y("y1")), new(X("x2"), Y("y2")) }, context);
                break;

            case "polyline":
            case "polygon":
                double[] points = ReadNumbers(element.Attribute("points")?.Value);
                var poly = new VectorPath();
                for (int i = 0; i + 1 < points.Length; i += 2) poly.Add(new Point2D(points[i], points[i + 1]));
                if (name == "polygon" && poly.Count > 1 && poly[0].DistanceTo(poly[^1]) > 0) poly.Add(poly[0]);
                AddShape(new[] { poly }, context);
                break;

            case "rect":
                AddRect(context, X("x"), Y("y"), X("width"), Y("height"), RadiusX(), RadiusY());
                break;

            case "circle":
                double diagonal = Math.Sqrt((context.Width * context.Width + context.Height * context.Height) / 2);
                double r = ReadLength(element, "r", diagonal) ?? 0;
                AddEllipse(context, X("cx"), Y("cy"), r, r);
                break;

            case "ellipse":
                AddEllipse(context, X("cx"), Y("cy"), RadiusX(), RadiusY());
                break;

            case "text":
                ReadText(element, context);
                break;

            // Without lines: the user has to know that they are missing
            case "foreignObject" when context.IsVisible && !string.IsNullOrWhiteSpace(element.Value):
                _textCount++;
                break;

            case "image" when context.IsVisible && element.Attributes().Any(a => a.Name.LocalName == "href"):
                _imageCount++;
                break;

            // Everything else is not drawn by itself (defs, clipPath, mask, pattern...)
        }
    }

    /// <summary>
    /// The children of a switch are different versions of the same thing, and the first that can be shown is the good one. The
    /// diagrams have there a web page, and then a text for the programs that cannot show it.
    /// </summary>
    private static bool IsKnown(XElement element) =>
        element.Name.LocalName != "foreignObject" &&
        element.Attribute("requiredExtensions") == null &&
        (element.Attribute("systemLanguage")?.Value.Split(',').Any(IsUserLanguage) ?? true);

    private static bool IsUserLanguage(string language) =>
        language.Trim().Split('-')[0].Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The element that another one refers to.</summary>
    private XElement? FindTarget(XElement element)
    {
        string? id = element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "href")?.Value.Trim().TrimStart('#');
        return id == null ? null : _elementsById.GetValueOrDefault(id);
    }

    /// <summary>Reads an svg or symbol element, whose viewBox is fitted and centered in its own area.</summary>
    private void ReadViewport(XElement element, XElement? use, Context context, double x, double y)
    {
        double width = ReadLength(use, "width", context.Width) ?? ReadLength(element, "width", context.Width) ?? context.Width;
        double height = ReadLength(use, "height", context.Height) ?? ReadLength(element, "height", context.Height) ?? context.Height;
        double[] viewBox = ReadNumbers(element.Attribute("viewBox")?.Value);
        if (viewBox.Length != 4) viewBox = new[] { 0, 0, width, height };
        if (width <= 0 || height <= 0 || viewBox[2] <= 0 || viewBox[3] <= 0) return;

        double scaleX = width / viewBox[2];
        double scaleY = height / viewBox[3];
        if (element.Attribute("preserveAspectRatio")?.Value.Trim() != "none") scaleX = scaleY = Math.Min(scaleX, scaleY);

        Matrix matrix = context.Matrix;
        matrix.TranslatePrepend(x + (width - viewBox[2] * scaleX) / 2, y + (height - viewBox[3] * scaleY) / 2);
        matrix.ScalePrepend(scaleX, scaleY);
        matrix.TranslatePrepend(-viewBox[0], -viewBox[1]);

        Context content = context with { Matrix = matrix, Width = viewBox[2], Height = viewBox[3] };
        foreach (XElement child in element.Elements()) ReadElement(child, content);
    }

    private void AddRect(Context context, double x, double y, double width, double height, double rx, double ry)
    {
        if (width <= 0 || height <= 0) return;

        // Without a stroke, a rectangle as large as the page is its background and not a frame to draw
        if (_style.IsUnderstood && context.Stroke == null && width >= context.Width && height >= context.Height) return;

        rx = Math.Clamp(rx, 0, width / 2);
        ry = Math.Clamp(ry, 0, height / 2);
        double right = x + width;
        double bottom = y + height;

        var path = new VectorPath { new(x + rx, y), new(right - rx, y) };
        AddArc(path, rx, ry, 0, false, true, new(right, y + ry));
        path.Add(new(right, bottom - ry));
        AddArc(path, rx, ry, 0, false, true, new(right - rx, bottom));
        path.Add(new(x + rx, bottom));
        AddArc(path, rx, ry, 0, false, true, new(x, bottom - ry));
        path.Add(new(x, y + ry));
        AddArc(path, rx, ry, 0, false, true, new(x + rx, y));
        AddShape(new[] { path }, context);
    }

    private void AddEllipse(Context context, double cx, double cy, double rx, double ry)
    {
        if (rx <= 0 || ry <= 0) return;

        var path = new VectorPath();
        for (double angle = 0; angle <= 360; angle += ArcStep)
        {
            double radians = angle * Math.PI / 180;
            path.Add(new Point2D(cx + rx * Math.Cos(radians), cy + ry * Math.Sin(radians)));
        }
        AddShape(new[] { path }, context);
    }

    private bool IsSeen(Context context) =>
        !_style.IsUnderstood || (context.IsVisible && (context.Fill ?? context.Stroke) != null);

    /// <summary>Adds the lines around an area to the drawing. What is painted inside them is a shape.</summary>
    private void AddShape(IEnumerable<VectorPath> outlines, Context context)
    {
        int first = _paths.Count;
        foreach (VectorPath outline in outlines) AddPath(outline, context);

        if (!context.IsVisible || context.Fill is not Paint fill || fill.Opacity * context.FillOpacity * context.Opacity < MinOpacity) return;
        if (!_paths.Skip(first).Any(HasInside)) return;

        _shapes.Add(new Shape(first, _paths.Count - first, fill.Color, context.IsEvenOdd)
        {
            IsOpaque = fill.IsWritten && _style.IsUnderstood
        });
    }

    /// <summary>A straight line has nothing inside, even when the file says how to paint it.</summary>
    private static bool HasInside(VectorPath outline)
    {
        double size = outline.TotalLength;
        Point2D start = outline[0];
        return outline.Zip(outline.Skip(1)).Any(side =>
        {
            (Point2D a, Point2D b) = side;
            double area = (a.X - start.X) * (b.Y - start.Y) - (a.Y - start.Y) * (b.X - start.X);
            return Math.Abs(area) > 1e-6 * size * size;
        });
    }

    /// <summary>Adds a path to the drawing, unless it is invisible.</summary>
    private void AddPath(VectorPath path, Context context)
    {
        if (path.Count < 2 || !IsSeen(context)) return;

        var placed = new VectorPath { Color = (context.Stroke ?? context.Fill)?.Color ?? SvgColor.Black };
        foreach (Point2D point in path)
        {
            Point2D p = Transform(context.Matrix, point);
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return;
            placed.Add(p);
        }
        _paths.Add(placed);
    }

    private static Point2D Transform(Matrix matrix, Point2D point)
    {
        var p = matrix.Transform(new System.Windows.Point(point.X, point.Y));
        return new Point2D(p.X, p.Y);
    }

    #endregion

    #region Path Data

    /// <summary>Reads the shapes written as in the d attribute of a path.</summary>
    public static List<VectorPath> ParsePathData(string data)
    {
        var paths = new List<VectorPath>();
        var path = new VectorPath();

        Point2D current = new();
        Point2D start = new();   // Where Z goes back to
        Point2D control = new(); // Last control point, continued by S and T
        char command = ' ';
        char previous = ' ';
        int position = 0;

        while (true)
        {
            // Without a new letter, the numbers that follow belong to the same command
            Match letter = PathCommandRegex.Match(data, position);
            if (letter.Success)
            {
                command = letter.Groups[1].Value[0];
                position += letter.Length;
            }
            else if (command is ' ' or 'Z' or 'z') break;

            // At the end of the data, or at an error, what has been read so far is drawn
            char kind = char.ToUpperInvariant(command);
            double[]? args = ReadPathArguments(data, ref position, PathArguments[kind]);
            if (args == null || (previous == ' ' && kind != 'M')) break;

            bool isRelative = command != kind;
            double baseX = isRelative ? current.X : 0;
            double baseY = isRelative ? current.Y : 0;
            Point2D PointAt(int index) => new(baseX + args[index], baseY + args[index + 1]);
            Point2D ReflectedControl() => new(2 * current.X - control.X, 2 * current.Y - control.Y);

            switch (kind)
            {
                case 'M':
                    if (path.Count > 1) paths.Add(path);
                    current = start = PointAt(0);
                    path = new VectorPath { current };
                    command = isRelative ? 'l' : 'L';
                    break;

                case 'L':
                    current = PointAt(0);
                    path.Add(current);
                    break;

                case 'H':
                    current = new(baseX + args[0], current.Y);
                    path.Add(current);
                    break;

                case 'V':
                    current = new(current.X, baseY + args[0]);
                    path.Add(current);
                    break;

                case 'C':
                    control = PointAt(2);
                    AddCubicBezier(path, current, PointAt(0), control, PointAt(4));
                    current = PointAt(4);
                    break;

                case 'S':
                    Point2D firstControl = previous is 'C' or 'S' ? ReflectedControl() : current;
                    control = PointAt(0);
                    AddCubicBezier(path, current, firstControl, control, PointAt(2));
                    current = PointAt(2);
                    break;

                case 'Q':
                    control = PointAt(0);
                    AddQuadBezier(path, current, control, PointAt(2));
                    current = PointAt(2);
                    break;

                case 'T':
                    control = previous is 'Q' or 'T' ? ReflectedControl() : current;
                    AddQuadBezier(path, current, control, PointAt(0));
                    current = PointAt(0);
                    break;

                case 'A':
                    AddArc(path, args[0], args[1], args[2], args[3] == 1, args[4] == 1, PointAt(5));
                    current = PointAt(5);
                    break;

                case 'Z':
                    if (current.DistanceTo(start) > 0) path.Add(start);
                    if (path.Count > 1) paths.Add(path);
                    current = start;
                    path = new VectorPath { start };
                    break;
            }
            previous = kind;
        }

        if (path.Count > 1) paths.Add(path);
        return paths;
    }

    /// <summary>Returns null when an argument is missing or not valid.</summary>
    private static double[]? ReadPathArguments(string data, ref int position, string kinds)
    {
        var args = new double[kinds.Length];
        for (int i = 0; i < kinds.Length; i++)
        {
            Match match = (kinds[i] == 'f' ? PathFlagRegex : PathNumberRegex).Match(data, position);
            if (!match.Success) return null;
            args[i] = ParseNumber(match.Groups[1].Value);
            position += match.Length;
        }
        return args;
    }

    private static void AddCubicBezier(VectorPath path, Point2D p0, Point2D p1, Point2D p2, Point2D p3, int segments = 16)
    {
        for (int i = 1; i <= segments; i++)
        {
            double t = (double)i / segments;
            double u = 1.0 - t;
            double x = u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X;
            double y = u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y;
            path.Add(new Point2D(x, y));
        }
    }

    private static void AddQuadBezier(VectorPath path, Point2D p0, Point2D p1, Point2D p2, int segments = 12)
    {
        for (int i = 1; i <= segments; i++)
        {
            double t = (double)i / segments;
            double u = 1.0 - t;
            double x = u * u * p0.X + 2 * u * t * p1.X + t * t * p2.X;
            double y = u * u * p0.Y + 2 * u * t * p1.Y + t * t * p2.Y;
            path.Add(new Point2D(x, y));
        }
    }

    /// <summary>Adds an elliptical arc from the last point of the path to the given end.</summary>
    private static void AddArc(VectorPath path, double rx, double ry, double rotation, bool isLarge, bool isClockwise, Point2D end)
    {
        Point2D start = path[^1];
        if (start.DistanceTo(end) == 0) return;

        rx = Math.Abs(rx);
        ry = Math.Abs(ry);
        if (rx == 0 || ry == 0)
        {
            path.Add(end);
            return;
        }

        // Coordinates where the ellipse is a circle with radius 1 and the middle of the chord is the origin:
        // the arc goes from (startX, startY) to (-startX, -startY)
        double cos = Math.Cos(rotation * Math.PI / 180);
        double sin = Math.Sin(rotation * Math.PI / 180);
        double halfX = (start.X - end.X) / 2;
        double halfY = (start.Y - end.Y) / 2;
        double startX = (cos * halfX + sin * halfY) / rx;
        double startY = (cos * halfY - sin * halfX) / ry;

        // An ellipse too small to reach both points is enlarged
        double halfChord = Math.Sqrt(startX * startX + startY * startY);
        if (halfChord > 1)
        {
            rx *= halfChord;
            ry *= halfChord;
            startX /= halfChord;
            startY /= halfChord;
            halfChord = 1;
        }

        double toCenter = Math.Sqrt(1 / (halfChord * halfChord) - 1);
        if (isLarge == isClockwise) toCenter = -toCenter;
        double centerX = toCenter * startY;
        double centerY = -toCenter * startX;

        double startAngle = Math.Atan2(startY - centerY, startX - centerX);
        double sweep = Math.Atan2(-startY - centerY, -startX - centerX) - startAngle;
        if (isClockwise && sweep < 0) sweep += 2 * Math.PI;
        if (!isClockwise && sweep > 0) sweep -= 2 * Math.PI;

        int segments = (int)Math.Ceiling(Math.Abs(sweep) * 180 / Math.PI / ArcStep);
        for (int i = 1; i <= segments; i++)
        {
            double angle = startAngle + sweep * i / segments;
            double x = (centerX + Math.Cos(angle)) * rx;
            double y = (centerY + Math.Sin(angle)) * ry;
            path.Add(new Point2D(
                cos * x - sin * y + (start.X + end.X) / 2,
                sin * x + cos * y + (start.Y + end.Y) / 2));
        }
    }

    #endregion

    #region Attributes

    private static Matrix ApplyTransform(Matrix matrix, string? transform)
    {
        foreach (Match function in TransformRegex.Matches(transform ?? ""))
        {
            double[] args = ReadNumbers(function.Groups[2].Value);
            double Arg(int index, double missing = 0) => index < args.Length ? args[index] : missing;

            switch (function.Groups[1].Value)
            {
                case "matrix" when args.Length == 6:
                    matrix.Prepend(new Matrix(args[0], args[1], args[2], args[3], args[4], args[5]));
                    break;
                case "translate":
                    matrix.TranslatePrepend(Arg(0), Arg(1));
                    break;
                case "scale":
                    matrix.ScalePrepend(Arg(0, 1), Arg(1, Arg(0, 1)));
                    break;
                case "rotate":
                    matrix.RotateAtPrepend(Arg(0), Arg(1), Arg(2));
                    break;
                case "skewX":
                    matrix.SkewPrepend(Arg(0), 0);
                    break;
                case "skewY":
                    matrix.SkewPrepend(0, Arg(0));
                    break;
            }
        }
        return matrix;
    }

    /// <summary>The color of the fill or of the stroke of an element, or null when it cannot be seen.</summary>
    private Paint? ReadPaint(Dictionary<string, string> style, string property, Paint? inherited, int currentColor)
    {
        if (IsZero(style, property + "-opacity")) return null;

        string paint = style.GetValueOrDefault(property, "");
        if (paint == "" || paint.Equals("inherit", StringComparison.OrdinalIgnoreCase)) return inherited;

        // After the name of a gradient there can be the color to use without it
        Match url = UrlRegex.Match(paint);
        if (url.Success)
        {
            return FindAverage(url.Groups[1].Value.Trim(), currentColor)
                ?? new Paint(SvgColor.Read(url.Groups[2].Value) ?? SvgColor.Black);
        }
        return ReadColor(paint, currentColor) is int color ? new Paint(color) : null;
    }

    private static int? ReadColor(string text, int currentColor) =>
        text.Equals("currentcolor", StringComparison.OrdinalIgnoreCase) ? currentColor : SvgColor.Read(text);

    /// <summary>The average color of a gradient, which a pen cannot draw. Null when there is no gradient with that name.</summary>
    private Paint? FindAverage(string gradientId, int currentColor)
    {
        XElement? gradient = _elementsById.GetValueOrDefault(gradientId);
        for (int depth = 0; gradient != null && depth < MaxUseDepth; depth++)
        {
            List<Paint> stops = gradient.Elements()
                .Where(element => element.Name.LocalName == "stop")
                .Select(_style.Read)
                .Select(style => ReadColor(style.GetValueOrDefault("stop-color", "black"), currentColor) is int color
                    ? new Paint(color, ReadOpacity(style, "stop-opacity") ?? 1)
                    : new Paint(SvgColor.Black, 0))
                .ToList();
            if (stops.Count > 0)
            {
                double total = stops.Sum(stop => stop.Opacity);
                double Average(int shift) => total == 0 ? 0 : stops.Sum(stop => (stop.Color >> shift & 255) * stop.Opacity) / total;
                return new Paint(SvgColor.Join(Average(16), Average(8), Average(0)), total / stops.Count);
            }
            gradient = FindTarget(gradient); // It can have the colors of another one
        }
        return null;
    }

    /// <summary>From 0 to 1, or null when it is not written.</summary>
    private static double? ReadOpacity(Dictionary<string, string> style, string property) =>
        ReadLength(style.GetValueOrDefault(property), percentBase: 1) is double opacity ? Math.Clamp(opacity, 0, 1) : null;

    private static bool IsZero(Dictionary<string, string> style, string property) =>
        ReadNumbers(style.GetValueOrDefault(property)) is [0];

    private static double? ReadLength(XElement? element, string name, double percentBase) =>
        ReadLength(element?.Attribute(name)?.Value, percentBase);

    /// <summary>Reads a length in user units (px), or null when it is missing or not a length.</summary>
    private static double? ReadLength(string? text, double percentBase, double fontSize = DefaultFontSize)
    {
        Match match = LengthRegex.Match(text ?? "");
        if (!match.Success) return null;

        double? unit = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "" or "px" => 1,
            "%" => percentBase / 100,
            "mm" => 96 / 25.4,
            "cm" => 96 / 2.54,
            "q" => 96 / 101.6,
            "in" => 96,
            "pt" => 96 / 72.0,
            "pc" => 16,
            "em" => fontSize,
            "ex" => fontSize / 2,
            "rem" => DefaultFontSize,
            _ => null
        };
        return ParseNumber(match.Groups[1].Value) * unit;
    }

    private static double[] ReadNumbers(string? text) =>
        NumberRegex.Matches(text ?? "").Select(match => ParseNumber(match.Value)).ToArray();

    private static double ParseNumber(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    #endregion
}
