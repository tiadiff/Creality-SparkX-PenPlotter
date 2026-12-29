using System.IO;
using System.Windows.Media.Media3D;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>Reads the drawing of a CAD, seen from above, as polylines. In a DXF Y goes up: here it is turned, as in an SVG.</summary>
public sealed partial class DxfParser
{
    private const int MaxDepth = 32;              // Of a block inside another one
    private const int MaxObjects = 500_000;       // With all the copies of the blocks
    private const double Tolerance = 1.0 / 8000;  // Between a curve and its points, compared with the size of the drawing
    private const double ShortestDash = 1.0 / 400; // With its space. The shorter ones would be a line with a lot of work
    private const int MaxDashes = 5000;           // In a line
    private const int MaxHalvings = 10;           // Of a piece of a curve

    // Names of the colors, of the lines and of the layers that depend on something else
    private const int ByBlock = 0;
    private const int ByLayer = 256;
    private const int White = 0xffffff;

    /// <summary>How the lines of an object are drawn.</summary>
    /// <param name="LineType">The name of its dashes.</param>
    private sealed record Style(string Layer, int Color, string LineType, double LineTypeScale = 1);

    /// <summary>What an object finds around it.</summary>
    /// <param name="Matrix">From the coordinates of the block to those of the drawing.</param>
    /// <param name="Style">Of the block, for the objects that ask to have the same.</param>
    private sealed record Context(Matrix3D Matrix, Style Style, int Depth = 0);

    private readonly DxfDocument _document;
    private readonly List<VectorPath> _lines = new();
    private readonly List<VectorPath> _borders = new(); // Of the areas
    private readonly List<Shape> _areas = new();
    private readonly SortedSet<string> _missingCharacters = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _unknown = new(StringComparer.Ordinal);
    private int _imageCount;
    private int _objectCount;
    private bool _hasHiddenLayers;

    private bool _isDraft = true; // Only to know how large the drawing is
    private double _size;

    /// <exception cref="DrawingException">It is not a DXF that can be read, or it is too large.</exception>
    public static VectorContent Parse(byte[] data)
    {
        var parser = new DxfParser(new DxfDocument(data));
        parser.ReadDrawing();
        parser._size = FindSize(parser._borders.Concat(parser._lines));
        parser._isDraft = false;
        parser.ReadDrawing();

        // The areas are below, as the CAD programs show them: they never cover a line
        return new VectorContent(
            parser._borders.Concat(parser._lines).ToList(), parser._areas, 0, parser._imageCount, Array.Empty<string>(),
            FindUnit((int)parser._document.GetSetting("$INSUNITS", 0)))
        {
            MissingCharacters = parser._missingCharacters.ToList(),
            UnknownObjects = parser._unknown.ToList(),
            HasHiddenLayers = parser._hasHiddenLayers
        };
    }

    private DxfParser(DxfDocument document) => _document = document;

    private static double FindSize(IEnumerable<VectorPath> lines)
    {
        var bounds = new PlotDrawing(lines.ToList());
        return bounds.IsEmpty ? 0 : Math.Max(bounds.Width, bounds.Height);
    }

    /// <summary>A drawing without a unit is in millimeters.</summary>
    private static double FindUnit(int number) => number switch
    {
        1 => 25.4,        // Inches
        2 => 304.8,       // Feet
        5 => 10,          // Centimeters
        6 => 1000,        // Meters
        7 => 1e6,         // Kilometers
        8 => 25.4e-6,     // Microinches
        9 => 0.0254,      // Thousandths of an inch
        10 => 914.4,      // Yards
        13 => 0.001,      // Micrometers
        14 => 100,        // Decimeters
        21 => 1200000 / 3937.0, // Feet of the American maps
        _ => 1
    };

    private void ReadDrawing()
    {
        _lines.Clear();
        _borders.Clear();
        _areas.Clear();
        _imageCount = 0;
        _objectCount = 0;

        // The sheets with the title block come after the model. When there is nothing else, they are the drawing
        ILookup<bool, DxfObject> onSheet = _document.Entities.ToLookup(item => item.Integer(67) == 1);
        var context = new Context(Matrix3D.Identity, new Style("0", SvgColor.Black, ""));
        foreach (DxfObject item in onSheet[false]) Read(item, context);
        if (_lines.Count + _borders.Count > 0) return;

        foreach (DxfObject item in onSheet[true]) Read(item, context);
    }

    #region Objects

