using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>
/// Shortens the travels between strokes that are already in a reasonable order. Going always to the nearest one leaves some
/// behind, and in the end it takes long travels to reach them: here pieces of the route are turned back to front, or moved
/// elsewhere, as long as this makes it shorter.
/// </summary>
internal sealed class StrokeRoute
{
    private const int NeighborCount = 8;
    private const int LongestMoved = 3;           // Strokes moved elsewhere together
    private const double LeastGain = 1e-6;        // mm
    private const long StepLimit = 150_000_000;   // Counted, and not timed: the same drawing always gives the same route

    private readonly Point2D _start;
    private readonly Point2D[] _ends;    // Of the stroke s: 2 s is its first point, 2 s + 1 the last one
    private readonly int[] _route;       // The end each stroke is begun from, in the order in which they are drawn
    private readonly int[] _places;      // Of each stroke in the route
    private readonly int[] _neighbors;   // For each end, the nearest ones of the other strokes. -1: there are no more
    private readonly Queue<int> _toCheck = new();
    private readonly bool[] _isWaiting;
    private long _steps;

    /// <param name="ends">For each stroke its first point and its last one, in the order in which they are drawn now.</param>
    public StrokeRoute(Point2D start, Point2D[] ends)
    {
        _start = start;
        _ends = ends;
        int count = ends.Length / 2;
        _route = Enumerable.Range(0, count).Select(stroke => 2 * stroke).ToArray();
        _places = Enumerable.Range(0, count).ToArray();
        _isWaiting = new bool[count];
        _neighbors = new NeighborGrid(ends).FindAll(NeighborCount);
    }

    private Point2D Entry(int place) => _ends[_route[place]];
    private Point2D Exit(int place) => place < 0 ? _start : _ends[_route[place] ^ 1];

    /// <summary>The travel that comes before a stroke. After the last one there is none.</summary>
    private double Travel(int place) => place == _route.Length ? 0 : Exit(place - 1).DistanceTo(Entry(place));

    /// <summary>For each stroke the end it is begun from: twice its index, plus one when it is drawn backwards.</summary>
    public int[] Improve()
    {
        for (int place = 0; place < _route.Length; place++) Check(place);
        while (_steps < StepLimit && _toCheck.TryDequeue(out int stroke))
        {
            _isWaiting[stroke] = false;
            while (_steps < StepLimit && TryAround(stroke))
            {
                // Again, until nothing around it can be improved
            }
        }
        return _route;
    }

    private void Check(int place)
    {
        if (place < 0 || place >= _route.Length) return;

        int stroke = _route[place] / 2;
        if (_isWaiting[stroke]) return;

        _isWaiting[stroke] = true;
        _toCheck.Enqueue(stroke);
    }

    private bool TryAround(int stroke) => TryTurn(2 * stroke) || TryTurn(2 * stroke + 1) || TryMove(stroke);

    /// <summary>Turns back to front a piece of the route that begins or ends at the stroke, to go from this end to a nearer one.</summary>
    private bool TryTurn(int end)
    {
        int place = _places[end / 2];
        bool isEntry = _route[place] == end;
        double travel = Travel(isEntry ? place : place + 1);
        for (int i = end * NeighborCount; i < (end + 1) * NeighborCount && _neighbors[i] >= 0; i++)
        {
            _steps++;
            int neighbor = _neighbors[i];
            if (_ends[end].DistanceTo(_ends[neighbor]) >= travel) return false; // The others are even farther

            int other = _places[neighbor / 2];
            if (_route[other] == neighbor != isEntry) continue; // Joined by turning only when they are both entries, or both exits

            (int first, int last) = isEntry
                ? (Math.Min(place, other), Math.Max(place, other) - 1)
                : (Math.Min(place, other) + 1, Math.Max(place, other));
            double before = Travel(first) + Travel(last + 1);
            double after = Exit(first - 1).DistanceTo(Exit(last)) + (last + 1 == _route.Length ? 0 : Entry(first).DistanceTo(Entry(last + 1)));
            if (after >= before - LeastGain) continue;

            Turn(first, last);
            CheckEnds(first, last);
            return true;
        }
        return false;
    }

    /// <summary>Moves the stroke, alone or with those that follow it, beside another one.</summary>
    private bool TryMove(int stroke)
    {
        int first = _places[stroke];
        for (int count = 1; count <= LongestMoved && first + count <= _route.Length; count++)
        {
            int last = first + count - 1;
            double saved = Travel(first) + Travel(last + 1)
                - (last + 1 == _route.Length ? 0 : Exit(first - 1).DistanceTo(Entry(last + 1)));
            if (saved <= LeastGain) continue;
            if (TryMove(first, last, _route[first], saved) || TryMove(first, last, _route[last] ^ 1, saved)) return true;
        }
        return false;
    }

    /// <param name="end">The first or the last one of the piece that is moved.</param>
    /// <param name="saved">By taking the piece away from where it is.</param>
    private bool TryMove(int first, int last, int end, double saved)
    {
        bool isEntry = end == _route[first];
        Point2D far = isEntry ? Exit(last) : Entry(first);
        for (int i = end * NeighborCount; i < (end + 1) * NeighborCount && _neighbors[i] >= 0; i++)
        {
            _steps++;
            int neighbor = _neighbors[i];
            double near = _ends[end].DistanceTo(_ends[neighbor]);
            if (near >= saved) return false;

            int other = _places[neighbor / 2];
            if (other >= first && other <= last) continue;

            // Beside an entry the piece goes before that stroke, beside an exit after it
            bool isBefore = _route[other] == neighbor;
            int next = isBefore ? other : other + 1; // The piece goes between the stroke before this one and this one
            if (next == first || next == last + 1) continue;

            double added = near - Travel(next);
            if (isBefore) added += Exit(next - 1).DistanceTo(far);
            else if (next < _route.Length) added += far.DistanceTo(Entry(next));
            if (added >= saved - LeastGain) continue;

            Move(first, last, next, isTurned: isEntry == isBefore);
            return true;
        }
        return false;
    }

