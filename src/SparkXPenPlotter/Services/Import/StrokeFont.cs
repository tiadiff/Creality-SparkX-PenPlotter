using System.Text;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter.Services;

/// <summary>A way to write letters. Whatever the font, a capital letter is 14 units high and stands on Y = 14.</summary>
public interface ILettering
{
    double LineHeight { get; }

    double Measure(string row);

    /// <summary>The strokes of a row that begins at X = 0.</summary>
    List<VectorPath> Write(string row);

    /// <summary>The characters that would be left out.</summary>
    IEnumerable<string> FindMissing(string text);
}

/// <summary>
/// Letters as a pen writes them, made of single strokes. The letters of a common font are areas to fill instead: a pen can
/// only go around them.
/// </summary>
public sealed class StrokeFont : ILettering
{
    private const double Spacing = 3.2; // Between two letters
    private const double SpaceWidth = 5.5;
    private const double AccentGap = 1.5;

    private const string RingBefore = "M8 9.5A4 4.5 0 0 0 0 9.5A4 4.5 0 0 0 8 9.5"; // Of the letters with the stem on the right
    private const string RingAfter = "M0 9.5A4 4.5 0 0 1 8 9.5A4 4.5 0 0 1 0 9.5";
    private const string CapitalO = "M6 0A6 7 0 0 0 6 14A6 7 0 0 0 6 0";
    private const string SmallO = "M4 5A4 4.5 0 0 0 4 14A4 4.5 0 0 0 4 5";
    private const string CapitalS = "M9 2.4C8.2 0.9 6.8 0 4.9 0C2.3 0 0.5 1.5 0.5 3.6C0.5 8.2 9.5 5.6 9.5 10.3C9.5 12.5 7.6 14 4.9 14C2.6 14 0.9 13 0 11.2";
    private const string Heart = "M6 13.5C-2 7.5 -0.5 1.5 3 1.5C4.8 1.5 6 3 6 4.2C6 3 7.2 1.5 9 1.5C12.5 1.5 14 7.5 6 13.5";
    private const string Star = "M7 0L8.57 4.84H13.66L9.54 7.83L11.11 12.66L7 9.67L2.89 12.66L4.46 7.83L0.34 4.84H5.43Z";

