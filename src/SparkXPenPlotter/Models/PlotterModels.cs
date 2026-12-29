using System.Text.Json.Serialization;

namespace SparkXPenPlotter.Models;

public readonly record struct Point2D(double X, double Y)
{
    public double DistanceTo(Point2D other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <param name="part">How much of the way to go: 0 is here and 1 is there.</param>
    public Point2D Towards(Point2D other, double part) => new(X + (other.X - X) * part, Y + (other.Y - Y) * part);

    public override string ToString() => $"({X:F2}, {Y:F2})";
}

public class VectorPath : List<Point2D>
{
    public VectorPath() { }
    public VectorPath(IEnumerable<Point2D> pts) : base(pts) { }

    /// <summary>The color it has in its file: red, green and blue, as in 0xff0000. Black where there are no colors.</summary>
    public int Color { get; init; }

    public double TotalLength
    {
        get
        {
            if (Count < 2) return 0;
            double len = 0;
            for (int i = 1; i < Count; i++)
            {
                len += this[i - 1].DistanceTo(this[i]);
            }
            return len;
        }
    }
}

/// <summary>
/// An area of a drawing, inside some of its lines. It covers what is below: the lines that come before them.
/// </summary>
/// <param name="First">The index of the first line around it.</param>
/// <param name="Count">How many lines are around it and its holes. The last point of each is joined to the first one.</param>
/// <param name="Color">Null when there is nothing to draw inside it: it only covers.</param>
/// <param name="IsEvenOdd">What is inside is seen from how many lines are around it, and not from their directions.</param>
public sealed record Shape(int First, int Count, int? Color = 0, bool IsEvenOdd = false)
{
    /// <summary>Compared with the darkest color drawn with the same pen, from 0 to 1.</summary>
    public double Darkness { get; init; } = 1;

    /// <summary>
    /// Whether it hides what is below also when only the outlines are drawn. Not when nobody has chosen its color: in an SVG
    /// that says nothing a shape is black, even if it has been made only for its outline.
    /// </summary>
    public bool IsOpaque { get; init; }

    public IEnumerable<VectorPath> FindOutlines(IReadOnlyList<VectorPath> lines) => lines.Skip(First).Take(Count);
}

/// <summary>The color of a pen, with the name to show.</summary>
/// <param name="IsWhite">On a white sheet it is not seen: it is usually there to cover what is below.</param>
public sealed record PenColor(int Rgb, string Name, bool IsWhite = false);

public enum PenTip
{
    Marker,
    Fine,
    Detailed
}

/// <summary>How an image made of pixels becomes lines.</summary>
public enum ImageStyle
{
    Edges,
    Hatching,
    Waves
}

/// <summary>What the pen does inside the shapes.</summary>
public enum FillStyle
{
    None,
    Hatching,
    Solid
}

/// <summary>How the lines are taken from the file and how large they are on the sheet.</summary>
public record DrawingOptions
{
    public PenTip Tip { get; init; } = PenTip.Marker;

    // Only for images: an SVG file is drawn as it is
    public ImageStyle Style { get; init; } = ImageStyle.Edges;
    public int Threshold { get; init; } = 45;     // Lower = more lines
    public double MinStroke { get; init; } = 4.0; // mm on paper: shorter edges are left out

    public FillStyle Fill { get; init; } = FillStyle.None; // Only for the shapes of an SVG and the letters with an outline
    public bool HasCoveredLines { get; init; } // With nothing filled, also the outlines behind other shapes

    public int SizePercent { get; init; } = 100; // Of the largest size that fits inside the margins
    public bool IsRealSize { get; init; }        // Only for SVG and DXF files: 100% is the size written in the file
    public int? Color { get; init; }             // Only for SVG and DXF files: the pen to draw with. Null when one draws everything
    public int QuarterTurns { get; init; }       // Clockwise

    /// <summary>
    /// How far the center of the drawing is from the one of the sheet (mm): positive to the right and towards the back. Where
    /// there is no room for it, the drawing stops at the margins.
    /// </summary>
    public Point2D Shift { get; init; }

    // The same drawing can be repeated on the sheet, side by side
    public int Columns { get; init; } = 1;
    public int Rows { get; init; } = 1;
    public double CopyGap { get; init; } = 5; // mm between two copies

    /// <summary>The sheet is divided in equal parts, to be cut or already cut: each copy is at the center of its own.</summary>
    public bool IsInParts { get; init; }
    public double PartGap { get; init; } // mm between two parts. When there is none, the marks to cut them are drawn too

    [JsonIgnore]
    public int CopyCount => Columns * Rows;

    [JsonIgnore]
    public bool HasParts => IsInParts && CopyCount > 1;

    /// <summary>The distance in use, between the copies or between the parts (mm).</summary>
    [JsonIgnore]
    public double Gap => IsInParts ? PartGap : CopyGap;

    /// <summary>How wide the line is on paper (mm).</summary>
    [JsonIgnore]
    public double TipWidth => Tip switch
    {
        PenTip.Marker => 1,
        PenTip.Fine => 0.5,
        _ => 0.3
    };

    /// <summary>The options suggested for a tip: a thick one needs fewer and longer lines.</summary>
    public DrawingOptions For(PenTip tip) => tip switch
    {
        PenTip.Marker => this with { Tip = tip, Threshold = 45, MinStroke = 4.0 },
        PenTip.Fine => this with { Tip = tip, Threshold = 35, MinStroke = 2.0 },
        _ => this with { Tip = tip, Threshold = 25, MinStroke = 1.0 }
    };

    /// <summary>
    /// Without what has been chosen looking at one drawing, and makes no sense for another. The parts are of the sheet: they stay.
    /// </summary>
    public DrawingOptions ForAnotherDrawing() => this with
    {
        QuarterTurns = 0,
        IsRealSize = false,
        HasCoveredLines = false,
        Color = null,
        Shift = default,
        Columns = IsInParts ? Columns : 1,
        Rows = IsInParts ? Rows : 1
    };
}

public enum TextAlign
{
    Left,
    Center,
    Right
}

/// <summary>A text to draw in place of a file.</summary>
public sealed record DrawingText
{
    public string Content { get; init; } = "";
    public string? Font { get; init; } // One of Windows. Null for the letters made of single strokes
    public TextAlign Align { get; init; } = TextAlign.Center;
    public bool IsWrapped { get; init; } // Long rows are divided, to have the largest letters the sheet allows

    /// <summary>Many texts: each takes the place of a copy, and those that are left go on the next sheets.</summary>
    public bool IsSeries { get; init; }
    public int Sheet { get; init; } // The one shown, from 0. Only for a series
}

/// <summary>
/// Sizes, speeds and pen position. Always replaced, never modified: a job keeps the ones it started with.
/// </summary>
public record PlotterSettings
{
    /// <summary>
    /// G-code height given to the tip when it touches the paper. The number is arbitrary: it only has to be
    /// the same when the contact is registered and when a drawing is made.
    /// </summary>
    public const double ContactZ = 5.0;

    public const double ShortLiftReach = 5; // mm: two strokes as near as this can have a short lift between them

    public double BedWidth { get; init; } = 260.0;
    public double BedHeight { get; init; } = 260.0;

    public double PaperWidth { get; init; } = 200.0;
    public double PaperHeight { get; init; } = 150.0;

    public double SafetyMargin { get; init; } = 15.0; // mm from paper edge

    public double PenLift { get; init; } = 3.0;    // mm above the paper between two strokes
    public bool HasShortLifts { get; init; }       // Between near ones the pen is lifted by ShortLift only
    public int DrawSpeed { get; init; } = 1500;    // mm/min
    public int TravelSpeed { get; init; } = 3000;  // mm/min

    /// <summary>
    /// How quickly those speeds are reached (mm/s²). The SparkX i7 prints with 10000: the pen, which sticks out beside the nozzle, would
    /// shake at every start and at every corner.
    /// </summary>
    public int Acceleration { get; init; } = 2000;

    // Pen tip position relative to the nozzle (tip = nozzle + offset)
    public double PenOffsetX { get; init; }
    public double PenOffsetY { get; init; }

    /// <summary>Point of the sheet the tip was touching when the offset was found. Anywhere: it was typed by hand.</summary>
    public TouchPoint OffsetPoint { get; init; } = TouchPoint.Anywhere;

    [JsonIgnore]
    public double TravelZ => ContactZ + PenLift;

    /// <summary>Enough when the sheet is flat: in a few millimeters it cannot rise that much.</summary>
    [JsonIgnore]
    public double ShortLift => Math.Min(1, PenLift);

    /// <summary>High above the sheet: where the pen is kept before and after a job.</summary>
    [JsonIgnore]
    public double RestZ => TravelZ + 15;

    /// <summary>Where the nozzle is left, out of the way, when a job ends.</summary>
    [JsonIgnore]
    public Point2D ParkingPlace => new(10, BedHeight - 20);

    [JsonIgnore]
    public Point2D PaperCenter => new(BedWidth / 2, BedHeight / 2);

    /// <summary>Front left corner of the sheet, which is at the center of the bed.</summary>
    [JsonIgnore]
    public Point2D PaperCorner => new((BedWidth - PaperWidth) / 2, (BedHeight - PaperHeight) / 2);

    /// <summary>Where the nozzle has to be for the tip to reach a point.</summary>
    public Point2D NozzleFor(Point2D tip) => new(tip.X - PenOffsetX, tip.Y - PenOffsetY);

    /// <summary>Position on the bed of a point of the sheet, or null when it can be any.</summary>
    public Point2D? FindTouchPoint(TouchPoint point) => point switch
    {
        TouchPoint.PaperCenter => PaperCenter,
        TouchPoint.PaperCorner => PaperCorner,
        _ => null
    };

    /// <summary>
    /// The same settings with the bed and the sheet of others. For the app the sheet is always at the center of the bed, so
    /// the point touched by the pen gets new coordinates: the offset follows it, and on the printer it stays where it is.
    /// </summary>
    public PlotterSettings WithSizesOf(PlotterSettings other)
    {
        PlotterSettings resized = this with
        {
            BedWidth = other.BedWidth,
            BedHeight = other.BedHeight,
            PaperWidth = other.PaperWidth,
            PaperHeight = other.PaperHeight,
            SafetyMargin = other.SafetyMargin
        };
        if (FindTouchPoint(OffsetPoint) is not Point2D before || resized.FindTouchPoint(OffsetPoint) is not Point2D after) return resized;

        return resized with
        {
            PenOffsetX = Math.Round(PenOffsetX + after.X - before.X, 2),
            PenOffsetY = Math.Round(PenOffsetY + after.Y - before.Y, 2)
        };
    }
}

/// <summary>A drawing placed on the sheet: strokes in bed coordinates (mm), in the order they are drawn.</summary>
public sealed class PlotDrawing
{
    public static readonly PlotDrawing Empty = new(Array.Empty<VectorPath>());

    private readonly (double MinX, double MaxX, double MinY, double MaxY) _reach; // Of all the lines

    public IReadOnlyList<VectorPath> Strokes { get; }

    /// <summary>The lines for other pens. They are not made with these strokes, but the sizes are those of the whole drawing.</summary>
    public IReadOnlyList<VectorPath> Others { get; }

    public double MinX { get; }
    public double MaxX { get; }
    public double MinY { get; }
    public double MaxY { get; }

    /// <summary>How many mm a unit of the file has become.</summary>
    public double Scale { get; }

    public bool IsEmpty => Strokes.Count == 0;
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;

    /// <param name="bounds">
    /// What decides the sizes. Without it, they are those of all the lines. Some can go beyond: the marks to cut the sheet.
    /// </param>
    public PlotDrawing(
        IReadOnlyList<VectorPath> strokes, double scale = 1, IReadOnlyList<VectorPath>? others = null,
        IReadOnlyList<VectorPath>? bounds = null)
    {
        Strokes = strokes;
        Others = others ?? Array.Empty<VectorPath>();
        Scale = scale;

        IEnumerable<VectorPath> lines = strokes.Concat(Others);
        (MinX, MaxX, MinY, MaxY) = Surround(bounds ?? lines);
        _reach = bounds == null ? (MinX, MaxX, MinY, MaxY) : Surround(bounds.Concat(lines));
    }

    private static (double MinX, double MaxX, double MinY, double MaxY) Surround(IEnumerable<VectorPath> lines)
    {
        (double minX, double maxX) = (double.MaxValue, double.MinValue);
        (double minY, double maxY) = (double.MaxValue, double.MinValue);
        foreach (VectorPath line in lines)
        {
            foreach (Point2D pt in line)
            {
                minX = Math.Min(minX, pt.X);
                maxX = Math.Max(maxX, pt.X);
                minY = Math.Min(minY, pt.Y);
                maxY = Math.Max(maxY, pt.Y);
            }
        }
        return minX <= maxX ? (minX, maxX, minY, maxY) : default;
    }

    /// <summary>True when the pen would make the same lines in the same places: the drawing may have been prepared again.</summary>
    public bool IsSameAs(PlotDrawing other) => this == other ||
        (Scale == other.Scale && MinX == other.MinX && MaxX == other.MaxX && MinY == other.MinY && MaxY == other.MaxY
        && HaveSameLines(Strokes, other.Strokes) && HaveSameLines(Others, other.Others));

    private static bool HaveSameLines(IReadOnlyList<VectorPath> some, IReadOnlyList<VectorPath> others) =>
        some.Count == others.Count &&
        some.Zip(others).All(pair => pair.First.Color == pair.Second.Color && pair.First.SequenceEqual(pair.Second));

    /// <summary>Where the pen goes on from a point already drawn: after the last one of a stroke it is the next stroke.</summary>
    public PlotPosition FindNext(PlotPosition position) =>
        position.Stroke < Strokes.Count && position.Point >= Strokes[position.Stroke].Count - 1
            ? new PlotPosition(position.Stroke + 1, 0)
            : position;

    /// <summary>The rectangle around everything the pen draws, as a single stroke.</summary>
    public PlotDrawing GetOutline() => new(new[] { MakeRectangle(_reach) });

    /// <summary>The rectangle that decides the sizes, as a single stroke.</summary>
    public PlotDrawing GetFrame() => new(new[] { MakeRectangle((MinX, MaxX, MinY, MaxY)) });

    private static VectorPath MakeRectangle((double MinX, double MaxX, double MinY, double MaxY) area) => new()
    {
        new(area.MinX, area.MinY), new(area.MaxX, area.MinY), new(area.MaxX, area.MaxY), new(area.MinX, area.MaxY),
        new(area.MinX, area.MinY)
    };
}

/// <summary>A point of a drawing. The strokes before it, and the points before it in its stroke, come first.</summary>
public readonly record struct PlotPosition(int Stroke, int Point);
