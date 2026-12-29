using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

// The drawings of the CAD programs
public static partial class UnitTests
{
    #region Writing a DXF

    /// <summary>
    /// A DXF made of rows like "LINE|10=0|20=0|11=10|21=5": the kind of an object and then its codes with their values. In the
    /// header a row is "$INSUNITS|70=1".
    /// </summary>
    private static byte[] MakeDxf(string entities, string blocks = "", string tables = "", string header = "", Encoding? encoding = null)
    {
        var text = new StringBuilder();
        void Add(string code, string value) => text.Append(code.PadLeft(3)).Append("\r\n").Append(value).Append("\r\n");
        void AddSection(string name, string rows, string code)
        {
            Add("0", "SECTION");
            Add("2", name);
            foreach (string row in rows.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = Regex.Split(row, @"\|(?=\d+=)"); // A text can have a | of its own
                Add(code, parts[0]);
                foreach (string part in parts.Skip(1)) Add(part[..part.IndexOf('=')], part[(part.IndexOf('=') + 1)..]);
            }
            Add("0", "ENDSEC");
        }

        AddSection("HEADER", header, "9");
        AddSection("TABLES", tables, "0");
        AddSection("BLOCKS", blocks, "0");
        AddSection("ENTITIES", entities, "0");
        Add("0", "EOF");
        return (encoding ?? new UTF8Encoding(false)).GetBytes(text.ToString());
    }

    private static VectorContent ReadDxf(string entities, string blocks = "", string tables = "", string header = "") =>
        DxfParser.Parse(MakeDxf(entities, blocks, tables, header));

    /// <summary>The box around the lines, with Y that goes down as in an SVG.</summary>
    private static void IsWithin(string name, IEnumerable<VectorPath> lines, double left, double top, double right, double bottom, double tolerance = 0.01)
    {
        (double Left, double Top, double Right, double Bottom) found = Bounds(lines);
        bool isOk = Math.Abs(found.Left - left) <= tolerance && Math.Abs(found.Top - top) <= tolerance &&
            Math.Abs(found.Right - right) <= tolerance && Math.Abs(found.Bottom - bottom) <= tolerance;
        Check(name, isOk, FormattableString.Invariant($"{found} invece di ({left}, {top}, {right}, {bottom})"));
    }

    private static bool IsSame(IReadOnlyList<VectorPath> first, IReadOnlyList<VectorPath> second, double tolerance = 1e-6) =>
        first.Count == second.Count && first.Zip(second).All(pair => pair.First.Count == pair.Second.Count &&
            pair.First.Zip(pair.Second).All(points => points.First.DistanceTo(points.Second) <= tolerance));

    private static bool IsClosed(VectorPath line) => line[0] == line[^1];

    #endregion