    // Written as the path of an SVG. Small letters go from 5 to 14 and, below the line, to 18
    private static readonly Dictionary<char, string> Shapes = new()
    {
        ['A'] = "M0 14L5.5 0L11 14M1.96 9H9.04",
        ['B'] = "M0 7H5.5A3.5 3.5 0 0 0 5.5 0H0V14H6A3.5 3.5 0 0 0 6 7H5.5",
        ['C'] = "M11 3.13A6 7 0 1 0 11 10.87",
        ['D'] = "M0 0V14H4A7 7 0 0 0 4 0Z",
        ['E'] = "M9 0H0V14H9M0 7H7",
        ['F'] = "M9 0H0V14M0 7H7",
        ['G'] = "M11 3.13A6 7 0 1 0 12 7H7",
        ['H'] = "M0 0V14M9.5 0V14M0 7H9.5",
        ['I'] = "M0 0V14",
        ['J'] = "M6 0V10.5A3 3.5 0 0 1 0 10.5",
        ['K'] = "M0 0V14M9 0L0 8.5M3.3 5.38L9.5 14",
        ['L'] = "M0 0V14H8",
        ['M'] = "M0 14V0L6 9L12 0V14",
        ['N'] = "M0 14V0L9.5 14V0",
        ['O'] = CapitalO,
        ['P'] = "M0 14V0H5.5A4 4 0 0 1 5.5 8H0",
        ['Q'] = CapitalO + "M7.5 10L12 15",
        ['R'] = "M0 14V0H5.5A3.75 3.75 0 0 1 5.5 7.5H0M5 7.5L9.5 14",
        ['S'] = CapitalS,
        ['T'] = "M0 0H10M5 0V14",
        ['U'] = "M0 0V9A4.75 5 0 0 0 9.5 9V0",
        ['V'] = "M0 0L5.5 14L11 0",
        ['W'] = "M0 0L3.5 14L7 2L10.5 14L14 0",
        ['X'] = "M0 0L9.5 14M9.5 0L0 14",
        ['Y'] = "M0 0L5 7.5L10 0M5 7.5V14",
        ['Z'] = "M0 0H9.5L0 14H9.5",

        ['a'] = RingBefore + "M8 5V14",
        ['b'] = "M0 0V14" + RingAfter,
        ['c'] = "M7.2 6.8A4 4.5 0 1 0 7.2 12.2",
        ['d'] = RingBefore + "M8 0V14",
        ['e'] = "M0 9.5H8A4 4.5 0 1 0 7.2 12.2",
        ['f'] = "M5.5 0H5A2.5 3 0 0 0 2.5 3V14M0 5H5.5",
        ['g'] = RingBefore + "M8 5V14.5A4 3.5 0 0 1 0.8 16.6",
        ['h'] = "M0 0V14M0 9A3.5 4 0 0 1 7 9V14",
        ['i'] = "M0 5V14M0 1V1.8",
        ['ı'] = "M0 5V14",
        ['j'] = "M3 5V15A2.5 3 0 0 1 0.5 18H0M3 1V1.8",
        ['k'] = "M0 0V14M6.5 5L0 10.5M2.4 8.47L7 14",
        ['l'] = "M0 0V11.5A2.5 2.5 0 0 0 2.5 14",
        ['m'] = "M0 5V14M0 8.5A3 3.5 0 0 1 6 8.5V14M6 8.5A3 3.5 0 0 1 12 8.5V14",
        ['n'] = "M0 5V14M0 9A3.5 4 0 0 1 7 9V14",
        ['o'] = SmallO,
        ['p'] = "M0 5V18" + RingAfter,
        ['q'] = RingBefore + "M8 5V18",
        ['r'] = "M0 5V14M0 9.5C0 6.5 2 5 4.5 5.2",
        ['s'] = "M6.4 6.6C5.9 5.6 4.9 5 3.5 5C1.7 5 0.4 5.9 0.4 7.3C0.4 10.3 6.8 8.6 6.8 11.6C6.8 13.1 5.4 14 3.5 14C1.8 14 0.6 13.3 0 12.1",
        ['t'] = "M2.5 1V11.5A2.5 2.5 0 0 0 5 14H5.5M0 5H5.5",
        ['u'] = "M7 5V14M0 5V10A3.5 4 0 0 0 7 10",
        ['v'] = "M0 5L4 14L8 5",
        ['w'] = "M0 5L2.75 14L5.5 6.5L8.25 14L11 5",
        ['x'] = "M0 5L7 14M7 5L0 14",
        ['y'] = "M0 5L4 14M8 5L2.5 17.2C2.2 17.8 1.7 18 1 18H0.3",
        ['z'] = "M0 5H6.5L0 14H6.5",

        ['0'] = "M4.25 0A4.25 7 0 0 0 4.25 14A4.25 7 0 0 0 4.25 0",
        ['1'] = "M0 3L4 0V14",
        ['2'] = "M0.3 3.6C0.5 1.4 2 0 4.2 0C6.5 0 8.1 1.5 8.1 3.7C8.1 7 0 9.5 0 14H8.5",
        ['3'] = "M0.4 2.6C1 1 2.3 0 4.1 0C6.4 0 7.9 1.4 7.9 3.4C7.9 5.4 6.4 6.7 4.2 6.7H3M4.2 6.7C6.8 6.7 8.5 8 8.5 10.3C8.5 12.5 6.7 14 4.1 14C2 14 0.6 13 0 11.2",
        ['4'] = "M6.5 14V0L0 9.5H9",
        ['5'] = "M7.6 0H1.2L0.6 6.2C1.5 5.4 2.8 5 4.1 5C6.7 5 8.5 6.8 8.5 9.4C8.5 12.1 6.6 14 4 14C2 14 0.6 13.1 0 11.5",
        ['6'] = "M7.4 1.8C6.7 0.6 5.7 0 4.5 0C1.7 0 0 3 0 7.8V9.3A4.25 4.7 0 0 0 8.5 9.3A4.25 4.7 0 0 0 0 9.3",
        ['7'] = "M0 0H8.5L3 14",
        ['8'] = "M4.25 6.5A3.4 3.25 0 0 0 4.25 0A3.4 3.25 0 0 0 4.25 6.5A4.25 3.75 0 0 0 4.25 14A4.25 3.75 0 0 0 4.25 6.5",
        ['9'] = "M1.1 12.2C1.8 13.4 2.8 14 4 14C6.8 14 8.5 11 8.5 6.2V4.7A4.25 4.7 0 0 0 0 4.7A4.25 4.7 0 0 0 8.5 4.7",
        ['²'] = "M0.15 1.8C0.25 0.7 1 0 2.1 0C3.25 0 4.05 0.75 4.05 1.85C4.05 3.5 0 4.75 0 7H4.25",
        ['³'] = "M0.2 1.3C0.5 0.5 1.15 0 2.05 0C3.2 0 3.95 0.7 3.95 1.7C3.95 2.7 3.2 3.35 2.1 3.35H1.5M2.1 3.35C3.4 3.35 4.25 4 4.25 5.15C4.25 6.25 3.35 7 2.05 7C1 7 0.3 6.5 0 5.6",

        ['.'] = "M0 13.2V14",
        [','] = "M0.8 13.2V14L0 16.4",
        [':'] = "M0 6V6.8M0 13.2V14",
        [';'] = "M0.8 6V6.8M0.8 13.2V14L0 16.4",
        ['!'] = "M0 0V9.5M0 13.2V14",
        ['¡'] = "M0 4V4.8M0 8.5V18",
        ['?'] = "M0 3.4C0.2 1.3 1.6 0 3.7 0C5.9 0 7.4 1.4 7.4 3.5C7.4 6.6 3.6 6.4 3.6 9.5M3.6 13.2V14",
        ['¿'] = "M7.4 14.6C7.2 16.7 5.8 18 3.7 18C1.5 18 0 16.6 0 14.5C0 11.4 3.8 11.6 3.8 8.5M3.8 4.8V4",
        ['\''] = "M0 0V3.5",
        ['"'] = "M0 0V3.5M2.5 0V3.5",
        ['`'] = "M0 0L2.4 2.6",
        ['('] = "M3 -1C-1 4 -1 11 3 16",
        [')'] = "M0 -1C4 4 4 11 0 16",
        ['['] = "M3.5 -1H0V16H3.5",
        [']'] = "M0 -1H3.5V16H0",
        ['{'] = "M3.5 -1C0.5 -1 2.5 7.5 0 7.5C2.5 7.5 0.5 16 3.5 16",
        ['}'] = "M0 -1C3 -1 1 7.5 3.5 7.5C1 7.5 3 16 0 16",
        ['/'] = "M6 -1L0 15",
        ['\\'] = "M0 -1L6 15",
        ['|'] = "M0 -1V16",
        ['-'] = "M0 9H5",
        ['–'] = "M0 9H8",
        ['—'] = "M0 9H13",
        ['_'] = "M0 16H9",
        ['·'] = "M0 8.6V9.4",
        ['•'] = "M1.5 7.5A1.5 1.5 0 0 0 1.5 10.5A1.5 1.5 0 0 0 1.5 7.5",

        ['+'] = "M4.5 4.5V13.5M0 9H9",
        ['='] = "M0 7H8.5M0 11H8.5",
        ['×'] = "M0 5.5L7 12.5M7 5.5L0 12.5",
        ['÷'] = "M0 9H9M4.5 5V5.8M4.5 12.2V13",
        ['±'] = "M4.5 3V11M0 7H9M0 14H9",
        ['<'] = "M8 4.5L0 9L8 13.5",
        ['>'] = "M0 4.5L8 9L0 13.5",
        ['~'] = "M0 10C1.5 7.5 3.5 7.5 4.5 9C5.5 10.5 7.5 10.5 9 8",
        ['^'] = "M0 5L3.5 0L7 5",
        ['*'] = "M3.5 0V7M0.5 1.75L6.5 5.25M6.5 1.75L0.5 5.25",
        ['%'] = "M9.5 0L1 14M2.5 0A2.5 3 0 0 0 2.5 6A2.5 3 0 0 0 2.5 0M8 8A2.5 3 0 0 0 8 14A2.5 3 0 0 0 8 8",
        ['°'] = "M2.2 0A2.2 2.2 0 0 0 2.2 4.4A2.2 2.2 0 0 0 2.2 0",
        ['º'] = "M2.2 0A2.2 2.6 0 0 0 2.2 5.2A2.2 2.6 0 0 0 2.2 0M0 7.2H4.4",
        ['ª'] = "M4.4 2.6A2.2 2.6 0 0 0 0 2.6A2.2 2.6 0 0 0 4.4 2.6M4.4 0V5.2M0 7.2H4.4",
        ['«'] = "M4 5.5L0 9L4 12.5M8.5 5.5L4.5 9L8.5 12.5",
        ['»'] = "M0 5.5L4 9L0 12.5M4.5 5.5L8.5 9L4.5 12.5",

        ['#'] = "M4 0L2 14M8.5 0L6.5 14M1 4.7H10.5M0 9.3H9.5",
        ['&'] = "M10 14L2.4 4.6C1.2 3 1.8 0 4.4 0C7 0 7.6 2.8 5.8 4.6C4 6.4 0 7.2 0 10.4C0 12.6 1.7 14 4 14C7.4 14 9.2 11.4 9.6 8",
        ['@'] = "M9.5 7.5A3 3.2 0 0 0 3.5 7.5A3 3.2 0 0 0 9.5 7.5M9.5 4.3V9A1.9 2 0 0 0 13.3 9V7A6.65 7 0 1 0 10.5 12.7",
        ['€'] = "M10.5 1.6A5.5 7 0 1 0 10.5 12.4M0 5.5H8M0 8.5H8",
        ['$'] = CapitalS + "M4.9 -2V16",
        ['£'] = "M8.5 2.6C8 1 6.9 0 5.3 0C3.3 0 2.2 1.6 2.2 3.8V9C2.2 11.5 1.5 13.2 0 14H9M0 7.5H6.5",
        ['µ'] = "M0 5V18M0 10A3.5 4 0 0 0 7 10M7 5V14",

        ['ß'] = "M0 14V3.5A3.5 3.5 0 0 1 7 3.5C7 5.5 4.5 6 4.5 7.5C4.5 9.2 8 9 8 11.5C8 13 6.8 14 5.3 14C4.4 14 3.7 13.8 3 13.3",
        ['ø'] = SmallO + "M7.6 3.8L0.4 15.2",
        ['Ø'] = CapitalO + "M10.8 -1L1.2 15",
        ['æ'] = RingBefore + "M8 9.5H16A4 4.5 0 1 0 15.2 12.2",
        ['Æ'] = "M15 0H7L0 14M8.5 0V14H15M8.5 7H13.5M2.5 9H8.5",
        ['œ'] = SmallO + "M8 9.5H16A4 4.5 0 1 0 15.2 12.2",
        ['Œ'] = "M15.5 0H6A6 7 0 0 0 6 14H15.5M8.5 0V14M8.5 7H14",

        ['≤'] = "M8 2L0 6L8 10M0 13.5H8",
        ['≥'] = "M0 2L8 6L0 10M0 13.5H8",
        ['≈'] = "M0 8C1.5 5.5 3.5 5.5 4.5 7C5.5 8.5 7.5 8.5 9 6M0 12.5C1.5 10 3.5 10 4.5 11.5C5.5 13 7.5 13 9 10.5",
        ['√'] = "M0 8.5L2 7.5L5 14L9 0H15",
        ['∞'] = "M7 9C5 6 4 5.5 3 5.5A3 3.5 0 0 0 3 12.5C4 12.5 5 12 7 9C9 6 10 5.5 11 5.5A3 3.5 0 0 1 11 12.5C10 12.5 9 12 7 9",
        ['¹'] = "M0 1.5L2 0V7",
        ['©'] = "M7 0A7 7 0 0 0 7 14A7 7 0 0 0 7 0M9.6 4.9A3.4 3.4 0 1 0 9.6 9.1",
        ['®'] = "M7 0A7 7 0 0 0 7 14A7 7 0 0 0 7 0M5 10.2V3.8H7.4A1.8 1.8 0 0 1 7.4 7.4H5M7.2 7.4L9.4 10.2",

        ['Δ'] = "M0 14L6 0L12 14Z",
        ['Σ'] = "M9 0H0L5.5 7L0 14H9",
        ['Φ'] = "M5.5 2.5A5.5 4.5 0 0 0 5.5 11.5A5.5 4.5 0 0 0 5.5 2.5M5.5 0V14",
        ['Ω'] = "M0 14H4V12.6A6 6.5 0 1 1 8 12.6V14H12",
        ['α'] = "M8.5 5C7.3 10 5.8 14 3.6 14A3.6 4.5 0 0 1 3.6 5C5.8 5 6.6 11 9 14",
        ['β'] = "M0 18V3.5A3.2 3.5 0 0 1 6.4 3.5C6.4 5.6 5 6.7 2.8 6.7C5.6 6.7 7.4 8.1 7.4 10.4C7.4 12.6 5.8 14 3.7 14C2 14 0.7 13.2 0 12",
        ['γ'] = "M0 5.4C2 4.2 3.2 8 4 12.5M8 5L4 12.5V18",
        ['δ'] = "M6.5 1.2C5.5 0.2 2 -0.3 2 2C2 4.2 7.6 5 7.6 9.8A3.8 4.2 0 0 1 0 9.8C0 7.2 1.8 5.6 4 5.6",
        ['θ'] = "M3.75 0A3.75 7 0 0 0 3.75 14A3.75 7 0 0 0 3.75 0M0 7H7.5",
        ['λ'] = "M0.5 0H1.5C2.6 0 3 0.8 3.4 2L7.8 14M4.25 4.3L0 14",
        ['π'] = "M0 5.5H9.5M2.6 5.5V14M6.8 5.5V12A2 2 0 0 0 8.8 14H9.4",
        ['σ'] = "M9.5 5H4A4 4.5 0 0 0 4 14A4 4.5 0 0 0 4 5",
        ['τ'] = "M0 5H7.5M3.75 5V11.5A2.5 2.5 0 0 0 6.25 14",
        ['φ'] = "M4.5 5A4.5 4.5 0 0 0 4.5 14A4.5 4.5 0 0 0 4.5 5M4.5 1.5V17.5",
        ['ω'] = "M1.6 5C0.4 6.5 0 8 0 9.8C0 12.4 1 14 2.6 14C4.4 14 5 12.4 5 9.5C5 12.4 5.6 14 7.4 14C9 14 10 12.4 10 9.8C10 8 9.6 6.5 8.4 5",

        ['♥'] = Heart,
        ['♡'] = Heart,
        ['★'] = Star,
        ['☆'] = Star,
        ['☺'] = "M7 0A7 7 0 0 0 7 14A7 7 0 0 0 7 0M4.7 4.2V5.6M9.3 4.2V5.6M3.3 8.6A4 4 0 0 0 10.7 8.6",
        ['✓'] = "M0 8L4 13L11 1",
        ['→'] = "M0 9H12M8 5L12 9L8 13",
        ['←'] = "M12 9H0M4 5L0 9L4 13",
        ['↑'] = "M4 14V1M0 5L4 1L8 5",
        ['↓'] = "M4 1V14M0 10L4 14L8 10"
    };

