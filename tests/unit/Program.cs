using System.IO;
using System.Text;
using SparkXPenPlotter.Services;

/// <summary>
/// Without arguments: all the checks of the parts that need neither a window nor a printer. With "svg folder": the lines read
/// from each SVG file of the folder, to compare them with those of cli/pen_plotter.py. With "wizard number": the pages of one of
/// the random uses of the guided procedure. With "wizards first last": what goes wrong in many of them.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        DataFolder.Path = Path.Combine(AppContext.BaseDirectory, "SparkXPenPlotter");
        if (args.Length > 1 && args[0] == "svg") return PrintLines(args[1]);
        if (args.Length > 1 && args[0] == "wizard") return UnitTests.TellWizard(int.Parse(args[1]));
        if (args.Length > 2 && args[0] == "wizards") return UnitTests.TryWizards(int.Parse(args[1]), int.Parse(args[2]));
        return UnitTests.Run();
    }

    private static int PrintLines(string folder)
    {
        var results = new Dictionary<string, object>();
        foreach (string file in Directory.GetFiles(folder, "*.svg"))
        {
            VectorContent content = SvgParser.ParseSvg(File.ReadAllText(file));
            results[Path.GetFileName(file)] = new
            {
                lines = content.Lines.Select(line => line.Select(point => new[] { point.X, point.Y })),
                colors = content.Lines.Select(line => line.Color),
                texts = content.TextCount,
                images = content.ImageCount
            };
        }
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(results));
        return 0;
    }
}
