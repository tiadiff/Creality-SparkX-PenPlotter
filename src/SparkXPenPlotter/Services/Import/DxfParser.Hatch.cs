using System.Windows.Media.Media3D;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

// The areas filled with a color or with parallel lines
public sealed partial class DxfParser
{
    private const int MaxHatchLines = 3000; // In one direction. If they are more, they are so close that the area is solid

    /// <summary>Reads the values one by one: in a hatching the meaning of a code depends on what comes before it.</summary>
    private sealed class Cursor(List<(int Code, string Value)> values)
    {
        private int _next;

        public int? NextCode => FindCode(0);

        public int? FindCode(int distance) => _next + distance < values.Count ? values[_next + distance].Code : null;

        public bool SkipTo(int code)
        {
            int found = values.FindIndex(_next, couple => couple.Code == code);
            if (found >= 0) _next = found;
            return found >= 0;
        }

        /// <summary>The value, if it is the next one.</summary>
        public double Take(int code, double missing = 0) =>
            NextCode == code ? DxfDocument.ReadNumber(values[_next++].Value) : missing;

        /// <summary>How many things follow. More than what is left would be a mistake in the file.</summary>
        public int TakeCount(int code) => (int)Math.Clamp(Take(code), 0, values.Count - _next);

        /// <param name="code">Of X. That of Y is 10 more.</param>
        public Point3D TakePoint(int code) => new(Take(code), Take(code + 10), 0);
    }

    private void ReadHatch(DxfObject item, Style style, Matrix3D matrix)
    {
        var cursor = new Cursor(item.Values);
        if (!cursor.SkipTo(91)) return;

        var borders = new List<VectorPath>();
        var outer = new List<VectorPath>();
        int count = cursor.TakeCount(91);
        for (int i = 0; i < count; i++)
        {
            int flags = (int)cursor.Take(92);
            VectorPath border = Close((flags & 2) != 0 ? ReadPolygon(cursor, matrix) : ReadEdges(cursor, matrix));
            int sources = cursor.TakeCount(97);
            while (sources-- > 0 && cursor.NextCode == 330) cursor.Take(330);
            borders.Add(border);
            if ((flags & 17) != 0) outer.Add(border);
        }

        bool isFilledThrough = (int)cursor.Take(75) == 2; // Also inside the borders that are inside
        if (isFilledThrough && outer.Count > 0) borders = outer;
        borders.RemoveAll(border => border.Count < 3);
        if (borders.Count == 0) return;

        bool isSolid = item.Integer(70) == 1 || !cursor.SkipTo(78);
        if (_isDraft || isSolid)
        {
            AddArea(borders, style);
            return;
        }

        int families = cursor.TakeCount(78);
        var lines = new List<VectorPath>();
        for (int i = 0; i < families; i++)
        {
            double angle = ToRadians(cursor.Take(53));
            var start = new Point3D(cursor.Take(43), cursor.Take(44), 0);
            var step = new Vector3D(cursor.Take(45), cursor.Take(46), 0);
            double[] dashes = new double[cursor.TakeCount(79)];
            for (int dash = 0; dash < dashes.Length; dash++) dashes[dash] = cursor.Take(49);
            if (!AddParallels(lines, borders, start, step, new Vector3D(Math.Cos(angle), Math.Sin(angle), 0), dashes, matrix))
            {
                AddArea(borders, style);
                return;
            }
        }
        int color = FindInk(style);
        _lines.AddRange(lines.Select(line => new VectorPath(line) { Color = color }));
    }

    private VectorPath ReadPolygon(Cursor cursor, Matrix3D matrix)
    {
        cursor.Take(72); // Whether there are arcs
        cursor.Take(73); // Whether it is closed: it always is
        var corners = new List<Corner>();
        int count = cursor.TakeCount(93);
        for (int i = 0; i < count; i++) corners.Add(new Corner(cursor.TakePoint(10), cursor.Take(42)));
        return Join(FindSides(corners, isClosed: true, matrix));
    }

    /// <summary>A border made of different curves. Some programs write a few of them from the end to the start.</summary>
    private VectorPath ReadEdges(Cursor cursor, Matrix3D matrix)
    {
        var border = new VectorPath();
        int count = cursor.TakeCount(93);
        for (int i = 0; i < count; i++)
        {
            VectorPath edge = (int)cursor.Take(72) switch
            {
                1 => new VectorPath { Place(cursor.TakePoint(10), matrix), Place(cursor.TakePoint(11), matrix) },
                2 => ReadArcEdge(cursor, matrix),
                3 => ReadEllipseEdge(cursor, matrix),
                4 => ReadSplineEdge(cursor, matrix),
                _ => new VectorPath()
            };
            if (edge.Count == 0) continue;

            if (border.Count > 0 && border[^1].DistanceTo(edge[^1]) < border[^1].DistanceTo(edge[0])) edge.Reverse();
            border = Join(new[] { border, edge });
        }
        return border;
    }

    /// <summary>The angles of what turns to the right are measured to the right.</summary>
    private VectorPath ReadArcEdge(Cursor cursor, Matrix3D matrix)
    {
        Point3D center = cursor.TakePoint(10);
        double radius = cursor.Take(40);
        (double start, double turn) = ReadTurn(cursor);
        return FindArc(center, radius, start, turn, matrix);
    }