    private void Read(DxfObject item, Context context)
    {
        if (++_objectCount > MaxObjects)
        {
            throw new DrawingException("Il disegno ha troppi oggetti: esporta solo la parte che serve.");
        }
        if (item.Integer(60) == 1) return; // Made invisible one by one

        Style style = ReadStyle(item, context);
        bool isContainer = item.Kind is "INSERT" or "DIMENSION" or "ACAD_TABLE";
        if (isContainer ? IsFrozen(style.Layer) : IsHidden(style.Layer))
        {
            _hasHiddenLayers = true;
            return;
        }

        // Many objects are flat, and write their points on their own plane
        Matrix3D matrix = FindPlane(item) * context.Matrix;
        switch (item.Kind)
        {
            case "LINE":
                AddLine(new VectorPath { Place(item.Point(10), context.Matrix), Place(item.Point(11), context.Matrix) }, style);
                break;

            case "LWPOLYLINE":
                ReadLightPolyline(item, style, matrix);
                break;

            case "POLYLINE":
                ReadPolyline(item, style, matrix, context.Matrix);
                break;

            case "CIRCLE":
                AddLine(FindArc(item.Point(10), item.Number(40), 0, 2 * Math.PI, matrix), style);
                break;

            case "ARC":
                double from = ToRadians(item.Number(50));
                double to = ToRadians(item.Number(51));
                AddLine(FindArc(item.Point(10), item.Number(40), from, FindTurn(from, to), matrix), style);
                break;

            case "ELLIPSE":
                ReadEllipse(item, style, context.Matrix);
                break;

            case "SPLINE":
                ReadSpline(item, style, context.Matrix);
                break;

            case "POINT":
                if ((int)_document.GetSetting("$PDMODE", 0) != 1) AddLine(MakeDot(Place(item.Point(10), context.Matrix)), style);
                break;

            case "SOLID":
            case "TRACE":
                // The last two corners are exchanged
                Point3D[] corners = { item.Point(10), item.Point(11), item.Point(item.Has(13) ? 13 : 12), item.Point(12) };
                AddArea(new List<VectorPath> { Close(new VectorPath(corners.Select(corner => Place(corner, matrix)))) }, style);
                break;

            case "3DFACE":
                ReadFace(item, style, context.Matrix);
                break;

            case "HATCH":
                ReadHatch(item, style, matrix);
                break;

            case "TEXT":
                ReadText(item, style, matrix);
                break;

            case "MTEXT":
                ReadParagraphs(item, style, matrix);
                break;

            case "ATTDEF":
                // Inside a block it is only the place of a text, unless the text is always the same
                if ((item.Integer(70) & 2) != 0) ReadText(item, style, matrix);
                break;

            case "INSERT":
                ReadInsert(item, style, context, matrix);
                break;

            case "DIMENSION":
            case "ACAD_TABLE":
                ReadPicture(item, style, context);
                break;

            case "LEADER":
                List<Point3D> stops = item.Points(10);
                if (item.Integer(72) == 1 && stops.Count > 2) AddLine(FindCurveThrough(stops, context.Matrix), style);
                else AddLine(new VectorPath(stops.Select(stop => Place(stop, context.Matrix))), style);
                break;

            case "IMAGE":
            case "OLE2FRAME":
            case "OLEFRAME":
            case "PDFUNDERLAY":
            case "DWFUNDERLAY":
            case "DGNUNDERLAY":
                _imageCount++;
                break;

            // Not to be seen on paper: the lines without end, the windows of a sheet, what hides, the lights
            case "XLINE" or "RAY" or "VIEWPORT" or "WIPEOUT" or "LIGHT" or "SUN" or "CAMERA" or "SEQEND" or "VERTEX" or "ATTRIB":
                break;

            default:
                _unknown.Add(item.Kind);
                break;
        }
    }