    private static void DxfCurves()
    {
        VectorPath line = ReadDxf("LINE|10=0|20=0|11=10|21=5").Lines.Single();
        Check("dxf: linea, con Y verso l'alto", line.SequenceEqual(new[] { new Point2D(0, 0), new Point2D(10, -5) }), string.Join(" ", line));

        VectorPath circle = ReadDxf("CIRCLE|10=30|20=40|40=10").Lines.Single();
        Check("dxf: cerchio chiuso", IsClosed(circle), circle.Count);
        Check("dxf: punti del cerchio sulla circonferenza", circle.TrueForAll(pt => Math.Abs(pt.DistanceTo(new Point2D(30, -40)) - 10) < 1e-9));
        Near("dxf: cerchio senza angoli che si vedano", circle.TotalLength, 20 * Math.PI, 0.02);

        VectorPath arc = ReadDxf("ARC|10=0|20=0|40=10|50=350|51=10").Lines.Single();
        Near("dxf: arco a cavallo di zero", arc.TotalLength, 20 * Math.PI / 180 * 10, 0.001);
        Near("dxf: arco dalla parte giusta", arc.Min(pt => pt.X), 10 * Math.Cos(10 * Math.PI / 180), 1e-6);
        IsWithin("dxf: quarto di cerchio in alto a destra", ReadDxf("ARC|10=0|20=0|40=10|50=0|51=90").Lines, 0, -10, 10, 0);
        Check("dxf: arco di un giro intero", IsClosed(ReadDxf("ARC|10=0|20=0|40=10|50=0|51=360").Lines.Single()));

        IsWithin("dxf: ellisse", ReadDxf("ELLIPSE|10=0|20=0|11=20|21=0|40=0.5|41=0|42=6.283185307").Lines, -20, -10, 20, 10);
        IsWithin("dxf: ellisse in piedi", ReadDxf("ELLIPSE|10=0|20=0|11=0|21=20|40=0.5|41=0|42=6.283185307").Lines, -10, -20, 10, 20);
        IsWithin("dxf: mezza ellisse sopra", ReadDxf("ELLIPSE|10=0|20=0|11=20|21=0|40=0.5|41=0|42=3.141592654").Lines, -20, -10, 20, 0);

        VectorPath dot = ReadDxf("POINT|10=3|20=4").Lines.Single();
        Check("dxf: punto", dot.Count == 2 && dot[0] == new Point2D(3, -4) && IsClosed(dot), dot.Count);
        Check("dxf: punti invisibili", ReadDxf("POINT|10=3|20=4", header: "$PDMODE|70=1").Lines.Count == 0);

        // Four points with nothing else along the curve: a Bézier
        VectorPath curve = ReadDxf(
            "SPLINE|71=3|40=0|40=0|40=0|40=0|40=1|40=1|40=1|40=1|10=0|20=0|10=0|20=30|10=40|20=30|10=40|20=0").Lines.Single();
        var middle = new Point2D(20, -22.5); // (0 + 3 · 0 + 3 · 40 + 40) / 8 and (0 + 3 · 30 + 3 · 30 + 0) / 8
        Check("dxf: spline dal primo all'ultimo punto", curve[0] == new Point2D(0, 0) && curve[^1] == new Point2D(40, 0), $"{curve[0]} {curve[^1]}");
        Check("dxf: spline a metà", curve.Min(pt => pt.DistanceTo(middle)) < 1e-6, curve.Min(pt => pt.DistanceTo(middle)));

        VectorPath quarter = ReadDxf(
            "SPLINE|71=2|40=0|40=0|40=0|40=1|40=1|40=1|41=1|41=0.70710678118|41=1|10=10|20=0|10=10|20=10|10=0|20=10").Lines.Single();
        Check("dxf: spline con i pesi, un quarto di cerchio", quarter.TrueForAll(pt => Math.Abs(pt.DistanceTo(default) - 10) < 1e-6));

        var stops = new[] { new Point2D(0, 0), new Point2D(10, -10), new Point2D(20, 0), new Point2D(30, -5) };
        VectorPath through = ReadDxf("SPLINE|71=3|74=4|11=0|21=0|11=10|21=10|11=20|21=0|11=30|21=5").Lines.Single();
        Check("dxf: spline che passa per i punti", stops.All(stop => through.Exists(pt => pt.DistanceTo(stop) < 1e-6)));
        Check("dxf: spline senza spigoli", FindSharpestTurn(through) < 15, FindSharpestTurn(through));

        foreach ((int unit, double size) in new[] { (0, 1.0), (1, 25.4), (4, 1.0), (5, 10.0), (6, 1000.0) })
        {
            Near($"dxf: unità {unit}", ReadDxf("LINE|10=0|20=0|11=1|21=0", header: $"$INSUNITS|70={unit}").MillimetersPerUnit, size);
        }
    }

    /// <summary>In degrees.</summary>
    private static double FindSharpestTurn(VectorPath line)
    {
        double sharpest = 0;
        for (int i = 2; i < line.Count; i++)
        {
            double before = Math.Atan2(line[i - 1].Y - line[i - 2].Y, line[i - 1].X - line[i - 2].X);
            double after = Math.Atan2(line[i].Y - line[i - 1].Y, line[i].X - line[i - 1].X);
            sharpest = Math.Max(sharpest, Math.Abs(Math.IEEERemainder(after - before, 2 * Math.PI)));
        }
        return sharpest * 180 / Math.PI;
    }

