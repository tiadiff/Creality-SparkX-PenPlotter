using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>The drawing for other programs: the whole sheet seen from above, at its real size.</summary>
public static class DrawingExport
{
    private const double MillimetersPerInch = 25.4;
    private const double UnitsPerMillimeter = 96 / MillimetersPerInch; // Those of WPF
    private const double Dpi = 300;
    private const double MaxPixels = 6000; // Of the longest side
    private const int StrokesPerPart = 500; // WPF is slow with too many lines in the same geometry

    /// <summary>One line for each stroke, in the order in which they are drawn.</summary>
    /// <param name="lineWidth">The one of the tip (mm).</param>
    /// <param name="color">The one of the pen: the strokes are all of the same one, and no longer have it.</param>
    public static string ToSvg(PlotDrawing drawing, PlotterSettings settings, double lineWidth, int color, string title)
    {
        string width = Format(settings.PaperWidth);
        string height = Format(settings.PaperHeight);
        var svg = new StringBuilder();
        svg.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        svg.AppendLine($"""<svg xmlns="http://www.w3.org/2000/svg" width="{width}mm" height="{height}mm" viewBox="0 0 {width} {height}">""");
        svg.AppendLine($"  <title>{SecurityElement.Escape(title)}</title>");
        svg.AppendLine($"""  <g fill="none" stroke="#{color:x6}" stroke-width="{Format(lineWidth)}" stroke-linecap="round" stroke-linejoin="round">""");
        foreach (VectorPath stroke in drawing.Strokes)
        {
            IEnumerable<string> points = stroke.Select(pt => FindPlace(pt, settings)).Select(place => $"{Format(place.X)},{Format(place.Y)}");
            svg.AppendLine($"""    <path d="M{string.Join(" L", points)}"/>""");
        }
        svg.AppendLine("  </g>");
        svg.AppendLine("</svg>");
        return svg.ToString();
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>From the bed to the sheet, where Y goes down from the edge at the back (mm).</summary>
    private static Point FindPlace(Point2D pt, PlotterSettings settings) =>
        new(pt.X - settings.PaperCorner.X, settings.PaperCorner.Y + settings.PaperHeight - pt.Y);

    /// <summary>A picture that is printed at the real size.</summary>
    /// <param name="lineWidth">The one of the tip (mm).</param>
    /// <param name="color">The one of the pen.</param>
    public static byte[] ToPng(PlotDrawing drawing, PlotterSettings settings, double lineWidth, int color)
    {
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(UnitsPerMillimeter, UnitsPerMillimeter));
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, settings.PaperWidth, settings.PaperHeight));
            Pen pen = CreatePen(color, lineWidth);
            foreach (VectorPath[] part in drawing.Strokes.Chunk(StrokesPerPart)) context.DrawGeometry(null, pen, CreateGeometry(part, settings));
        }

        double dpi = Math.Min(Dpi, MaxPixels * MillimetersPerInch / Math.Max(settings.PaperWidth, settings.PaperHeight));
        int CountPixels(double millimeters) => (int)Math.Round(millimeters / MillimetersPerInch * dpi);
        var bitmap = new RenderTargetBitmap(
            CountPixels(settings.PaperWidth), CountPixels(settings.PaperHeight), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = new MemoryStream();
        encoder.Save(file);
        return file.ToArray();
    }

    private static Pen CreatePen(int color, double width)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
        return new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
    }

    private static StreamGeometry CreateGeometry(IEnumerable<VectorPath> strokes, PlotterSettings settings)
    {
        var geometry = new StreamGeometry();
        using StreamGeometryContext context = geometry.Open();
        foreach (VectorPath stroke in strokes)
        {
            context.BeginFigure(FindPlace(stroke[0], settings), isFilled: false, isClosed: false);
            context.PolyLineTo(stroke.Skip(1).Select(pt => FindPlace(pt, settings)).ToList(), isStroked: true, isSmoothJoin: false);
        }
        return geometry;
    }
}