    /// <summary>An arrangement of other objects, that can be turned, stretched and repeated in rows and columns.</summary>
    private void ReadInsert(DxfObject item, Style style, Context context, Matrix3D plane)
    {
        foreach (DxfObject attribute in item.Parts.Where(part => part.Kind == "ATTRIB" && (part.Integer(70) & 1) == 0))
        {
            Style look = ReadStyle(attribute, context);
            if (!IsHidden(look.Layer)) ReadText(attribute, look, FindPlane(attribute) * context.Matrix);
        }

        if (FindBlock(item, context) is not DxfObject block) return;

        static double ReadScale(double scale) => scale == 0 ? 1 : scale;
        var scale = new Vector3D(ReadScale(item.Number(41, 1)), ReadScale(item.Number(42, 1)), ReadScale(item.Number(43, 1)));
        int columns = Math.Max(1, item.Integer(70, 1));
        int rows = Math.Max(1, item.Integer(71, 1));
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                Matrix3D matrix = Matrix3D.Identity;
                matrix.Translate(-(Vector3D)block.Point(10));
                matrix.Scale(scale);
                matrix.Translate(new Vector3D(column * item.Number(44), row * item.Number(45), 0));
                matrix.Append(FindTurnAround(item.Number(50)));
                matrix.Translate((Vector3D)item.Point(10));
                var inside = new Context(matrix * plane, style, context.Depth + 1);
                foreach (DxfObject part in block.Parts) Read(part, inside);
            }
        }
    }

    /// <summary>The CAD programs leave a picture of the objects that are hard to draw: a block already in its place.</summary>
    private void ReadPicture(DxfObject item, Style style, Context context)
    {
        if (FindBlock(item, context) is not DxfObject block) return;

        Matrix3D matrix = context.Matrix;
        if (item.Kind == "ACAD_TABLE") matrix.Prepend(new TranslateTransform3D((Vector3D)item.Point(10)).Value);
        foreach (DxfObject part in block.Parts) Read(part, new Context(matrix, style, context.Depth + 1));
    }

    private DxfObject? FindBlock(DxfObject item, Context context)
    {
        _document.Blocks.TryGetValue(item.Text(2), out DxfObject? block);
        if (block == null) _unknown.Add(item.Kind);
        else if (block.Parts.Count == 0 && (block.Integer(70) & 4) != 0) _unknown.Add("XREF"); // It is in another file
        return context.Depth < MaxDepth ? block : null;
    }

    #endregion

    #region Style

    private Style ReadStyle(DxfObject item, Context context)
    {
        string layer = item.Text(8, "0").Trim();
        if (layer == "0" && context.Depth > 0) layer = context.Style.Layer;
        DxfObject? sheet = _document.Layers.GetValueOrDefault(layer);

        int number = item.Integer(62, ByLayer);
        int color = item.Has(420) ? item.Integer(420) & White
            : number == ByBlock ? context.Style.Color
            : number != ByLayer ? DxfColor.Find(number)
            : sheet == null ? SvgColor.Black
            : sheet.Has(420) ? sheet.Integer(420) & White
            : DxfColor.Find(sheet.Integer(62, DxfColor.Foreground));

        string lineType = item.Text(6, "BYLAYER").Trim().ToUpperInvariant();
        if (lineType == "BYLAYER") lineType = sheet?.Text(6).Trim() ?? "";
        else if (lineType == "BYBLOCK") lineType = context.Style.LineType;
        return new Style(layer, color, lineType, item.Number(48, 1));
    }

    private bool IsFrozen(string layer) => _document.Layers.GetValueOrDefault(layer) is DxfObject sheet && (sheet.Integer(70) & 1) != 0;

    /// <summary>Also the layers that the CAD programs do not print. Defpoints is always one of them.</summary>
    private bool IsHidden(string layer) =>
        IsFrozen(layer) || layer.Equals("Defpoints", StringComparison.OrdinalIgnoreCase) ||
        (_document.Layers.GetValueOrDefault(layer) is DxfObject sheet && (sheet.Integer(62, 1) < 0 || sheet.Integer(290, 1) == 0));

    /// <summary>The lengths of its lines and, negative, of the spaces between them. Null for a line without spaces.</summary>
    private double[]? FindDashes(Style style)
    {
        if (_document.LineTypes.GetValueOrDefault(style.LineType) is not DxfObject type) return null;

        double scale = Math.Abs(_document.GetSetting("$LTSCALE", 1) * style.LineTypeScale);
        double[] dashes = type.Numbers(49).Select(length => length * scale).ToArray();
        return Array.Exists(dashes, length => length < 0) && dashes.Sum(Math.Abs) >= _size * ShortestDash ? dashes : null;
    }

    #endregion

    #region Lines

    /// <summary>On a black screen the white lines are the ones to draw: on paper they are black.</summary>
    private static int FindInk(Style style) => style.Color == White ? SvgColor.Black : style.Color;

    /// <param name="isWhole">The dashes go on beyond the corners, instead of beginning again from each of them.</param>
    private void AddLine(VectorPath line, Style style, bool isWhole = true)
    {
        if (line.Count < 2 || !line.TrueForAll(pt => double.IsFinite(pt.X) && double.IsFinite(pt.Y))) return;

        int color = FindInk(style);
        double[]? dashes = _isDraft ? null : FindDashes(style);
        if (dashes == null || !isWhole)
        {
            _lines.Add(new VectorPath(line) { Color = color });
            return;
        }
        _lines.AddRange(Divide(line, dashes).Select(dash => new VectorPath(dash) { Color = color }));
    }

    /// <param name="sides">One after the other, each from a corner to the next one.</param>
    private void AddSides(List<VectorPath> sides, Style style, bool isWhole)
    {
        if (isWhole || FindDashes(style) == null) AddLine(Join(sides), style);
        else sides.ForEach(side => AddLine(side, style));
    }

    /// <summary>Divides a line into dashes. At both ends there is a dash, longer than the others when it is needed.</summary>
    private static List<VectorPath> Divide(VectorPath line, double[] dashes)
    {
        double length = line.TotalLength;
        double period = dashes.Sum(Math.Abs);
        double first = Math.Max(0, dashes[0]);
        double repeats = Math.Floor((length - first) / period);
        if (repeats < 1 || repeats * dashes.Length > MaxDashes) return new List<VectorPath> { line };

        double extra = (length - first - repeats * period) / 2;
        var pieces = new List<VectorPath>();
        var ruler = new Ruler(line);
        double position = 0;
        int last = (int)repeats * dashes.Length;
        for (int i = 0; i <= last; i++)
        {
            double dash = dashes[i % dashes.Length];
            double end = i == last ? length : position + Math.Abs(dash) + (i == 0 ? extra : 0);
            if (dash >= 0) pieces.Add(ruler.Cut(position, end));
            position = end;
        }
        return pieces;
    }

    /// <summary>Finds the points of a line from their distance from its start.</summary>
    private sealed class Ruler
    {
        private readonly VectorPath _line;
        private readonly double[] _distances;

        public Ruler(VectorPath line)
        {
            _line = line;
            _distances = new double[line.Count];
            for (int i = 1; i < line.Count; i++) _distances[i] = _distances[i - 1] + line[i - 1].DistanceTo(line[i]);
        }

        public VectorPath Cut(double start, double end)
        {
            var piece = new VectorPath { PointAt(start) };
            int next = Array.BinarySearch(_distances, start);
            next = next < 0 ? ~next : next + 1;
            while (next < _line.Count && _distances[next] < end) piece.Add(_line[next++]);
            piece.Add(PointAt(end));
            return piece;
        }

        private Point2D PointAt(double distance)
        {
            int index = Array.BinarySearch(_distances, distance);
            if (index >= 0) return _line[index];

            index = Math.Clamp(~index, 1, _line.Count - 1);
            double side = _distances[index] - _distances[index - 1];
            return side == 0 ? _line[index] : _line[index - 1].Towards(_line[index], (distance - _distances[index - 1]) / side);
        }
    }

    private void AddArea(List<VectorPath> borders, Style style)
    {
        borders.RemoveAll(border => border.Count < 3 || !border.TrueForAll(pt => double.IsFinite(pt.X) && double.IsFinite(pt.Y)));
        if (borders.Count == 0) return;

        _areas.Add(new Shape(_borders.Count, borders.Count, style.Color, IsEvenOdd: true));
        _borders.AddRange(borders.Select(border => new VectorPath(border) { Color = style.Color }));
    }

    private static VectorPath MakeDot(Point2D place) => new() { place, place };

    private static VectorPath Close(VectorPath line)
    {
        if (line.Count > 1 && line[0] != line[^1]) line.Add(line[0]);
        return line;
    }

    private static VectorPath Join(IEnumerable<VectorPath> pieces)
    {
        var line = new VectorPath();
        foreach (VectorPath piece in pieces) line.AddRange(line.Count > 0 && piece.Count > 0 && line[^1] == piece[0] ? piece.Skip(1) : piece);
        return line;
    }

    #endregion
}