    private static void DxfPolylines()
    {
        VectorPath square = ReadDxf("LWPOLYLINE|90=4|70=1|10=0|20=0|10=10|20=0|10=10|20=10|10=0|20=10").Lines.Single();
        Check("dxf: polilinea chiusa", square.Count == 5 && IsClosed(square), square.Count);
        Near("dxf: giro della polilinea", square.TotalLength, 40);
        Check("dxf: polilinea aperta", ReadDxf("LWPOLYLINE|90=3|70=0|10=0|20=0|10=10|20=0|10=10|20=10").Lines.Single().Count == 3);

        // Half a circle that turns to the left goes below the line from its start to its end
        IsWithin("dxf: lato curvo a sinistra", ReadDxf("LWPOLYLINE|90=2|70=0|10=0|20=0|42=1|10=10|20=0").Lines, 0, 0, 10, 5);
        IsWithin("dxf: lato curvo a destra", ReadDxf("LWPOLYLINE|90=2|70=0|10=0|20=0|42=-1|10=10|20=0").Lines, 0, -5, 10, 0);
        VectorPath round = ReadDxf("LWPOLYLINE|90=2|70=1|10=0|20=0|42=1|10=10|20=0|42=1").Lines.Single();
        Near("dxf: due lati curvi fanno un cerchio", round.TotalLength, 10 * Math.PI, 0.01);

        string corners = "VERTEX|10=0|20=0|42=1\nVERTEX|10=10|20=0\nVERTEX|10=10|20=10\nSEQEND";
        Check("dxf: polilinea di una volta", IsSame(
            ReadDxf($"POLYLINE|66=1|70=0\n{corners}").Lines,
            ReadDxf("LWPOLYLINE|90=3|70=0|10=0|20=0|42=1|10=10|20=0|10=10|20=10").Lines));
        Check("dxf: gli oggetti dopo una polilinea sono a parte", ReadDxf($"POLYLINE|66=1|70=0\n{corners}\nLINE|10=0|20=0|11=1|21=1").Lines.Count == 2);

        // What is seen from behind, as after a mirror
        IsWithin("dxf: cerchio visto da dietro", ReadDxf("CIRCLE|10=30|20=5|40=5|210=0|220=0|230=-1").Lines, -35, -10, -25, 0);
        IsWithin("dxf: linea vista da dietro, che ha già le sue coordinate",
            ReadDxf("LINE|10=30|20=5|11=40|21=5|210=0|220=0|230=-1").Lines, 30, -5, 40, -5);

        string cube = string.Join("\n",
            "POLYLINE|66=1|70=64|71=4|72=1",
            "VERTEX|10=0|20=0|70=192", "VERTEX|10=10|20=0|70=192", "VERTEX|10=10|20=10|70=192", "VERTEX|10=0|20=10|70=192",
            "VERTEX|10=0|20=0|70=128|71=1|72=2|73=-3|74=4", "SEQEND");
        Check("dxf: superficie a facce, senza il lato nascosto", ReadDxf(cube).Lines.Count == 3, ReadDxf(cube).Lines.Count);
        Check("dxf: faccia nello spazio", ReadDxf("3DFACE|10=0|20=0|11=10|21=0|12=10|22=10|13=0|23=10|70=2").Lines.Count == 3);
    }

