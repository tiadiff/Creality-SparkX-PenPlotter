using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SparkXPenPlotter;
using SparkXPenPlotter.Controls;
using SparkXPenPlotter.Models;

public class FakeDialog
{
    public static string? NextPath;
    public static int NextFilter; // The kind of file chosen in the list, from 1. With 0 it is not touched
    public static string Last = "";
    public static int HoldMilliseconds; // How long the user thinks about it: meanwhile the window goes on, as behind a real one
    public static readonly List<string> Opened = new();
    private static int _depth;
    public string Filter { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Title { get; set; } = "";
    public int FilterIndex { get; set; } = 1;

    public bool? ShowDialog(Window owner)
    {
        Last = $"{GetType().Name}|{FileName}|{Filter}";
        string? path = NextPath;
        if (NextFilter > 0) FilterIndex = NextFilter;
        NextPath = null;
        NextFilter = 0;
        _depth++;
        Opened.Add($"{_depth}|{Last}");
        if (HoldMilliseconds > 0)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoldMilliseconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        _depth--;
        if (path == null) return false;

        FileName = path;
        return true;
    }
}

public class FakeOpenDialog : FakeDialog { }
public class FakeSaveDialog : FakeDialog { }

/// <summary>The capture of the mouse, as WPF does it: whoever loses it is told at once.</summary>
public static class LabMouse
{
    private static UIElement? _owner;

    public static bool Capture(UIElement element)
    {
        _owner = element;
        return true;
    }

    public static void Release(UIElement element)
    {
        if (_owner != element) return;

        _owner = null;
        element.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.LostMouseCaptureEvent });
    }
}

public static class Harness
{
    private static readonly List<string> Log = new();
    private static MainWindow? _window;
    private static double _longestGap;

    public static string DataFolder => Environment.GetEnvironmentVariable("LAB_DATA") ?? AppContext.BaseDirectory;
    public static string PrinterAddress => Environment.GetEnvironmentVariable("LAB_PRINTER") ?? "127.0.0.1:17125";
    public static string? RequestedFile => Environment.GetEnvironmentVariable("LAB_FILE");
    public static string InstanceName => Environment.GetEnvironmentVariable("LAB_NAME") ?? "SparkXPenPlotterLab";
    public static bool StartsWithWizard => Environment.GetEnvironmentVariable("LAB_GUIDED") == "1";
    public static bool IsAnimated => false; // Nothing moves on a desktop nobody sees: the pictures would always be of the first moment
    public static bool IsPublished; // The program is the one of the zip: see PackageHook.cs
    public static string Restored = "";
    public static string Copied = "";
    public static string Nearby = ""; // The addresses the search tries, all on this computer

    public static void Note(string text) => Log.Add(text);

    /// <summary>In place of the network of this computer, which is never looked at. A | separates the groups.</summary>
    public static List<List<SparkXPenPlotter.Models.PrinterAddress>> FindPlaces() => Nearby
        .Split('|')
        .Select(group => group
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(text => SparkXPenPlotter.Models.PrinterAddress.Parse(text)!.Value)
            .Where(address => address.Host == "127.0.0.1")
            .ToList())
        .ToList();

    public static void Start(string program, string arguments) => Note($"start {program} {arguments}");

    /// <summary>The clipboard is the one of whoever is working on this computer: it is left alone.</summary>
    public static void Copy(string text) => Copied = text;

    /// <summary>A mistake in the program that only what has been saved brings out: while the window is being made.</summary>
    public static void MayFail(string savedAddress)
    {
        if (savedAddress.StartsWith("guasto")) throw new InvalidOperationException("guasto di prova all'apertura");
    }

    public static MessageBoxResult ShowBox(string text, string title, MessageBoxButton buttons, MessageBoxImage icon)
    {
        Note($"box [{icon}] {title}: {text}");
        return MessageBoxResult.OK;
    }

