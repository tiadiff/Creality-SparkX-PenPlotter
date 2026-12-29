using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>
/// Draws the shapes as they are seen: what they cover is left out, and their inside is filled with parallel lines when asked.
/// Everything is in mm and already in its place on the sheet.
/// </summary>
public static class ShapePainter
{
    // Compared with the width of the tip
    private const double SolidDistance = 0.75;   // Between the lines that have to leave no paper
    private const double HatchingDistance = 2.5; // Between those of a hatching, for the darkest color
    private const double MaxDistance = 10;       // For the lightest ones
    private const double MaxLink = 10;           // From a line to the next one, with the pen down

    private const double SolidDarkness = 0.9; // From this on, a color is as dark as the pen

    /// <summary>What is seen of the lines, and the ones that fill the shapes.</summary>
    /// <param name="shapes">In the order they are painted, as the lines.</param>
    /// <param name="tip">How wide a line is on paper.</param>
    /// <param name="origin">Where the filling lines are counted from: they move together with the drawing.</param>
    public static List<VectorPath> Paint(
        IReadOnlyList<VectorPath> lines, IReadOnlyList<Shape> shapes, FillStyle style, double tip, Point2D origin)
    {
        var map = new ShapeMap(lines, shapes);
        var painted = new List<VectorPath>();
        int next = 0; // The first shape painted after the line
        for (int i = 0; i < lines.Count; i++)
        {
            while (next < shapes.Count && shapes[next].First <= i) next++;
            int above = next;
            if (above == shapes.Count) painted.Add(lines[i]);
            else painted.AddRange(FindVisible(lines[i], pt => IsCovered(pt, map, shapes, above), map.PixelSize, tip));
        }
        if (style == FillStyle.None) return painted;

        foreach (var group in shapes.Where(shape => shape.Color != null).GroupBy(shape => (shape.Color, shape.Darkness)))
        {
            bool isSolid = style == FillStyle.Solid && group.Key.Darkness >= SolidDarkness;
            double closest = style == FillStyle.Solid ? 1 : HatchingDistance;
            double distance = isSolid ? SolidDistance : Math.Min(closest / group.Key.Darkness, MaxDistance);

            bool[] isInGroup = shapes.Select(shape => (shape.Color, shape.Darkness) == group.Key).ToArray();
            var bounds = new PlotDrawing(group.SelectMany(shape => shape.FindOutlines(lines)).ToList());
            var area = new Area(bounds, pt => map.FindAt(pt) is >= 0 and int shape && isInGroup[shape], map.PixelSize);
            List<List<VectorPath>> rows = Fill(area, distance * tip, isSolid, tip, origin);
            IEnumerable<VectorPath> filling = isSolid ? Join(rows, area, MaxLink * tip) : rows.SelectMany(row => row);
            painted.AddRange(filling.Select(line => new VectorPath(line) { Color = group.Key.Color!.Value }));
        }
        return painted;
    }

    private static Point2D Round(Point2D pt) => new(Math.Round(pt.X, 2), Math.Round(pt.Y, 2));

    #region Covered lines

    /// <param name="above">The first of the shapes painted after the line that goes through the point.</param>
    private static bool IsCovered(Point2D pt, ShapeMap map, IReadOnlyList<Shape> shapes, int above)
    {
        // On the border of a shape there is already its outline. That of a white one may not be drawn: the line has to stay
        (int first, int last) = map.FindAround(pt);
        return first >= above || (last >= above && shapes[last].Color != null);
    }

    /// <summary>The parts of a line that are not covered. The covered ones shorter than the tip would not be noticed.</summary>
    private static IEnumerable<VectorPath> FindVisible(VectorPath line, Predicate<Point2D> isCovered, double precision, double tip)
    {
        var distances = new double[line.Count]; // From the start of the line to each of its points
        for (int i = 1; i < line.Count; i++) distances[i] = distances[i - 1] + line[i - 1].DistanceTo(line[i]);

        Point2D PointAt(double distance)
        {
            int index = Array.BinarySearch(distances, distance);
            if (index < 0) index = Math.Min(~index, line.Count - 1);
            if (distances[index] <= distance) return line[index];
            return line[index - 1].Towards(line[index], (distance - distances[index - 1]) / (distances[index] - distances[index - 1]));
        }

        int steps = Math.Max(1, (int)Math.Ceiling(distances[^1] / precision));
        double step = distances[^1] / steps;
        bool[] isVisible = Enumerable.Range(0, steps + 1).Select(i => !isCovered(PointAt(i * step))).ToArray();
        if (!isVisible.Contains(false)) return new[] { line };

        return ImageShader.FindStretches(isVisible.Length, i => isVisible[i], maxGap: tip / step, minLength: tip / 2 / step)
            .Select(stretch =>
            {
                double start = stretch.First * step;
                double end = stretch.Last * step;
                IEnumerable<Point2D> between = line.Where((_, i) => distances[i] > start && distances[i] < end);
                return new VectorPath(between.Prepend(Round(PointAt(start))).Append(Round(PointAt(end)))) { Color = line.Color };
            });
    }

