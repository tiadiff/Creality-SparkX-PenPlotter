using System.Text.RegularExpressions;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>A text written in the window, or a series of them: each takes the place of a copy.</summary>
public sealed class WrittenText : DrawingSource
{
    private const int NameLength = 24;

    private readonly DrawingText _text;
    private readonly IReadOnlyList<string> _contents; // Only one, when it is not a series

    public override string Name { get; }
    public override string FileName => IsSeries ? $"Testo {_text.Sheet + 1}" : "Testo";
    public override string? Warning { get; }
    public override bool HasShapes => _text.Font != null;

    public bool IsSeries => _contents.Count > 1;

    public WrittenText(DrawingText text)
    {
        _text = text;
        _contents = Divide(text);
        Name =
            IsSeries ? $"Serie di {_contents.Count} testi"
            : string.IsNullOrWhiteSpace(text.Content) ? "Testo"
            : $"Testo {Quote(text.Content)}";
        Warning = DescribeMissing(TextVectorizer.FindMissing(text));
    }

    public override string GetEmptyAdvice(DrawingOptions options) =>
        "Scrivi il testo nella scheda «Disegno»: l'anteprima si aggiorna mentre scrivi.";

    #region Series

    /// <summary>
    /// The texts of a series: one for each row. When there are empty rows among them, they are what divides a text from the
    /// next: an address has more than one row.
    /// </summary>
    private static IReadOnlyList<string> Divide(DrawingText text)
    {
        if (!text.IsSeries) return new[] { text.Content };

        string content = text.Content.ReplaceLineEndings("\n").Replace('\t', ' ').Trim();
        string[] blocks = Regex.Split(content, @"\n\s*\n");
        return blocks.Length > 1 ? blocks : content.Split('\n').Select(row => row.Trim()).ToArray();
    }

    public int CountSheets(DrawingOptions options) => (_contents.Count + options.CopyCount - 1) / options.CopyCount;

    /// <summary>The sheet shown, from 0. When more texts are put on each one there are fewer sheets than before.</summary>
    public int FindSheet(DrawingOptions options) => Math.Clamp(_text.Sheet, 0, CountSheets(options) - 1);

    /// <summary>What is on a sheet, to show it: only the first text and the last one.</summary>
    public string DescribeSheet(int sheet, DrawingOptions options)
    {
        int first = sheet * options.CopyCount;
        int last = Math.Min(first + options.CopyCount, _contents.Count) - 1;
        return first == last ? Quote(_contents[first]) : $"da {Quote(_contents[first])} a {Quote(_contents[last])}";
    }

    public override string DescribeCopies(DrawingOptions options)
    {
        if (!IsSeries) return base.DescribeCopies(options);

        int count = Math.Min(options.CopyCount, _contents.Count - FindSheet(options) * options.CopyCount);
        return count == 1 ? "1 testo" : $"{count} testi";
    }

    #endregion

    protected override PlotDrawing Draw(DrawingOptions options, PlotterSettings settings)
    {
        (double width, double height) = DrawingLayout.GetSpace(options, settings);
        (List<List<VectorPath>> texts, double? scale) = TextVectorizer.Write(_text, _contents, width, height, options.SizePercent);
        if (!IsSeries) return DrawingLayout.Place(texts[0], options, settings, exactScale: scale, shapes: FindLetters(texts[0], options));

        // The frame is around all the texts, those of the other sheets too: the rows are in the same places on every sheet
        var frame = new PlotDrawing(texts.SelectMany(strokes => strokes).ToList());
        if (frame.IsEmpty) return PlotDrawing.Empty;

        // One rectangle for each place, and then the marks to cut the sheet, if they are needed
        PlotDrawing places = DrawingLayout.Place(frame.GetFrame().Strokes, options, settings, exactScale: scale);
        int first = FindSheet(options) * options.CopyCount;
        var written = new List<VectorPath>();
        for (int i = 0; i < options.CopyCount; i++)
        {
            int index = first + DrawingLayout.FindPlace(i, options);
            if (index >= texts.Count) continue; // The last sheet can have some places left

            var place = new PlotDrawing(new[] { places.Strokes[i] });
            DrawingOptions here = options with
            {
                Columns = 1,
                Rows = 1,
                Shift = new Point2D(
                    (place.MinX + place.MaxX) / 2 - settings.PaperCenter.X, (place.MinY + place.MaxY) / 2 - settings.PaperCenter.Y)
            };
            PlotDrawing one = DrawingLayout.Place(
                texts[index], here, settings, exactScale: places.Scale, shapes: FindLetters(texts[index], options), frame: frame);
            written.AddRange(one.Strokes);
        }
        written.AddRange(places.Strokes.Skip(options.CopyCount));
        return new PlotDrawing(written, places.Scale, bounds: places.GetFrame().Strokes);
    }

    /// <summary>The letters to fill. Null when only their outlines are drawn, or when they are already made of single strokes.</summary>
    private Shape[]? FindLetters(List<VectorPath> strokes, DrawingOptions options) =>
        HasShapes && options.Fill != FillStyle.None ? new[] { new Shape(0, strokes.Count) } : null;

    private static string Quote(string content) => $"«{Shorten(content)}»";

    private static string Shorten(string content)
    {
        string line = string.Join(' ', content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= NameLength) return line;

        // Some characters, like the emoji, are made of two that cannot be divided
        int length = char.IsHighSurrogate(line[NameLength - 1]) ? NameLength - 1 : NameLength;
        return line[..length].TrimEnd() + "…";
    }

    public static string? DescribeMissing(IReadOnlyCollection<string> missing) => missing.Count == 0
        ? null
        : $"La penna non sa scrivere {string.Join(' ', missing.Take(8))}{(missing.Count > 8 ? " …" : "")}: scegli un carattere di Windows, oppure toglili.";
}
