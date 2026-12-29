using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>Shades of gray of an image, row by row: 0 = black, 255 = white.</summary>
public record GrayImage(byte[] Pixels, int Width, int Height);

public static class ImageVectorizer
{
    private const int MaxImageSize = 1400; // px on the longest side: smooth vectors, less camera noise

    /// <summary>Loads an image and reduces it if too large. What is transparent becomes white, like the paper.</summary>
    public static GrayImage LoadGrayscale(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        BitmapSource bitmap = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        if (FindOrientation(frame) is Transform turn) bitmap = new TransformedBitmap(bitmap, turn);

        double scale = (double)MaxImageSize / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        if (scale < 1) bitmap = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));

        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        var colors = new byte[width * height * 4];
        bitmap.CopyPixels(colors, width * 4, 0);

        var pixels = new byte[width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            // Pbgra32 colors are already multiplied by the opacity: only the white behind them is missing
            int c = i * 4;
            double luminance = 0.114 * colors[c] + 0.587 * colors[c + 1] + 0.299 * colors[c + 2];
            pixels[i] = (byte)Math.Min(255, luminance + 255 - colors[c + 3]);
        }
        return new GrayImage(pixels, width, height);
    }

    /// <summary>The phones save the photos as the sensor sees them, and write how to turn them. Null when they are already right.</summary>
    private static Transform? FindOrientation(BitmapFrame frame)
    {
        object? orientation = null;
        try
        {
            orientation = (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation");
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or IOException or COMException)
        {
            // Not all the formats have it
        }
        if (orientation is not ushort number) return null;

        // First the mirror, then the turn. Four of them are only written by the programs that turn an image without saving it again
        double angle = number switch
        {
            3 or 4 => 180,
            5 or 8 => 270,
            6 or 7 => 90,
            _ => 0
        };
        bool isMirrored = number is 2 or 4 or 5 or 7;
        if (angle == 0 && !isMirrored) return null;

        Matrix matrix = Matrix.Identity;
        if (isMirrored) matrix.Scale(-1, 1);
        matrix.Rotate(angle);
        return new MatrixTransform(matrix);
    }

    /// <summary>Follows the outlines of an image. Each outline is one stroke, drawn once.</summary>
    public static List<VectorPath> VectorizeImage(GrayImage image, int threshold, bool markerMode)
    {
        bool[] edges = FindEdges(image, threshold);
        ThinToOnePixel(edges, image.Width);

        double epsilon = markerMode ? 1.8 : 1.0;
        return TraceLines(edges, image.Width).ConvertAll(line => RamerDouglasPeucker(line, epsilon));
    }

    /// <summary>Marks the pixels where the brightness changes most. Those along the border are never marked.</summary>
    private static bool[] FindEdges(GrayImage image, int threshold)
    {
        int width = image.Width;
        int height = image.Height;
        byte[] pixels = image.Pixels;

        // 1. Gaussian blur (3x3) to smooth out camera noise. The border keeps its own color,
        //    otherwise the image would look framed
        var blurred = (byte[])pixels.Clone();
        for (int y = 1; y < height - 1; y++)
        {
            for (int i = y * width + 1; i < (y + 1) * width - 1; i++)
            {
                int sum =
                    pixels[i - width - 1] + 2 * pixels[i - width] + pixels[i - width + 1] +
                    2 * pixels[i - 1]     + 4 * pixels[i]         + 2 * pixels[i + 1] +
                    pixels[i + width - 1] + 2 * pixels[i + width] + pixels[i + width + 1];
                blurred[i] = (byte)(sum / 16);
            }
        }

        // 2. Sobel edge detection
        var strength = new int[pixels.Length]; // Squared
        var across = new int[pixels.Length];   // Step to the next pixel in the direction that crosses the edge
        for (int y = 1; y < height - 1; y++)
        {
            for (int i = y * width + 1; i < (y + 1) * width - 1; i++)
            {
                int gx =
                    -blurred[i - width - 1] + blurred[i - width + 1] +
                    -2 * blurred[i - 1]     + 2 * blurred[i + 1] +
                    -blurred[i + width - 1] + blurred[i + width + 1];
                int gy =
                    -blurred[i - width - 1] - 2 * blurred[i - width] - blurred[i - width + 1] +
                    blurred[i + width - 1]  + 2 * blurred[i + width] + blurred[i + width + 1];

                strength[i] = gx * gx + gy * gy;
                across[i] =
                    Math.Abs(gx) > 2.4 * Math.Abs(gy) ? 1 :
                    Math.Abs(gy) > 2.4 * Math.Abs(gx) ? width :
                    gx > 0 == gy > 0 ? width + 1 : width - 1;
            }
        }

        // 3. An edge is several pixels wide: keep only its strongest part
        var edges = new bool[pixels.Length];
        for (int i = 0; i < edges.Length; i++)
        {
            edges[i] = strength[i] > threshold * threshold &&
                strength[i] >= strength[i - across[i]] &&
                strength[i] >= strength[i + across[i]];
        }
        return edges;
    }

    /// <summary>Reduces every line to a width of one pixel without breaking it (Guo-Hall thinning).</summary>
    private static void ThinToOnePixel(bool[] mask, int width)
    {
        static int Count(bool a, bool b, bool c, bool d) => (a ? 1 : 0) + (b ? 1 : 0) + (c ? 1 : 0) + (d ? 1 : 0);

        List<int> line = Enumerable.Range(0, mask.Length).Where(i => mask[i]).ToList();
        var removed = new List<int>();
        bool isUpperSide = false;
        int unchangedPasses = 0;

        // Pixels are taken from the two opposite sides in turn, until neither has any to remove
        while (unchangedPasses < 2)
        {
            foreach (int i in line)
            {
                bool n = mask[i - width], ne = mask[i - width + 1], e = mask[i + 1], se = mask[i + width + 1];
                bool s = mask[i + width], sw = mask[i + width - 1], w = mask[i - 1], nw = mask[i - width - 1];

                int branches = Count(!n && (ne || e), !e && (se || s), !s && (sw || w), !w && (nw || n));
                int neighbours = Math.Min(Count(nw || n, ne || e, se || s, sw || w), Count(n || ne, e || se, s || sw, w || nw));
                bool isInside = isUpperSide ? (n || ne || !se) && e : (s || sw || !nw) && w;

                if (branches == 1 && neighbours is 2 or 3 && !isInside) removed.Add(i);
            }

            unchangedPasses = removed.Count == 0 ? unchangedPasses + 1 : 0;
            foreach (int i in removed) mask[i] = false;
            line.RemoveAll(i => !mask[i]);
            removed.Clear();
            isUpperSide = !isUpperSide;
        }
    }

    /// <summary>Follows lines one pixel wide from end to end.</summary>
    private static List<List<Point2D>> TraceLines(bool[] mask, int width)
    {
        int[] around = { 1, width + 1, width, width - 1, -1, -width - 1, -width, -width + 1 };
        var visited = new bool[mask.Length];
        var lines = new List<List<Point2D>>();

        Point2D PointAt(int index) => new(index % width, index / width);

        // Neighbour that best continues the direction of the last pixels, or -1
        int FindNext(List<int> line, bool isVisited)
        {
            int current = line[^1];
            Point2D here = PointAt(current);
            Point2D before = PointAt(line[Math.Max(0, line.Count - 6)]);
            int best = -1;
            double bestScore = double.MinValue;

            foreach (int step in around)
            {
                int next = current + step;
                if (!mask[next] || visited[next] != isVisited || line.IndexOf(next, Math.Max(0, line.Count - 3)) >= 0) continue;

                Point2D there = PointAt(next);
                double score = ((there.X - here.X) * (here.X - before.X) + (there.Y - here.Y) * (here.Y - before.Y))
                    / here.DistanceTo(there);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = next;
                }
            }
            return best;
        }

        void Extend(List<int> line)
        {
            int next;
            while ((next = FindNext(line, isVisited: false)) >= 0)
            {
                visited[next] = true;
                line.Add(next);
            }

            // Close the loop, or reach the line where this one ends, so that no gap is left
            next = FindNext(line, isVisited: true);
            if (next >= 0) line.Add(next);
        }

        for (int start = 0; start < mask.Length; start++)
        {
            if (!mask[start] || visited[start]) continue;

            visited[start] = true;
            var line = new List<int> { start };
            Extend(line);
            if (line[^1] != start)
            {
                // The first pixel found can be anywhere along the line: follow the other half as well
                line.Reverse();
                Extend(line);
            }
            if (line.Count > 4) lines.Add(line.ConvertAll(PointAt));
        }
        return lines;
    }

    /// <summary>Removes the points that are closer than epsilon to the line that remains.</summary>
    public static VectorPath RamerDouglasPeucker(List<Point2D> points, double epsilon)
    {
        if (points.Count < 3) return new VectorPath(points);

        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var ranges = new Stack<(int First, int Last)>();
        ranges.Push((0, points.Count - 1));

        while (ranges.Count > 0)
        {
            var (first, last) = ranges.Pop();
            double maxDist = epsilon;
            int maxIndex = -1;
            for (int i = first + 1; i < last; i++)
            {
                double dist = DistanceToSegment(points[i], points[first], points[last]);
                if (dist > maxDist)
                {
                    maxDist = dist;
                    maxIndex = i;
                }
            }

            if (maxIndex < 0) continue;
            keep[maxIndex] = true;
            ranges.Push((first, maxIndex));
            ranges.Push((maxIndex, last));
        }
        return new VectorPath(points.Where((_, i) => keep[i]));
    }

    private static double DistanceToSegment(Point2D pt, Point2D start, Point2D end)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double lengthSquared = dx * dx + dy * dy;
        if (lengthSquared == 0) return pt.DistanceTo(start);

        double t = Math.Clamp(((pt.X - start.X) * dx + (pt.Y - start.Y) * dy) / lengthSquared, 0, 1);
        return pt.DistanceTo(new Point2D(start.X + t * dx, start.Y + t * dy));
    }
}
