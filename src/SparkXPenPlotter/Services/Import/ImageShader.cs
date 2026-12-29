using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>
/// Draws the shades of an image with a pen, which has only one color: where the image is darker there are more lines, or
/// higher waves.
/// </summary>
public static class ImageShader
{
    // How dark a point is goes from 0 to 1
    private const double White = 0.06; // Up to this the paper is left as it is
    private const double Dark = 0.62;  // From this on, other lines cross the first ones
    private const double Black = 0.98; // All the lines are there

    private const double MinContrast = 60;       // Levels of gray, of 255, between white and black
    private const double Clarity = 0.7;          // How much things stand out from what is around them
    private const double GoldenRatio = 0.618034;
    private const double Precision = 0.1;        // mm: where a line starts and where it ends

    /// <summary>The image as large as it can be in the space given. Everything is in mm. A white image has no strokes.</summary>
    public static List<VectorPath> Shade(GrayImage image, DrawingOptions options, double width, double height)
    {
        if (ReadShades(image, width, height) is not Shades shades) return new List<VectorPath>();

        // With all the detail there is still some paper between a line and the next one, or the sheet would only get soaked
        double tip = options.TipWidth;
        double distance = (tip + 0.25) * Math.Pow(5, (options.Threshold - 20) / 120.0);
        if (options.Style == ImageStyle.Waves)
        {
            double rowHeight = 1.8 * distance;
            return Wave(Refine(shades, rowHeight), rowHeight, tip).ToList();
        }

        shades = Refine(shades, distance);
        return Hatch(shades, distance, tip, White, Dark, isMirrored: false)
            .Concat(Hatch(shades, distance, tip, Dark, Black, isMirrored: true))
            .ToList();
    }

    #region Lines

    /// <summary>
    /// Parallel lines at 45°. Each is drawn where the image is darker than a value of its own: there are no steps between a
    /// shade and the next one. With the golden ratio, neighbouring lines never have similar values.
    /// </summary>
    private static IEnumerable<VectorPath> Hatch(
        Shades shades, double distance, double tip, double lightest, double darkest, bool isMirrored)
    {
        double step = distance * Math.Sqrt(2);
        double samplesPerMm = 1 / (Precision * Math.Sqrt(2));
        for (int line = 0; (line + 0.5) * step < shades.Width + shades.Height; line++)
        {
            double sum = (line + 0.5) * step; // Of x and y: it is the same all along the line
            double threshold = lightest + (darkest - lightest) * (line * GoldenRatio % 1);
            double first = Math.Max(0, sum - shades.Height);
            double last = Math.Min(shades.Width, sum);

            Point2D PointAt(int index)
            {
                double x = first + index * Precision;
                return new Point2D(isMirrored ? shades.Width - x : x, sum - x);
            }

            IEnumerable<(int First, int Last)> stretches = FindStretches(
                (int)((last - first) / Precision) + 1,
                index => shades.At(PointAt(index)) > threshold,
                maxGap: 1.5 * tip * samplesPerMm,
                minLength: 2 * tip * samplesPerMm);
            foreach ((int start, int end) in stretches) yield return new VectorPath { PointAt(start), PointAt(end) };
        }
    }

    /// <summary>Horizontal lines that swing more where the image is darker: few long strokes, so they take less time.</summary>
    private static IEnumerable<VectorPath> Wave(Shades shades, double rowHeight, double tip)
    {
        int rows = Math.Max(1, (int)(shades.Height / rowHeight));
        double highest = Math.Max(0, shades.Height / rows - tip / 2) / 2;

        // A wave is at least as long as two lines side by side. Of the short ones the tops are enough, because the tip is too
        // thick to show the curve. The points of half a wave are an odd number: one is always at the top
        double length = Math.Max(2 * tip, 0.6 * rowHeight);
        int points = 2 * (int)(length / (4 * tip)) + 1;
        double step = length / 2 / points;

        for (int row = 0; row < rows; row++)
        {
            double middle = (row + 0.5) * shades.Height / rows;
            double DarknessAt(int index) => shades.At(new Point2D(index * step, middle));
            Point2D PointAt(int index) =>
                new(index * step, middle + highest * DarknessAt(index) * Math.Sin((index + 0.5) / points * Math.PI));

            IEnumerable<(int First, int Last)> stretches = FindStretches(
                (int)(shades.Width / step) + 1,
                index => DarknessAt(index) > White,
                maxGap: rowHeight / step,
                minLength: rowHeight / step);
            foreach ((int start, int end) in stretches)
            {
                yield return new VectorPath(Enumerable.Range(start, end - start + 1).Select(PointAt));
            }
        }
    }

