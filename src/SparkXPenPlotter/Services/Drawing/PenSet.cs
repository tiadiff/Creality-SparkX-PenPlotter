using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>The pens needed to draw some lines and shapes with their colors. Similar colors are drawn with the same pen.</summary>
public sealed class PenSet
{
    private const double SamePenDistance = 60; // Between two colors, as points of a cube with a side of 255
    private const string White = "bianco";

    private readonly Dictionary<int, int> _pens = new(); // For each color, the one of its pen

    /// <summary>From the lightest: a light pen would get dirty on a dark ink.</summary>
    public IReadOnlyList<PenColor> Colors { get; }

    /// <param name="shapes">A white one does not need a pen: the sheet is already white.</param>
    public PenSet(IReadOnlyList<VectorPath> lines, IReadOnlyList<Shape>? shapes = null)
    {
        // Among similar colors, the most used is the one of the pen. The lines come first: they are always drawn
        IEnumerable<int> colors = SortByUse(lines.Select(line => (line.Color, line.TotalLength)));
        if (shapes != null)
        {
            IEnumerable<int> fills = SortByUse(shapes
                .Where(shape => shape.Color != null)
                .Select(shape => (shape.Color!.Value, shape.FindOutlines(lines).Sum(line => line.TotalLength))));
            colors = colors.Concat(fills.Where(color => !IsWhite(color))).Distinct();
        }

        var pens = new List<int>();
        foreach (int color in colors)
        {
            int nearest = pens.DefaultIfEmpty(color).MinBy(pen => GetDistance(pen, color));
            _pens[color] = GetDistance(nearest, color) <= SamePenDistance ? nearest : color;
            if (_pens[color] == color) pens.Add(color);
        }
        Colors = Describe(pens.OrderByDescending(GetLightness).ToList());
    }

    /// <summary>The pen for a color of the drawing. Null for a white that is only inside the shapes.</summary>
    public PenColor? FindPen(int color) =>
        _pens.TryGetValue(color, out int found) ? Colors.First(pen => pen.Rgb == found) : null;

    public static bool IsWhite(int color) => FindName(color) == White;

    /// <summary>From 0 for white to 1 for black.</summary>
    public static double GetDarkness(int color) => 1 - GetLightness(color) / 255;

    private static IEnumerable<int> SortByUse(IEnumerable<(int Color, double Length)> uses) => uses
        .GroupBy(use => use.Color)
        .OrderByDescending(group => group.Sum(use => use.Length))
        .Select(group => group.Key);

    private static (int Red, int Green, int Blue) Divide(int color) => (color >> 16 & 255, color >> 8 & 255, color & 255);

    private static double GetDistance(int a, int b)
    {
        (int redA, int greenA, int blueA) = Divide(a);
        (int redB, int greenB, int blueB) = Divide(b);
        return Math.Sqrt(Math.Pow(redA - redB, 2) + Math.Pow(greenA - greenB, 2) + Math.Pow(blueA - blueB, 2));
    }

    private static double GetLightness(int color)
    {
        (int red, int green, int blue) = Divide(color);
        return 0.2126 * red + 0.7152 * green + 0.0722 * blue; // As the eye sees them
    }

    #region Names

    /// <param name="pens">From the lightest.</param>
    private static List<PenColor> Describe(List<int> pens)
    {
        List<string> names = pens.ConvertAll(FindName);
        return pens.Select((pen, i) =>
        {
            string name = names[i];
            int count = names.Count(other => other == name);
            int rank = names.Take(i).Count(other => other == name);
            string shade = count == 1 ? "" : count == 2 ? (rank == 0 ? " chiaro" : " scuro") : $" {rank + 1}";
            return new PenColor(pen, name + shade, IsWhite: name == White);
        }).ToList();
    }

    /// <summary>The name used for a pen, written for the user.</summary>
    private static string FindName(int color)
    {
        (int red, int green, int blue) = Divide(color);
        int max = Math.Max(red, Math.Max(green, blue));
        int min = Math.Min(red, Math.Min(green, blue));
        double lightness = (max + min) / 510.0;
        double range = max - min;
        if (range < 32) return lightness > 0.88 ? White : lightness < 0.17 ? "nero" : "grigio";

        double hue =
            max == red ? 60 * (green - blue) / range + (green < blue ? 360 : 0) :
            max == green ? 60 * (blue - red) / range + 120 :
            60 * (red - green) / range + 240;
        return hue switch
        {
            < 15 or >= 345 => lightness > 0.72 ? "rosa" : "rosso",
            < 45 => max < 190 ? "marrone" : "arancione",
            < 70 => max < 150 ? "verde" : "giallo",
            < 165 => "verde",
            < 205 => max >= 150 ? "azzurro" : hue < 185 ? "verde" : "blu",
            < 255 => lightness > 0.6 ? "azzurro" : "blu",
            < 290 => "viola",
            _ => max < 170 ? "viola" : lightness > 0.72 ? "rosa" : "fucsia"
        };
    }

    #endregion
}
