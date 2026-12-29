using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

// The copies, the files saved for other programs, the examples, the colors of the two themes
public static partial class UnitTests
{
    private static readonly PlotterSettings Sheet = new(); // 200 × 150 mm in the middle of a bed of 260 × 260, with margins of 15

    private static void CompressedSvg()
    {
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'><path d='M0 0H10V10' fill='none' stroke='black'/></svg>";
        string path = Path.Combine(Path.GetTempPath(), $"prova_{Guid.NewGuid():N}.svgz");
        using (FileStream file = File.Create(path))
        using (var compressed = new GZipStream(file, CompressionLevel.Optimal))
        {
            compressed.Write(Encoding.UTF8.GetBytes(svg));
        }
        try
        {
            var drawing = (VectorFile)DrawingSource.Load(path);
            Near("svgz: misure del disegno", drawing.RealSize.Width, 10 * 25.4 / 96, 1e-9);
            Check("svgz: non è un disegno tecnico", !drawing.IsTechnical);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Copies()
    {
        var lines = new List<VectorPath> { Line(0, 0, 40, 0, 40, 30), Line(0, 30, 10, 30) }; // 4 : 3
        var one = new DrawingOptions();
        DrawingOptions six = one with { Columns = 3, Rows = 2, CopyGap = 5 };
        PlotDrawing drawing = DrawingLayout.Place(lines, six, Sheet);
        Check("copie: tutti i tratti di ognuna", drawing.Strokes.Count == 6 * 2, drawing.Strokes.Count);
        Check("copie: dentro i margini", DrawingLayout.IsInside(drawing.Width, drawing.Height, Sheet), $"{drawing.Width} × {drawing.Height}");
        Near("copie: al centro del foglio, X", (drawing.MinX + drawing.MaxX) / 2, Sheet.PaperCenter.X, 0.011);
        Near("copie: al centro del foglio, Y", (drawing.MinY + drawing.MaxY) / 2, Sheet.PaperCenter.Y, 0.011);

        // The space for each one is (170 - 2 · 5) / 3 = 53.33 × (120 - 5) / 2 = 57.5 mm
        (double width, double height) = DrawingLayout.FindCopySize(drawing, six, Sheet);
        Near("copie: larghezza di ognuna", width, 160 / 3.0, 0.02);
        Near("copie: altezza di ognuna", height, 160 / 3.0 * 3 / 4, 0.02);
        (double Left, double Top, double Right, double Bottom)[] places = drawing.Strokes.Chunk(2).Select(Bounds).ToArray();
        Check("copie: tutte uguali", places.All(place => Math.Abs(place.Right - place.Left - width) < 0.02 && Math.Abs(place.Bottom - place.Top - height) < 0.02));
        Near("copie: distanza fra le colonne", places[1].Left - places[0].Right, 5, 0.011);
        Near("copie: distanza fra le righe", places[0].Top - places[5].Bottom, 5, 0.011);
        Check("copie: dall'ultima di una fila si passa a quella accanto", places[3].Left == places[2].Left && places[3].Top < places[2].Top);
        Check("copie: ognuna finisce prima della seguente", places.Distinct().Count() == 6);

        PlotDrawing single = DrawingLayout.Place(lines, one, Sheet);
        Check("copie: una sola è il disegno di sempre", single.Strokes.Count == 2 && Math.Abs(single.Width - 160) < 0.02, single.Width);
        PlotDrawing turned = DrawingLayout.Place(lines, six with { QuarterTurns = 1 }, Sheet);
        Check("copie: girate restano dentro i margini", DrawingLayout.IsInside(turned.Width, turned.Height, Sheet) && turned.Height > 0);
        PlotDrawing moved = DrawingLayout.Place(lines, six with { SizePercent = 50, Shift = new Point2D(1000, 1000) }, Sheet);
        Near("copie: spostate si fermano al margine", moved.MaxX, Sheet.PaperCenter.X + 85, 0.011);
        Near("copie: spostate si fermano al margine dietro", moved.MaxY, Sheet.PaperCenter.Y + 60, 0.011);
        PlotDrawing real = DrawingLayout.Place(lines, six, Sheet, exactScale: 1);
        Near("copie: a misure reali", DrawingLayout.FindCopySize(real, six, Sheet).Width, 40, 0.02);

        Check("copie: quante ne stanno", DrawingLayout.FindCopies(50, 50, 5, Sheet) == (3, 2), DrawingLayout.FindCopies(50, 50, 5, Sheet));
        Check("copie: quante ne stanno senza spazio", DrawingLayout.FindCopies(170, 120, 5, Sheet) == (1, 1) && DrawingLayout.FindCopies(85, 60, 0, Sheet) == (2, 2));
        Check("copie: almeno una e mai troppe", DrawingLayout.FindCopies(1000, 1000, 5, Sheet) == (1, 1) &&
            DrawingLayout.FindCopies(1, 1, 0, Sheet) == (DrawingLayout.MaxCopies, DrawingLayout.MaxCopies));
        Check("misure dentro i margini", DrawingLayout.IsInside(170, 120, Sheet) && !DrawingLayout.IsInside(171, 120, Sheet) && !DrawingLayout.IsInside(170, 121, Sheet));

        var heavy = new List<VectorPath> { new(Enumerable.Range(0, 200_000).Select(i => new Point2D(i % 100, i / 100.0))) };
        Fails("copie: troppi punti", "troppi punti", () => DrawingLayout.Place(heavy, one with { Columns = 4, Rows = 4 }, Sheet));

        // The dots are in each copy, and also the lines of the other pens
        var dotted = new List<VectorPath> { new() { new Point2D(0, 0), new Point2D(0, 0) }, Line(10, 10, 20, 20) };
        PlotDrawing pair = DrawingLayout.Place(dotted, one with { Columns = 2 }, Sheet);
        Check("copie: anche i punti", pair.Strokes.Count == 4 && pair.Strokes.Count(stroke => stroke.TotalLength == 0) == 2, pair.Strokes.Count);
        VectorFile colored = ReadFile("<g fill='none'><path d='M10 10H90' stroke='red'/><path d='M10 50H90' stroke='blue'/></g>");
        PlotDrawing red = colored.Place(new DrawingOptions { Color = 0xff0000, Columns = 2 }, Sheet);
        int blue = red.Others.Count(line => line.Color == 0x0000ff);
        Check("copie: anche le altre penne", red.Strokes.Count == 2 && blue == 2 && red.Others.All(line => line.Color != 0xff0000), $"{red.Strokes.Count} e {blue}");
    }

    private static void SavedDrawings()
    {
        const int ink = 0xd02040;
        VectorFile file = ReadFile("<path d='M10 10H90' stroke='black' fill='none'/><path d='M50 50h0' stroke='black' stroke-linecap='round'/>");
        PlotDrawing drawing = file.Place(new DrawingOptions(), Sheet);
        string svg = DrawingExport.ToSvg(drawing, Sheet, 0.5, ink, "Prova <uno> & «due»");
        VectorContent read = SvgParser.ParseSvg(svg);
        Check("svg salvato: gli stessi tratti", read.Lines.Count == drawing.Strokes.Count, $"{read.Lines.Count} invece di {drawing.Strokes.Count}");
        Check("svg salvato: il colore della penna", read.Lines.All(line => line.Color == ink), $"{read.Lines[0].Color:x6}");
        double scale = read.MillimetersPerUnit;
        (double Left, double Top, double Right, double Bottom) box = Bounds(read.Lines);
        Near("svg salvato: a misura reale", (box.Right - box.Left) * scale, drawing.Width, 0.02);
        Near("svg salvato: posizione sul foglio", box.Left * scale, drawing.MinX - Sheet.PaperCorner.X, 0.02);
        Near("svg salvato: il dietro del foglio è in alto", box.Top * scale, Sheet.PaperCorner.Y + Sheet.PaperHeight - drawing.MaxY, 0.02);
        Check("svg salvato: il titolo non rompe il file", svg.Contains("Prova &lt;uno&gt; &amp;"), svg[..200]);
        Check("svg salvato: spessore della punta", svg.Contains("stroke-width=\"0.5\""));

        byte[] png = DrawingExport.ToPng(drawing, Sheet, 0.5, ink);
        BitmapFrame picture = BitmapFrame.Create(new MemoryStream(png));
        Check("png salvato: 300 punti per pollice", picture is { PixelWidth: 2362, PixelHeight: 1772 } && Math.Abs(picture.DpiX - 300) < 1, $"{picture.PixelWidth} × {picture.PixelHeight}, {picture.DpiX}");
        Color At(Point2D pt)
        {
            double pixels = 300 / 25.4;
            var pixel = new byte[4];
            var converted = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
            int x = (int)((pt.X - Sheet.PaperCorner.X) * pixels);
            int y = (int)((Sheet.PaperCorner.Y + Sheet.PaperHeight - pt.Y) * pixels);
            converted.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }
        Color inkColor = Color.FromRgb(ink >> 16, ink >> 8 & 255, ink & 255);
        VectorPath line = drawing.Strokes.First(stroke => stroke.TotalLength > 0);
        VectorPath dot = drawing.Strokes.Single(stroke => stroke.TotalLength == 0);
        Check("png salvato: linea del colore della penna", At(line[0].Towards(line[^1], 0.4)) == inkColor, At(line[0].Towards(line[^1], 0.4)));
        Check("png salvato: anche i punti", At(dot[0]) == inkColor, At(dot[0]));
        Check("png salvato: foglio bianco", At(new Point2D(Sheet.PaperCorner.X + 2, Sheet.PaperCorner.Y + 2)) == Color.FromRgb(255, 255, 255));

        BitmapFrame large = BitmapFrame.Create(new MemoryStream(DrawingExport.ToPng(drawing, new PlotterSettings { PaperWidth = 1000, PaperHeight = 500 }, 0.5, ink)));
        Check("png salvato: mai troppo grande", large is { PixelWidth: 6000, PixelHeight: 3000 }, $"{large.PixelWidth} × {large.PixelHeight}");
    }

    private static void Examples()
    {
        Check("esempi: nomi diversi", Sample.All.Select(sample => sample.Name).Distinct().Count() == Sample.All.Count);
        foreach (Sample sample in Sample.All)
        {
            var file = (VectorFile)DrawingSource.Load(sample.Path);
            Check($"esempio {sample.FileName}: niente di dimenticato", file.Warning == null, file.Warning);
            Check($"esempio {sample.FileName}: si riconosce", Sample.Find(sample.Path.ToUpperInvariant()) == sample);
            var options = new DrawingOptions { IsRealSize = sample.IsRealSize };
            PlotDrawing drawing = file.Place(options, Sheet);
            Check($"esempio {sample.FileName}: sta sul foglio proposto", DrawingLayout.FindSizeProblem(drawing, Sheet) == null && !drawing.IsEmpty,
                $"{drawing.Width:0.0} × {drawing.Height:0.0}");
        }
        Check("esempi: un altro file non lo è", Sample.Find(Path.Combine(Path.GetTempPath(), "calibrazione.svg")) == null);

        // The ruler is only useful if it is exact
        var ruler = (VectorFile)DrawingSource.Load(Sample.All.Single(sample => sample.FileName.StartsWith("righello")).Path);
        VectorPath square = ruler.Place(new DrawingOptions { IsRealSize = true }, Sheet).Strokes.MaxBy(stroke => stroke.TotalLength)!;
        (double Left, double Top, double Right, double Bottom) side = Bounds(new[] { square });
        Near("righello: 100 mm di larghezza", side.Right - side.Left, 100, 0.011);
        Near("righello: 100 mm di altezza", side.Bottom - side.Top, 100, 0.011);
    }

    private static void RequestsToOpen()
    {
        Check("apertura: niente in attesa", OpenRequest.Take() == null);
        OpenRequest.Leave(@"C:\disegni\prova è.svg");
        Check("apertura: il file lasciato dalla seconda copia", OpenRequest.Take() == @"C:\disegni\prova è.svg");
        Check("apertura: si prende una volta sola", OpenRequest.Take() == null);
        string path = Path.Combine(DataFolder.Path, "open.json");
        File.WriteAllText(path, "{\"Path\":\"C:\\\\vecchio.svg\",\"AskedAt\":\"2020-01-01T00:00:00Z\"}");
        Check("apertura: una richiesta vecchia non torna", OpenRequest.Take() == null && !File.Exists(path));
        File.WriteAllText(path, "{rotto");
        Check("apertura: richiesta illeggibile", OpenRequest.Take() == null);
        File.Delete(path);
    }

    private static void SymbolsOfPen()
    {
        const string symbols = "≤≥≈≠√∞¹©®ΔΣΦΩαβγδθλπσμµτφω⌀∅½¼¾′″";
        List<string> missing = StrokeFont.Instance.FindMissing(symbols).ToList();
        Check("penna: simboli dei disegni tecnici", missing.Count == 0, string.Join(" ", missing));
        Check("penna: diverso, con la sua barra", StrokeFont.Instance.Write("≠").Count == StrokeFont.Instance.Write("=").Count + 1);
        IsWithin("penna: diverso, della stessa larghezza", StrokeFont.Instance.Write("≠").Take(2), 0, 7, 8.5, 11);
        foreach (char symbol in "≤≥≈√∞ΔΣΦΩαβγδθλπσµτφω©®")
        {
            (double Left, double Top, double Right, double Bottom) box = Bounds(StrokeFont.Instance.Write(symbol.ToString()));
            bool isInRow = box is { Left: > -0.01, Top: > -0.5, Bottom: < 18.5 } && box.Right <= StrokeFont.Instance.Measure(symbol.ToString()) + 0.01;
            Check($"penna: {symbol} sta nella riga", isInRow, box);
        }
    }

    private static readonly Regex ColorRegex = new(@"x:Key=""(\w+)""\s+Color=""#(?:[0-9A-Fa-f]{2})?([0-9A-Fa-f]{6})""");

    /// <summary>The two themes have the same colors, and what is written with them can be read.</summary>
    private static void ThemeColors()
    {
        string folder = Path.Combine(FindRepository(), "src", "SparkXPenPlotter", "Themes");
        Dictionary<string, int> dark = ReadColors(Path.Combine(folder, "Colors.Dark.xaml"));
        Dictionary<string, int> light = ReadColors(Path.Combine(folder, "Colors.Light.xaml"));
        Check("temi: gli stessi colori in tutti e due", dark.Count > 20 && dark.Keys.Order().SequenceEqual(light.Keys.Order()),
            string.Join(" ", dark.Keys.Except(light.Keys).Concat(light.Keys.Except(dark.Keys))));

        const string backgrounds = "WindowBrush PanelBrush SideBrush";
        (string Text, string Places)[] pairs =
        {
            ("TextBrush", backgrounds + " ButtonBrush ButtonHoverBrush InvalidBrush"), ("SoftTextBrush", backgrounds + " ButtonBrush"),
            ("MutedTextBrush", backgrounds), ("AccentBrush", "PanelBrush"), ("AttentionBrush", "PanelBrush"), ("BedTextBrush", "PanelBrush"),
            ("OnColorBrush", "PrimaryBrush PrimaryHoverBrush WarningBrush DangerBrush DangerHoverBrush PlotterModeBrush PrintingModeBrush OtherModeBrush")
        };
        foreach ((string theme, Dictionary<string, int> colors) in new[] { ("scuro", dark), ("chiaro", light) })
        {
            foreach ((string text, string places) in pairs)
            {
                foreach (string place in places.Split(' '))
                {
                    double contrast = FindContrast(colors.GetValueOrDefault(text), colors.GetValueOrDefault(place));
                    Check($"tema {theme}: {text} si legge su {place}", contrast >= 4.5, FormattableString.Invariant($"{contrast:0.00}"));
                }
            }
        }
    }

    private static string FindRepository()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "SparkXPenPlotter.sln"))) folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("la cartella del progetto");
    }

    private static Dictionary<string, int> ReadColors(string path) => ColorRegex.Matches(File.ReadAllText(path))
        .ToDictionary(match => match.Groups[1].Value, match => Convert.ToInt32(match.Groups[2].Value, 16));

    /// <summary>From 1, the same color, to 21, black on white: the rule of the accessible pages.</summary>
    private static double FindContrast(int first, int second)
    {
        static double FindLight(int color)
        {
            static double Straighten(int channel)
            {
                double value = channel / 255.0;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Straighten(color >> 16 & 255) + 0.7152 * Straighten(color >> 8 & 255) + 0.0722 * Straighten(color & 255);
        }
        double a = FindLight(first);
        double b = FindLight(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
}