    // Added to the letter before them, at the middle: from this height up, or down for the ones below
    private static readonly Dictionary<char, string> MarksAbove = new()
    {
        ['\u0300'] = "M-1.6 -2.6L0.8 0",       // à
        ['\u0301'] = "M1.6 -2.6L-0.8 0",       // á
        ['\u0302'] = "M-2 0L0 -2.4L2 0",       // â
        ['\u0303'] = "M-2.6 -0.3C-1.4 -2.4 -0.4 -1.8 0.1 -1.1C0.6 -0.4 1.6 0 2.6 -2", // ã
        ['\u0304'] = "M-2.2 0H2.2",            // ā
        ['\u0306'] = "M-2.2 -2.2A2.2 2.2 0 0 0 2.2 -2.2", // ă
        ['\u0307'] = "M0 -0.8V0",              // ż
        ['\u0308'] = "M-1.8 -0.8V0M1.8 -0.8V0", // ä
        ['\u030A'] = "M0 -3A1.5 1.5 0 0 0 0 0A1.5 1.5 0 0 0 0 -3", // å
        ['\u030B'] = "M-0.6 -2.6L-2 0M2.4 -2.6L1 0", // ő
        ['\u030C'] = "M-2 -2.4L0 0L2 -2.4"     // č
    };

