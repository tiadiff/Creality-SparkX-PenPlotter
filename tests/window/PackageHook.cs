using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO;
using System.Media;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows;
using SparkXPenPlotter.Services;

/// <summary>
/// .NET runs this before the published program, which is not changed in any way: it only receives another folder for what it
/// remembers, with the address of the simulated printer. See package.py.
/// </summary>
internal static class StartupHook
{
    private const string ThisComputer = "127.0.0.1";

    private static NetworkGuard? _guard; // Kept, or it would stop listening

    public static void Initialize()
    {
        Console.SetIn(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)));
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
        _guard = new NetworkGuard();
        if (Environment.GetEnvironmentVariable("LAB_PROBE") is string port) TryGuard(port);

        try
        {
            UseLaboratory();
        }
        catch (Exception ex)
        {
            Leave(ex.ToString()); // Without all of this the program would look for the real printer
        }
        Silence();
        new Thread(FollowWindow) { IsBackground = true }.Start();
    }

    private static void UseLaboratory()
    {
        string folder = Environment.GetEnvironmentVariable("LAB_DATA") ?? "";
        string printer = Environment.GetEnvironmentVariable("LAB_PRINTER") ?? "";
        if (folder == "" || !printer.StartsWith(ThisComputer + ":")) Leave($"no laboratory: folder {folder}, printer {printer}");

        DataFolder.Path = Path.Combine(folder, "SparkXPenPlotter");
        string address = PreferencesStore.Load().PrinterAddress;
        if (address != printer) Leave($"the program would call {address} instead of {printer}");
    }

    /// <summary>The end of a job makes a sound, and here nobody is waiting for it. For a question Windows has none.</summary>
    private static void Silence()
    {
        foreach (string name in new[] { "s_asterisk", "s_hand" })
        {
            typeof(SystemSounds).GetField(name, BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, SystemSounds.Question);
        }
    }

    private static void FollowWindow()
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(60); Thread.Sleep(50))
        {
            bool isOpen = Application.Current?.Dispatcher.Invoke(() =>
            {
                if (Application.Current.MainWindow is not { IsLoaded: true } window) return false;
                Harness.IsPublished = true;
                Harness.Take(window);
                return true;
            }) == true;
            if (!isOpen) continue;

            Harness.ReadCommands();
            return;
        }
        Leave("the window did not open");
    }

    /// <summary>
    /// 127.0.0.2 is this computer too, but the guard does not know it: it has to end the program before anything is heard there.
    /// The request is made as the program makes its own.
    /// </summary>
    private static void TryGuard(string port)
    {
        try
        {
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
            client.GetAsync($"http://127.0.0.2:{port}/").Wait();
        }
        catch (AggregateException)
        {
            // It has been tried: the guard does not work
        }
        Environment.Exit(1);
    }

    public static void Leave(string reason)
    {
        Console.WriteLine("REFUSED " + reason.Replace("\r", "").Replace("\n", " "));
        Environment.Exit(Probe.Refused);
    }
}

/// <summary>Ends the program just before it connects to anything but this computer.</summary>
internal sealed class NetworkGuard : EventListener
{
    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name is "System.Net.Sockets" or "System.Net.NameResolution") EnableEvents(source, EventLevel.Informational);
    }

    /// <summary>It is called by who is about to connect, which waits for the answer.</summary>
    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        string target = e.Payload?.FirstOrDefault() as string ?? "";
        bool isLeaving = e.EventName switch
        {
            "ConnectStart" => !IsThisComputer(target),
            "ResolutionStart" => target != "127.0.0.1",
            _ => false
        };
        if (isLeaving) StartupHook.Leave($"{e.EventName} {target}");
    }

    /// <summary>As the system writes it: InterNetwork:16:{port, port, address…}, or the same four numbers at the end of a longer address.</summary>
    private static bool IsThisComputer(string address)
    {
        string[] numbers = address.Split('{', '}')[1].Split(',');
        int first = address.StartsWith("InterNetworkV6") ? 18 : 2;
        return string.Join('.', numbers.Skip(first).Take(4)) == "127.0.0.1";
    }
}

/// <summary>
/// To know whether .NET runs the hook at all, before trusting it with the program: if it does not, this ends with another number.
/// </summary>
public static class Probe
{
    public const int Refused = 97;
    public const int HookIgnored = 5;

    public static int Main() => HookIgnored;
}
