using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>Arranges a text in rows as large as the sheet allows.</summary>
public static class TextVectorizer
{
    /// <summary>From the line the letters stand on to the top of a capital one, before the text is scaled.</summary>
    public const double CapitalHeight = 14;

    private const double Descent = 4; // Below the line, in letters like the g

    private sealed record Word(string Text, double Width); // Or a whole row

    /// <summary>The characters that cannot be written.</summary>
    public static List<string> FindMissing(DrawingText text) => ChooseFont(text).FindMissing(text.Content).ToList();

    private static ILettering ChooseFont(DrawingText text) =>
        text.Font == null ? StrokeFont.Instance : new OutlineFont(text.Font);

    /// <param name="contents">What to write. More than one text have letters of the same size, and the first row at the same height.</param>
    /// <param name="width">The space for each text (mm). The width is that of the rows, however they are rotated.</param>
    /// <param name="height">The space for each text (mm).</param>
    /// <returns>The strokes of each text and their scale, which is null when they only have to be as large as possible.</returns>
    public static (List<List<VectorPath>> Texts, double? Scale) Write(
        DrawingText text, IReadOnlyList<string> contents, double width, double height, int sizePercent)
    {
        ILettering font = ChooseFont(text);
        List<string[]> paragraphs = contents.Select(content => content.ReplaceLineEndings("\n").Split('\n')).ToList();
        if (!text.IsWrapped) return (Align(paragraphs, text.Align, font), null);

        // Measured only once: the rows are arranged many times
        double space = font.Measure("n n") - 2 * font.Measure("n");
        List<List<Word[]>> words = paragraphs.ConvertAll(rows => ReadWords(rows, font));
        List<List<VectorPath>> Arrange(double maxWidth) => Align(words.ConvertAll(rows => Wrap(rows, space, maxWidth)), text.Align, font);

        // The larger the letters, the more the rows: there is one size that fills the space. The longest text decides it for all
        double widest = words.SelectMany(rows => rows).SelectMany(row => row).Select(word => word.Width).DefaultIfEmpty().Max();
        double smallest = 0;
        double largest = Math.Min(width / widest, height / CapitalHeight);
        for (int i = 0; i < 40; i++)
        {
            double middle = (smallest + largest) / 2;
            int count = words.Max(rows => Wrap(rows, space, width / middle).Count);
            bool isInside = ((count - 1) * font.LineHeight + CapitalHeight + Descent) * middle <= height;
            if (isInside) smallest = middle;
            else largest = middle;
        }

        // The space for the letters that go below the line can be left over
        List<List<VectorPath>> texts = Arrange(width / smallest);
        if (texts.TrueForAll(strokes => strokes.Count == 0)) return (texts, null);
        double scale = FindScale(texts, width, height);
        if (sizePercent == 100) return (texts, scale);

        // Smaller letters use the whole width again, on fewer rows
        scale *= sizePercent / 100.0;
        texts = Arrange(width / scale);
        return (texts, Math.Min(scale, FindScale(texts, width, height)));
    }

    private static double FindScale(List<List<VectorPath>> texts, double width, double height)
    {
        var bounds = new PlotDrawing(texts.SelectMany(strokes => strokes).ToList());
        return Math.Min(width / bounds.Width, height / bounds.Height);
    }

    /// <summary>The words of each row. The empty rows around the text do not take space from it.</summary>
    private static List<Word[]> ReadWords(string[] rows, ILettering font)
    {
        List<Word[]> words = rows
            .Select(row => row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => new Word(word, font.Measure(word))).ToArray())
            .ToList();
        int first = words.FindIndex(row => row.Length > 0);
        return first < 0 ? new List<Word[]>() : words.GetRange(first, words.FindLastIndex(row => row.Length > 0) - first + 1);
    }

    /// <summary>Starts a new row before each word that does not fit in the current one.</summary>
    private static List<string> Wrap(List<Word[]> paragraphs, double space, double maxWidth)
    {
        var rows = new List<string>();
        var row = new List<string>();
        foreach (Word[] words in paragraphs)
        {
            double width = 0;
            foreach (Word word in words)
            {
                if (row.Count > 0 && width + space + word.Width > maxWidth)
                {
                    rows.Add(string.Join(' ', row));
                    row.Clear();
                    width = 0;
                }
                width += row.Count == 0 ? word.Width : space + word.Width;
                row.Add(word.Text);
            }
            rows.Add(string.Join(' ', row)); // Without words it is an empty row, which leaves its space
            row.Clear();
        }
        return rows;
    }

    /// <summary>Puts the rows of each text one under the other. They are aligned also with those of the other texts.</summary>
    private static List<List<VectorPath>> Align(IEnumerable<IReadOnlyList<string>> texts, TextAlign align, ILettering font)
    {
        List<List<Word>> measured = texts
            .Select(rows => rows.Select(row => row.TrimEnd()).Select(row => new Word(row, font.Measure(row))).ToList())
            .ToList();
        double widest = measured.SelectMany(rows => rows).Select(row => row.Width).DefaultIfEmpty().Max();
        return measured.ConvertAll(rows => rows.SelectMany((row, i) =>
        {
            double x = align switch
            {
                TextAlign.Left => 0,
                TextAlign.Right => widest - row.Width,
                _ => (widest - row.Width) / 2
            };
            double y = i * font.LineHeight;
            return font.Write(row.Text).Select(stroke => new VectorPath(stroke.Select(point => new Point2D(point.X + x, point.Y + y))));
        }).ToList());
    }
}
