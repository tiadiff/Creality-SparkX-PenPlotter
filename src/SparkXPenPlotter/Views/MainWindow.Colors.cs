using System.Windows.Controls;
using System.Windows.Media;
using SparkXPenPlotter.Models;

namespace SparkXPenPlotter;

// The colors: a drawing made with one pen after the other, on a sheet that stays where it is until the last one
public partial class MainWindow
{
    /// <summary>An entry of the list of colors. Without a color, all the lines are for the same pen.</summary>
    private sealed record ColorChoice(int? Rgb, string Name, bool IsDrawn = false)
    {
        public Brush? Brush => Rgb is int color
            ? new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color))
            : null;

        public override string ToString() => IsDrawn ? $"{Name} · già sul foglio" : Name;
    }

    private static readonly ColorChoice SinglePen = new(null, "Tutti insieme, con una penna sola");

    private string? _mountedPen; // The color of the pen on the printer. Null when it is not known

    private IReadOnlyList<PenColor> Pens => _source?.GetPens(_options) ?? Array.Empty<PenColor>();

    private bool HasColors => Pens.Count > 1;

    /// <summary>The pen for the lines to draw. Null when they are all made with the same one, whatever it is.</summary>
    private PenColor? ChosenPen => HasColors ? Pens.FirstOrDefault(pen => pen.Rgb == _options.Color) : null;

    /// <summary>The pens the drawing needs, in order. White is left out: on a white sheet it would not be seen.</summary>
    private IEnumerable<PenColor> NeededPens => Pens.Where(pen => !pen.IsWhite && HasLines(pen));

    /// <summary>With the shapes filled, those of a color can be covered by others or too small for the tip.</summary>
    private bool HasLines(PenColor pen)
    {
        if (_isPreparing || ChosenPen == null) return true; // Not known yet
        return pen == ChosenPen ? !Drawing.IsEmpty : Drawing.Others.Any(line => line.Color == pen.Rgb);
    }

    private string DrawingName => ChosenPen is PenColor pen ? $"{_source!.Name} ({pen.Name})" : _source?.Name ?? "";

    private void UpdateColorPanel()
    {
        Show(ColorPanel, HasColors);
        if (!HasColors) return;

        var choices = new List<ColorChoice> { SinglePen };
        choices.AddRange(Pens.Select(pen => new ColorChoice(pen.Rgb, Capitalize(pen.Name), IsOnSheet(pen))));
        if (CmbColor.ItemsSource is not IEnumerable<ColorChoice> shown || !shown.SequenceEqual(choices)) CmbColor.ItemsSource = choices;
        CmbColor.SelectedIndex = choices.FindIndex(choice => choice.Rgb == _options.Color);

        List<string> drawn = Pens.Where(IsOnSheet).Select(pen => pen.Name).ToList();
        TxtColorHint.Text =
            ChosenPen == null ? $"Il file ha {Pens.Count} colori. Per usare penne diverse sceglili uno alla volta, dal più chiaro al più scuro."
            : drawn.Count > 0 ? $"Già sul foglio: {JoinNames(drawn)}."
            : "Gli altri colori restano in grigio: il programma ti dice quando cambiare la penna.";
        Show(BtnNewSheet, HasColorsOnSheet && ActiveRun == null);
        Enable(BtnNewSheet, BusyProblem);
    }

    private static string Capitalize(string name) => char.ToUpper(name[0]) + name[1..];

    private static string JoinNames(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} e {names[^1]}";

    private void ChooseColor(int? color)
    {
        _options = _options with { Color = color };
        UpdateDrawing();
    }

    private void CmbColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUpdatingUi && CmbColor.SelectedItem is ColorChoice choice) ChooseColor(choice.Rgb);
    }

    #region Change of pen

    /// <summary>The pen to mount before going on. Null when the one mounted is right, or when it is not known.</summary>
    private PenColor? FindNextPen()
    {
        if (ChosenPen is not PenColor chosen) return null;

        PenColor? missing = NeededPens.FirstOrDefault(pen => !IsOnSheet(pen)) ?? NeededPens.FirstOrDefault();
        PenColor next = IsOnSheet(chosen) && missing != null ? missing : chosen;
        bool isMounted = next == chosen && (_mountedPen == null || _mountedPen == chosen.Name);
        return isMounted ? null : next;
    }

    /// <summary>Brings the pen aside, waits for the user to change it and goes on with the lines of its color.</summary>
    private async Task ChangePenAsync()
    {
        _isPreparingJob = true;
        UpdateUi();
        try
        {
            await _session.WaitForStepAsync();
            bool canMove = _session.ParkProblem == null; // Otherwise it is changed where it is
            if (canMove && !await RunAsync(() => _session.ParkAsync(_settings))) return;
            if (FindNextPen() is not PenColor pen) return;

            bool isNewSheet = IsSheetComplete;
            string sheet =
                isNewSheet ? "Togli il foglio finito e mettine uno nuovo allo stesso posto.\n\n"
                : HasColorsOnSheet ? "Il foglio deve restare dov'è, o i colori non combaceranno.\n\n" : "";
            bool isPenMounted = await ConfirmAsync($"Monta la penna: {pen.Name}",
                "Fissala più o meno alla stessa altezza di quella di prima: la punta deve restare sollevata dal foglio.\n\n" +
                $"{sheet}Poi dovrai abbassarla finché lo sfiora e registrare di nuovo il contatto.",
                "Penna montata");
            if (!isPenMounted) return;

            if (isNewSheet) _sheet.Clear();
            _mountedPen = pen.Name;
            ChooseColor(pen.Rgb);
            await _preparation; // The tip may have to go where the new lines begin
            await RunAsync(() => _session.ChangePenAsync(_settings, FindTouchTarget()));
            SavePreferences();
            KeepSheet();
        }
        finally
        {
            _isPreparingJob = false;
            UpdateUi();
        }
    }

    #endregion
}
