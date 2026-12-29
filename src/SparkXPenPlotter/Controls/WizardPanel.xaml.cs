using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SparkXPenPlotter.Models;
using SparkXPenPlotter.Services;

namespace SparkXPenPlotter.Controls;

/// <summary>
/// The guided procedure as it is seen: where we are, one thing to do with what is needed to do it, and the button to go on. What is on
/// the pages is decided by <see cref="PlotWizard"/>; what the user asks is done by the <see cref="Host"/>.
/// </summary>
public partial class WizardPanel : UserControl
{
    /// <summary>The second click of a double one must not go on from a page nobody has read yet.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(300);

    private const int LongList = 5; // With more choices than these they are in two columns

    // In a window larger than this everything grows with it: who follows the pages is standing at the printer, not sitting at a desk
    private const double UsualWidth = 1240;
    private const double UsualHeight = 730;
    private const double LargestScale = 1.6;

    private const string TickFirst = "Metti la spunta quando è così: solo tu puoi vederlo.";

    private sealed record ChapterRow(int Number, string Name, WizardMark Mark, IReadOnlyList<StepRow> Steps);

    private sealed record StepRow(WizardStep Step, string Name, WizardMark Mark, bool CanReturn);

    private sealed class CheckRow(string text)
    {
        public string Text { get; } = text;
        public bool IsTicked { get; set; }
    }

    private WizardView? _view;
    private CheckRow[] _checks = Array.Empty<CheckRow>();
    private DateTime _shownAt;
    private string _shownPath = "";
    private bool _isUpdating = true; // The controls raise their events also when it is this that changes them, or makes them

    public WizardPanel()
    {
        InitializeComponent();
        Focusable = true;
        FocusVisualStyle = null;
        _isUpdating = false;
    }

    public IWizardHost Host { get; set; } = null!;

    /// <summary>The drawing on its sheet: the window shows it as it does on its own preview.</summary>
    public PlotPreview Preview => WizardPreview;

    #region What is shown

