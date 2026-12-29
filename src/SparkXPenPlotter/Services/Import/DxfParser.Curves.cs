using System.Windows.Media.Media3D;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

// The points of the curves, and the places where the objects are
public sealed partial class DxfParser
{
    private static double ToRadians(double degrees) => degrees * Math.PI / 180;

    /// <summary>How much an arc turns to the left. When it ends where it begins it is a whole circle.</summary>
    private static double FindTurn(double from, double to)
    {
        double turn = (to - from) % (2 * Math.PI);
        return turn <= 1e-9 ? turn + 2 * Math.PI : turn;
    }

    #region Places

    /// <summary>The point as it is seen from above, with Y that goes down.</summary>
    private static Point2D Place(Point3D point, Matrix3D matrix)
    {
        Point3D placed = matrix.Transform(point);
        return new Point2D(placed.X, -placed.Y);
    }

    /// <summary>
    /// The plane of a flat object, known only by the direction it faces: everybody finds the same axes with the same rule.
    /// What is seen from behind, as after a mirror, faces down.
    /// </summary>
    private static Matrix3D FindPlane(DxfObject item)
    {
        var normal = new Vector3D(item.Number(210), item.Number(220), item.Number(230, 1));
        if (normal.Length == 0 || (normal.X == 0 && normal.Y == 0 && normal.Z > 0)) return Matrix3D.Identity;

        normal.Normalize();
        bool isAlmostUp = Math.Abs(normal.X) < 1.0 / 64 && Math.Abs(normal.Y) < 1.0 / 64;
        Vector3D x = Vector3D.CrossProduct(isAlmostUp ? new Vector3D(0, 1, 0) : new Vector3D(0, 0, 1), normal);
        x.Normalize();
        Vector3D y = Vector3D.CrossProduct(normal, x);
        return new Matrix3D(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, normal.X, normal.Y, normal.Z, 0, 0, 0, 0, 1);
    }