    private static void DxfBlocks()
    {
        const string arrow = "BLOCK|2=FRECCIA|10=1|20=1\nLINE|8=0|10=1|20=1|11=2|21=1\nENDBLK\n";
        IsWithin("dxf: blocco girato e ingrandito",
            ReadDxf("INSERT|2=FRECCIA|10=10|20=20|41=2|42=2|50=90", arrow).Lines, 10, -22, 10, -20);
        IsWithin("dxf: blocco specchiato", ReadDxf("INSERT|2=freccia|10=10|20=20|41=-1", arrow).Lines, 9, -20, 10, -20);

        List<VectorPath> grid = ReadDxf("INSERT|2=FRECCIA|10=0|20=0|70=3|71=2|44=5|45=7", arrow).Lines;
        Check("dxf: blocco ripetuto", grid.Count == 6, grid.Count);
        IsWithin("dxf: file e colonne di un blocco", grid, 0, -7, 11, 0);
        IsWithin("dxf: file e colonne girate con il blocco",
            ReadDxf("INSERT|2=FRECCIA|10=0|20=0|50=90|70=3|71=2|44=5|45=7", arrow).Lines, -7, -11, 0, 0);

        const string nested = arrow + "BLOCK|2=COPPIA|10=0|20=0\nINSERT|2=FRECCIA|10=0|20=0\nINSERT|2=FRECCIA|10=0|20=5\nENDBLK\n";
        IsWithin("dxf: blocco dentro un blocco", ReadDxf("INSERT|2=COPPIA|10=100|20=0|41=2|42=2", nested).Lines, 100, -10, 102, 0);

        const string endless = "BLOCK|2=A|10=0|20=0\nLINE|10=0|20=0|11=1|21=0\nINSERT|2=A|10=1|20=0\nENDBLK\n";
        int depth = ReadDxf("INSERT|2=A|10=0|20=0", endless).Lines.Count;
        Check("dxf: un blocco che contiene se stesso finisce", depth is > 0 and < 100, depth);
        VectorContent manyInside = ReadDxf("LINE|10=0|20=0|11=1|21=0\nINSERT|2=MANCA|10=0|20=0");
        Check("dxf: blocco che non c'è", manyInside.Lines.Count == 1 && manyInside.UnknownObjects.SequenceEqual(new[] { "INSERT" }),
            $"{manyInside.Lines.Count} {string.Join(" ", manyInside.UnknownObjects)}");
        const string explosive = "BLOCK|2=A|10=0|20=0\nINSERT|2=A|10=1|20=0\nINSERT|2=A|10=2|20=0\nENDBLK\n";
        Fails("dxf: troppi oggetti uno dentro l'altro", "troppi oggetti", () => ReadDxf("INSERT|2=A|10=0|20=0", explosive));

        // The color and the layer of what is inside can be those of the block
        const string layers = "LAYER|2=Rossi|62=1\nLAYER|2=Blu|62=5\n";
        const string dressed = "BLOCK|2=B|10=0|20=0\nLINE|8=0|10=0|20=0|11=1|21=0\nLINE|8=0|62=0|10=0|20=1|11=1|21=1\nLINE|8=Blu|10=0|20=2|11=1|21=2\nENDBLK\n";
        int[] colors = ReadDxf("INSERT|2=B|8=Rossi|62=3|10=0|20=0", dressed, layers).Lines.ConvertAll(line => line.Color).ToArray();
        Check("dxf: colori dentro un blocco", colors.SequenceEqual(new[] { 0xff0000, 0x00ff00, 0x0000ff }), string.Join(" ", colors.Select(c => c.ToString("x6"))));

        const string label = "BLOCK|2=T|10=0|20=0\nLINE|10=0|20=0|11=1|21=0\nATTDEF|1=vuoto|2=NOME|40=5|10=0|20=0\nENDBLK\n";
        List<VectorPath> plain = ReadDxf("INSERT|2=T|10=0|20=0", label).Lines;
        List<VectorPath> named = ReadDxf("INSERT|2=T|66=1|10=0|20=0\nATTRIB|1=HI|2=NOME|40=5|10=0|20=10\nSEQEND", label).Lines;
        Check("dxf: attributo di un blocco", plain.Count == 1 && named.Count == 1 + StrokeFont.Instance.Write("HI").Count, $"{plain.Count} {named.Count}");

        const string dimension = "BLOCK|2=*D1|10=0|20=0\nLINE|10=0|20=5|11=30|21=5\nTEXT|1=30|40=3|10=12|20=6\nENDBLK\n";
        VectorContent withPicture = ReadDxf("DIMENSION|2=*D1|10=0|20=5", dimension);
        Check("dxf: quota con il suo disegno", withPicture.Lines.Count > 2 && withPicture.UnknownObjects.Count == 0, withPicture.Lines.Count);
        Check("dxf: quota senza disegno", ReadDxf("LINE|10=0|20=0|11=1|21=0\nDIMENSION|10=0|20=5").UnknownObjects.SequenceEqual(new[] { "DIMENSION" }));
        Check("dxf: riferimento a un altro file",
            ReadDxf("LINE|10=0|20=0|11=1|21=0\nINSERT|2=X|10=0|20=0", "BLOCK|2=X|70=4|10=0|20=0\nENDBLK\n").UnknownObjects.SequenceEqual(new[] { "XREF" }));
    }

    private static void Fails(string name, string expected, Action action)
    {
        try
        {
            action();
            Check(name, false, "nessun errore");
        }
        catch (DrawingException ex)
        {
            Check(name, ex.Message.Contains(expected), ex.Message);
        }
    }

