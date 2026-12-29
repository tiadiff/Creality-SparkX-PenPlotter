using System.IO;
using System.IO.Compression;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>A file that cannot be drawn. The message is written for the user.</summary>
public sealed class DrawingException(string message, Exception? cause = null) : Exception(message, cause);

/// <summary>
/// What is drawn: a file, which is read only once, or a text. The result is kept: a setting that does not change it does not
/// make the work start again.
/// </summary>
public abstract class DrawingSource
{
    public static readonly string[] VectorExtensions = { ".svg", ".svgz", ".dxf" };
    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic" };

    private const int AllColors = -1;

    private readonly Dictionary<int, PlotDrawing> _drawings = new(); // For each color
    private object? _placement; // The options and settings used for them

    /// <summary>Null when it does not come from a file.</summary>
    public virtual string? Path => null;

    public abstract string Name { get; }

    /// <summary>Suggested for the files made from this drawing, without the extension.</summary>
    public abstract string FileName { get; }

    /// <summary>What is missing from the drawing, written for the user. Null when nothing is.</summary>
    public virtual string? Warning => null;

    /// <summary>Whether it has something that can be filled.</summary>
    public virtual bool HasShapes => false;

    /// <summary>The pens it needs, from the lightest. Empty when it has no colors.</summary>
    public virtual IReadOnlyList<PenColor> GetPens(DrawingOptions options) => Array.Empty<PenColor>();

    /// <summary>When the version that has been read was saved.</summary>
    public DateTime? FileTime { get; private init; }

    /// <summary>What the copies on the sheet are, with their number, written for the user.</summary>
    public virtual string DescribeCopies(DrawingOptions options) => $"{options.CopyCount} copie";

    /// <summary>What to do when there is no line to draw, written for the user.</summary>
    public abstract string GetEmptyAdvice(DrawingOptions options);

    /// <summary>When a file was saved the last time. Null while it does not exist.</summary>
    public static DateTime? FindFileTime(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <exception cref="DrawingException">The file cannot be used.</exception>
    public static DrawingSource Load(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        bool isImage = ImageExtensions.Contains(extension);
        if (!isImage && !VectorExtensions.Contains(extension)) throw new DrawingException(DescribeUnsupported(name, extension));

        DateTime? time = FindFileTime(path); // First: what is saved while it is being read comes later
        VectorContent content;
        try
        {
            if (isImage) return new ImageFile(path, ImageVectorizer.LoadGrayscale(path)) { FileTime = time };

            content = extension == ".dxf" ? DxfParser.Parse(File.ReadAllBytes(path)) : SvgParser.ParseSvg(ReadText(path));
        }
        catch (DrawingException ex)
        {
            throw new DrawingException($"{name} non si può usare. {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new DrawingException($"{name} non esiste più: è stato spostato o eliminato.", ex);
        }
        catch (NotSupportedException ex) when (isImage)
        {
            // These two need an extension that Windows may not have. For the others it is the content that is wrong
            throw new DrawingException(extension is ".webp" or ".heic"
                ? $"Windows non sa leggere {name}: salvalo come PNG o JPG."
                : $"{name} non è un'immagine, o è danneggiato: aprilo con un altro programma e salvalo di nuovo come PNG o JPG.", ex);
        }
        catch (Exception ex)
        {
            throw new DrawingException($"Impossibile leggere {name}: il file è danneggiato o in uso. ({ex.Message})", ex);
        }

        if (content.Lines.Count > 0) return new VectorFile(path, content) { FileTime = time };
        throw new DrawingException($"{name} non contiene linee da disegnare. {VectorFile.DescribeSkipped(content)}".TrimEnd());
    }

    /// <summary>What to do with the files of the programs that have a format of their own.</summary>
    private static string DescribeUnsupported(string name, string extension) => extension switch
    {
        ".dwg" => $"{name} è un DWG, che solo il CAD sa leggere: aprilo lì e salvalo come DXF.",
        ".ai" or ".cdr" or ".eps" or ".pdf" or ".ps" or ".afdesign" or ".odg" or ".vsdx" or ".emf" or ".wmf" =>
            $"{name} non si può leggere così com'è: aprilo nel programma di grafica ed esportalo come SVG.",
        ".stl" or ".step" or ".stp" or ".3mf" or ".obj" or ".igs" or ".iges" or ".fcstd" or ".f3d" or ".sldprt" =>
            $"{name} è un modello 3D: per disegnarne una vista esportala dal CAD come DXF o SVG.",
        ".gcode" or ".nc" => $"{name} è già pronto per la stampante. Qui si apre il disegno da cui è nato.",
        _ => $"{name} ha un formato non supportato: sono accettati i disegni SVG e DXF, e le immagini PNG, JPG, BMP, GIF e TIF."
    };

    /// <summary>The SVG files can also be compressed.</summary>
    private static string ReadText(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        bool isCompressed = data is [0x1f, 0x8b, ..];
        Stream stream = new MemoryStream(data);
        using var reader = new StreamReader(isCompressed ? new GZipStream(stream, CompressionMode.Decompress) : stream);
        return reader.ReadToEnd();
    }

    /// <summary>Returns the same drawing as before when nothing that changes it has been modified.</summary>
    public PlotDrawing Place(DrawingOptions options, PlotterSettings settings)
    {
        object placement = (options with { Color = null }, settings.BedWidth, settings.BedHeight,
            settings.PaperWidth, settings.PaperHeight, settings.SafetyMargin);
        if (!placement.Equals(_placement)) _drawings.Clear();
        _placement = placement;

        int color = options.Color ?? AllColors;
        if (!_drawings.TryGetValue(color, out PlotDrawing? drawing))
        {
            drawing = Draw(options, settings);
            _drawings.Add(color, drawing);
        }
        return drawing;
    }

    protected abstract PlotDrawing Draw(DrawingOptions options, PlotterSettings settings);
}
