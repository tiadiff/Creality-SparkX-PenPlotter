using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Themes;

namespace SparkXPenPlotter;

// What is not needed to draw: the guide and the look of the window
public partial class MainWindow
{
    private static readonly string ManualFile = Path.Combine(AppContext.BaseDirectory, "docs", "Guida_utente.pdf");

    private IInputElement? _focusBeforeHelp;

    private void ShowHelp(bool isVisible)
    {
        if (isVisible == (Help.Visibility == Visibility.Visible)) return;

        if (isVisible)
        {
            _focusBeforeHelp = Keyboard.FocusedElement;
            Help.HasManual = File.Exists(ManualFile);
            Show(Help, true);
            Help.TakeFocus();
        }
        else
        {
            Show(Help, false);
            _focusBeforeHelp?.Focus();
        }
    }

    private void Help_Closed(object? sender, EventArgs e) => ShowHelp(false);

    private void Help_ManualRequested(object? sender, EventArgs e) => OpenManual();

    private static void OpenManual() => Process.Start("explorer.exe", $"\"{ManualFile}\"");

    private void BtnMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BtnMenu, Placement = PlacementMode.Bottom };
        menu.Items.Add(CreateCommand("\uE897", "Guida rapida", () => ShowHelp(true), "F1"));
        if (File.Exists(ManualFile)) menu.Items.Add(CreateCommand("\uE8A5", "Guida completa (PDF)", OpenManual));
        if (_session.Address is PrinterAddress printer)
        {
            menu.Items.Add(CreateCommand("\uE774", "Apri Fluidd nel browser", () => Process.Start("explorer.exe", $"\"{printer.FluiddPage}\"")));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateThemeCommand("\uE708", "Tema scuro", ThemeChoice.Dark));
        menu.Items.Add(CreateThemeCommand("\uE706", "Tema chiaro", ThemeChoice.Light));
        menu.Items.Add(CreateThemeCommand("\uE770", "Come Windows", ThemeChoice.System));
        menu.IsOpen = true;
    }

    private static MenuItem CreateCommand(string icon, string name, Action act, string keys = "")
    {
        var command = new MenuItem { Icon = icon, Header = name, InputGestureText = keys };
        command.Click += (_, _) => act();
        return command;
    }

    private MenuItem CreateThemeCommand(string icon, string name, ThemeChoice choice)
    {
        MenuItem command = CreateCommand(icon, name, () =>
        {
            AppTheme.Apply(choice);
            SavePreferences();
        });
        command.IsChecked = AppTheme.Choice == choice;
        return command;
    }
}
