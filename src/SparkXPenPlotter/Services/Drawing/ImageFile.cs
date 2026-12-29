using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>A photograph or another image made of pixels.</summary>
public sealed class ImageFile(string path, GrayImage image) : DrawingSource
{
    private List<VectorPath> _lines = new();
    private object? _lineOptions; // Those used to find the lines in the image

    public override string Path => path;
    public override string Name => System.IO.Path.GetFileName(path);
    public override string FileName => System.IO.Path.GetFileNameWithoutExtension(path);

    public override string GetEmptyAdvice(DrawingOptions options) => options.Style == ImageStyle.Edges
        ? "Aumenta il dettaglio, accetta tratti più corti oppure scegli lo stile «Tratteggio»."
        : "L'immagine è bianca: aprine un'altra.";

    protected override PlotDrawing Draw(DrawingOptions options, PlotterSettings settings)
    {
        if (options.Style != ImageStyle.Edges)
        {
            // The distance between the lines depends on the tip: a smaller drawing has fewer of them
            (double width, double height) = DrawingLayout.GetSpace(options, settings);
            double size = options.SizePercent / 100.0;
            List<VectorPath> shades = ImageShader.Shade(image, options, width * size, height * size);
            return DrawingLayout.Place(shades, options, settings, exactScale: 1);
        }

        bool isMarker = options.Tip == PenTip.Marker;
        object lineOptions = (options.Threshold, isMarker);
        if (!lineOptions.Equals(_lineOptions))
        {
            _lines = ImageVectorizer.VectorizeImage(image, options.Threshold, isMarker);
            _lineOptions = lineOptions;
        }

        // The filter is for the specks of a photo: the other drawings are made as they are
        return DrawingLayout.Place(_lines, options, settings, options.MinStroke);
    }
}