/// <summary>The colors of the CAD programs, which have a number.</summary>
public static class DxfColor
{
    /// <summary>White on a black screen and black on paper.</summary>
    public const int Foreground = 7;

    private static readonly int[] First = { 0, 0xff0000, 0xffff00, 0x00ff00, 0x00ffff, 0x0000ff, 0xff00ff, 0, 0x808080, 0xc0c0c0 };
    private static readonly int[] Grays = { 0x333333, 0x5b5b5b, 0x848484, 0xadadad, 0xd6d6d6, 0xffffff };
    private static readonly double[] Levels = { 255, 165, 127, 76, 38 };

    /// <param name="number">It is negative when the layer is off.</param>
    public static int Find(int number)
    {
        number = Math.Abs(number);
        if (number < First.Length) return First[number];
        if (number >= 250) return Grays[Math.Min(number - 250, Grays.Length - 1)];

        // Groups of ten around the wheel of the colors: five levels of light, each one full and then half faded
        double level = Levels[number % 10 / 2];
        double least = number % 2 == 0 ? 0 : level / 2;
        double hue = (number / 10 - 1) * 15 / 60.0;
        double Channel(double center)
        {
            double distance = Math.Abs(((hue - center) % 6 + 9) % 6 - 3);
            return Math.Floor(least + (level - least) * Math.Clamp(2 - distance, 0, 1));
        }
        return SvgColor.Join(Channel(0), Channel(2), Channel(4));
    }
}