    private static Matrix3D FindTurnAround(double degrees)
    {
        double cos = Math.Cos(ToRadians(degrees));
        double sin = Math.Sin(ToRadians(degrees));
        return new Matrix3D(cos, sin, 0, 0, -sin, cos, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
    }

    #endregion

    #region Curves

    /// <summary>The points of a curve, closer where it bends more.</summary>
    /// <param name="pieces">How many parts it has at least.</param>
    private VectorPath FindCurve(Func<double, Point3D> curve, double start, double end, int pieces, Matrix3D matrix)
    {
        Point2D At(double value) => Place(curve(value), matrix);

        var line = new VectorPath { At(start) };
        void AddUntil(double from, double to, Point2D last, int halvings)
        {
            double middle = (from + to) / 2;
            Point2D found = At(middle);
            if (_isDraft || halvings == 0 || FindDistance(found, line[^1], last) <= _size * Tolerance)
            {
                line.Add(last);
                return;
            }
            AddUntil(from, middle, found, halvings - 1);
            AddUntil(middle, to, last, halvings - 1);
        }
        for (int i = 1; i <= pieces; i++)
        {
            double from = start + (end - start) * (i - 1) / pieces;
            double to = start + (end - start) * i / pieces;
            AddUntil(from, to, At(to), MaxHalvings);
        }
        return line;
    }

    /// <summary>From a point to the line between two others.</summary>
    private static double FindDistance(Point2D point, Point2D start, Point2D end)
    {
        double length = start.DistanceTo(end);
        if (length == 0) return point.DistanceTo(start);

        double area = (end.X - start.X) * (point.Y - start.Y) - (end.Y - start.Y) * (point.X - start.X);
        return Math.Abs(area) / length;
    }

    /// <param name="turn">To the left when it is positive.</param>
    private VectorPath FindArc(Point3D center, double radius, double start, double turn, Matrix3D matrix)
    {
        if (radius <= 0) return new VectorPath();

        int pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) / (Math.PI / 4) - 1e-9));
        VectorPath arc = FindCurve(
            angle => new Point3D(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle), center.Z),
            start, start + turn, pieces, matrix);
        bool isWhole = Math.Abs(Math.Abs(turn) - 2 * Math.PI) < 1e-9;
        if (isWhole) arc[^1] = arc[0]; // The same point, without the errors of the last decimals
        return arc;
    }

    private void ReadEllipse(DxfObject item, Style style, Matrix3D matrix)
    {
        var normal = new Vector3D(item.Number(210), item.Number(220), item.Number(230, 1));
        if (normal.Length == 0) normal = new Vector3D(0, 0, 1);
        normal.Normalize();
        var major = (Vector3D)item.Point(11);
        Vector3D minor = Vector3D.CrossProduct(normal, major) * item.Number(40, 1);
        double start = item.Number(41);
        double turn = FindTurn(start, item.Number(42, 2 * Math.PI));
        AddLine(FindEllipse(item.Point(10), major, minor, start, turn, matrix), style);
    }

    private VectorPath FindEllipse(Point3D center, Vector3D major, Vector3D minor, double start, double turn, Matrix3D matrix)
    {
        int pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) / (Math.PI / 8) - 1e-9));
        return FindCurve(angle => center + major * Math.Cos(angle) + minor * Math.Sin(angle), start, start + turn, pieces, matrix);
    }

    private void ReadSpline(DxfObject item, Style style, Matrix3D matrix)
    {
        List<Point3D> points = item.Points(10);
        List<Point3D> stops = item.Points(11); // Where it passes. They are enough when there is nothing else
        if (points.Count > 1) AddLine(FindSpline(item.Integer(71, 3), item.Numbers(40).ToArray(), points, item.Numbers(41).ToArray(), matrix), style);
        else if (stops.Count > 1) AddLine(FindCurveThrough(stops, matrix), style);
    }

    /// <summary>A NURBS, the curve of all the CAD programs.</summary>
    /// <param name="knots">Where, along the curve, the points that attract it change.</param>
    /// <param name="weights">How much each point attracts it. Without them all the points do it in the same way.</param>
    private VectorPath FindSpline(int degree, double[] knots, List<Point3D> points, double[] weights, Matrix3D matrix)
    {
        int count = points.Count;
        degree = Math.Clamp(degree, 1, count - 1);
        bool isGood = knots.Length == count + degree + 1 && knots.Zip(knots.Skip(1)).All(pair => pair.First <= pair.Second)
            && knots[degree] < knots[count];
        if (!isGood) knots = Enumerable.Range(0, count + degree + 1).Select(i => (double)Math.Clamp(i - degree, 0, count - degree)).ToArray();
        if (weights.Length != count || weights.Any(weight => weight <= 0)) weights = Enumerable.Repeat(1.0, count).ToArray();

        // Between the two points where it is, the curve is found by going part of the way from each one to the next
        Point3D At(double value)
        {
            int span = degree;
            while (span < count - 1 && value >= knots[span + 1]) span++;
            var near = new Point4D[degree + 1];
            for (int i = 0; i <= degree; i++)
            {
                Point3D point = points[span - degree + i];
                double weight = weights[span - degree + i];
                near[i] = new Point4D(point.X * weight, point.Y * weight, point.Z * weight, weight);
            }
            for (int round = 1; round <= degree; round++)
            {
                for (int i = degree; i >= round; i--)
                {
                    double first = knots[span - degree + i];
                    double range = knots[span + 1 + i - round] - first;
                    double part = range == 0 ? 0 : (value - first) / range;
                    near[i] = Blend(near[i - 1], near[i], part);
                }
            }
            Point4D found = near[degree];
            return new Point3D(found.X / found.W, found.Y / found.W, found.Z / found.W);
        }

        double[] spans = knots[degree..(count + 1)].Distinct().ToArray();
        return Join(spans.Zip(spans.Skip(1)).Select(span => FindCurve(At, span.First, span.Second, degree, matrix)));
    }

    private static Point4D Blend(Point4D start, Point4D end, double part) => new(
        start.X + (end.X - start.X) * part, start.Y + (end.Y - start.Y) * part,
        start.Z + (end.Z - start.Z) * part, start.W + (end.W - start.W) * part);

    /// <summary>A smooth curve that passes through some points: a cubic, straight at both ends.</summary>
    private VectorPath FindCurveThrough(List<Point3D> points, Matrix3D matrix)
    {
        int last = points.Count - 1;
        var places = new double[last + 1]; // Along the curve
        for (int i = 1; i <= last; i++) places[i] = places[i - 1] + Math.Max((points[i] - points[i - 1]).Length, 1e-9);

        // How much it bends at each point: the solution of a system where each point depends on the two beside it
        var bends = new Vector3D[last + 1];
        var factors = new double[last + 1];
        for (int i = 1; i < last; i++)
        {
            double before = places[i] - places[i - 1];
            double after = places[i + 1] - places[i];
            Vector3D change = 6 * ((points[i + 1] - points[i]) / after - (points[i] - points[i - 1]) / before);
            double divisor = 2 * (before + after) - before * factors[i - 1];
            factors[i] = after / divisor;
            bends[i] = (change - before * bends[i - 1]) / divisor;
        }
        for (int i = last - 1; i > 0; i--) bends[i] -= factors[i] * bends[i + 1];

        return Join(Enumerable.Range(1, last).Select(i =>
        {
            double range = places[i] - places[i - 1];
            Point3D At(double value)
            {
                double part = (value - places[i - 1]) / range;
                double rest = 1 - part;
                return points[i - 1] + (points[i] - points[i - 1]) * part
                    + ((rest * rest * rest - rest) * bends[i - 1] + (part * part * part - part) * bends[i]) * (range * range / 6);
            }
            return FindCurve(At, places[i - 1], places[i], 4, matrix);
        }));
    }

    #endregion

    #region Polylines

    /// <param name="Bulge">How much the side that starts here bends: 0 is straight, 1 is half a circle to the left.</param>
    private readonly record struct Corner(Point3D Point, double Bulge);

    private void ReadLightPolyline(DxfObject item, Style style, Matrix3D matrix)
    {
        var corners = new List<Corner>();
        double height = item.Number(38);
        foreach ((int code, string value) in item.Values)
        {
            double number = code is 10 or 20 or 42 ? DxfDocument.ReadNumber(value) : 0;
            if (code == 10) corners.Add(new Corner(new Point3D(number, 0, height), 0));
            else if (corners.Count == 0) continue;
            else if (code == 20) corners[^1] = corners[^1] with { Point = corners[^1].Point with { Y = number } };
            else if (code == 42) corners[^1] = corners[^1] with { Bulge = number };
        }
        int flags = item.Integer(70);
        AddSides(FindSides(corners, (flags & 1) != 0, matrix), style, isWhole: (flags & 128) != 0);
    }

    private void ReadPolyline(DxfObject item, Style style, Matrix3D matrix, Matrix3D space)
    {
        int flags = item.Integer(70);
        bool isClosed = (flags & 1) != 0;
        if ((flags & 64) != 0)
        {
            ReadFaces(item, style, space);
            return;
        }

        // When the corners have been smoothed, the original ones are still there and are not to be seen
        List<Corner> corners = item.Parts.Where(part => (part.Integer(70) & 16) == 0)
            .Select(part => new Corner(part.Point(10), part.Number(42))).ToList();
        if ((flags & 16) != 0)
        {
            bool isSmooth = (flags & 4) != 0;
            ReadNet(corners, item.Integer(isSmooth ? 73 : 71), item.Integer(isSmooth ? 74 : 72), isClosed, (flags & 32) != 0, style, space);
            return;
        }

        bool isInSpace = (flags & 8) != 0;
        if (isInSpace) corners = corners.ConvertAll(corner => corner with { Bulge = 0 });
        AddSides(FindSides(corners, isClosed, isInSpace ? space : matrix), style, isWhole: (flags & 128) != 0);
    }

    private List<VectorPath> FindSides(List<Corner> corners, bool isClosed, Matrix3D matrix)
    {
        var sides = new List<VectorPath>();
        for (int i = 0; i < (isClosed ? corners.Count : corners.Count - 1); i++)
        {
            Corner start = corners[i];
            Point3D end = corners[(i + 1) % corners.Count].Point;
            sides.Add(FindSide(start.Point, end, start.Bulge, matrix));
        }
        if (corners.Count == 1) sides.Add(MakeDot(Place(corners[0].Point, matrix)));
        return sides;
    }

    private VectorPath FindSide(Point3D start, Point3D end, double bulge, Matrix3D matrix)
    {
        double x = end.X - start.X;
        double y = end.Y - start.Y;
        double length = Math.Sqrt(x * x + y * y);
        if (Math.Abs(bulge) < 1e-9 || length == 0) return new VectorPath { Place(start, matrix), Place(end, matrix) };

        // The bulge is the tangent of a quarter of the angle that the side turns
        double shift = (1 - bulge * bulge) / (4 * bulge);
        var center = new Point3D((start.X + end.X) / 2 - y * shift, (start.Y + end.Y) / 2 + x * shift, start.Z);
        double radius = length * (1 + bulge * bulge) / (4 * Math.Abs(bulge));
        VectorPath arc = FindArc(center, radius, Math.Atan2(start.Y - center.Y, start.X - center.X), 4 * Math.Atan(bulge), matrix);
        arc[0] = Place(start, matrix);
        arc[^1] = Place(end, matrix);
        return arc;
    }

    /// <summary>A surface made of rows of points: its lines go along both directions.</summary>
    private void ReadNet(List<Corner> corners, int rows, int columns, bool isRound, bool isTube, Style style, Matrix3D matrix)
    {
        if (rows < 1 || columns < 1 || corners.Count < rows * columns) return;

        Point2D At(int row, int column) => Place(corners[row % rows * columns + column % columns].Point, matrix);
        for (int row = 0; row < rows; row++)
        {
            AddLine(new VectorPath(Enumerable.Range(0, isTube ? columns + 1 : columns).Select(column => At(row, column))), style);
        }
        for (int column = 0; column < columns; column++)
        {
            AddLine(new VectorPath(Enumerable.Range(0, isRound ? rows + 1 : rows).Select(row => At(row, column))), style);
        }
    }

    /// <summary>A solid made of faces. Each one says which of the points are its corners, and which sides are not to be seen.</summary>
    private void ReadFaces(DxfObject item, Style style, Matrix3D matrix)
    {
        List<Point2D> points = item.Parts.Where(part => (part.Integer(70) & 64) != 0)
            .Select(part => Place(part.Point(10), matrix)).ToList();
        var sides = new HashSet<(int, int)>(); // Two faces share a side
        foreach (DxfObject face in item.Parts.Where(part => (part.Integer(70) & 192) == 128))
        {
            int[] corners = Enumerable.Range(71, 4).Select(code => face.Integer(code)).Where(corner => corner != 0).ToArray();
            for (int i = 0; i < corners.Length; i++)
            {
                int from = Math.Abs(corners[i]);
                int to = Math.Abs(corners[(i + 1) % corners.Length]);
                bool isSeen = corners[i] > 0 && Math.Max(from, to) <= points.Count;
                if (isSeen && sides.Add((Math.Min(from, to), Math.Max(from, to)))) AddLine(new VectorPath { points[from - 1], points[to - 1] }, style);
            }
        }
    }

    private void ReadFace(DxfObject item, Style style, Matrix3D matrix)
    {
        Point2D[] corners = new[] { 10, 11, 12, 13 }.Where(item.Has).Select(code => Place(item.Point(code), matrix)).ToArray();
        int hidden = item.Integer(70);
        for (int i = 0; i < corners.Length; i++)
        {
            Point2D next = corners[(i + 1) % corners.Length];
            if ((hidden & 1 << i) == 0 && corners[i] != next) AddLine(new VectorPath { corners[i], next }, style);
        }
    }

    #endregion
}
