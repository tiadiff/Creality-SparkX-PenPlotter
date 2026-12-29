using System.IO;

namespace SparkXPenPlotter.Services;

/// <summary>A drawing that comes with the app, ready to be tried.</summary>
/// <param name="Use">What it is for, in two words.</param>
/// <param name="IsRealSize">Whether it only makes sense at the size it was made for.</param>
public sealed record Sample(string FileName, string Name, string Use, string Description, bool IsRealSize = false)
{
    private static readonly string Folder = System.IO.Path.Combine(AppContext.BaseDirectory, "samples");

    /// <summary>The first one is also what is seen the first time the app is opened.</summary>
    public static readonly IReadOnlyList<Sample> All = new Sample[]
    {
        new("calibrazione.svg", "Disegno di prova", "per cominciare",
            "Un quadrato, un cerchio e una stella: pochi tratti per vedere se tutto funziona."),
        new("prova_penna.svg", "Prova della penna", "linee e lettere",
            "Linee sempre più vicine, cerchi e lettere sempre più piccoli: fa vedere fin dove arriva la penna montata.", IsRealSize: true),
        new("righello_100mm.svg", "Righello", "misure giuste",
            "Un quadrato con le tacche ogni millimetro: misuralo con un righello vero per controllare che 100 mm siano 100 mm.", IsRealSize: true),
        new("registro_colori.svg", "Registro dei colori", "tre penne",
            "Mirini di tre colori uno sopra l'altro: fanno vedere se le penne cambiate a mano vanno a finire nello stesso punto.", IsRealSize: true),
        new("barca.svg", "Barca a vela", "forme da riempire",
            "Forme colorate, con una sopra l'altra: per provare il tratteggio, il pieno e il disegno a più colori."),
        new("piastra_forata.dxf", "Piastra forata", "DXF in scala 1:1",
            "Un disegno tecnico con fori, assi e quote, come quelli che escono da un CAD.", IsRealSize: true)
    };

    public string Path => System.IO.Path.Combine(Folder, FileName);

    /// <summary>Null when the file is not one of these.</summary>
    public static Sample? Find(string path) => All.FirstOrDefault(sample => sample.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
}
