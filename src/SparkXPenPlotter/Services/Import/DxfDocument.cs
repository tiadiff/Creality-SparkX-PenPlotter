using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;

namespace SparkXPenPlotter.Services;

/// <summary>
/// Something written in a DXF: a line, a layer, a block. All that is known about it is a list of couples: a number, which says
/// what the value is, and the value.
/// </summary>
public sealed class DxfObject(string kind)
{
    public string Kind { get; } = kind;

    public List<(int Code, string Value)> Values { get; } = new();

    /// <summary>What belongs to it and comes after: the corners of a polyline, what is inside a block.</summary>
    public List<DxfObject> Parts { get; } = new();

    public bool Has(int code) => Values.Exists(couple => couple.Code == code);

    /// <summary>The first value with that code.</summary>
    public string Text(int code, string missing = "")
    {
        foreach ((int found, string value) in Values)
        {
            if (found == code) return value;
        }
        return missing;
    }

    public double Number(int code, double missing = 0) => Has(code) ? DxfDocument.ReadNumber(Text(code)) : missing;

    public int Integer(int code, int missing = 0) => Has(code) ? (int)DxfDocument.ReadNumber(Text(code)) : missing;

    public IEnumerable<double> Numbers(int code) =>
        Values.Where(couple => couple.Code == code).Select(couple => DxfDocument.ReadNumber(couple.Value));

    /// <param name="code">Of X. Those of Y and Z are 10 and 20 more.</param>
    public Point3D Point(int code) => new(Number(code), Number(code + 10), Number(code + 20));

    /// <summary>All the points with that code: each one begins with its X.</summary>
    public List<Point3D> Points(int code)
    {
        var points = new List<Point3D>();
        foreach ((int found, string value) in Values)
        {
            if (found == code) points.Add(new Point3D(DxfDocument.ReadNumber(value), 0, 0));
            else if (points.Count == 0) continue;
            else if (found == code + 10) points[^1] = points[^1] with { Y = DxfDocument.ReadNumber(value) };
            else if (found == code + 20) points[^1] = points[^1] with { Z = DxfDocument.ReadNumber(value) };
        }
        return points;
    }
}

/// <summary>The parts of a DXF that say what is seen. This is the format the CAD programs use to exchange their drawings.</summary>
public sealed class DxfDocument
{
    private const int Comment = 999;
    private const int EmbeddedObject = 101; // What comes after uses the same codes with another meaning
    private const int WindowsLatin = 1252;

    private static readonly Regex CodePageRegex = new(@"\$DWGCODEPAGE\s+3\s+\D*(\d+)", RegexOptions.IgnoreCase);

    private readonly Dictionary<string, string> _header = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, DxfObject> Layers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, DxfObject> LineTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, DxfObject> Blocks { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DxfObject> Entities { get; } = new();

    /// <exception cref="DrawingException">It is not a DXF that can be read.</exception>
    public DxfDocument(byte[] data)
    {
        string section = "";
        DxfObject? block = null;
        DxfObject? owner = null; // Of the objects that come next, if they are its parts
        bool isDxf = false;
        foreach (DxfObject item in ReadObjects(Decode(data)))
        {
            bool isPart = item.Kind is "VERTEX" or "ATTRIB";
            switch (item.Kind)
            {
                case "SECTION":
                    isDxf = true;
                    section = item.Text(2).ToUpperInvariant();
                    if (section == "HEADER") ReadHeader(item);
                    break;

                case "LAYER" when section == "TABLES":
                    Layers[item.Text(2)] = item;
                    break;

                case "LTYPE" when section == "TABLES":
                    LineTypes[item.Text(2)] = item;
                    break;

                case "BLOCK" when section == "BLOCKS":
                    block = item;
                    owner = null;
                    Blocks[item.Text(2)] = item;
                    break;

                case "ENDBLK":
                    block = null;
                    owner = null;
                    break;
                case "ENDSEC":
                    section = ""; // The end of the file is not an object
                    block = null;
                    owner = null;
                    break;

                case "SEQEND":
                    owner = null;
                    break;

                case var _ when isPart && owner != null:
                    owner.Parts.Add(item);
                    break;

                case var _ when section == "ENTITIES" || block != null:
                    (block?.Parts ?? Entities).Add(item);
                    owner = item.Kind is "POLYLINE" or "INSERT" ? item : null;
                    break;
            }
        }
        if (!isDxf) throw new DrawingException("Il contenuto non è quello di un DXF: esportalo di nuovo dal programma di disegno.");
    }

    /// <param name="name">With the $, as in the file.</param>
    public double GetSetting(string name, double missing) =>
        _header.TryGetValue(name, out string? value) ? ReadNumber(value) : missing;

    public static double ReadNumber(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : 0;

    private void ReadHeader(DxfObject header)
    {
        string name = "";
        foreach ((int code, string value) in header.Values)
        {
            if (code == 9) name = value.Trim();
            else if (name != "") _header.TryAdd(name, value); // The first number is enough for what is used here
        }
    }

    private static IEnumerable<DxfObject> ReadObjects(string text)
    {
        var reader = new StringReader(text);
        DxfObject? item = null;
        bool isEmbedded = false;
        while (reader.ReadLine() is string first && reader.ReadLine() is string value)
        {
            if (!int.TryParse(first, out int code)) break; // It is damaged from here on: what comes before is good

            if (code == 0)
            {
                if (item != null) yield return item;
                item = new DxfObject(value.Trim().ToUpperInvariant());
                isEmbedded = false;
            }
            else if (code == EmbeddedObject) isEmbedded = true;
            else if (code != Comment && !isEmbedded) item?.Values.Add((code, value));
        }
        if (item != null) yield return item;
    }

    /// <summary>The recent files are in UTF-8. The others say which characters they use.</summary>
    private static string Decode(byte[] data)
    {
        if (data.AsSpan().StartsWith("AutoCAD Binary DXF"u8))
        {
            throw new DrawingException("È un DXF binario, che qui non si può leggere: nel CAD salvalo come DXF ASCII, cioè di testo.");
        }
        if (data.AsSpan().StartsWith("AC10"u8)) throw new DrawingException("È un DWG con un altro nome: nel CAD salvalo come DXF.");

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            string simple = Encoding.Latin1.GetString(data);
            Match page = CodePageRegex.Match(simple);
            int number = page.Success && int.TryParse(page.Groups[1].Value, out int found) ? found : WindowsLatin;
            try
            {
                return Encoding.GetEncoding(number).GetString(data);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                return simple;
            }
        }
    }
}