    private static void DxfLayersAndColors()
    {
        const string line = "|10=0|20=0|11=1|21=0";
        int FindColor(string entity, string tables = "") => ReadDxf(entity, tables: tables).Lines.Single().Color;
        const string red = "LAYER|2=Rossi|62=1\n";
        Check("dxf: colore del livello", FindColor($"LINE|8=Rossi{line}", red) == 0xff0000);
        Check("dxf: colore proprio", FindColor($"LINE|8=Rossi|62=5{line}", red) == 0x0000ff);
        Check("dxf: colore scritto per intero", FindColor($"LINE|8=Rossi|62=5|420=1193046{line}", red) == 0x123456);
        Check("dxf: il bianco dello schermo è il nero del foglio", FindColor($"LINE|62=7{line}") == 0 && FindColor($"LINE|420=16777215{line}") == 0);
        Check("dxf: colori della ruota", DxfColor.Find(10) == 0xff0000 && DxfColor.Find(30) == 0xff7f00 && DxfColor.Find(90) == 0x00ff00 && DxfColor.Find(170) == 0x0000ff,
            $"{DxfColor.Find(10):x6} {DxfColor.Find(30):x6} {DxfColor.Find(90):x6} {DxfColor.Find(170):x6}");
        Check("dxf: ogni numero ha un colore", Enumerable.Range(-300, 700).All(number => DxfColor.Find(number) is >= 0 and <= 0xffffff));

        foreach ((string name, string layer) in new[]
        {
            ("spento", "LAYER|2=Via|62=-1"), ("congelato", "LAYER|2=Via|62=1|70=1"), ("che non si stampa", "LAYER|2=Via|62=1|290=0")
        })
        {
            VectorContent content = ReadDxf($"LINE|8=Via{line}\nLINE|8=0{line}", tables: layer);
            Check($"dxf: livello {name}", content.Lines.Count == 1 && content.HasHiddenLayers, content.Lines.Count);
        }
        Check("dxf: Defpoints non si stampa mai", ReadDxf($"LINE|8=defpoints{line}").Lines.Count == 0);
        Check("dxf: oggetto invisibile", ReadDxf($"LINE|60=1{line}\nLINE{line}").Lines.Count == 1);

        // Dashes of 2 with spaces of 1
        const string dashed = "LTYPE|2=TRATTI|73=2|40=3|49=2|49=-1\nLAYER|2=Assi|6=Tratti\n";
        List<VectorPath> ReadDashes(string entity, string header = "") => ReadDxf(entity, tables: dashed, header: header).Lines;
        List<VectorPath> dashes = ReadDashes("LINE|6=TRATTI|10=0|20=0|11=100|21=0");
        Check("dxf: tratteggio", dashes.Count is 33 or 34, dashes.Count);
        Check("dxf: un tratto a entrambi i capi", dashes[0][0].X == 0 && dashes[^1][^1].X == 100, $"{dashes[0][0]} {dashes[^1][^1]}");
        Near("dxf: spazi del tratteggio", dashes[1][0].X - dashes[0][^1].X, 1, 1e-6);
        Check("dxf: tratteggio del livello", IsSame(dashes, ReadDashes("LINE|8=Assi|10=0|20=0|11=100|21=0")));
        int doubled = ReadDashes("LINE|6=TRATTI|10=0|20=0|11=100|21=0", "$LTSCALE|40=2").Count;
        int halved = ReadDashes("LINE|6=TRATTI|48=0.5|10=0|20=0|11=100|21=0").Count;
        Check("dxf: scala dei tratteggi", doubled is 16 or 17 && halved is 66 or 67, $"{doubled} {halved}");
        Check("dxf: linea troppo corta per un tratteggio", ReadDashes("LINE|6=TRATTI|10=0|20=0|11=3|21=0").Count == 1);
        Check("dxf: tratteggio troppo fitto per la penna", ReadDashes("LINE|6=TRATTI|10=0|20=0|11=3000|21=0").Count == 1);
        List<VectorPath> frame = ReadDashes("LWPOLYLINE|6=TRATTI|90=4|70=1|10=0|20=0|10=30|20=0|10=30|20=30|10=0|20=30");
        Check("dxf: tratteggio intero negli angoli", new[] { new Point2D(0, 0), new Point2D(30, 0), new Point2D(30, -30), new Point2D(0, -30) }
            .All(corner => frame.Count(dash => dash.Exists(pt => pt.DistanceTo(corner) < 1e-6)) == 2));
    }

