using System.Windows;
using Microsoft.Win32;

namespace SparkXPenPlotter.Themes;

public enum ThemeChoice
{
    Dark,
    Light,
    System // The one chosen in Windows for all the apps
}

/// <summary>
/// The colors in use. Colors.Dark.xaml and Colors.Light.xaml give the same names to different colors: one takes the place of
/// the other among the resources of the app, and whatever uses those names changes with them.
/// </summary>
public static class AppTheme
{
    private const string WindowsSettings = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static bool _isFollowingWindows;

    public static ThemeChoice Choice { get; private set; } = ThemeChoice.Dark;

    /// <summary>True also at the beginning: these are the colors App.xaml starts with.</summary>
    public static bool IsDark { get; private set; } = true;

    /// <summary>The colors have changed, because of the user or of Windows.</summary>
    public static event Action? Changed;

    public static void Apply(ThemeChoice choice)
    {
        Choice = choice;
        if (choice == ThemeChoice.System && !_isFollowingWindows)
        {
            _isFollowingWindows = true;
            SystemEvents.UserPreferenceChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(UpdateColors);
        }
        UpdateColors();
    }

    private static void UpdateColors()
    {
        bool isDark = Choice == ThemeChoice.Dark || (Choice == ThemeChoice.System && IsWindowsDark());
        if (isDark == IsDark) return;

        IsDark = isDark;
        Application.Current.Resources.MergedDictionaries[0] = Load(isDark);
        Changed?.Invoke();
    }

    public static ResourceDictionary Load(bool isDark) => new()
    {
        Source = new Uri($"/SparkXPenPlotter;component/Themes/Colors.{(isDark ? "Dark" : "Light")}.xaml", UriKind.Relative)
    };

    private static bool IsWindowsDark()
    {
        using RegistryKey? settings = Registry.CurrentUser.OpenSubKey(WindowsSettings);
        return settings?.GetValue("AppsUseLightTheme") is 0;
    }
}
