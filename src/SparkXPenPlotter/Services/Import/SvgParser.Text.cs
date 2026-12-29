using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

// The texts, written with the fonts of Windows: the pen goes around their letters
public sealed partial class SvgParser
{
    private const double FontSize = 100; // The letters are drawn at this size and then scaled, so that all are equally precise
    private const string DefaultFont = "Arial";

    // The names that the browsers replace too
    private static readonly Dictionary<string, string> KnownFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sans-serif"] = "Arial", ["serif"] = "Times New Roman", ["monospace"] = "Consolas", ["cursive"] = "Comic Sans MS",
        ["fantasy"] = "Impact", ["system-ui"] = "Segoe UI", ["Helvetica"] = "Arial", ["Times"] = "Times New Roman",
        ["Courier"] = "Courier New"
    };

    // In the font property: style and weight, size, names
    private static readonly Regex FontRegex = new(
        @"^((?:[\w-]+\s+)*?)([\d.]+(?:[a-z]+|%)|(?:xx?-)?(?:small|large)|medium|smaller|larger)(?:\s*/\s*\S+)?\s+(.+)$", RegexOptions.IgnoreCase);

    // Names like Arial-BoldMT and TimesNewRomanPSMT, written by Illustrator
    private static readonly Regex PostScriptRegex = new(@"^(\w+?)(?:PS)?(?:-(\w+?))?(?:MT)?$");

    /// <summary>How a text is written. An element inherits what it does not declare.</summary>
    /// <param name="Fonts">The names accepted, from the preferred one.</param>
    /// <param name="Spacing">Added after each letter.</param>
    /// <param name="Anchor">Which part of a row is at its x.</param>
    /// <param name="Baseline">Which height of the letters is at their y.</param>
    /// <param name="Rise">For what is written above or below the line.</param>
    private sealed record TextStyle(
        string Fonts = "", double Size = DefaultFontSize, int Weight = 400, bool IsItalic = false, double Spacing = 0,
        string Anchor = "", string Baseline = "", double Rise = 0, bool KeepsSpaces = false, bool IsVertical = false);

    /// <summary>A letter and the place it has been given, if any.</summary>
    /// <param name="track">The line it follows.</param>
    private sealed class Letter(string text, Context context, List<VectorPath>? track)
    {
        public string Text => text;
        public Context Context => context;
        public List<VectorPath>? Track => track;

        public double? X;
        public double? Y;
        public double? MoveX;
        public double? MoveY;
        public double? Angle;

        /// <summary>Whether it can be written together with the ones before: the font decides their distance, and can join them.</summary>
        public bool IsJoinedTo(Letter first) =>
            context == first.Context && track == null && context.Text.Spacing == 0 &&
            (MoveX ?? 0) == 0 && (MoveY ?? 0) == 0 && (Angle ?? 0) == 0 && (first.Angle ?? 0) == 0;
    }

    private sealed record TextRun(string Text, Letter First, OutlineFont Font, double X, double Y, double Width);

    private readonly Dictionary<(string, int, bool), OutlineFont> _fonts = new();
    private readonly List<string> _missingFonts = new();

    private void ReadText(XElement element, Context context)
    {
        var letters = new List<Letter>();
        AddLetters(letters, element, context, null);
        int lineCount = _paths.Count;

        var end = new Point();
        for (int first = 0, next; first < letters.Count && !context.Text.IsVertical; first = next)
        {
            next = first + 1;
            while (next < letters.Count && letters[next].X == null && letters[next].Y == null && letters[next].Track == letters[first].Track) next++;
            end = WriteRow(letters.GetRange(first, next - first), end);
        }

        // The user has to know that it is missing
        bool isSeen = letters.Any(letter => letter.Text != " " && IsSeen(letter.Context));
        if (isSeen && _paths.Count == lineCount) _textCount++;
    }

    #region Letters

    private void AddLetters(List<Letter> letters, XElement element, Context context, List<VectorPath>? track)
    {
        int start = letters.Count;
        foreach (XNode node in element.Nodes())
        {
            if (node is XText text)
            {
                AddLetters(letters, text.Value, context, track);
            }
            else if (node is XElement child && Enter(child, context) is Context content)
            {
                if (child.Name.LocalName is "tspan" or "a") AddLetters(letters, child, content, track);
                else if (child.Name.LocalName == "textPath") AddLettersOnTrack(letters, child, content);
            }
        }

        // What an inner element has already placed stays there
        double?[] x = ReadLengths(element, "x", context.Width, context);
        double?[] y = ReadLengths(element, "y", context.Height, context);
        double?[] moveX = ReadLengths(element, "dx", context.Width, context);
        double?[] moveY = ReadLengths(element, "dy", context.Height, context);
        double[] angles = ReadNumbers(element.Attribute("rotate")?.Value);
        for (int i = 0; start + i < letters.Count; i++)
        {
            Letter letter = letters[start + i];
            letter.X ??= x.ElementAtOrDefault(i);
            letter.Y ??= y.ElementAtOrDefault(i);
            letter.MoveX ??= moveX.ElementAtOrDefault(i);
            letter.MoveY ??= moveY.ElementAtOrDefault(i);
            if (angles.Length > 0) letter.Angle ??= angles[Math.Min(i, angles.Length - 1)];
        }
    }

    /// <summary>The spaces and the line breaks, however many, are a single space.</summary>
    private static void AddLetters(List<Letter> letters, string content, Context context, List<VectorPath>? track)
    {
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(content);
        while (elements.MoveNext())
        {
            string letter = elements.GetTextElement();
            if (letter is " " or "\t" or "\n" or "\r" or "\r\n")
            {
                letter = " ";
                if (!context.Text.KeepsSpaces && (letters.Count == 0 || letters[^1].Text == " ")) continue;
            }
            letters.Add(new Letter(letter, context, track));
        }
    }

    private void AddLettersOnTrack(List<Letter> letters, XElement element, Context context)
    {
        XElement? target = FindTarget(element);
        Matrix matrix = ApplyTransform(Matrix.Identity, target?.Attribute("transform")?.Value);
        List<VectorPath> track = ParsePathData(target?.Attribute("d")?.Value ?? "")
            .Select(line => new VectorPath(line.Select(point => Transform(matrix, point))))
            .ToList();

        int start = letters.Count;
        AddLetters(letters, element, context, track);
        if (letters.Count > start)
        {
            double length = track.Sum(line => line.Zip(line.Skip(1), (point, next) => point.DistanceTo(next)).Sum());
            letters[start].X = (letters[start].X ?? 0) + (ReadLength(element.Attribute("startOffset")?.Value, length, context.Text.Size) ?? 0);
        }
    }

    #endregion

    #region Rows

    /// <summary>Writes the letters that follow a given place. Returns where they end.</summary>
    private Point WriteRow(List<Letter> letters, Point current)
    {
        List<VectorPath>? track = letters[0].Track;
        double x = letters[0].X ?? current.X;
        double y = letters[0].Y ?? (track == null ? current.Y : 0);

        var runs = new List<TextRun>();
        for (int i = 0, next; i < letters.Count; i = next)
        {
            Letter first = letters[i];
            next = i + 1;
            while (next < letters.Count && letters[next].IsJoinedTo(first)) next++;

            TextStyle style = first.Context.Text;
            OutlineFont font = FindFont(style);
            string content = string.Concat(letters.GetRange(i, next - i).Select(letter => letter.Text));
            x += first.MoveX ?? 0;
            y += first.MoveY ?? 0;
            runs.Add(new TextRun(content, first, font, x, y, font.Measure(content.TrimEnd()) * style.Size / FontSize));
            x += font.Measure(content) * style.Size / FontSize + style.Spacing;
        }

        // The spaces at the end of a row do not move it
        if (runs.FindLast(run => run.Text != " ") is TextRun last)
        {
            double width = last.X + last.Width - runs[0].X;
            double shift = letters[0].Context.Text.Anchor switch
            {
                "middle" => -width / 2,
                "end" => -width,
                _ => 0
            };
            foreach (TextRun run in runs) Write(run, shift, track);
        }
        return new Point(x, y);
    }

    private void Write(TextRun run, double shift, List<VectorPath>? track)
    {
        Context context = run.First.Context;
        double scale = context.Text.Size / FontSize;
        double y = run.Y + FindBaseline(context.Text.Baseline, run.Font) * scale - context.Text.Rise;
        if (scale <= 0) return;

        var matrix = new Matrix(scale, 0, 0, scale, 0, 0);
        if (track == null)
        {
            matrix.Rotate(run.First.Angle ?? 0);
            matrix.Translate(run.X + shift, y);
        }
        else
        {
            // The middle of the letter is on the line. Those that do not fit are not drawn
            if (FindPlace(track, run.X + shift + run.Width / 2) is not (Point2D place, double angle)) return;
            matrix.Translate(-run.Width / 2, y);
            matrix.Rotate(angle);
            matrix.Translate(place.X, place.Y);
        }

        context = context with { Matrix = matrix * context.Matrix };
        AddShape(run.Font.Write(run.Text), context);
    }

    /// <summary>How much lower than usual the letters are, for the chosen height to be on their line.</summary>
    private static double FindBaseline(string name, OutlineFont font) => name switch
    {
        "middle" => font.SmallHeight / 2,
        "central" => (font.Ascent - font.Descent) / 2,
        "hanging" => font.Ascent * 0.8,
        "text-before-edge" or "before-edge" or "text-top" => font.Ascent,
        "text-after-edge" or "after-edge" or "text-bottom" or "ideographic" => -font.Descent,
        _ => 0
    };

    private static (Point2D Place, double Angle)? FindPlace(List<VectorPath> track, double distance)
    {
        if (distance < 0) return null;

        foreach (VectorPath line in track)
        {
            for (int i = 1; i < line.Count; i++)
            {
                Point2D start = line[i - 1];
                Point2D end = line[i];
                double length = start.DistanceTo(end);
                if (distance <= length && length > 0)
                {
                    double part = distance / length;
                    double angle = Math.Atan2(end.Y - start.Y, end.X - start.X) * 180 / Math.PI;
                    return (new Point2D(start.X + (end.X - start.X) * part, start.Y + (end.Y - start.Y) * part), angle);
                }
                distance -= length;
            }
        }
        return null;
    }

    #endregion

    #region Fonts

    private static TextStyle ReadTextStyle(XElement element, Dictionary<string, string> style, TextStyle parent)
    {
        string? Read(string name) =>
            style.TryGetValue(name, out string? value) && value is not ("" or "inherit") ? value.ToLowerInvariant() : null;

        // The font property contains the others, and those that it does not name go back to normal
        Match font = FontRegex.Match(style.GetValueOrDefault("font", ""));
        string[] words = font.Groups[1].Value.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string? ReadWord(Func<string, bool> isWanted) => font.Success ? words.FirstOrDefault(isWanted, "normal") : null;

        string? weight = Read("font-weight") ?? ReadWord(word => word is "bold" or "bolder" or "lighter" || char.IsDigit(word[0]));
        string? slant = Read("font-style") ?? ReadWord(word => word is "italic" or "oblique");
        double size = ReadFontSize(Read("font-size") ?? font.Groups[2].Value.ToLowerInvariant(), parent.Size);
        string? spaces = Read("white-space") ?? element.Attribute(XNamespace.Xml + "space")?.Value;
        return new TextStyle(
            Fonts: Read("font-family") != null ? style["font-family"] : font.Success ? font.Groups[3].Value : parent.Fonts,
            Size: size,
            Weight: ReadWeight(weight, parent.Weight),
            IsItalic: slant == null ? parent.IsItalic : slant != "normal",
            Spacing: Read("letter-spacing") is string spacing ? ReadLength(spacing, 0, size) ?? 0 : parent.Spacing,
            Anchor: Read("text-anchor") ?? parent.Anchor,
            Baseline: Read("dominant-baseline") ?? Read("alignment-baseline") ?? parent.Baseline,
            Rise: parent.Rise + Read("baseline-shift") switch
            {
                null or "baseline" => 0,
                "super" => parent.Size * 0.4,
                "sub" => parent.Size * -0.2,
                string shift => ReadLength(shift, size, size) ?? 0
            },
            KeepsSpaces: spaces == null ? parent.KeepsSpaces : spaces is "preserve" or "pre" or "pre-wrap" or "break-spaces",
            IsVertical: Read("writing-mode") is string mode ? mode.StartsWith("tb") || mode.StartsWith("vertical") : parent.IsVertical);
    }

    private static double ReadFontSize(string text, double inherited) => text switch
    {
        "xx-small" => 9,
        "x-small" => 10,
        "small" => 13,
        "medium" => 16,
        "large" => 18,
        "x-large" => 24,
        "xx-large" => 32,
        "smaller" => inherited / 1.2,
        "larger" => inherited * 1.2,
        _ => ReadLength(text, inherited, inherited) ?? inherited
    };

    private static int ReadWeight(string? text, int inherited) => text switch
    {
        "normal" => 400,
        "bold" => 700,
        "bolder" => inherited < 600 ? 700 : 900,
        "lighter" => inherited < 600 ? 100 : 400,
        _ => int.TryParse(text, out int weight) ? Math.Clamp(weight, 1, 999) : inherited
    };

    /// <summary>The first font that is installed, among those accepted.</summary>
    private OutlineFont FindFont(TextStyle style)
    {
        var key = (style.Fonts, style.Weight, style.IsItalic);
        if (_fonts.TryGetValue(key, out OutlineFont? font)) return font;

        // With a # it would not be a name, but a file to read
        string[] names = style.Fonts.Split(',').Select(name => name.Trim(' ', '"', '\'')).Where(name => name != "" && !name.Contains('#')).ToArray();
        Typeface? typeface = names.Select(name => FindTypeface(name, style.Weight, style.IsItalic)).FirstOrDefault(found => found != null);
        if (typeface == null && names.Length > 0 && !_missingFonts.Contains(names[0])) _missingFonts.Add(names[0]);

        font = new OutlineFont(typeface ?? CreateTypeface(DefaultFont, style.Weight, style.IsItalic), FontSize);
        _fonts.Add(key, font);
        return font;
    }

    private static Typeface? FindTypeface(string name, int weight, bool isItalic)
    {
        Typeface typeface = CreateTypeface(KnownFonts.GetValueOrDefault(name, name), weight, isItalic);
        if (typeface.TryGetGlyphTypeface(out _)) return typeface;

        Match match = PostScriptRegex.Match(name);
        string? family = Fonts.SystemFontFamilies
            .Select(installed => installed.Source)
            .FirstOrDefault(installed => match.Groups[1].Value.Equals(installed.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));
        if (family == null) return null;

        string variant = match.Groups[2].Value;
        return CreateTypeface(family, variant.Contains("Bold") ? 700 : weight, isItalic || variant.Contains("Italic") || variant.Contains("Oblique"));
    }

    private static Typeface CreateTypeface(string family, int weight, bool isItalic) => new(
        new FontFamily(family), isItalic ? FontStyles.Italic : FontStyles.Normal, FontWeight.FromOpenTypeWeight(weight), FontStretches.Normal);

    #endregion

    private static double?[] ReadLengths(XElement element, string name, double percentBase, Context context) =>
        (element.Attribute(name)?.Value ?? "")
        .Split(new[] { ' ', ',', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(length => ReadLength(length, percentBase, context.Text.Size))
        .ToArray();
}
