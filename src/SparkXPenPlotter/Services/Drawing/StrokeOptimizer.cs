using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>Prepares the strokes for the pen: no line is drawn twice and the travels between them are short.</summary>
public static class StrokeOptimizer
{
    private const double JoinDistance = 0.1; // mm: less than the width of a line, so the pen can stay down

    private static readonly Point2D Start = new(0, 0); // The front left corner of the bed

    /// <summary>The strokes given are not modified.</summary>
    public static List<VectorPath> Optimize(IEnumerable<VectorPath> strokes)
    {
        List<VectorPath> unique = strokes.Where(stroke => stroke.Count > 0)
            .Select(RemoveRepeatedPoints)
            .Distinct(new SameLineComparer())
            .ToList();
        return Join(ShortenTravels(Join(Sort(unique)))).ConvertAll(RemoveRepeatedPoints);
    }

    private static VectorPath RemoveRepeatedPoints(VectorPath stroke)
    {
        var clean = new VectorPath(stroke.Where((pt, i) => i == 0 || pt != stroke[i - 1]));
        if (clean.Count == 1) clean.Add(clean[0]); // A dot: the pen touches the paper without moving
        return clean;
    }

    /// <summary>After each stroke comes the nearest of those left, starting from its nearest end.</summary>
    private static List<VectorPath> Sort(List<VectorPath> strokes)
    {
        var sorted = new List<VectorPath>(strokes.Count);
        var isTaken = new bool[strokes.Count];
        Point2D position = Start;
        EndGrid? grid = null;

        while (sorted.Count < strokes.Count)
        {
            // When half of the ends are gone, a coarser grid finds the next one in fewer steps
            int left = strokes.Count - sorted.Count;
            if (grid == null || left <= grid.StrokeCount / 2) grid = new EndGrid(strokes, isTaken, left);

            int end = grid.FindNearest(position);
            VectorPath stroke = strokes[end / 2];
            isTaken[end / 2] = true;
            if (end % 2 == 1) stroke.Reverse();

            sorted.Add(stroke);
            position = stroke[^1];
        }
        return sorted;
    }

    /// <summary>
    /// Improves the order found by going always to the nearest stroke, which leaves some behind and in the end takes long
    /// travels to reach them. Twice: where a closed line begins depends on the order, and the order on where it begins.
    /// </summary>
    private static List<VectorPath> ShortenTravels(List<VectorPath> strokes)
    {
        for (int round = 0; round < 2; round++)
        {
            strokes = Reorder(strokes);
            TurnLoops(strokes);
        }
        return strokes;
    }

    private static List<VectorPath> Reorder(List<VectorPath> strokes)
    {
        if (strokes.Count < 2) return strokes;

        Point2D[] ends = strokes.SelectMany(stroke => new[] { stroke[0], stroke[^1] }).ToArray();
        var ordered = new List<VectorPath>(strokes.Count);
        foreach (int end in new StrokeRoute(Start, ends).Improve())
        {
            VectorPath stroke = strokes[end / 2];
            if (end % 2 == 1) stroke.Reverse();
            ordered.Add(stroke);
        }
        return ordered;
    }

    /// <summary>A closed line can begin from any of its points: from the one that is nearest to what comes before and after it.</summary>
    private static void TurnLoops(List<VectorPath> strokes)
    {
        for (int i = 0; i < strokes.Count; i++)
        {
            VectorPath loop = strokes[i];
            if (loop.Count < 4 || loop[0] != loop[^1]) continue;

            Point2D before = i == 0 ? Start : strokes[i - 1][^1];
            Point2D? after = i == strokes.Count - 1 ? null : strokes[i + 1][0];
            double Travels(Point2D pt) => before.DistanceTo(pt) + (after is Point2D next ? pt.DistanceTo(next) : 0);

            int first = Enumerable.Range(0, loop.Count - 1).MinBy(index => Travels(loop[index]));
            if (first > 0) strokes[i] = new VectorPath(loop.Skip(first).Concat(loop.Skip(1).Take(first)));
        }
    }

