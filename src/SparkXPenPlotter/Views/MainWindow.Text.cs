using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

namespace SparkXPenPlotter;

// The text to draw in place of a file
public partial class MainWindow
{
    private const string PenLetters = "Penna · un solo tratto"; // First of the list, before the fonts of Windows

    private DrawingText _text = new();
    private List<string> _windowsFonts = new(); // Read a moment after the window has opened

    private void UpdateTextPanel()
    {
        Show(TextPanel, _source is WrittenText);
        if (_source is not WrittenText text) return;

        Show(SeriesPanel, _text.IsSeries);
        TxtSheet.Text =
            !text.IsSeries ? "Scrivi un testo su ogni riga."
            : SheetCount == 1 ? "I testi stanno tutti su questo foglio."
            : $"Foglio {SheetIndex + 1} di {SheetCount}: {text.DescribeSheet(SheetIndex, _options)}";
        Show(BtnPreviousSheet, SheetCount > 1);
        Show(BtnNextSheet, SheetCount > 1);
        Enable(BtnPreviousSheet, SheetIndex == 0 ? "Questo è il primo foglio." : null);
        Enable(BtnNextSheet, SheetIndex == SheetCount - 1 ? "Questo è l'ultimo foglio." : null);

        (double height, bool isSmall) = MeasureLetters();
        string advice = _text.IsWrapped ? "accorcia il testo o scegli una punta più sottile" : "prova «A capo automatico» o una punta più sottile";
        TxtTextHint.Text =
            Drawing.IsEmpty ? "" :
            isSmall ? $"Lettere alte {height:0.#} mm, poche per questa punta: {advice}." :
            $"Lettere alte {height:0} mm.";
        TxtTextHint.SetResourceReference(ForegroundProperty, isSmall ? "AttentionBrush" : "MutedTextBrush");
        Show(TxtTextHint, TxtTextHint.Text != "");
    }

    /// <summary>
    /// How tall the letters are on paper (mm), and whether they are too small: their lines would touch each other. Around the letters
    /// of Windows the pen goes twice, unless they are full.
    /// </summary>
    private (double Height, bool IsSmall) MeasureLetters()
    {
        double height = Drawing.Scale * TextVectorizer.CapitalHeight;
        double readable = _options.TipWidth * (_text.Font == null ? 6 : _options.Fill == FillStyle.Solid ? 8 : 12);
        return (height, height < readable);
    }

    /// <summary>Draws the text in place of the file.</summary>
    private void UseText()
    {
        _loadRequest++; // A file still being read arrives too late
        _isLoading = false;
        if (_source is not (null or WrittenText)) ForgetChoices();
        _source = new WrittenText(_text);
        UpdateDrawing();
    }

    private void BtnWriteText_Click(object sender, RoutedEventArgs e)
    {
        if (_source is not WrittenText)
        {
            HideMessage();
            UseText();
            SavePreferences();
        }
        TxtText.UpdateLayout(); // It has just appeared: before this it cannot take the focus
        TxtText.Focus();
        TxtText.SelectAll();
    }

    #region Choices

    private void ShowText() => ChangeControls(() =>
    {
        TxtText.Text = _text.Content;
        CmbFont.ItemsSource = _text.Font == null ? new[] { PenLetters } : new[] { PenLetters, _text.Font };
        ShowTextOptions();
    });

    private void ShowTextOptions()
    {
        RdoAlignLeft.IsChecked = _text.Align == TextAlign.Left;
        RdoAlignCenter.IsChecked = _text.Align == TextAlign.Center;
        RdoAlignRight.IsChecked = _text.Align == TextAlign.Right;
        ChkWrap.IsChecked = _text.IsWrapped;
        ChkSeries.IsChecked = _text.IsSeries;
        CmbFont.SelectedItem = _text.Font ?? PenLetters;
        ShowWrapping();
    }

    /// <summary>The same words, written in another way.</summary>
    private void WriteAgain(DrawingText text)
    {
        _text = text;
        ChangeControls(ShowTextOptions);
        UseText();
    }

    /// <summary>The rows are divided in the field only when they are on the sheet too.</summary>
    private void ShowWrapping() => TxtText.TextWrapping = _text.IsWrapped ? TextWrapping.Wrap : TextWrapping.NoWrap;

    /// <summary>The fonts of Windows are many: they are read without making the window wait.</summary>
    private async Task ReadFontsAsync()
    {
        List<string> fonts = await Task.Run(() => Fonts.SystemFontFamilies
            .Select(family => family.Source)
            .Distinct()
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .ToList());

        _windowsFonts = fonts;
        bool isMissing = _text.Font != null && !fonts.Contains(_text.Font); // Uninstalled since the last time
        if (isMissing) _text = _text with { Font = null };
        ChangeControls(() =>
        {
            CmbFont.ItemsSource = fonts.Prepend(PenLetters).ToList();
            CmbFont.SelectedItem = _text.Font ?? PenLetters;
        });
        if (isMissing && _source is WrittenText) UseText();
        else UpdateUi();
    }

    private void ReadText()
    {
        if (_isUpdatingUi) return;

        _text = new DrawingText
        {
            Content = TxtText.Text,
            Font = CmbFont.SelectedIndex > 0 ? (string)CmbFont.SelectedItem : null,
            Align = RdoAlignLeft.IsChecked == true ? TextAlign.Left : RdoAlignRight.IsChecked == true ? TextAlign.Right : TextAlign.Center,
            IsWrapped = ChkWrap.IsChecked == true,
            IsSeries = ChkSeries.IsChecked == true,
            Sheet = SheetIndex
        };
        ShowWrapping();
        UseText();
    }

    private void TxtText_TextChanged(object sender, TextChangedEventArgs e) => ReadText();

    private void TxtText_LostFocus(object sender, RoutedEventArgs e) => SavePreferences();

    private void CmbFont_SelectionChanged(object sender, SelectionChangedEventArgs e) => ReadText();

    private void TextOption_Click(object sender, RoutedEventArgs e) => ReadText();

    #endregion

    #region Series

    private int SheetCount => _source is WrittenText text ? text.CountSheets(_options) : 1;

    private int SheetIndex => _source is WrittenText text ? text.FindSheet(_options) : 0;

    /// <summary>The sheet shown is one of a series, and it has been drawn.</summary>
    private bool IsSeriesSheetDrawn => SheetCount > 1 && IsSheetOfThisDrawing && IsOnSheet(null);

    private string DescribeSheet(int sheet) =>
        _source is WrittenText text && sheet < SheetCount ? text.DescribeSheet(sheet, _options) : "";

    private void ShowSheet(int sheet)
    {
        _text = _text with { Sheet = sheet };
        UseText();
        SavePreferences();
    }

    /// <summary>The sheet done is taken away, and the next one is drawn. After the last one the series is ready to begin again.</summary>
    private async Task DrawNextSheetAsync()
    {
        bool isLast = SheetIndex == SheetCount - 1;
        ShowSheet(isLast ? 0 : SheetIndex + 1);
        if (!isLast) await StartAsync(PlotJobKind.Drawing);
    }

    private void BtnPreviousSheet_Click(object sender, RoutedEventArgs e) => ShowSheet(SheetIndex - 1);

    private void BtnNextSheet_Click(object sender, RoutedEventArgs e) => ShowSheet(SheetIndex + 1);

    #endregion
}
