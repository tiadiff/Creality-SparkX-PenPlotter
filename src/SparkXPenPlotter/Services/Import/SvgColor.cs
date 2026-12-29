using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace SparkXPenPlotter.Services;

/// <summary>Reads the colors as they are written in an SVG. They are numbers like 0xff0000: red, green and blue.</summary>
public static class SvgColor
{
    public const int Black = 0;

    private static readonly Regex FunctionRegex = new(@"^(rgb|hsl)a?\s*\((.*)\)$");
    private static readonly Regex ValueRegex = new(@"([-+]?(?:\d+\.?\d*|\.\d+)(?:e[-+]?\d+)?)(%?)");

    // Windows has the same names as the web
    private static readonly Dictionary<string, int> Names = typeof(Colors).GetProperties().ToDictionary(
        property => property.Name.ToLowerInvariant(),
        property => property.GetValue(null) is Color color ? Join(color.R, color.G, color.B) : Black);

    /// <summary>Returns null when it paints nothing. What has no color of its own, like a gradient, is black.</summary>
    public static int? Read(string text)
    {
        text = text.Trim().ToLowerInvariant();
        if (text is "none" or "transparent") return null;
        if (text.StartsWith('#')) return ReadDigits(text[1..]);

        Match function = FunctionRegex.Match(text);
        return function.Success
            ? ReadFunction(function.Groups[1].Value, function.Groups[2].Value)
            : Names.GetValueOrDefault(text.Replace("grey", "gray"), Black);
    }

    private static int? ReadDigits(string digits)
    {
        if (digits.Length is 3 or 4) digits = string.Concat(digits.Select(digit => $"{digit}{digit}"));
        if (digits.Length == 8 && digits.EndsWith("00")) return null; // The last two are the opacity

        bool isColor = int.TryParse(
            digits[..Math.Min(6, digits.Length)], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int color);
        return isColor && digits.Length is 6 or 8 ? color : Black;
    }

    private static int? ReadFunction(string name, string arguments)
    {
        MatchCollection values = ValueRegex.Matches(arguments);
        double Number(int index) => double.Parse(values[index].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (values.Count < 3) return Black;
        if (values.Count > 3 && Number(3) <= 0) return null;

        if (name == "rgb")
        {
            double Channel(int index) => values[index].Groups[2].Value == "%" ? Number(index) * 255 / 100 : Number(index);
            return Join(Channel(0), Channel(1), Channel(2));
        }

        double hue = Number(0) / 30;
        double lightness = Math.Clamp(Number(2) / 100, 0, 1);
        double range = Math.Clamp(Number(1) / 100, 0, 1) * Math.Min(lightness, 1 - lightness);
        double ChannelAt(int start)
        {
            double position = ((start + hue) % 12 + 12) % 12;
            return 255 * (lightness - range * Math.Clamp(Math.Min(position - 3, 9 - position), -1, 1));
        }
        return Join(ChannelAt(0), ChannelAt(8), ChannelAt(4));
    }

    public static int Join(double red, double green, double blue)
    {
        static int Round(double channel) => (int)Math.Round(Math.Clamp(channel, 0, 255));
        return Round(red) << 16 | Round(green) << 8 | Round(blue);
    }
}