    private void Turn(int first, int last)
    {
        _steps += last - first + 1;
        for (; first <= last; first++, last--)
        {
            int moved = _route[first] ^ 1;
            Put(_route[last] ^ 1, first);
            Put(moved, last);
        }
    }

    /// <param name="next">What comes after the piece in its new place: it is outside of it.</param>
    private void Move(int first, int last, int next, bool isTurned)
    {
        int count = last - first + 1;
        int[] piece = _route[first..(last + 1)];
        if (isTurned) piece = piece.Reverse().Select(end => end ^ 1).ToArray();

        int target = next > last ? next - count : next;
        if (next > last)
        {
            for (int place = last + 1; place < next; place++) Put(_route[place], place - count);
        }
        else
        {
            for (int place = first - 1; place >= next; place--) Put(_route[place], place + count);
        }
        for (int i = 0; i < count; i++) Put(piece[i], target + i);
        _steps += Math.Abs(next - first) + count;

        CheckEnds(target, target + count - 1);
        int gap = next > last ? first : last + 1;
        Check(gap - 1);
        Check(gap);
    }

    private void Put(int end, int place)
    {
        _route[place] = end;
        _places[end / 2] = place;
    }

    private void CheckEnds(int first, int last)
    {
        Check(first - 1);
        Check(first);
        Check(last);
        Check(last + 1);
    }

    /// <summary>Finds which ends are near each one.</summary>
    private sealed class NeighborGrid
    {
        private const int MostCompared = 64; // In the same cell: many strokes may begin from the same point

        private readonly Point2D[] _ends;
        private readonly int[] _firstOfCell;
        private readonly int[] _sorted; // The ends, cell by cell
        private readonly double _minX, _minY, _cellSize;
        private readonly int _columns, _rows;

        public NeighborGrid(Point2D[] ends)
        {
            _ends = ends;
            _minX = ends.Min(pt => pt.X);
            _minY = ends.Min(pt => pt.Y);
            double width = ends.Max(pt => pt.X) - _minX;
            double height = ends.Max(pt => pt.Y) - _minY;

            // About four ends in each cell, even when they are all on one line
            _cellSize = Math.Max(Math.Sqrt(width * height * 4 / ends.Length), Math.Max(width, height) * 4 / ends.Length);
            if (_cellSize == 0) _cellSize = 1;
            _columns = (int)(width / _cellSize) + 1;
            _rows = (int)(height / _cellSize) + 1;

            int[] cells = ends.Select(CellOf).ToArray();
            _firstOfCell = new int[_columns * _rows + 1];
            foreach (int cell in cells) _firstOfCell[cell + 1]++;
            for (int cell = 0; cell < _columns * _rows; cell++) _firstOfCell[cell + 1] += _firstOfCell[cell];
            _sorted = new int[ends.Length];
            var filled = new int[_columns * _rows];
            for (int end = 0; end < ends.Length; end++) _sorted[_firstOfCell[cells[end]] + filled[cells[end]]++] = end;
        }

        private int CellOf(Point2D pt) => (int)((pt.Y - _minY) / _cellSize) * _columns + (int)((pt.X - _minX) / _cellSize);

        public int[] FindAll(int count)
        {
            var all = new int[_ends.Length * count];
            Array.Fill(all, -1);
            Parallel.For(0, _ends.Length, end => Find(end, all.AsSpan(end * count, count)));
            return all;
        }

        private void Find(int end, Span<int> nearest)
        {
            Span<double> distances = stackalloc double[nearest.Length];
            distances.Fill(double.MaxValue);
            Point2D position = _ends[end];
            int column = (int)((position.X - _minX) / _cellSize);
            int row = (int)((position.Y - _minY) / _cellSize);

            // From its cell outwards. What is in a ring is at least (ring - 1) cells away
            for (int ring = 0; ring <= Math.Max(_columns, _rows) && distances[^1] > (ring - 1) * _cellSize; ring++)
            {
                for (int y = Math.Max(0, row - ring); y <= Math.Min(_rows - 1, row + ring); y++)
                {
                    int step = Math.Abs(y - row) == ring ? 1 : 2 * ring; // Inside the ring there are only its two sides
                    for (int x = column - ring; x <= column + ring; x += step)
                    {
                        if (x < 0 || x >= _columns) continue;

                        int cell = y * _columns + x;
                        int last = Math.Min(_firstOfCell[cell + 1], _firstOfCell[cell] + MostCompared);
                        for (int i = _firstOfCell[cell]; i < last; i++)
                        {
                            int other = _sorted[i];
                            if (other / 2 == end / 2) continue;

                            double distance = _ends[other].DistanceTo(position);
                            if (distance < distances[^1]) Insert(nearest, distances, other, distance);
                        }
                    }
                }
            }
        }

        private static void Insert(Span<int> nearest, Span<double> distances, int end, double distance)
        {
            int place = nearest.Length - 1;
            for (; place > 0 && distances[place - 1] > distance; place--)
            {
                nearest[place] = nearest[place - 1];
                distances[place] = distances[place - 1];
            }
            nearest[place] = end;
            distances[place] = distance;
        }
    }
}
