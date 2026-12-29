using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using SparkXPenPlotter.Services;

namespace SparkXPenPlotter;

/// <summary>
/// Only one window at a time: two of them would send commands to the same printer without knowing of each other.
/// </summary>
public partial class App : Application
{
    private const string Title = "SparkX Pen Plotter Studio";

    private static readonly TimeSpan ErrorPause = TimeSpan.FromSeconds(30);

    private EventWaitHandle? _showRequest; // Set by whoever starts the app again
    private bool _isShowingError;
    private string? _shownError;
    private DateTime _errorClosedAt;

    public App()
    {
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        // Nothing can be saved from these: they are only written down
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ErrorLog.Add((Exception)e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => ErrorLog.Add(e.Exception);
        ShutdownMode = ShutdownMode.OnMainWindowClose; // Not with the last one: see what happens when a window cannot open
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // With "Open with", or when a file is dragged on the icon of the app
        string? file = e.Args.Length > 0 ? Path.GetFullPath(e.Args[0]) : null;

        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "SparkXPenPlotter", out bool isFirst);
        if (!isFirst)
        {
            if (file != null) OpenRequest.Leave(file);
            const int anyProcess = -1;
            AllowSetForegroundWindow(anyProcess); // Windows lets only the app just started come to the front
            _showRequest.Set();
            Shutdown();
            return;
        }

        ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) => Dispatcher.BeginInvoke(AnswerRequest),
            null, Timeout.Infinite, executeOnlyOnce: false);
        try
        {
            OpenWindow(file);
        }
        catch (Exception ex)
        {
            // What has been saved must never keep the app from opening: it would not open the next time either
            ErrorLog.Add(ex);
            MainWindow = null; // Or the app would end with it
            foreach (MainWindow failed in Windows.OfType<MainWindow>().ToList()) failed.Abandon();
            if (PreferencesStore.SetAside() is not string oldPreferences) throw;

            MessageBox.Show(
                "Le impostazioni salvate non permettevano di aprire il programma: si riparte da quelle iniziali.\n\n" +
                $"Quelle di prima sono in {oldPreferences}\nI particolari dell'errore sono in {ErrorLog.Path}",
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            OpenWindow(file);
        }
    }

    private void OpenWindow(string? file)
    {
        MainWindow = new MainWindow(file);
        MainWindow.Show();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        (MainWindow as MainWindow)?.KeepState();
    }

    /// <summary>The app has been started again: this window comes to the front, with the file that has been chosen, if any.</summary>
    private async void AnswerRequest()
    {
        if (MainWindow is not MainWindow window) return;

        if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window);
        window.Activate();
        if (OpenRequest.Take() is string file) await window.OpenFileAsync(file);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Stay open, so that a running job can still be stopped. Without a window there is nothing to go back to
        e.Handled = MainWindow?.IsLoaded == true;
        ErrorLog.Add(e.Exception);

        // Behind the message the window goes on, and an error that comes back every second would never leave it to the user
        string error = e.Exception.Message;
        if (_isShowingError || (error == _shownError && DateTime.UtcNow - _errorClosedAt < ErrorPause)) return;

        _isShowingError = true;
        MessageBox.Show($"Errore imprevisto:\n\n{error}\n\nI particolari sono in {ErrorLog.Path}",
            Title, MessageBoxButton.OK, MessageBoxImage.Error);
        _isShowingError = false;
        _shownError = error;
        _errorClosedAt = DateTime.UtcNow;
    }
}