    /// <summary>Far from the desk of the user, without ever taking the focus from him.</summary>
    public static Window Prepare(Window window)
    {
        Restored = FormattableString.Invariant(
            $"{window.Left} {window.Top} {window.Width} {window.Height} {window.WindowState} {window.WindowStartupLocation}");
        window.WindowState = WindowState.Normal;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 30000;
        window.Top = 30000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        Take(window);
        return window;
    }

    /// <summary>The commands are for this window.</summary>
    public static void Take(Window window)
    {
        _window = (MainWindow)window;

        var clock = Stopwatch.StartNew();
        double last = 0;
        var pulse = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
        pulse.Tick += (_, _) =>
        {
            double now = clock.Elapsed.TotalMilliseconds;
            _longestGap = Math.Max(_longestGap, now - last);
            last = now;
        };
        pulse.Start();
    }

    [STAThread]
    public static void Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);

        var app = new App();
        app.InitializeComponent();
        new Thread(ReadCommands) { IsBackground = true }.Start();
        app.Run();
        Console.WriteLine("app closed");
        Console.Out.Flush();
    }

    /// <summary>One line for each command and one for each answer, until there are no others: then the program ends.</summary>
    public static void ReadCommands()
    {
        string? line;
        while ((line = Console.ReadLine()) != null)
        {
            int patience = 250; // The window may still open after a message: it is waited for a little longer
            while (_window == null && (Log.Count == 0 || patience-- > 0)) Thread.Sleep(20);
            string answer;
            try
            {
                if (_window == null) throw new InvalidOperationException("the window did not open: " + string.Join("; ", Log.ToArray()));

                string[] parts = line.Split('\t').Select(Unescape).ToArray();
                answer = _window.Dispatcher.Invoke(() => Execute(parts), DispatcherPriority.Input);
            }
            catch (Exception ex)
            {
                answer = "EXCEPTION " + (ex is TargetInvocationException { InnerException: Exception inner } ? inner : ex);
            }
            Console.WriteLine(answer.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n"));
            Console.Out.Flush();
        }
        Environment.Exit(0);
    }

    private static string Unescape(string text) =>
        text.Replace("\\\\", "\0").Replace("\\n", "\n").Replace("\0", "\\");

    private static MainWindow Window => _window!;

    #region Elements

    private static IEnumerable<FrameworkElement> GetTree(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement element) yield return element;
            foreach (FrameworkElement nested in GetTree(child)) yield return nested;
        }
    }

    private static FrameworkElement Find(string name) =>
        Window.FindName(name) as FrameworkElement
        ?? GetTree(Window).FirstOrDefault(item => item.Name == name)
        ?? GetTree(Window).FirstOrDefault(item => AutomationProperties.GetName(item) == name || item.ToolTip as string == name)
        ?? throw new ArgumentException("No element " + name);

    /// <summary>Why the mouse could not click there, or null.</summary>
    private static string? FindObstacle(FrameworkElement element)
    {
        if (!element.IsVisible) return "not visible";
        if (!element.IsEnabled) return "disabled: " + element.ToolTip;

        element.BringIntoView();
        Window.UpdateLayout();
        Point center = element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), Window);
        DependencyObject? hit = Window.InputHitTest(center) as DependencyObject;
        for (DependencyObject? item = hit; item != null; item = VisualTreeHelper.GetParent(item))
        {
            if (item == element) return null;
        }
        return "covered by " + (hit as FrameworkElement)?.Name + " " + hit?.GetType().Name;
    }

    private static string Describe(object? value) => value switch
    {
        null => "null",
        string text => text,
        ICollection collection => collection.Count.ToString(),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static object? Evaluate(object? target, string path)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public
            | BindingFlags.DeclaredOnly;
        foreach (string part in path.Split('.'))
        {
            if (target == null) return null;
            string name = part;
            string? index = null;
            int bracket = part.IndexOf('[');
            if (bracket >= 0)
            {
                index = part[(bracket + 1)..^1];
                name = part[..bracket];
            }

            object? found = null;
            bool isFound = false;
            for (Type? type = target.GetType(); type != null && !isFound; type = type.BaseType)
            {
                if (name.EndsWith("()"))
                {
                    MethodInfo? method = type.GetMethod(name[..^2], flags, Type.EmptyTypes);
                    if (method == null) continue;
                    found = method.Invoke(target, null);
                }
                else if (type.GetField(name, flags) is FieldInfo field)
                {
                    found = field.GetValue(target);
                }
                else if (type.GetProperty(name, flags) is PropertyInfo property)
                {
                    found = property.GetValue(target);
                }
                else
                {
                    continue;
                }
                isFound = true;
            }
            if (!isFound) throw new ArgumentException($"No member {name} in {target.GetType().Name}");
            target = found;
            if (index != null && target != null)
            {
                int position = int.Parse(index);
                target = ((IEnumerable)target).Cast<object?>().ElementAt(position < 0 ? ((ICollection)target).Count + position : position);
            }
        }
        return target;
    }

    private static string DescribeState()
    {
        static string Text(string name) => ((TextBlock)Find(name)).Text;
        static JsonNode? If(bool condition, Func<JsonNode?> create) => condition ? create() : null;

        var cards = new JsonObject();
        foreach (StepCard card in GetTree(Window).OfType<StepCard>())
        {
            cards[card.Name] = new JsonObject
            {
                ["open"] = card.IsExpanded,
                ["current"] = card.IsCurrent,
                ["done"] = card.IsDone,
                ["summary"] = card.Summary
            };
        }
        var usable = new JsonArray();
        foreach (Button button in GetTree(Window).OfType<Button>())
        {
            if (button.Name != "" && button.IsVisible && button.IsEnabled) usable.Add(button.Name);
        }
        var main = (Button)Find("BtnMain");
        var action = (Button)Find("BtnMessageAction");
        var progress = (ProgressBar)Find("Progress");
        var state = new JsonObject
        {
            ["status"] = Text("TxtStatus"),
            ["mode"] = Find("ModeBadge").IsVisible ? Text("TxtMode") : "",
            ["title"] = Text("TxtTitle"),
            ["details"] = Find("TxtDetails").IsVisible ? Text("TxtDetails") : "",
            ["progress"] = If(progress.IsVisible && !progress.IsIndeterminate, () => progress.Value),
            ["waiting"] = progress.IsVisible && progress.IsIndeterminate,
            ["main"] = If(main.IsVisible, () => main.Content?.ToString()),
            ["mainEnabled"] = main.IsVisible && main.IsEnabled,
            ["message"] = If(Find("MessageBar").IsVisible, () => Text("TxtMessage")),
            ["messageIcon"] = If(Find("MessageBar").IsVisible, () => ((int)Text("MessageIcon")[0]).ToString("X")),
            ["messageAction"] = If(action.IsVisible, () => action.Content?.ToString()),
            ["question"] = If(Find("Question").IsVisible, () => Text("TxtQuestionTitle")),
            ["questionText"] = If(Find("Question").IsVisible, () => Text("TxtQuestion") + string.Join("\n",
                ((ItemsControl)Find("QuestionFindings")).Items.Cast<SparkXPenPlotter.Services.Finding>()
                    .Select(finding => $"{finding.Mark}  {finding.Text}"))),
            ["info"] = Text("TxtDrawingInfo"),
            ["activity"] = Describe(Evaluate(Window, "_session.Activity")),
            ["run"] = Describe(Evaluate(Window, "_session.Run.State")),
            ["preparing"] = Describe(Evaluate(Window, "_isPreparingJob")),
            ["link"] = Describe(Evaluate(Window, "_session.Status.Link")),
            ["wizard"] = If(Find("Wizard").IsVisible, DescribeWizard),
            ["usable"] = usable,
            ["cards"] = cards
        };
        return state.ToJsonString();
    }

    /// <summary>A page of the guided procedure, as it is seen.</summary>
    private static JsonNode DescribeWizard()
    {
        Window.UpdateLayout();
        static string Text(string name) => Find(name) is TextBlock { IsVisible: true } block ? block.Text : "";
        static IEnumerable<T> Items<T>(string name) => Find(name) is ItemsControl { IsVisible: true } list ? list.Items.Cast<T>() : Array.Empty<T>();

        var next = (Button)Find("BtnWizardNext");
        var second = (Button)Find("BtnWizardSecond");
        var action = (Button)Find("BtnWizardMessageAction");
        var path = (IReadOnlyList<WizardPlace>)Evaluate(Find("Wizard"), "_view.Path")!;
        return new JsonObject
        {
            ["step"] = Describe(Evaluate(Window, "_wizard.Step")),
            ["place"] = Text("TxtWizardPlace"),
            ["title"] = Text("TxtWizardTitle"),
            ["text"] = Text("TxtWizardText"),
            ["points"] = new JsonArray(Items<string>("Points").Select(point => (JsonNode)point).ToArray()),
            ["hint"] = Text("TxtWizardHint"),
            ["news"] = Text("TxtWizardNews"),
            ["message"] = Text("TxtWizardMessage"),
            ["messageAction"] = action.IsVisible ? action.Content?.ToString() : "",
            ["choices"] = new JsonArray(Items<WizardChoice>("Choices").Select(choice => (JsonNode)new JsonObject
            {
                ["name"] = choice.Name, ["text"] = choice.Text, ["isChosen"] = choice.IsChosen
            }).ToArray()),
            ["checks"] = new JsonArray(Items<object>("Checks").Select(check => (JsonNode)new JsonObject
            {
                ["text"] = Describe(Evaluate(check, "Text")), ["isTicked"] = (bool)Evaluate(check, "IsTicked")!
            }).ToArray()),
            ["next"] = next.Content?.ToString(),
            ["canGoOn"] = next.IsEnabled,
            ["second"] = second.IsVisible ? second.Content?.ToString() : "",
            ["canGoBack"] = Find("BtnWizardBack").IsEnabled,
            ["problem"] = Text("TxtWizardProblem"),
            ["isWaiting"] = Find("WizardWait").IsVisible,
            ["isObstacle"] = (bool)Evaluate(Find("Wizard"), "_view.Page.IsObstacle")!,
            ["picture"] = Describe(Evaluate(Find("Wizard"), "_view.Page.Picture")),
            ["tool"] = Describe(Evaluate(Find("Wizard"), "_view.Page.Tool")),
            ["job"] = $"{Text("TxtWizardJob")} | {Text("TxtWizardJobDetails")} | {Text("TxtWizardPercent")}",
            ["height"] = Text("TxtWizardHeight"),
            ["path"] = new JsonArray(path.Select(place => (JsonNode)$"{place.Name} {place.Mark}").ToArray()),
            ["facts"] = new JsonArray(Items<WizardFact>("Facts").Select(fact => (JsonNode)$"{fact.Name}: {fact.Value}").ToArray())
        };
    }

    #endregion

    #region Commands

    private static string Execute(string[] parts)
    {
        double Number(int index) => double.Parse(parts[index], CultureInfo.InvariantCulture);

        switch (parts[0])
        {
            case "state":
                return DescribeState();
            case "eval":
                return Describe(Evaluate(Window, parts[1]));
            case "get":
                return Find(parts[1]) switch
                {
                    TextBox box => box.Text,
                    TextBlock block => block.Text,
                    RangeBase range => Describe(range.Value),
                    System.Windows.Controls.Primitives.ToggleButton toggle => Describe(toggle.IsChecked),
                    ComboBox combo => Describe(combo.SelectedItem),
                    ContentControl control => Describe(control.Content),
                    var other => Describe(other)
                };
            case "tooltip":
                return Describe(Find(parts[1]).ToolTip);
            case "visible":
                return Describe(Find(parts[1]).IsVisible);
            case "enabled":
                return Describe(Find(parts[1]).IsEnabled);
            case "open":
                ((StepCard)Find(parts[1])).IsExpanded = parts.Length < 3 || parts[2] == "yes";
                Window.UpdateLayout();
                return "ok";
            case "press":
            {
                var button = (ButtonBase)Find(parts[1]);
                if (FindObstacle(button) is string obstacle) return "BLOCKED " + obstacle;
                if (IsPublished && UsesTheDesk(button)) return "BLOCKED the clipboard and the dialogs are those of whoever is working here";
                typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);
                return "ok";
            }
            case "soon":
            {
                // The fastest click there can be: in the very moment the button can be pressed
                var button = (ButtonBase)Find(parts[1]);
                string label = parts[2];
                bool isPressed = false;
                void Watch()
                {
                    if (isPressed || !button.IsEnabled || !button.IsVisible || button.Content as string != label) return;
                    isPressed = true;
                    Window.Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
                        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null));
                }
                button.IsEnabledChanged += (_, _) => Watch();
                button.IsVisibleChanged += (_, _) => Watch();
                System.ComponentModel.DependencyPropertyDescriptor
                    .FromProperty(ContentControl.ContentProperty, typeof(ContentControl))
                    .AddValueChanged(button, (_, _) => Watch());
                return "ok";
            }
            case "set":
            {
                var box = (TextBox)Find(parts[1]);
                if (FindObstacle(box) is string obstacle) return "BLOCKED " + obstacle;
                box.Text = parts[2];
                return "ok";
            }
            case "leave":
                Find(parts[1]).RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                return "ok";
            case "slider":
            {
                var slider = (Slider)Find(parts[1]);
                if (FindObstacle(slider) is string obstacle) return "BLOCKED " + obstacle;
                slider.Value = Number(2);
                return "ok";
            }
            case "combo":
            {
                var combo = (ComboBox)Find(parts[1]);
                if (FindObstacle(combo) is string obstacle) return "BLOCKED " + obstacle;
                if (!int.TryParse(parts[2], out int position))
                {
                    position = combo.Items.Cast<object>().Select(Describe).ToList().IndexOf(parts[2]);
                    if (position < 0) return "no item " + parts[2];
                }
                combo.SelectedIndex = position;
                return "ok";
            }
            case "dropdown":
            {
                // The desktop is hidden: the list can really be opened
                var combo = (ComboBox)Find(parts[1]);
                var clock = Stopwatch.StartNew();
                combo.IsDropDownOpen = true;
                Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                double milliseconds = clock.Elapsed.TotalMilliseconds;
                combo.IsDropDownOpen = false;
                return Describe(Math.Round(milliseconds));
            }
            case "key":
            {
                FrameworkElement element = parts[1] == "" ? Window : Find(parts[1]);
                var key = Enum.Parse<Key>(parts[2]);
                var source = PresentationSource.FromVisual(Window)!;
                foreach (RoutedEvent kind in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
                {
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = kind };
                    element.RaiseEvent(args);
                    if (args.Handled) return "handled";
                }
                return "ignored";
            }
            case "drop":
            {
                var data = new DataObject(DataFormats.FileDrop, parts[1..]);
                ConstructorInfo create = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
                foreach (RoutedEvent kind in new[] { DragDrop.PreviewDragOverEvent, DragDrop.PreviewDropEvent })
                {
                    var args = (DragEventArgs)create.Invoke(new object[]
                    {
                        data, DragDropKeyStates.None, DragDropEffects.Copy, Window, new Point(100, 100)
                    });
                    args.RoutedEvent = kind;
                    Window.RaiseEvent(args);
                    if (kind == DragDrop.PreviewDragOverEvent && args.Effects == DragDropEffects.None) return "refused";
                }
                return "ok";
            }
            case "nearby":
                Nearby = parts[1];
                return "ok";
            case "scene":
            {
                // One of the pictures of the guided procedure, at a moment of its movement (from 0 to 1)
                var scene = (WizardScene)Find("Scene");
                scene.Phase = Number(1);
                return Describe(scene.Phase);
            }
            case "menu":
                return FindMenu() is ContextMenu listed
                    ? string.Join("\n", listed.Items.Cast<object>().Select(DescribeMenuItem))
                    : "closed";
            case "choose":
            {
                if (FindMenu() is not ContextMenu opened) return "closed";
                MenuItem? item = opened.Items.OfType<MenuItem>().FirstOrDefault(item => item.Header as string == parts[1]);
                if (item == null) return "no item " + parts[1];
                typeof(MenuItem).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(item, null);
                return "ok";
            }
            case "inview":
            {
                // Whether the user sees all of it without scrolling. The hidden desktop is not redrawn on its own
                Window.UpdateLayout();
                FrameworkElement item = Find(parts[1]);
                DependencyObject? parent = VisualTreeHelper.GetParent(item);
                while (parent is not (null or ScrollViewer)) parent = VisualTreeHelper.GetParent(parent);
                if (parent is not ScrollViewer viewer) return "no viewer";
                var visiblePart = (UIElement)viewer.Template.FindName("PART_ScrollContentPresenter", viewer); // Without its margins
                Rect place = item.TransformToAncestor(visiblePart).TransformBounds(new Rect(item.RenderSize));
                bool isInView = item.IsVisible && place.Top >= -1 && place.Bottom <= viewer.ViewportHeight + 1;
                return isInView ? "True" : string.Create(CultureInfo.InvariantCulture,
                    $"visible {item.IsVisible}, from {place.Top:F1} to {place.Bottom:F1} of {viewer.ViewportHeight:F1}, " +
                    $"scrolled {viewer.VerticalOffset:F1}");
            }
            case "tracescroll":
            {
                // Who moves the cards, and by how much
                var clock = Stopwatch.StartNew();
                var viewer = (ScrollViewer)Find("Sidebar");
                viewer.ScrollChanged += (_, e) => Note(string.Create(CultureInfo.InvariantCulture,
                    $"{clock.ElapsedMilliseconds} scrolled to {e.VerticalOffset:F1} by {e.VerticalChange:F1}, " +
                    $"content {e.ExtentHeight:F1}, view {e.ViewportHeight:F1}"));
                Window.AddHandler(FrameworkElement.RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler((_, e) => Note(
                    string.Create(CultureInfo.InvariantCulture,
                        $"{clock.ElapsedMilliseconds} asked by {(e.TargetObject as FrameworkElement)?.Name} " +
                        $"{e.TargetObject.GetType().Name} {e.TargetRect}"))),
                    true);
                return "ok";
            }
            case "closemenu":
                if (FindMenu() is ContextMenu unused) unused.IsOpen = false;
                return "ok";
            case "rendermenu":
            {
                if (FindMenu() is not ContextMenu shown) return "closed";
                shown.UpdateLayout();
                Save(shown, shown.ActualWidth, shown.ActualHeight, parts[1], 1);
                return "ok";
            }
            case "nextpath":
                FakeDialog.NextPath = parts[1];
                FakeDialog.NextFilter = parts.Length > 2 ? int.Parse(parts[2]) : 0;
                return "ok";
            case "jpeg":
            {
                // A photo as cameras write them, from a picture made by the scenario
                var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
                encoder.Frames.Add(BitmapFrame.Create(new Uri(parts[1]), BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
                using FileStream file = File.Create(parts[2]);
                encoder.Save(file);
                return "ok";
            }
            case "dialog":
                return FakeDialog.Last;
            case "hold":
                FakeDialog.HoldMilliseconds = int.Parse(parts[1]);
                return "ok";
            case "dialogs":
            {
                string opened = string.Join("\n", FakeDialog.Opened);
                FakeDialog.Opened.Clear();
                return opened;
            }
            case "fail":
                // A mistake in the program while the window is open
                Window.Dispatcher.BeginInvoke((Action)(() => throw new InvalidOperationException(parts[1])));
                return "ok";
            case "log":
            {
                string text = string.Join("\n---\n", Log);
                Log.Clear();
                return text;
            }
            case "restored":
                return Restored;
            case "copied":
                return Copied;
            case "hang":
            {
                double gap = _longestGap;
                _longestGap = 0;
                return Describe(Math.Round(gap));
            }
            case "size":
                Window.Width = Number(1);
                Window.Height = Number(2);
                Window.UpdateLayout();
                return "ok";
            case "scroll":
                ((ScrollViewer)Find("Sidebar")).ScrollToVerticalOffset(Number(1));
                Window.UpdateLayout();
                return "ok";
            case "wheel":
            {
                var preview = (UIElement)Find(parts[1]);
                preview.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, int.Parse(parts[2]))
                {
                    RoutedEvent = Mouse.MouseWheelEvent
                });
                return "ok";
            }
            case "drag":
            {
                // From a point of the bed to another (mm), in small steps as the mouse does
                var preview = (PlotPreview)Find(Find("Wizard").IsVisible ? "WizardPreview" : "Preview");
                var plane = (ContainerVisual)Evaluate(preview, "_plane")!;
                object? Call(string name, params object[] values) => typeof(PlotPreview)
                    .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(preview, values);
                Point At(double x, double y) => plane.Transform.Transform(new Point(x, y));
                Point from = At(Number(1), Number(2));
                Point to = At(Number(3), Number(4));
                string end = parts.Length > 5 ? parts[5] : "leave";
                Call("Follow", from);
                string pointer = Describe(preview.Cursor);
                Call("Take", from);
                bool isTaken = Evaluate(preview, "_taken") != null || Evaluate(preview, "_panned") != null;
                const int steps = 20;
                for (int i = 1; i <= steps; i++) Call("Follow", from + (to - from) * i / steps);
                if (end == "leave") Call("Leave");
                if (end == "cancel") LabMouse.Release(preview);
                return $"{(isTaken ? "taken" : "free")} {pointer}";
            }
            case "leave_mouse":
                typeof(PlotPreview).GetMethod("Leave", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Find("Preview"), null);
                return "ok";
            case "render":
            {
                // Without the borders of Windows, which are not drawn in here
                Window.UpdateLayout();
                var content = (FrameworkElement)Window.Content;
                Save(Window, content.ActualWidth, content.ActualHeight, parts[1], parts.Length > 2 ? Number(2) : 1);
                return "ok";
            }
            case "tooltips":
            {
                // Drawn aside, because opening them would show them on the desk
                var tips = new StackPanel { Background = (Brush)Window.FindResource("PanelBrush"), Width = 360 };
                foreach (string name in parts[2..])
                {
                    tips.Children.Add(new ContentControl
                    {
                        Content = new Border { Child = CreateToolTip(Describe(Find(name).ToolTip)), Margin = new Thickness(6) }
                    });
                }
                tips.Measure(new Size(360, double.PositiveInfinity));
                tips.Arrange(new Rect(tips.DesiredSize));
                tips.UpdateLayout();
                Save(tips, tips.ActualWidth, tips.ActualHeight, parts[1], 1);
                return "ok";
            }
            case "list":
            {
                var combo = (ComboBox)Find(parts[1]);
                var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
                var child = (FrameworkElement)popup.Child;
                child.Measure(new Size(combo.ActualWidth, 400));
                child.Arrange(new Rect(child.DesiredSize));
                child.UpdateLayout();
                Save(child, child.ActualWidth, child.ActualHeight, parts[2], 1);
                return "ok";
            }
            case "close":
                Window.Dispatcher.BeginInvoke(Window.Close);
                return "ok";
            case "throw":
                Window.Dispatcher.BeginInvoke(() => throw new InvalidOperationException("prova"));
                return "ok";
            case "activate":
                // On the hidden desktop Windows does not always hand over the focus: the window is told as Windows would
                _other?.Hide();
                Window.Activate();
                if (!Window.IsActive) SendMessage(new System.Windows.Interop.WindowInteropHelper(Window).Handle, 0x0006, 1, 0);
                return Window.IsActive.ToString();
            case "elsewhere":
                // The user is doing something else, in another window
                _other ??= new Window
                {
                    Owner = Window, Width = 200, Height = 80, Left = 30000, Top = 31500, ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual
                };
                _other.Show();
                _other.Activate();
                if (Window.IsActive) SendMessage(new System.Windows.Interop.WindowInteropHelper(Window).Handle, 0x0006, 0, 0);
                return Window.IsActive.ToString();
            case "focus":
            {
                object? focused = Keyboard.FocusedElement;
                return focused is FrameworkElement item ? $"{item.GetType().Name} {item.Name}" : Describe(focused);
            }
            case "texts":
            {
                // Texts cut because there is no room for them
                var cut = new List<string>();
                foreach (TextBlock block in GetTree(Window).OfType<TextBlock>())
                {
                    if (!block.IsVisible || block.Text == "") continue;
                    Sight sight = FindSight(block);
                    if (sight == Sight.Cut) cut.Add(block.Text);
                    if (sight != Sight.Whole || block.TextWrapping != TextWrapping.NoWrap) continue;
                    var free = new TextBlock
                    {
                        Text = block.Text, FontSize = block.FontSize, FontFamily = block.FontFamily, FontWeight = block.FontWeight
                    };
                    free.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (free.DesiredSize.Width > block.ActualWidth + 1) cut.Add(block.Text);
                }
                return string.Join("\n", cut);
            }
            default:
                return "unknown command";
        }
    }

    private static Window? _other;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint first, nint second);

    private static ContextMenu? FindMenu() => PresentationSource.CurrentSources
        .Cast<PresentationSource>()
        .Where(source => source.RootVisual != null)
        .SelectMany(source => GetTree(source.RootVisual))
        .OfType<ContextMenu>()
        .FirstOrDefault(menu => menu.IsOpen);

    private static string DescribeMenuItem(object item) => item is MenuItem entry
        ? $"{entry.Header}|{entry.InputGestureText}|{entry.ToolTip}"
        : "-";

    private enum Sight
    {
        Whole,
        Cut,
        Nothing
    }

    /// <summary>How much of an element is seen, from side to side: each of the panels it is in shows only what it has room for.</summary>
    private static Sight FindSight(FrameworkElement element)
    {
        var sight = Sight.Whole;
        for (DependencyObject? parent = element; parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not FrameworkElement frame || LayoutInformation.GetLayoutClip(frame)?.Bounds is not Rect shown) continue;

            Rect place = element.TransformToAncestor(frame).TransformBounds(new Rect(element.RenderSize));
            if (Rect.Intersect(place, shown) is { Width: < 1 } or { Height: < 1 }) return Sight.Nothing; // Also when they only touch
            if (place.Left < shown.Left - 1 || place.Right > shown.Right + 1) sight = Sight.Cut;
        }
        return sight;
    }

    /// <summary>In the copy of the laboratory something else takes the place of these. The published program is not changed.</summary>
    private static bool UsesTheDesk(ButtonBase button) =>
        button.Name is "BtnOpenFile" or "BtnSave"
        || new[] { button.Content as string, AutomationProperties.GetName(button) }.Any(text => text is "Copia il rapporto" or "Un file…");

    private static UIElement CreateToolTip(string text)
    {
        // A ToolTip refuses to have a parent: its template is applied to a control with the same properties
        var style = (Style)Window.FindResource(typeof(ToolTip));
        var template = (ControlTemplate)style.Setters.OfType<Setter>().Single(setter => setter.Property == Control.TemplateProperty).Value;
        return new ToolTipLook(text, template);
    }

    private sealed class ToolTipLook : Decorator
    {
        public ToolTipLook(string text, ControlTemplate template)
        {
            var block = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Window.FindResource("TextBrush"),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12.5,
                MaxWidth = 340
            };
            Child = new Border
            {
                Background = (Brush)Window.FindResource("WindowBrush"),
                BorderBrush = (Brush)Window.FindResource("EdgeBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Child = block
            };
        }
    }

    private static void Save(Visual visual, double width, double height, string path, double zoom)
    {
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(width * zoom), (int)Math.Ceiling(height * zoom), 96 * zoom, 96 * zoom, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        // Un antivirus o l'indicizzazione possono tenere occupato il file per un attimo.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using FileStream stream = File.Create(path);
                encoder.Save(stream);
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                System.Threading.Thread.Sleep(100);
            }
        }
    }

    #endregion
}