    #endregion

    #region Filling

    /// <summary>The points where some shapes are seen.</summary>
    private sealed record Area(PlotDrawing Bounds, Predicate<Point2D> Contains, double Precision);

    /// <summary>Parallel lines at 45°, as long as the area allows. The ink goes as far as its border and no further.</summary>
    private static List<List<VectorPath>> Fill(Area area, double distance, bool isSolid, double tip, Point2D origin)
    {
        // At the ends the pen leaves half a circle. Solid ink has to reach the outline, whatever its angle is
        double gap = tip * (isSolid ? 0.4 : 0.5);
        double minLength = tip * (isSolid ? 0.3 : 1);

        // Seen from the origin. A point is found with its distances along the lines and across them
        double left = area.Bounds.MinX - origin.X;
        double right = area.Bounds.MaxX - origin.X;
        double front = area.Bounds.MinY - origin.Y;
        double back = area.Bounds.MaxY - origin.Y;
        double diagonal = Math.Sqrt(2);

        var rows = new List<List<VectorPath>>();
        int first = (int)Math.Ceiling((front - right) / diagonal / distance - 0.5);
        int last = (int)Math.Floor((back - left) / diagonal / distance - 0.5);
        for (int row = first; row <= last; row++)
        {
            double across = (row + 0.5) * distance;
            double start = Math.Max(left * diagonal + across, front * diagonal - across);
            double end = Math.Min(right * diagonal + across, back * diagonal - across);
            Point2D PointAt(double along) => new(origin.X + (along - across) / diagonal, origin.Y + (along + across) / diagonal);

            IEnumerable<(int First, int Last)> stretches = ImageShader.FindStretches(
                (int)((end - start) / area.Precision) + 1,
                i => area.Contains(PointAt(start + i * area.Precision)),
                maxGap: 1,
                minLength: (2 * gap + minLength) / area.Precision);
            rows.Add(stretches.Select(stretch => new VectorPath
            {
                Round(PointAt(start + stretch.First * area.Precision + gap)),
                Round(PointAt(start + stretch.Last * area.Precision - gap))
            }).ToList());
        }
        return rows;
    }

    /// <summary>From the end of a line the pen goes on with the one beside it, without leaving the area.</summary>
    private static List<VectorPath> Join(List<List<VectorPath>> rows, Area area, double maxLink)
    {
        var strokes = new List<VectorPath>();
        var open = new List<VectorPath>(); // Those that end on the row before
        foreach (List<VectorPath> row in rows)
        {
            var reached = new List<VectorPath>();
            foreach (VectorPath line in row)
            {
                VectorPath? stroke = FindNearest(open, line);
                if (stroke != null && stroke[^1].DistanceTo(line[0]) <= maxLink && IsInside(stroke[^1], line[0], area))
                {
                    open.Remove(stroke);
                    stroke.AddRange(line);
                }
                else
                {
                    stroke = line;
                    strokes.Add(stroke);
                }
                reached.Add(stroke);
            }
            open = reached;
        }
        return strokes;
    }

    /// <summary>The stroke that ends nearest to a line. Both are turned so that one goes on from the end of the other.</summary>
    private static VectorPath? FindNearest(List<VectorPath> strokes, VectorPath line)
    {
        double DistanceTo(Point2D pt) => Math.Min(pt.DistanceTo(line[0]), pt.DistanceTo(line[1]));

        // A stroke with only a line can still go the other way
        double DistanceFrom(VectorPath stroke) =>
            stroke.Count > 2 ? DistanceTo(stroke[^1]) : Math.Min(DistanceTo(stroke[0]), DistanceTo(stroke[1]));

        VectorPath? nearest = strokes.MinBy(DistanceFrom);
        if (nearest == null) return null;

        if (nearest.Count == 2 && DistanceTo(nearest[0]) < DistanceTo(nearest[1])) nearest.Reverse();
        if (nearest[^1].DistanceTo(line[1]) < nearest[^1].DistanceTo(line[0])) line.Reverse();
        return nearest;
    }

    private static bool IsInside(Point2D start, Point2D end, Area area)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(start.DistanceTo(end) / area.Precision));
        return Enumerable.Range(0, steps + 1).All(i => area.Contains(start.Towards(end, (double)i / steps)));
    }

    #endregion
}