    private static void DxfHatches()
    {
        const string square = "72=0|73=1|93=4|10=0|20=0|10=20|20=0|10=20|20=20|10=0|20=20|97=0";
        const string hole = "72=0|73=1|93=4|10=5|20=5|10=15|20=5|10=15|20=15|10=5|20=15|97=0";
        VectorContent solid = ReadDxf($"HATCH|62=1|2=SOLID|70=1|71=0|91=2|92=3|{square}|92=2|{hole}|75=0|76=1|98=0");
        Check("dxf: campitura piena con un buco", solid.Shapes.Single() is { Count: 2, IsEvenOdd: true, Color: 0xff0000 }, solid.Shapes.Count);
        VectorContent covered = ReadDxf($"HATCH|2=SOLID|70=1|71=0|91=2|92=3|{square}|92=2|{hole}|75=2|76=1|98=0");
        Check("dxf: campitura che non guarda i buchi", covered.Shapes.Single().Count == 1, covered.Shapes.Single().Count);

        // Horizontal lines, one every 4
        string MakePattern(string borders, int count, string family) => $"HATCH|2=RIGHE|70=0|71=0|91={count}|{borders}|75=0|76=1|52=0|41=1|77=0|78=1|{family}|98=0";
        List<VectorPath> rows = ReadDxf(MakePattern($"92=3|{square}", 1, "53=0|43=0|44=2|45=0|46=4|79=0")).Lines;
        Check("dxf: campitura a righe", rows.Select(row => Math.Round(-row[0].Y, 6)).Order().SequenceEqual(new[] { 2.0, 6, 10, 14, 18 }), rows.Count);
        Check("dxf: righe da un bordo all'altro", rows.TrueForAll(row => Math.Abs(row.TotalLength - 20) < 1e-6));
        List<VectorPath> split = ReadDxf(MakePattern($"92=3|{square}|92=2|{hole}", 2, "53=0|43=0|44=2|45=0|46=4|79=0")).Lines;
        Check("dxf: righe interrotte dal buco", split.Count == 5 + 3, split.Count);
        Near("dxf: lunghezza delle righe interrotte", split.Sum(row => row.TotalLength), 5 * 20 - 3 * 10, 1e-6);
        List<VectorPath> slanted = ReadDxf(MakePattern($"92=3|{square}", 1, "53=45|43=0|44=0|45=-2.828427|46=2.828427|79=0")).Lines;
        Check("dxf: righe inclinate", slanted.TrueForAll(row => Math.Abs(row[0].X - row[1].X + row[0].Y - row[1].Y) < 1e-6) && slanted.Count == 7, slanted.Count);
        List<VectorPath> dashes = ReadDxf(MakePattern($"92=3|{square}", 1, "53=0|43=0|44=2|45=0|46=4|79=2|49=3|49=-2")).Lines;
        Check("dxf: righe tratteggiate", dashes.Count == 5 * 4 && dashes.TrueForAll(dash => Math.Abs(dash.TotalLength - 3) < 1e-6), dashes.Count);
        Check("dxf: righe troppo fitte diventano un pieno",
            ReadDxf(MakePattern($"92=3|{square}", 1, "53=0|43=0|44=0|45=0|46=0.001|79=0")).Shapes.Count == 1);

        // A border made of two arcs: the angles of what turns to the right are written the other way
        const string circle = "92=1|93=2|72=2|10=0|20=0|40=10|50=0|51=180|73=1|72=2|10=0|20=0|40=10|50=180|51=360|73=1|97=0";
        VectorContent round = ReadDxf($"HATCH|2=SOLID|70=1|71=0|91=1|{circle}|75=0|76=1|98=0");
        IsWithin("dxf: bordo fatto di archi", round.Lines, -10, -10, 10, 10);
        Near("dxf: giro del bordo", round.Lines.Single().TotalLength, 20 * Math.PI, 0.03);
        const string turned = "92=1|93=2|72=1|10=-10|20=0|11=10|21=0|72=2|10=0|20=0|40=10|50=180|51=360|73=0|97=0";
        IsWithin("dxf: arco del bordo verso destra", ReadDxf($"HATCH|2=SOLID|70=1|71=0|91=1|{turned}|75=0|76=1|98=0").Lines, -10, -10, 10, 0);

        VectorContent trace = ReadDxf("SOLID|10=0|20=0|11=10|21=0|12=0|22=10|13=10|23=10");
        Near("dxf: solido, con gli ultimi due angoli scambiati", trace.Lines.Single().TotalLength, 40);
        Check("dxf: le campiture stanno sotto le linee",
            ReadDxf($"LINE|10=0|20=0|11=1|21=1\nHATCH|2=SOLID|70=1|71=0|91=1|92=3|{square}|75=0|76=1|98=0").Shapes.Single().First == 0);
    }

