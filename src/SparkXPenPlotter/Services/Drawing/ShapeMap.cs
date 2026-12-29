using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>Which shape is seen in each point of the sheet: the last of those painted there.</summary>
public sealed class ShapeMap
{
    private const double MinPixelSize = 0.1; // mm
    private const double MaxPixels = 16e6;   // On the largest sheets the pixels are larger, to save memory
    private const int Nothing = -1;

    private readonly double _minX, _minY;
    private readonly int _columns, _rows;
    private readonly int[] _pixels; // Row by row, the index of the shape seen

    /// <summary>How precise the map is (mm).</summary>
    public double PixelSize { get; }

    /// <param name="shapes">In the order they are painted.</param>
    public ShapeMap(IReadOnlyList<VectorPath> lines, IReadOnlyList<Shape> shapes)
    {
        var bounds = new PlotDrawing(shapes.SelectMany(shape => shape.FindOutlines(lines)).ToList());
        PixelSize = Math.Max(MinPixelSize, Math.Sqrt(bounds.Width * bounds.Height / MaxPixels));
        _minX = bounds.MinX;
        _minY = bounds.MinY;
        _columns = (int)Math.Ceiling(bounds.Width / PixelSize);
        _rows = (int)Math.Ceiling(bounds.Height / PixelSize);
        _pixels = new int[_columns * _rows];
        Array.Fill(_pixels, Nothing);

        var crossings = new List<(int Column, int Turn)>[_rows];
        for (int row = 0; row < _rows; row++) crossings[row] = new List<(int Column, int Turn)>();
        for (int i = 0; i < shapes.Count; i++) Paint(shapes[i].FindOutlines(lines), shapes[i].IsEvenOdd, i, crossings);
    }

    /// <summary>The index of the shape seen in a point. Negative where there is none.</summary>
    public int FindAt(Point2D pt) => FindAt(FindPixel(pt.X - _minX), FindPixel(pt.Y - _minY));

    /// <summary>The first and the last of the shapes seen in a point and right beside it.</summary>
    public (int First, int Last) FindAround(Point2D pt)
    {
        int column = FindPixel(pt.X - _minX);
        int row = FindPixel(pt.Y - _minY);
        int first = int.MaxValue;
        int last = Nothing;
        for (int y = row - 1; y <= row + 1; y++)
        {
            for (int x = column - 1; x <= column + 1; x++)
            {
                int shape = FindAt(x, y);
                first = Math.Min(first, shape);
                last = Math.Max(last, shape);
            }
        }
        return (first, last);
    }

    private int FindPixel(double distance) => (int)Math.Floor(distance / PixelSize);

    private int FindAt(int column, int row) =>
        column < 0 || column >= _columns || row < 0 || row >= _rows ? Nothing : _pixels[row * _columns + column];

    /// <param name="crossings">For each row, where the outlines cross its middle and whether they go up or down. Empty before
    /// and after.</param>
    private void Paint(IEnumerable<VectorPath> outlines, bool isEvenOdd, int index, List<(int Column, int Turn)>[] crossings)
    {
        int firstRow = _rows;
        int lastRow = -1;
        foreach (VectorPath outline in outlines)
        {
            Point2D start = outline[^1];
            foreach (Point2D end in outline)
            {
                int from = FindFirstMiddle(start.Y - _minY);
                int to = FindFirstMiddle(end.Y - _minY);
                for (int row = Math.Min(from, to); row < Math.Max(from, to); row++)
                {
                    double part = (_minY + (row + 0.5) * PixelSize - start.Y) / (end.Y - start.Y);
                    crossings[row].Add((FindFirstMiddle(start.Towards(end, part).X - _minX), Math.Sign(to - from)));
                    firstRow = Math.Min(firstRow, row);
                    lastRow = Math.Max(lastRow, row);
                }
                start = end;
            }
        }

        for (int row = firstRow; row <= lastRow; row++)
        {
            List<(int Column, int Turn)> found = crossings[row];
            found.Sort();
            int turns = 0;
            for (int i = 0; i + 1 < found.Count; i++)
            {
                turns += found[i].Turn;
                bool isInside = isEvenOdd ? turns % 2 != 0 : turns != 0;
                if (isInside) Array.Fill(_pixels, index, row * _columns + found[i].Column, found[i + 1].Column - found[i].Column);
            }
            found.Clear();
        }
    }

    /// <summary>The first pixel whose middle is not before a distance. A point between two lines belongs to only one of them.</summary>
    private int FindFirstMiddle(double distance) => (int)Math.Ceiling(distance / PixelSize - 0.5);
}
