using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>A font of Windows: the pen goes around its letters.</summary>
public sealed class OutlineFont : ILettering
{
    private const double Precision = 0.02; // How far a curve can be from the segments it is made of

    private readonly Typeface _typeface;
    private readonly double _size;
    private readonly double _baseline; // Where the letters stand

    public double LineHeight => _typeface.FontFamily.LineSpacing * _size;

    /// <summary>The space above and below the line on which the letters stand.</summary>
    public double Ascent => _typeface.FontFamily.Baseline * _size;
    public double Descent => LineHeight - Ascent;

    /// <summary>Of letters like the x.</summary>
    public double SmallHeight => _typeface.XHeight * _size;

    /// <param name="size">Of the font. The letters stand on the line y = 0.</param>
    public OutlineFont(Typeface typeface, double size)
    {
        _typeface = typeface;
        _size = size;
    }

    /// <summary>With the capital letters as high as the ones of the pen.</summary>
    public OutlineFont(string name)
    {
        _typeface = new Typeface(new FontFamily(name), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _baseline = TextVectorizer.CapitalHeight;

        // Measured on a letter: the font can declare a wrong height, and what it does not have is taken from another font
        _size = 100;
        FormattedText text = Format("H");
        Rect letter = text.BuildGeometry(new Point()).Bounds;
        double capital = letter.IsEmpty ? 0 : (text.Baseline - letter.Top) / _size;
        _size = TextVectorizer.CapitalHeight / (capital > 0.1 ? capital : 0.7);
    }

    public double Measure(string row) => Format(row).WidthIncludingTrailingWhitespace;

    public List<VectorPath> Write(string row)
    {
        FormattedText text = Format(row);
        Geometry letters = text.BuildGeometry(new Point(0, _baseline - text.Baseline));

        // Letters that touch each other, as in the fonts that imitate handwriting, have a single outline
        PathGeometry outlines = letters
            .GetOutlinedPathGeometry(Precision, ToleranceType.Absolute)
            .GetFlattenedPathGeometry(Precision, ToleranceType.Absolute);

        var strokes = new List<VectorPath>();
        foreach (PathFigure figure in outlines.Figures)
        {
            var stroke = new VectorPath { ToPoint(figure.StartPoint) };
            foreach (PathSegment segment in figure.Segments)
            {
                if (segment is PolyLineSegment lines) stroke.AddRange(lines.Points.Select(ToPoint));
                else if (segment is LineSegment line) stroke.Add(ToPoint(line.Point));
            }
            if (figure.IsClosed && stroke[^1] != stroke[0]) stroke.Add(stroke[0]);
            if (stroke.Count > 1) strokes.Add(stroke);
        }
        return strokes;
    }

    /// <summary>What this font does not have is taken by Windows from another one.</summary>
    public IEnumerable<string> FindMissing(string text) => Enumerable.Empty<string>();

    private FormattedText Format(string row) => new(
        row, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, _typeface, _size, Brushes.Black, pixelsPerDip: 1);

    private static Point2D ToPoint(Point point) => new(point.X, point.Y);
}
