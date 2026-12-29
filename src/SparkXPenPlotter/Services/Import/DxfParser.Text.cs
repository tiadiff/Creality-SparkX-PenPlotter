using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

// The texts, written with the letters of the pen: the fonts of the CAD programs are on the computer of who made the drawing
public sealed partial class DxfParser
{
    private const double RowDistance = 5.0 / 3; // Compared with the height of a capital letter
    private const double Descent = 4 / TextVectorizer.CapitalHeight;

    private static readonly Regex UnicodeRegex = new(@"\\U\+([0-9A-Fa-f]{4})");
    private static readonly Regex SymbolRegex = new(@"%%(\d{3}|.)", RegexOptions.Singleline);

    /// <summary>A text of one row, that can also be stretched between two points.</summary>
    private void ReadText(DxfObject item, Style style, Matrix3D matrix)
    {
        string row = ReadSymbols(item.Text(1));
        double height = item.Number(40, 1);
        double stretch = item.Number(41, 1);
        if (stretch == 0) stretch = 1;
        int across = item.Integer(72);
        int up = item.Integer(item.Kind == "TEXT" ? 73 : 74);
        bool isBetween = across is 3 or 5 && item.Has(11);
        bool isAligned = (across != 0 || up != 0) && item.Has(11);
        Point3D place = item.Point(isAligned && !isBetween ? 11 : 10);
        double angle = item.Number(50);
        double width = Measure(row, height) * stretch;
        if (isBetween && width > 0)
        {
            Vector3D space = item.Point(11) - item.Point(10);
            angle = Math.Atan2(space.Y, space.X) * 180 / Math.PI;
            double ratio = space.Length / width;
            if (across == 3) height *= ratio;
            else stretch *= ratio;
            width = space.Length;
        }

        double x = across switch
        {
            1 or 4 => -width / 2,
            2 => -width,
            _ => 0
        };
        double y = up switch
        {
            1 => height * Descent,
            2 => -height / 2,
            3 => -height,
            _ => across == 4 ? -height / 2 : 0
        };
        Matrix3D position = Matrix3D.Identity;
        position.Translate(new Vector3D(x, y, 0));
        int turns = item.Integer(71);
        position.Scale(new Vector3D((turns & 2) != 0 ? -1 : 1, (turns & 4) != 0 ? -1 : 1, 1));
        position.Append(FindTurnAround(angle));
        position.Translate((Vector3D)place);
        AddRow(row, height, stretch, item.Number(51), position * matrix, style);
    }

    /// <summary>A text of more rows, with its own codes for the fonts, the colors and the fractions.</summary>
    private void ReadParagraphs(DxfObject item, Style style, Matrix3D matrix)
    {
        string content = string.Concat(item.Values.Where(couple => couple.Code is 1 or 3).Select(couple => couple.Value));
        double height = item.Number(40, 1);
        List<string> paragraphs = ReadParagraphs(content, ref height);

        // The letters are not as wide as the original ones: a row a little too long is made narrower and stays a single row
        double width = item.Number(41);
        List<string> rows = paragraphs.SelectMany(paragraph => Wrap(paragraph, height, width * 1.2)).ToList();
        double distance = height * RowDistance * item.Number(44, 1);
        double total = height + (rows.Count - 1) * distance;
        int corner = Math.Clamp(item.Integer(71, 1) - 1, 0, 8); // From the top left, by rows
        double top = corner / 3 * total / 2;

        // The direction is written in two ways: the last one is the good one
        int code = item.Values.FindLast(couple => couple.Code is 11 or 50).Code;
        double angle = code == 11 ? Math.Atan2(item.Number(21), item.Number(11)) * 180 / Math.PI : item.Number(50);
        for (int i = 0; i < rows.Count; i++)
        {
            double length = Measure(rows[i], height);
            double stretch = width > 0 && length > width ? width / length : 1;
            Matrix3D position = Matrix3D.Identity;
            position.Translate(new Vector3D(-corner % 3 * length * stretch / 2, top - height - i * distance, 0));
            position.Append(FindTurnAround(angle));
            position.Translate((Vector3D)item.Point(10));
            AddRow(rows[i], height, stretch, 0, position * matrix, style);
        }
    }

    private static double Measure(string row, double height) => StrokeFont.Instance.Measure(row) * height / TextVectorizer.CapitalHeight;

