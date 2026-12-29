using System.Windows;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>A drawing made of lines, from a graphics program or from a CAD.</summary>
public sealed class VectorFile : DrawingSource
{
    private const long MostComparisons = 20_000_000; // Between the shapes and the lines: with more of them it would take too long

    private readonly List<VectorPath> _lines; // With the colors of their pens
    private readonly List<Shape> _shapes;     // With the colors of the file
    private readonly PenSet _pens;
    private readonly List<PenColor> _linePens; // Enough when nothing is filled
    private readonly bool _hasOverlaps; // Some shapes may hide something, as far as their sizes tell
    private readonly double _millimetersPerUnit;

    public override string Path { get; }
    public override string Name => System.IO.Path.GetFileName(Path);
    public override string FileName => System.IO.Path.GetFileNameWithoutExtension(Path);
    public override string? Warning { get; }
    public override bool HasShapes { get; }

    /// <summary>The size written in the file (mm).</summary>
    public (double Width, double Height) RealSize { get; }

    /// <summary>Whether it comes from a CAD, where the sizes are those of something real.</summary>
    public bool IsTechnical { get; }

    private bool HasOnePen => _pens.Colors.Count == 1;

    public VectorFile(string path, VectorContent content)
    {
        Path = path;
        Warning = DescribeProblems(content);
        _shapes = content.Shapes;
        _pens = new PenSet(content.Lines, _shapes);
        _lines = content.Lines.ConvertAll(line => new VectorPath(line) { Color = _pens.FindPen(line.Color)!.Rgb });
        _linePens = _pens.Colors.Where(pen => _lines.Exists(line => line.Color == pen.Rgb)).ToList();
        HasShapes = _shapes.Exists(shape => !IsPaper(shape));
        _hasOverlaps = FindOverlaps(_lines, _shapes.FindAll(IsHiding));

        _millimetersPerUnit = content.MillimetersPerUnit;
        var bounds = new PlotDrawing(content.Lines);
        RealSize = (bounds.Width * _millimetersPerUnit, bounds.Height * _millimetersPerUnit);
        IsTechnical = System.IO.Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase);
    }

    public override IReadOnlyList<PenColor> GetPens(DrawingOptions options) =>
        GetFill(options) == FillStyle.None ? _linePens : _pens.Colors;

    public override string GetEmptyAdvice(DrawingOptions options) =>
        options.Color == null ? "Il file non contiene linee: aprine un altro."
        : GetFill(options) == FillStyle.None ? "Le linee di questo colore sono coperte da altre forme: scegli un altro colore, o togli la spunta a «Nascondi le linee coperte»."
        : options.Fill == FillStyle.Hatching ? "Le forme di questo colore sono troppo piccole per il tratteggio, o coperte da altre: scegli «Pieno» oppure un altro colore."
        : "Le forme di questo colore sono troppo piccole per la punta, o coperte da altre: scegli un altro colore.";

    /// <summary>Whether the user can choose to see also what is behind the shapes. When they are filled there is no choice.</summary>
    public bool CanShowCovered(DrawingOptions options) => _hasOverlaps && GetFill(options) == FillStyle.None;

    /// <summary>Without shapes to fill it is not even asked how: what was chosen for another drawing does not count.</summary>
    private FillStyle GetFill(DrawingOptions options) => HasShapes ? options.Fill : FillStyle.None;

    protected override PlotDrawing Draw(DrawingOptions options, PlotterSettings settings)
    {
        options = options with { Fill = GetFill(options) };
        double? realScale = options.IsRealSize ? _millimetersPerUnit * options.SizePercent / 100 : null;

        // With a single pen a white line has the same ink as the others. Between solid shapes it would be out of place
        bool isWhiteLeftOut = options.Fill == FillStyle.Solid && options.Color == null && !HasOnePen;
        HashSet<int> white = _pens.Colors.Where(pen => pen.IsWhite).Select(pen => pen.Rgb).ToHashSet();
        Predicate<VectorPath>? isChosen =
            options.Color is int color ? line => line.Color == color :
            isWhiteLeftOut ? line => !white.Contains(line.Color) : null;

        PlotDrawing drawing = DrawingLayout.Place(
            _lines, options, settings, exactScale: realScale, isChosen: isChosen, shapes: ChooseShapes(options),
            markColor: _pens.Colors[^1].Rgb); // The darkest pen, which is the last one
        return isWhiteLeftOut ? new PlotDrawing(drawing.Strokes, drawing.Scale, bounds: drawing.GetFrame().Strokes) : drawing;
    }

    /// <summary>The shapes with the pens that fill them. The others only cover what is below.</summary>
    private List<Shape> ChooseShapes(DrawingOptions options)
    {
        if (options.Fill == FillStyle.None)
        {
            return options.HasCoveredLines
                ? new List<Shape>()
                : _shapes.FindAll(IsHiding).ConvertAll(shape => IsPaper(shape) ? shape with { Color = null } : shape);
        }

        double darkest = PenSet.GetDarkness(_pens.Colors[^1].Rgb);
        return _shapes.ConvertAll(shape =>
        {
            int color = shape.Color!.Value;
            PenColor? pen = HasOnePen ? _pens.Colors[0] : _pens.FindPen(color);
            bool isWhiteChosen = pen is { IsWhite: true } && pen.Rgb == options.Color;
            if (pen == null || (IsPaper(shape) && !isWhiteChosen)) return shape with { Color = null };
            if (options.Color != null || HasOnePen) return shape with { Color = pen.Rgb };

            // With a single ink the lighter colors can only be made with fewer lines. A few levels are enough
            double darkness = PenSet.GetDarkness(color) / darkest;
            return shape with { Color = SvgColor.Black, Darkness = Math.Round(Math.Min(1, darkness), 1) };
        });
    }

    /// <summary>
    /// The sheet is already white: a shape of that color is there to cover what is below. In a file with nothing else it is
    /// what has to be drawn.
    /// </summary>
    private bool IsPaper(Shape shape)
    {
        bool isAllWhite = HasOnePen && _pens.Colors[0].IsWhite;
        int color = shape.Color!.Value;
        return !isAllWhite && (PenSet.IsWhite(color) || _pens.FindPen(color) is { IsWhite: true });
    }

    /// <summary>What is behind it is not seen, also when only the outlines are drawn.</summary>
    private bool IsHiding(Shape shape) => shape.IsOpaque || IsPaper(shape);

    /// <summary>Whether the rectangle around a shape meets that of something that comes before it.</summary>
    private static bool FindOverlaps(List<VectorPath> lines, List<Shape> shapes)
    {
        if ((long)lines.Count * shapes.Count > MostComparisons) return true;

        Rect[] boxes = lines.Select(line => Surround(line.Select(pt => new Rect(pt.X, pt.Y, 0, 0)))).ToArray();
        return shapes.Exists(shape =>
        {
            Rect area = Surround(boxes.Skip(shape.First).Take(shape.Count));
            for (int i = 0; i < shape.First; i++)
            {
                if (area.IntersectsWith(boxes[i])) return true;
            }
            return false;
        });
    }

    private static Rect Surround(IEnumerable<Rect> parts) => parts.Aggregate(Rect.Empty, Rect.Union);

    #region Problems

    private static string? DescribeProblems(VectorContent content)
    {
        string?[] problems =
        {
            DescribeMissingFonts(content.MissingFonts), WrittenText.DescribeMissing(content.MissingCharacters), DescribeSkipped(content)
        };
        string text = string.Join("\n", problems.Where(problem => problem != null));
        return text == "" ? null : text;
    }

    private static string? DescribeMissingFonts(IReadOnlyList<string> fonts) => fonts.Count switch
    {
        0 => null,
        1 => $"Il carattere «{fonts[0]}» non è installato: al suo posto è usato Arial.",
        _ => $"I caratteri {string.Join(", ", fonts.Take(3).Select(font => $"«{font}»"))}{(fonts.Count > 3 ? "…" : "")} non sono installati: al loro posto è usato Arial."
    };

    /// <summary>What is in the file and will not be on the sheet. Null when there is nothing.</summary>
    public static string? DescribeSkipped(VectorContent content)
    {
        bool isHidden = content.HasHiddenLayers && content.Lines.Count == 0;
        string?[] problems =
        {
            DescribeTextsAndImages(content.TextCount, content.ImageCount), DescribeUnknown(content.UnknownObjects),
            isHidden ? "Gli oggetti sono su livelli spenti, congelati o che non si stampano: nel CAD accendili e salva di nuovo." : null
        };
        string text = string.Join("\n", problems.Where(problem => problem != null));
        return text == "" ? null : text;
    }

    private static string? DescribeTextsAndImages(int texts, int images)
    {
        if (texts + images == 0) return null;

        var parts = new List<string>();
        if (texts > 0) parts.Add(texts == 1 ? "1 testo" : $"{texts} testi");
        if (images > 0) parts.Add(images == 1 ? "1 immagine" : $"{images} immagini");
        bool isOne = texts + images == 1;
        char end = texts > 0 ? (isOne ? 'o' : 'i') : (isOne ? 'a' : 'e');
        return $"Nel file {string.Join(" e ", parts)} {(isOne ? "non viene" : "non vengono")} disegnat{end}: " +
            $"per averl{end} sul foglio, convertil{end} in tracciati nel programma di grafica.";
    }

    private static string? DescribeUnknown(IReadOnlyList<string> objects)
    {
        if (objects.Count == 0) return null;

        List<string> names = objects.Select(NameObject).Distinct().ToList();
        string list = names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} e {names[^1]}";
        return $"Nel file ci sono oggetti che la penna non può seguire: {list}. Nel CAD esplodili, o trasformali in linee.";
    }

    private static string NameObject(string kind) => kind switch
    {
        "3DSOLID" or "BODY" or "MESH" or "SURFACE" or "EXTRUDEDSURFACE" or "LOFTEDSURFACE" or "REVOLVEDSURFACE" or "SWEPTSURFACE"
            or "PLANESURFACE" or "NURBSURFACE" => "solidi e superfici 3D",
        "REGION" => "regioni",
        "MLINE" => "multilinee",
        "MULTILEADER" or "MLEADER" => "direttrici con testo",
        "TOLERANCE" => "tolleranze geometriche",
        "HELIX" => "eliche",
        "INSERT" => "blocchi vuoti",
        "XREF" => "riferimenti ad altri file",
        "DIMENSION" => "quote senza disegno",
        "ACAD_PROXY_ENTITY" => "oggetti di altri programmi",
        _ => kind
    };

    #endregion
}
