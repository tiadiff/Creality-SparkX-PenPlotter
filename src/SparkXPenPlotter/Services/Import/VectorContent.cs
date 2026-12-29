using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>What there is to draw in a file made of lines.</summary>
/// <param name="Shapes">The areas with something inside, in the order they are painted.</param>
/// <param name="TextCount">How many visible texts cannot be drawn. The same for the images.</param>
/// <param name="MissingFonts">The texts that need them are written with another one.</param>
/// <param name="MillimetersPerUnit">How long a unit of the coordinates is on paper, at the size the file asks for.</param>
public sealed record VectorContent(
    List<VectorPath> Lines, List<Shape> Shapes, int TextCount, int ImageCount, IReadOnlyList<string> MissingFonts,
    double MillimetersPerUnit = VectorContent.SvgUnit)
{
    /// <summary>The pixel of the SVG files (mm).</summary>
    public const double SvgUnit = 25.4 / 96;

    /// <summary>The characters that the pen cannot write.</summary>
    public IReadOnlyList<string> MissingCharacters { get; init; } = Array.Empty<string>();

    /// <summary>The objects that are left out, with the names the CAD programs give them.</summary>
    public IReadOnlyList<string> UnknownObjects { get; init; } = Array.Empty<string>();

    /// <summary>Whether something is on layers that are not shown.</summary>
    public bool HasHiddenLayers { get; init; }
}