    private VectorPath ReadEllipseEdge(Cursor cursor, Matrix3D matrix)
    {
        Point3D center = cursor.TakePoint(10);
        var major = (Vector3D)cursor.TakePoint(11);
        Vector3D minor = new Vector3D(-major.Y, major.X, 0) * cursor.Take(40);
        (double start, double turn) = ReadTurn(cursor);
        return FindEllipse(center, major, minor, start, turn, matrix);
    }

    private static (double Start, double Turn) ReadTurn(Cursor cursor)
    {
        double start = ToRadians(cursor.Take(50));
        double turn = FindTurn(start, ToRadians(cursor.Take(51)));
        bool isLeft = cursor.Take(73, 1) != 0;
        return isLeft ? (start, turn) : (-start, -turn);
    }

    private VectorPath ReadSplineEdge(Cursor cursor, Matrix3D matrix)
    {
        int degree = (int)cursor.Take(94);
        cursor.Take(73); // Whether it has weights
        cursor.Take(74); // Whether it is periodic
        int knotCount = cursor.TakeCount(95);
        int pointCount = cursor.TakeCount(96);
        var knots = new List<double>();
        for (int i = 0; i < knotCount && cursor.NextCode == 40; i++) knots.Add(cursor.Take(40));
        var points = new List<Point3D>();
        var weights = new List<double>();
        for (int i = 0; i < pointCount; i++)
        {
            points.Add(cursor.TakePoint(10));
            if (cursor.NextCode == 42) weights.Add(cursor.Take(42));
        }

        // The recent files also have the points where it passes. The same code is then used for the sources of the border
        if (cursor.NextCode == 97 && cursor.FindCode(1) is 11 or 12 or 72 or 97)
        {
            int stops = cursor.TakeCount(97);
            for (int i = 0; i < stops && cursor.NextCode == 11; i++) cursor.TakePoint(11);
            if (cursor.NextCode == 12) cursor.TakePoint(12);
            if (cursor.NextCode == 13) cursor.TakePoint(13);
        }
        return points.Count > 1 ? FindSpline(degree, knots.ToArray(), points, weights.ToArray(), matrix) : new VectorPath();
    }

    /// <summary>Adds the parts of equally distant lines that are inside some borders.</summary>
    /// <param name="start">Where one of the lines has the start of its dashes.</param>
    /// <param name="step">From it to the one of the next line.</param>
    /// <returns>False when they are too close to be told apart.</returns>
    private static bool AddParallels(
        List<VectorPath> lines, List<VectorPath> borders, Point3D start, Vector3D step, Vector3D along, double[] dashes, Matrix3D matrix)
    {
        Point2D origin = Place(start, matrix);
        Point2D next = Place(start + step, matrix);
        Point2D ahead = Place(start + along, matrix);
        double unit = origin.DistanceTo(ahead);
        if (unit == 0) return true;

        // Two directions: along the lines and across them
        var x = new Point2D((ahead.X - origin.X) / unit, (ahead.Y - origin.Y) / unit);
        double Along(Point2D pt) => (pt.X - origin.X) * x.X + (pt.Y - origin.Y) * x.Y;
        double Across(Point2D pt) => (pt.Y - origin.Y) * x.X - (pt.X - origin.X) * x.Y;
        Point2D At(double position, double height) => new(origin.X + position * x.X - height * x.Y, origin.Y + position * x.Y + height * x.X);

        double distance = Across(next);
        if (Math.Abs(distance) < 1e-12) return true;

        List<(double Position, double Height)[]> turned = borders.ConvertAll(border => border.Select(pt => (Along(pt), Across(pt))).ToArray());
        double lowest = turned.Min(border => border.Min(pt => pt.Height)) / distance;
        double highest = turned.Max(border => border.Max(pt => pt.Height)) / distance;
        if (lowest > highest) (lowest, highest) = (highest, lowest);
        if (highest - lowest > MaxHatchLines) return false;

        for (double row = Math.Ceiling(lowest); row <= highest; row++)
        {
            double height = row * distance;
            var crossings = new List<double>();
            foreach ((double Position, double Height)[] border in turned)
            {
                for (int i = 1; i < border.Length; i++)
                {
                    (double from, double low) = border[i - 1];
                    (double to, double high) = border[i];
                    if (low > height != high > height) crossings.Add(from + (to - from) * (height - low) / (high - low));
                }
            }
            crossings.Sort();
            for (int i = 1; i < crossings.Count; i += 2)
            {
                double first = row * Along(next); // Where the dashes of this line begin
                foreach ((double from, double to) in FindDashesBetween(crossings[i - 1], crossings[i], first, dashes, unit))
                {
                    lines.Add(new VectorPath { At(from, height), At(to, height) });
                }
            }
        }
        return true;
    }

    private static IEnumerable<(double From, double To)> FindDashesBetween(double from, double to, double first, double[] dashes, double unit)
    {
        double period = dashes.Sum(Math.Abs) * unit;
        if (period == 0 || !Array.Exists(dashes, dash => dash < 0) || (to - from) / period > MaxDashes)
        {
            yield return (from, to);
            yield break;
        }

        double position = first + Math.Floor((from - first) / period) * period;
        while (position < to)
        {
            foreach (double dash in dashes)
            {
                double end = position + Math.Abs(dash) * unit;
                bool isInside = dash == 0 ? position >= from && position <= to : dash > 0 && end > from && position < to;
                if (isInside) yield return (Math.Max(position, from), Math.Min(end, to));
                position = end;
            }
        }
    }
}