    private void Panel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double scale = Math.Clamp(Math.Min(e.NewSize.Width / UsualWidth, e.NewSize.Height / UsualHeight), 1, LargestScale);
        scale = Math.Floor(scale * 20) / 20; // Not at every pixel, while the window is being stretched
        if (scale != PanelContent.LayoutTransform.Value.M11) PanelContent.LayoutTransform = new ScaleTransform(scale, scale);
    }

    public void Show(WizardView view)
    {
        WizardPage page = view.Page;
        bool isAnother = _view == null || _view.Page.Step != page.Step || _view.Page.IsObstacle != page.IsObstacle;
        bool wasBlocked = !BtnWizardNext.IsEnabled;
        _view = view;
        _isUpdating = true;
        try
        {
            if (isAnother || !_checks.Select(check => check.Text).SequenceEqual(page.Checks))
            {
                _checks = page.Checks.Select(text => new CheckRow(text)).ToArray();
                Checks.ItemsSource = _checks;
            }
            ShowPath(view);
            ShowWords(view);
            ShowDrawingTools(view);
            ShowPrinterTools(view);
            ShowJob(view);
            ShowPicture(view);
            ShowBar(view);
        }
        finally
        {
            _isUpdating = false;
        }

        if (isAnother) Turn();
        else if (wasBlocked && BtnWizardNext.IsEnabled && Keyboard.FocusedElement is not (TextBox or CheckBox)) BtnWizardNext.Focus();
    }

    private static void Show(UIElement element, bool isVisible) => element.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A control that cannot be used says why.</summary>
    private static void Enable(FrameworkElement element, string? problem)
    {
        element.IsEnabled = problem == null;
        element.ToolTip = problem;
        ToolTipService.SetShowOnDisabled(element, true);
    }

    private void ShowPath(WizardView view)
    {
        var chapters = view.Path
            .GroupBy(place => PlotWizard.GetChapter(place.Step))
            .Select((chapter, i) => new ChapterRow(
                i + 1,
                PlotWizard.GetName(chapter.Key),
                chapter.Any(place => place.Mark == WizardMark.Current) ? WizardMark.Current
                    : chapter.All(place => place.Mark == WizardMark.Done) ? WizardMark.Done : WizardMark.Next,
                chapter.Select(place => new StepRow(place.Step, place.Name, place.Mark, view.CanReturnTo(place.Step))).ToList()))
            .ToList();

        // Made again only when something is different: it would lose where it has been scrolled to
        string path = string.Join(";", chapters.SelectMany(chapter => chapter.Steps));
        if (path != _shownPath)
        {
            _shownPath = path;
            Chapters.ItemsSource = chapters;
            Dispatcher.BeginInvoke(ShowCurrentChapter, DispatcherPriority.Loaded);
        }

        int index = view.Path.TakeWhile(place => place.Mark != WizardMark.Current).Count();
        string chapterName = PlotWizard.GetName(PlotWizard.GetChapter(view.Page.Step));
        TxtWizardPlace.Text = $"Passo {index + 1} di {view.Path.Count} · {chapterName}";
        WizardProgress.Value = view.Path.Count == 0 ? 0 : (double)index / view.Path.Count;
        if (!view.Facts.SequenceEqual(Facts.ItemsSource as IEnumerable<WizardFact> ?? Array.Empty<WizardFact>())) Facts.ItemsSource = view.Facts;
    }

    private void ShowCurrentChapter()
    {
        int current = Chapters.Items.Cast<ChapterRow>().ToList().FindIndex(chapter => chapter.Mark == WizardMark.Current);
        if (current >= 0 && Chapters.ItemContainerGenerator.ContainerFromIndex(current) is FrameworkElement row) row.BringIntoView();
    }

    private void ShowWords(WizardView view)
    {
        WizardPage page = view.Page;
        TxtWizardTitle.Text = page.Title;
        TxtWizardText.Text = page.Text;
        TxtWizardHint.Text = page.Hint;
        Show(HintRow, page.Hint != "");
        TxtWizardNews.Text = view.News ?? "";
        Show(TxtWizardNews, view.News != null);

        if (!page.Points.SequenceEqual(Points.ItemsSource as IEnumerable<string> ?? Array.Empty<string>())) Points.ItemsSource = page.Points;
        Show(Points, page.Points.Count > 0);
        if (!page.Choices.SequenceEqual(Choices.ItemsSource as IEnumerable<WizardChoice> ?? Array.Empty<WizardChoice>()))
        {
            Choices.ItemsPanel = CreateListPanel(page.Choices.Count > LongList ? 2 : 1);
            Choices.ItemsSource = page.Choices;
        }
        Show(Choices, page.Choices.Count > 0);
        Choices.IsEnabled = !page.IsWaiting;
        Show(Checks, page.Checks.Count > 0);
        Checks.IsEnabled = !page.IsWaiting;
    }

    private static ItemsPanelTemplate CreateListPanel(int columns)
    {
        var panel = new FrameworkElementFactory(typeof(UniformGrid));
        panel.SetValue(UniformGrid.ColumnsProperty, columns);
        return new ItemsPanelTemplate(panel);
    }

    private void ShowDrawingTools(WizardView view)
    {
        WizardTool tool = view.Page.Tool;
        Show(TxtWizardWords, tool == WizardTool.Text);
        if (tool == WizardTool.Text && TxtWizardWords.Text != view.Text) TxtWizardWords.Text = view.Text;

        Show(CmbWizardFont, tool == WizardTool.Font);
        if (!ReferenceEquals(CmbWizardFont.ItemsSource, view.Fonts)) CmbWizardFont.ItemsSource = view.Fonts;
        CmbWizardFont.SelectedItem = view.Font;

        Show(PaperTool, tool == WizardTool.Paper);
        if (tool == WizardTool.Paper && !PaperTool.IsKeyboardFocusWithin)
        {
            TxtWizardPaperW.Text = view.PaperWidth;
            TxtWizardPaperH.Text = view.PaperHeight;
        }

        Show(SizeTool, tool == WizardTool.Size);
        if (!SliderWizardSize.IsMouseCaptureWithin) SliderWizardSize.Value = view.SizePercent;
        TxtWizardSize.Text = $"{view.SizePercent:0}%";
        Show(ChkWizardRealSize, view.RealSize != null);
        ChkWizardRealSize.Content = view.RealSize;
        ChkWizardRealSize.IsChecked = view.IsRealSize;

        Show(PlaceTool, tool == WizardTool.Place);
        TxtWizardPosition.Text = view.Position;
        BtnWizardCenter.IsEnabled = !view.IsCentered;
    }

    private void ShowPrinterTools(WizardView view)
    {
        WizardPage page = view.Page;
        Show(AddressTool, page.Tool == WizardTool.Address);
        if (!TxtWizardAddress.IsKeyboardFocusWithin) TxtWizardAddress.Text = view.Address;
        TxtWizardAddressProblem.Text = view.AddressProblem ?? "";
        Show(TxtWizardAddressProblem, view.AddressProblem != null);
        BtnWizardSearch.Content = view.IsSearching ? "La sto cercando…" : "Cercala nella rete";
        BtnWizardSearch.IsEnabled = !view.IsSearching;
        if (!ReferenceEquals(FoundPrinters.ItemsSource, view.Found)) FoundPrinters.ItemsSource = view.Found;

        Show(ReportTool, page.Tool == WizardTool.Report);
        if (!ReferenceEquals(Findings.ItemsSource, view.Findings)) Findings.ItemsSource = view.Findings;

        Show(FlatTool, page.Tool == WizardTool.Flat);
        Show(HeightTool, page.Tool == WizardTool.Height);
        Enable(FlatTool, view.MoveProblem);
        Enable(HeightTool, view.MoveProblem);
        BtnWizardLower.Content = $"Abbassa {page.JogStep:0.#} mm";
        BtnWizardRaise.Content = $"Alza {page.JogStep:0.#} mm";
        TxtWizardHeight.Text = view.Height;
    }

    private void ShowJob(WizardView view)
    {
        Show(JobTool, view.Page.Tool == WizardTool.Job);
        TxtWizardJob.Text = view.JobTitle;
        TxtWizardJobDetails.Text = view.JobDetails;
        TxtWizardPercent.Text = $"{view.JobProgress:0}%";
        WizardJobProgress.Value = view.JobProgress;

        foreach (UIElement element in new UIElement[] { TxtWizardPressure, BtnWizardLighter, BtnWizardHeavier }) Show(element, view.HasPressure);
        Enable(BtnWizardLighter, view.PressureProblem);
        Enable(BtnWizardHeavier, view.PressureProblem);
        TxtWizardSpeed.Text = view.Speed;
        foreach (UIElement element in new UIElement[] { TxtWizardSpeed, BtnWizardSlower, BtnWizardFaster }) Show(element, view.HasSpeed);
        Enable(BtnWizardSlower, view.SlowerProblem);
        Enable(BtnWizardFaster, view.FasterProblem);

        BtnWizardPause.Content = view.IsPaused ? "Riprendi" : "Pausa";
        BtnWizardPause.Tag = view.IsPaused ? "\uE768" : "\uE769";
        BtnWizardPause.IsEnabled = view.CanPause;
        BtnWizardStop.IsEnabled = view.CanStop;
    }

    private void ShowPicture(WizardView view)
    {
        bool isPreview = view.Page.Picture == WizardPicture.Preview;
        Show(WizardPreview, isPreview);
        Show(Scene, !isPreview);
        if (!isPreview) Scene.Show(view.Page.Picture, view.Bed, view.Sheet, view.HasPen, view.PenColor, view.Sketch);
    }

    private void ShowBar(WizardView view)
    {
        WizardPage page = view.Page;
        string? problem = page.NextProblem ?? (Array.TrueForAll(_checks, check => check.IsTicked) ? null : TickFirst);
        BtnWizardNext.Content = page.NextText;
        BtnWizardNext.IsEnabled = problem == null;
        TxtWizardProblem.Text = problem ?? "";
        Show(WizardWait, page.IsWaiting);
        BtnWizardSecond.Content = page.SecondText;
        Show(BtnWizardSecond, page.SecondText != "");
        BtnWizardBack.IsEnabled = view.CanGoBack;
        BtnWizardRestart.IsEnabled = view.CanBeginAgain;
    }

    /// <summary>A new page: read from the top, and with the keyboard where it is needed.</summary>
    private void Turn()
    {
        _shownAt = DateTime.UtcNow;
        Words.ScrollToTop();
        if (SystemParameters.ClientAreaAnimation)
        {
            var time = TimeSpan.FromMilliseconds(220);
            var shift = new TranslateTransform();
            PageContent.RenderTransform = shift;
            PageContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time));
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(22, 0, time) { EasingFunction = new CubicEase() });
        }
        UIElementAutomationPeer.FromElement(TxtWizardTitle)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        Dispatcher.BeginInvoke(TakeFocus, DispatcherPriority.Loaded);
    }

    public void TakeFocus()
    {
        if (!IsVisible || _view == null) return;

        if (_view.Page.Tool == WizardTool.Text)
        {
            TxtWizardWords.Focus();
            TxtWizardWords.CaretIndex = TxtWizardWords.Text.Length;
        }
        else if (BtnWizardNext.IsEnabled)
        {
            BtnWizardNext.Focus();
        }
        else if (_checks.Length > 0)
        {
            Checks.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
        else
        {
            Focus();
        }
    }

    /// <summary>What has just been done, or what has gone wrong.</summary>
    /// <param name="action">What can be done about it. Null when there is nothing.</param>
    public void ShowMessage(string brush, string icon, string text, string? action)
    {
        WizardMessage.SetResourceReference(Border.BackgroundProperty, brush);
        WizardMessageIcon.Text = icon;
        TxtWizardMessage.Text = text;
        BtnWizardMessageAction.Content = action;
        Show(BtnWizardMessageAction, action != null);
        Show(WizardMessage, true);
        UIElementAutomationPeer.FromElement(TxtWizardMessage)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void HideMessage() => Show(WizardMessage, false);

    /// <summary>What is not made of controls is drawn again with the colors of the theme in use.</summary>
    public void ChangeColors()
    {
        WizardPreview.ChangeColors();
        Scene.ChangeColors();
    }

    #endregion

    #region Going on

    private async void BtnNext_Click(object sender, RoutedEventArgs e)
    {
        if (DateTime.UtcNow - _shownAt >= Patience) await Host.GoOnAsync();
    }

    private async void BtnSecond_Click(object sender, RoutedEventArgs e)
    {
        if (DateTime.UtcNow - _shownAt >= Patience) await Host.GiveOtherAnswerAsync();
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e) => Host.GoBack();

    private void BtnExit_Click(object sender, RoutedEventArgs e) => Host.LeaveWizard();

    private void BtnRestart_Click(object sender, RoutedEventArgs e) => Host.RestartWizard();

    private void BtnStep_Click(object sender, RoutedEventArgs e) => Host.ReturnTo((WizardStep)((Button)sender).Tag);

    private void BtnMessageAction_Click(object sender, RoutedEventArgs e) => Host.RunMessageAction();

    private async void BtnChoice_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not WizardChoice choice) return;

        await Host.ChooseAsync(choice);
        if (choice.IsChosen != null && BtnWizardNext.IsEnabled) BtnWizardNext.Focus(); // Then Enter is enough
    }

    private void Check_Click(object sender, RoutedEventArgs e)
    {
        if (_view == null) return;

        ShowBar(_view);
        if (BtnWizardNext.IsEnabled) BtnWizardNext.Focus();
    }

    /// <summary>One thing each time a key is pressed: held down, it would move the pen many times before it is seen moving.</summary>
    private async void Panel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.Left)
        {
            e.Handled = true;
            if (BtnWizardBack.IsEnabled) Host.GoBack();
            return;
        }
        if (_view == null || Keyboard.Modifiers != ModifierKeys.None || Keyboard.FocusedElement is TextBox or Slider) return;

        if (e.Key is Key.Enter or Key.Space && e.IsRepeat)
        {
            e.Handled = true; // Held down, it would turn one page after the other
            return;
        }

        double step = _view.Page.JogStep;
        double flat = FlatStep;
        (double X, double Y, double Z)? move = (_view.Page.Tool, e.Key) switch
        {
            (WizardTool.Flat, Key.Left) => (-flat, 0, 0),
            (WizardTool.Flat, Key.Right) => (flat, 0, 0),
            (WizardTool.Flat, Key.Up) => (0, flat, 0),
            (WizardTool.Flat, Key.Down) => (0, -flat, 0),
            (WizardTool.Height, Key.Up or Key.PageUp) => (0, 0, step),
            (WizardTool.Height, Key.Down or Key.PageDown) => (0, 0, -step),
            _ => null
        };
        if (move is not (double dx, double dy, double dz)) return;

        e.Handled = true;
        if (!e.IsRepeat && _view.MoveProblem == null) await Host.MoveAsync(dx, dy, dz);
    }

    #endregion

    #region Tools

    private double FlatStep => RdoWizardStep10.IsChecked == true ? 10 : RdoWizardStep1.IsChecked == true ? 1 : 0.1;

    private void TxtWizardWords_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUpdating) Host.ChangeText(TxtWizardWords.Text);
    }

    private void CmbWizardFont_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUpdating && CmbWizardFont.SelectedItem is string font) Host.ChangeFont(font);
    }

    private void Paper_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUpdating) Host.ChangePaper(TxtWizardPaperW.Text, TxtWizardPaperH.Text);
    }

    private void SliderWizardSize_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isUpdating) Host.ChangeSize(e.NewValue);
    }

    private void ChkWizardRealSize_Click(object sender, RoutedEventArgs e) => Host.ChangeRealSize(ChkWizardRealSize.IsChecked == true);

    private void BtnRotate_Click(object sender, RoutedEventArgs e) => Host.Rotate();

    private void BtnCenter_Click(object sender, RoutedEventArgs e) => Host.Center();

    private async void BtnConnect_Click(object sender, RoutedEventArgs e) => await Host.ConnectAsync(TxtWizardAddress.Text);

    private async void TxtWizardAddress_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        await Host.ConnectAsync(TxtWizardAddress.Text);
    }

    private async void BtnSearch_Click(object sender, RoutedEventArgs e) => await Host.SearchAsync();

    private async void BtnFound_Click(object sender, RoutedEventArgs e) => await Host.UsePrinterAsync((FoundPrinter)((Button)sender).Content);

    private void BtnCopyReport_Click(object sender, RoutedEventArgs e) => Host.CopyReport();

    private async void BtnFlat_Click(object sender, RoutedEventArgs e)
    {
        string[] direction = ((string)((Button)sender).CommandParameter).Split(',');
        await Host.MoveAsync(int.Parse(direction[0]) * FlatStep, int.Parse(direction[1]) * FlatStep, 0);
    }

    private async void BtnLower_Click(object sender, RoutedEventArgs e) => await Host.MoveAsync(0, 0, -(_view?.Page.JogStep ?? 0));

    private async void BtnRaise_Click(object sender, RoutedEventArgs e) => await Host.MoveAsync(0, 0, _view?.Page.JogStep ?? 0);

    private async void BtnLighter_Click(object sender, RoutedEventArgs e) => await Host.ChangePressureAsync(isHarder: false);

    private async void BtnHeavier_Click(object sender, RoutedEventArgs e) => await Host.ChangePressureAsync(isHarder: true);

    private async void BtnSlower_Click(object sender, RoutedEventArgs e) => await Host.ChangeSpeedAsync(isFaster: false);

    private async void BtnFaster_Click(object sender, RoutedEventArgs e) => await Host.ChangeSpeedAsync(isFaster: true);

    private async void BtnPause_Click(object sender, RoutedEventArgs e) => await Host.PauseAsync();

    private async void BtnStop_Click(object sender, RoutedEventArgs e) => await Host.StopAsync();

    #endregion
}