    private static void DxfTexts()
    {
        // The letter H has no parts below the line, and it is as wide as its two stems
        double width = StrokeFont.Instance.Measure("H") * 7 / 14;
        IsWithin("dxf: testo", ReadDxf("TEXT|1=H|40=7|10=10|20=20").Lines, 10, -27, 10 + width, -20);
        IsWithin("dxf: testo al centro", ReadDxf("TEXT|1=H|40=7|10=0|20=0|11=10|21=20|72=1").Lines, 10 - width / 2, -27, 10 + width / 2, -20);
        IsWithin("dxf: testo a destra, in alto", ReadDxf("TEXT|1=H|40=7|10=0|20=0|11=10|21=20|72=2|73=3").Lines, 10 - width, -20, 10, -13);
        IsWithin("dxf: testo a metà altezza", ReadDxf("TEXT|1=H|40=7|10=0|20=0|11=10|21=20|72=1|73=2").Lines, 10 - width / 2, -23.5, 10 + width / 2, -16.5);
        IsWithin("dxf: testo in verticale", ReadDxf("TEXT|1=H|40=7|10=10|20=20|50=90").Lines, 3, -20 - width, 10, -20);
        IsWithin("dxf: testo stretto", ReadDxf("TEXT|1=H|40=7|41=0.5|10=10|20=20").Lines, 10, -27, 10 + width / 2, -20);
        IsWithin("dxf: testo adattato fra due punti", ReadDxf("TEXT|1=HH|40=7|10=0|20=0|11=40|21=0|72=5").Lines, 0, -7, 40, 0);
        IsWithin("dxf: testo allineato fra due punti",
            ReadDxf("TEXT|1=H|40=7|10=0|20=0|11=0|21=19|72=3").Lines, -28, -19, 0, 0);
        IsWithin("dxf: testo allo specchio", ReadDxf("TEXT|1=H|40=7|71=2|10=10|20=20").Lines, 10 - width, -27, 10, -20);

        List<VectorPath> Write(string text) => ReadDxf($"TEXT|40=14|10=0|20=0|1={text}").Lines;
        Check("dxf: simbolo del diametro", IsSame(Write("%%c10"), Write("Ø10")) && IsSame(Write("⌀10"), Write("Ø10")));
        Check("dxf: gradi e più o meno", IsSame(Write("45%%d %%P0.1"), Write("45° ±0.1")));
        Check("dxf: sottolineato", IsSame(Write("%%uCiao%%u"), Write("Ciao")));
        Check("dxf: percento e codici", IsSame(Write("5%%%"), Write("5%")) && IsSame(Write("%%065"), Write("A")) && IsSame(Write(@"\U+00C8"), Write("È")));

        List<VectorPath> Read(string text, string more = "") => ReadDxf($"MTEXT|40=14|10=0|20=0{more}|1={text}").Lines;
        IsWithin("dxf: testo su più righe", Read(@"HH\PHH"), 0, 0, StrokeFont.Instance.Measure("HH"), 14 + 14 * 5.0 / 3);
        (double Left, double Top, double Right, double Bottom) center = Bounds(Read(@"HH\PHH", "|71=5"));
        Near("dxf: testo attorno al suo centro, X", center.Left + center.Right, 0, 1e-6);
        Near("dxf: testo attorno al suo centro, Y", center.Top + center.Bottom, 0, 1e-6);
        IsWithin("dxf: testo sopra il punto", Read("HH", "|71=7"), 0, -14, StrokeFont.Instance.Measure("HH"), 0);
        IsWithin("dxf: direzione di un testo", Read("H", "|11=0|21=1"), 0, -StrokeFont.Instance.Measure("H"), 14, 0);
        Check("dxf: caratteri e colori dentro il testo", IsSame(Read(@"{\fArial|b0|i0;\C1;Ci\Lao\l}"), Read("Ciao")));
        Check("dxf: spazi e caratteri speciali", IsSame(Read(@"a\~b\\c\{d\}"), Read("a b")) == false && IsSame(Read(@"a\~b"), Read("a b")));
        Check("dxf: frazioni", IsSame(Read(@"\S1/2;"), Read("1/2")) && IsSame(Read(@"\S1#2;"), Read("1/2")) && IsSame(Read(@"\S+0.1^ -0.1;"), Read("+0.1/-0.1")));
        IsWithin("dxf: altezza scritta nel testo", Read(@"\H7;H"), 0, 0, StrokeFont.Instance.Measure("H") / 2, 7);
        IsWithin("dxf: altezza in proporzione", Read(@"{\H0.5x;H}"), 0, 0, StrokeFont.Instance.Measure("H") / 2, 7);
        double oneWord = StrokeFont.Instance.Measure("HHHH");
        IsWithin("dxf: a capo quando la riga è piena", Read("HHHH HHHH", FormattableString.Invariant($"|41={oneWord}")), 0, 0, oneWord, 14 + 14 * 5.0 / 3);
        Check("dxf: testo lungo, in più pezzi", IsSame(ReadDxf("MTEXT|40=14|10=0|20=0|3=Ci|1=ao").Lines, Read("Ciao")));

        VectorContent strange = ReadDxf("TEXT|1=A漢|40=5|10=0|20=0");
        Check("dxf: caratteri che la penna non sa scrivere", strange.MissingCharacters.SequenceEqual(new[] { "漢" }), string.Join(" ", strange.MissingCharacters));
    }