    private static readonly Dictionary<char, string> MarksBelow = new()
    {
        ['\u0327'] = "M0 0V1C2.2 1 2.2 4 0 4H-1.2", // ç
        ['\u0328'] = "M0 0C-2 1.5 -1.5 4 1 3.6",    // ą
        ['\u0338'] = "M2.2 -10L-2.2 0"              // ≠
    };

    private static readonly (string Text, string Drawn)[] Replacements =
    {
        ("\u00A0", " "), ("\u2009", " "), ("\u202F", " "), ("\t", "    "), ("…", "..."),
        ("‘", "'"), ("’", "'"), ("‚", ","), ("“", "\""), ("”", "\""), ("„", "\""), ("´", "'"),
        ("\u2010", "-"), ("\u2011", "-"), ("−", "–"), ("′", "'"), ("″", "\""),
        ("⌀", "Ø"), ("∅", "Ø"), ("∆", "Δ"), ("μ", "µ"), ("½", "1/2"), ("¼", "1/4"), ("¾", "3/4"),
        ("❤", "♥"), ("✔", "✓"), ("⭐", "★"), ("🙂", "☺"), ("😊", "☺"), ("😀", "☺"), ("😃", "☺"), ("😄", "☺"),
        ("\uFE0F", ""), ("\u200B", ""), ("\u200D", ""), ("\u00AD", "") // Not visible
    };