    /// <param name="position">From the start of the row, on the line where the letters stand.</param>
    private void AddRow(string row, double height, double stretch, double slant, Matrix3D position, Style style)
    {
        if (!_isDraft) _missingCharacters.UnionWith(StrokeFont.Instance.FindMissing(row));

        // The letters stand on Y = 14, and their Y goes down
        double scale = height / TextVectorizer.CapitalHeight;
        double lean = Math.Tan(ToRadians(slant % 360)) * scale;
        const double foot = TextVectorizer.CapitalHeight;
        var letters = new Matrix3D(scale * stretch, 0, 0, 0, -lean, -scale, 0, 0, 0, 0, 1, 0, lean * foot, scale * foot, 0, 1);
        Matrix3D matrix = letters * position;
        int color = FindInk(style);
        foreach (VectorPath stroke in StrokeFont.Instance.Write(row))
        {
            var placed = new VectorPath(stroke.Select(pt => Place(new Point3D(pt.X, pt.Y, 0), matrix))) { Color = color };
            if (placed.TrueForAll(pt => double.IsFinite(pt.X) && double.IsFinite(pt.Y))) _lines.Add(placed);
        }
    }

    private static IEnumerable<string> Wrap(string paragraph, double height, double width)
    {
        if (width <= 0 || Measure(paragraph, height) <= width) return new[] { paragraph };

        var rows = new List<string>();
        string row = "";
        foreach (string word in paragraph.Split(' '))
        {
            string longer = row == "" ? word : $"{row} {word}";
            if (row != "" && Measure(longer, height) > width)
            {
                rows.Add(row);
                longer = word;
            }
            row = longer;
        }
        rows.Add(row);
        return rows;
    }

    #region Codes

    /// <summary>%%c is the diameter, %%d the degrees, %%p plus or minus. The others underline.</summary>
    private static string ReadSymbols(string text)
    {
        text = UnicodeRegex.Replace(text, match => ((char)int.Parse(match.Groups[1].Value, NumberStyles.HexNumber)).ToString());
        return SymbolRegex.Replace(text, match => match.Groups[1].Value.ToLowerInvariant() switch
        {
            "c" => "Ø",
            "d" => "°",
            "p" => "±",
            "%" => "%",
            { Length: 3 } number => ((char)int.Parse(number)).ToString(),
            _ => ""
        });
    }

    /// <param name="height">The text can begin with another one.</param>
    private static List<string> ReadParagraphs(string content, ref double height)
    {
        var rows = new List<string>();
        var row = new StringBuilder();
        bool isEmpty = true;
        void EndRow()
        {
            rows.Add(ReadSymbols(row.ToString()).TrimEnd());
            row.Clear();
        }

        content = UnicodeRegex.Replace(content, match => ((char)int.Parse(match.Groups[1].Value, NumberStyles.HexNumber)).ToString());
        for (int i = 0; i < content.Length; i++)
        {
            char character = content[i];
            char next = i + 1 < content.Length ? content[i + 1] : '\0';
            string TakeArgument()
            {
                int end = content.IndexOf(';', i + 1);
                if (end < 0) end = content.Length;
                string argument = content[Math.Min(i + 2, end)..end];
                i = end;
                return argument;
            }
            if (character is '{' or '}') continue;

            if (character == '^' && next is 'I' or 'J' or 'M')
            {
                if (next == 'J') EndRow();
                else if (next == 'I') row.Append("    ");
                i++;
                continue;
            }
            if (character != '\\' || next == '\0')
            {
                row.Append(character);
                isEmpty &= character == ' ';
                continue;
            }

            switch (next)
            {
                case 'P' or 'X' or 'N':
                    EndRow();
                    i++;
                    break;

                case '~':
                    row.Append(' ');
                    i++;
                    break;

                case 'S':
                    row.Append(ReadFraction(TakeArgument()));
                    isEmpty = false;
                    break;

                case 'H':
                    string size = TakeArgument();
                    double value = DxfDocument.ReadNumber(size.TrimEnd('x', 'X'));
                    bool isRelative = size.EndsWith('x') || size.EndsWith('X');
                    if (isEmpty && value > 0) height = isRelative ? height * value : value;
                    break;

                case 'f' or 'F' or 'W' or 'C' or 'c' or 'A' or 'T' or 'Q' or 'p':
                    TakeArgument();
                    break;

                case 'L' or 'l' or 'O' or 'o' or 'K' or 'k':
                    i++;
                    break;

                default: // A character with a meaning of its own, like the backslash itself
                    row.Append(next);
                    isEmpty = false;
                    i++;
                    break;
            }
        }
        EndRow();
        return rows;
    }

    /// <summary>The two numbers are one above the other. When one of them is missing, the other is only smaller.</summary>
    private static string ReadFraction(string text)
    {
        string[] parts = text.Split('^', '/', '#').Select(part => part.Trim()).Where(part => part != "").ToArray();
        return string.Join("/", parts);
    }

    #endregion
}