    private static void DxfFiles()
    {
        const string text = "TEXT|1=perché è così|40=5|10=0|20=0";
        List<VectorPath> expected = ReadDxf(text).Lines;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        List<VectorPath> ReadIn(int codePage, string content, string name) =>
            DxfParser.Parse(MakeDxf(content, header: $"$DWGCODEPAGE|3={name}", encoding: Encoding.GetEncoding(codePage))).Lines;
        Check("dxf: caratteri di Windows", IsSame(ReadIn(1252, text, "ANSI_1252"), expected));
        Check("dxf: caratteri di un'altra lingua", IsSame(
            ReadIn(1250, "TEXT|1=łódź|40=5|10=0|20=0", "ANSI_1250"), ReadDxf("TEXT|1=łódź|40=5|10=0|20=0").Lines));
        Check("dxf: caratteri che non si sa quali siano", ReadIn(1252, text, "SCONOSCIUTI").Count == expected.Count);

        Fails("dxf: binario", "binario", () => DxfParser.Parse(Encoding.ASCII.GetBytes("AutoCAD Binary DXF\r\n\u001a\0")));
        Fails("dxf: un DWG con un altro nome", "DWG", () => DxfParser.Parse(Encoding.ASCII.GetBytes("AC1032\0\0\0")));
        Fails("dxf: non è un DXF", "non è quello di un DXF", () => DxfParser.Parse(Encoding.ASCII.GetBytes("ciao\r\na tutti\r\n")));
        Fails("dxf: vuoto", "non è quello di un DXF", () => DxfParser.Parse(Array.Empty<byte>()));

        byte[] whole = MakeDxf(string.Join("\n", Enumerable.Range(0, 100).Select(i => $"LINE|10={i}|20=0|11={i}|21=5")));
        Check("dxf: un file interrotto si legge fin dove arriva", DxfParser.Parse(whole[..(whole.Length / 2)]).Lines.Count is > 30 and < 70);
        Check("dxf: commenti", ReadDxf("LINE|999=nota|10=0|20=0|999=altra|11=1|21=1").Lines.Count == 1);

        const string onSheet = "LINE|67=1|10=0|20=0|11=1|21=0\nLINE|67=1|10=0|20=0|11=2|21=0";
        Check("dxf: con il modello, i fogli non si disegnano", ReadDxf($"LINE|10=0|20=0|11=1|21=1\n{onSheet}").Lines.Count == 1);
        Check("dxf: senza il modello, si disegna il foglio", ReadDxf(onSheet).Lines.Count == 2);
        Check("dxf: immagini contate", ReadDxf("LINE|10=0|20=0|11=1|21=1\nIMAGE|10=0|20=0").ImageCount == 1);
        VectorContent strange = ReadDxf("LINE|10=0|20=0|11=1|21=1\n3DSOLID|1=dati\nXLINE|10=0|20=0|11=1|21=0");
        Check("dxf: oggetti che la penna non può seguire", strange.UnknownObjects.SequenceEqual(new[] { "3DSOLID" }) && strange.Lines.Count == 1,
            string.Join(" ", strange.UnknownObjects));

        // The same number of things as those of another program that reads the same file: see tools/make_samples.py
        byte[] plate = File.ReadAllBytes(Sample.All.Single(sample => sample.FileName.EndsWith(".dxf")).Path);
        VectorContent content = DxfParser.Parse(plate);
        Check("dxf: l'esempio si legge tutto", content.UnknownObjects.Count + content.MissingCharacters.Count + content.ImageCount == 0);

        // Nothing written by mistake in a file may stop the program
        var random = new Random(7);
        int failed = 0;
        string? problem = null;
        for (int attempt = 0; attempt < 600; attempt++)
        {
            byte[] damaged = (byte[])plate.Clone();
            for (int change = random.Next(1, 12); change > 0; change--)
            {
                int place = random.Next(damaged.Length);
                damaged[place] = random.Next(3) switch
                {
                    0 => (byte)random.Next(256),
                    1 => (byte)"0123456789.-"[random.Next(12)],
                    _ => damaged[random.Next(damaged.Length)]
                };
            }
            try
            {
                VectorContent read = DxfParser.Parse(damaged);
                if (!read.Lines.TrueForAll(line => line.TrueForAll(pt => double.IsFinite(pt.X) && double.IsFinite(pt.Y)))) problem = "punti che non esistono";
            }
            catch (DrawingException)
            {
                failed++;
            }
            catch (Exception ex)
            {
                problem = $"{attempt}: {ex}";
            }
        }
        Check("dxf: file danneggiato", problem == null && failed < 600, problem ?? $"{failed} rifiutati");
    }
}