    /// <summary>The strokes begin at X = 0. The top is the one of the letter, without the marks above it.</summary>
    private sealed record Glyph(List<VectorPath> Strokes, double Width, double Top);

    // After the shapes: what is static is created in the order in which it is written
    private static readonly Dictionary<char, Glyph> Glyphs = Shapes.ToDictionary(shape => shape.Key, shape => ReadGlyph(shape.Value));

    private static readonly Dictionary<char, List<VectorPath>> Marks = MarksAbove.Concat(MarksBelow)
        .ToDictionary(shape => shape.Key, shape => SvgParser.ParsePathData(shape.Value));

    public static readonly StrokeFont Instance = new();

    public double LineHeight => 24;

    private StrokeFont() { }

    public double Measure(string row) => Write(row, null);

    public List<VectorPath> Write(string row)
    {
        var strokes = new List<VectorPath>();
        Write(row, strokes);
        return strokes;
    }

    public IEnumerable<string> FindMissing(string text) => Simplify(text).EnumerateRunes()
        .Where(rune => !Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune))
        .Where(rune => !rune.IsBmp || (!Glyphs.ContainsKey((char)rune.Value) && !Marks.ContainsKey((char)rune.Value)))
        .Select(rune => rune.ToString())
        .Distinct();

    /// <summary>Adds the strokes of a row, if there is where, and returns its width.</summary>
    private static double Write(string row, List<VectorPath>? strokes)
    {
        string simple = Simplify(row);
        double x = 0;
        double end = 0;
        Glyph? letter = null; // The one a mark is added to
        double letterX = 0;
        for (int i = 0; i < simple.Length; i++)
        {
            char character = simple[i];
            bool isMarked = i + 1 < simple.Length && MarksAbove.ContainsKey(simple[i + 1]);
            if (character == ' ')
            {
                x += SpaceWidth;
                end = x;
                letter = null;
            }
            else if (Marks.TryGetValue(character, out List<VectorPath>? mark))
            {
                if (letter == null) continue;
                double y = MarksBelow.ContainsKey(character) ? TextVectorizer.CapitalHeight : letter.Top - AccentGap;
                strokes?.AddRange(mark.Select(stroke => Move(stroke, letterX + letter.Width / 2, y)));
            }
            else if (Glyphs.TryGetValue(character == 'i' && isMarked ? 'ı' : character, out letter))
            {
                strokes?.AddRange(letter.Strokes.Select(stroke => Move(stroke, x, 0)));
                letterX = x;
                end = x + letter.Width;
                x = end + Spacing;
            }
        }
        return end;
    }

    /// <summary>The same text with the characters that have a shape: an accented letter becomes the letter and its accent.</summary>
    private static string Simplify(string text)
    {
        // Half of a character, which can come from a text cut in the middle, would stop Normalize
        var simple = new StringBuilder(string.Concat(text.EnumerateRunes()));
        foreach ((string special, string drawn) in Replacements) simple.Replace(special, drawn);
        return simple.ToString().Normalize(NormalizationForm.FormD);
    }

    private static Glyph ReadGlyph(string shape)
    {
        List<VectorPath> strokes = SvgParser.ParsePathData(shape);
        var bounds = new PlotDrawing(strokes);
        return new Glyph(strokes.Select(stroke => Move(stroke, -bounds.MinX, 0)).ToList(), bounds.Width, bounds.MinY);
    }

    private static VectorPath Move(VectorPath stroke, double x, double y) =>
        new(stroke.Select(point => new Point2D(point.X + x, point.Y + y)));
}