    /// <summary>
    /// The parts of a line where the pen is down. The short gaps are drawn and the short parts are not: the pen would go up
    /// and down only for a dot.
    /// </summary>
    internal static IEnumerable<(int First, int Last)> FindStretches(int count, Func<int, bool> isDark, double maxGap, double minLength)
    {
        int first = -1;
        int last = -1;
        for (int index = 0; index < count; index++)
        {
            if (!isDark(index)) continue;

            if (first < 0) first = index;
            else if (index - last > maxGap)
            {
                if (last - first >= minLength) yield return (first, last);
                first = index;
            }
            last = index;
        }
        if (first >= 0 && last - first >= minLength) yield return (first, last);
    }

    #endregion

    #region Shades

    /// <summary>How dark the image is, pixel by pixel.</summary>
    private sealed record Shades(float[] Values, int Columns, int Rows, double PixelSize)
    {
        public double Width => Columns * PixelSize;
        public double Height => Rows * PixelSize;

        public double At(Point2D pt)
        {
            int column = Math.Clamp((int)(pt.X / PixelSize), 0, Columns - 1);
            int row = Math.Clamp((int)(pt.Y / PixelSize), 0, Rows - 1);
            return Values[row * Columns + column];
        }
    }

    /// <summary>Without the white around the drawing. Null when there is nothing else.</summary>
    private static Shades? ReadShades(GrayImage image, double width, double height)
    {
        (double black, double white) = FindContrast(image.Pixels);
        float[] darkness = Array.ConvertAll(image.Pixels, pixel => (float)Math.Clamp((white - pixel) / (white - black), 0, 1));

        int left = image.Width;
        int right = -1;
        int top = image.Height;
        int bottom = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (darkness[y * image.Width + x] <= White) continue;

                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        if (bottom < 0) return null;

        int columns = right - left + 1;
        int rows = bottom - top + 1;
        var values = new float[columns * rows];
        for (int y = 0; y < rows; y++) Array.Copy(darkness, (top + y) * image.Width + left, values, y * columns, columns);
        return new Shades(values, columns, rows, Math.Min(width / columns, height / rows));
    }

    /// <summary>The levels of gray to draw as black and as white: few images use the whole scale.</summary>
    private static (double Black, double White) FindContrast(byte[] pixels)
    {
        var count = new int[256];
        foreach (byte pixel in pixels) count[pixel]++;

        int FindLevel(double share)
        {
            double left = pixels.Length * share;
            int level = 0;
            while (left >= count[level]) left -= count[level++];
            return level;
        }

        // The very first and last levels often belong to a few pixels, much different from all the others
        double black = FindLevel(0.02);
        double white = FindLevel(0.98);

        // Shades almost equal stay so, or the noise of a plain image would become a drawing. The scale is widened where there
        // is room: a white sheet stays white and a black one black
        double missing = MinContrast - (white - black);
        if (missing > 0)
        {
            double share = black / (black + 255 - white);
            black -= missing * share;
            white += missing * (1 - share);
        }
        return (black, white);
    }

    /// <summary>
    /// Removes what is too small for lines at this distance and makes the rest stand out from what is around it: with so few
    /// shades, a face would blend with its background.
    /// </summary>
    private static Shades Refine(Shades shades, double distance)
    {
        float[] smooth = Blur(shades.Values, shades, distance / 4);
        float[] around = Blur(smooth, shades, distance * 5);
        for (int i = 0; i < smooth.Length; i++)
        {
            smooth[i] = (float)Math.Clamp(smooth[i] + Clarity * (smooth[i] - around[i]), 0, 1);
        }
        return shades with { Values = smooth };
    }

    /// <summary>Each value becomes the average of those around it. Done twice, or squares would appear.</summary>
    private static float[] Blur(float[] values, Shades shades, double distance)
    {
        int radius = (int)Math.Round(Math.Min(distance / shades.PixelSize, Math.Max(shades.Columns, shades.Rows)));
        if (radius == 0) return (float[])values.Clone();

        for (int pass = 0; pass < 2; pass++)
        {
            values = Average(values, shades.Rows, shades.Columns, lineStep: shades.Columns, step: 1, radius);
            values = Average(values, shades.Columns, shades.Rows, lineStep: 1, step: shades.Columns, radius);
        }
        return values;
    }

    /// <summary>The average along the lines, which are rows or columns. Beyond the ends the values are those of the ends.</summary>
    private static float[] Average(float[] values, int lines, int length, int lineStep, int step, int radius)
    {
        var averages = new float[values.Length];
        Parallel.For(0, lines, line =>
        {
            int first = line * lineStep;
            float ValueAt(int index) => values[first + Math.Clamp(index, 0, length - 1) * step];

            double sum = 0;
            for (int index = -radius; index <= radius; index++) sum += ValueAt(index);
            for (int index = 0; index < length; index++)
            {
                averages[first + index * step] = (float)(sum / (2 * radius + 1));
                sum += ValueAt(index + radius + 1) - ValueAt(index - radius);
            }
        });
        return averages;
    }

    #endregion
}