    /// <summary>A stroke that begins where the previous one ends is drawn without lifting the pen.</summary>
    private static List<VectorPath> Join(List<VectorPath> strokes)
    {
        var joined = new List<VectorPath>();
        foreach (VectorPath stroke in strokes)
        {
            if (joined.Count > 0 && joined[^1][^1].DistanceTo(stroke[0]) <= JoinDistance) joined[^1].AddRange(stroke);
            else joined.Add(stroke);
        }
        return joined;
    }

    /// <summary>The same points are the same line, whichever end they start from.</summary>
    private sealed class SameLineComparer : IEqualityComparer<VectorPath>
    {
        public bool Equals(VectorPath? a, VectorPath? b) =>
            a!.Count == b!.Count && (a.SequenceEqual(b) || a.SequenceEqual(Enumerable.Reverse(b)));

        public int GetHashCode(VectorPath line)
        {
            int hash = line.Count;
            foreach (Point2D pt in line) hash = unchecked(hash + pt.GetHashCode()); // The order does not matter
            return hash;
        }
    }

    /// <summary>
    /// Ends of the strokes divided into cells, so that only the nearest ones are compared.
    /// An end is a number: twice the index of its stroke, plus one for the last point.
    /// </summary>
    private sealed class EndGrid
    {
        private readonly List<VectorPath> _strokes;
        private readonly bool[] _isTaken;
        private readonly List<int>?[] _cells;
        private readonly double _minX, _minY, _cellSize;
        private readonly int _columns, _rows;

        public int StrokeCount { get; }

        public EndGrid(List<VectorPath> strokes, bool[] isTaken, int strokeCount)
        {
            _strokes = strokes;
            _isTaken = isTaken;
            StrokeCount = strokeCount;

            int[] ends = Enumerable.Range(0, strokes.Count * 2).Where(end => !isTaken[end / 2]).ToArray();
            _minX = ends.Min(end => PointOf(end).X);
            _minY = ends.Min(end => PointOf(end).Y);
            double width = ends.Max(end => PointOf(end).X) - _minX;
            double height = ends.Max(end => PointOf(end).Y) - _minY;

            // About two ends in each cell, even when they are all on one line
            _cellSize = Math.Max(Math.Sqrt(width * height / strokeCount), Math.Max(width, height) / strokeCount);
            if (_cellSize == 0) _cellSize = 1;
            _columns = (int)(width / _cellSize) + 1;
            _rows = (int)(height / _cellSize) + 1;

            _cells = new List<int>?[_columns * _rows];
            foreach (int end in ends)
            {
                Point2D pt = PointOf(end);
                int cell = CellOf(pt.Y - _minY) * _columns + CellOf(pt.X - _minX);
                (_cells[cell] ??= new List<int>()).Add(end);
            }
        }

        private Point2D PointOf(int end) => end % 2 == 0 ? _strokes[end / 2][0] : _strokes[end / 2][^1];

        private int CellOf(double distance) => (int)Math.Floor(distance / _cellSize);

        public int FindNearest(Point2D position)
        {
            int column = CellOf(position.X - _minX);
            int row = CellOf(position.Y - _minY);
            int nearest = -1;
            double shortest = double.MaxValue;

            // From the cell of the position outwards. What is in a ring is at least (ring - 1) cells away
            for (int ring = 0; shortest >= (ring - 1) * _cellSize; ring++)
            {
                for (int y = Math.Max(0, row - ring); y <= Math.Min(_rows - 1, row + ring); y++)
                {
                    int step = Math.Abs(y - row) == ring ? 1 : 2 * ring; // Inside the ring there are only its two sides
                    for (int x = column - ring; x <= column + ring; x += step)
                    {
                        if (x < 0 || x >= _columns || _cells[y * _columns + x] is not List<int> ends) continue;

                        foreach (int end in ends)
                        {
                            if (_isTaken[end / 2]) continue;

                            double distance = PointOf(end).DistanceTo(position);
                            if (distance < shortest || (distance == shortest && end < nearest))
                            {
                                shortest = distance;
                                nearest = end;
                            }
                        }
                    }
                }
            }
            return nearest;
        }
    }
}
