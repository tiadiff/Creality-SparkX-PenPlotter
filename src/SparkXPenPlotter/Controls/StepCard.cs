using System.Windows;
using System.Windows.Controls;

namespace SparkXPenPlotter.Controls;

/// <summary>A step of the work that can be opened and closed. Its look is in Themes/Controls.xaml.</summary>
public sealed class StepCard : Expander
{
    public static readonly DependencyProperty NumberProperty = Register<int>(nameof(Number), 0);
    public static readonly DependencyProperty SummaryProperty = Register<string>(nameof(Summary), "");
    public static readonly DependencyProperty IsDoneProperty = Register<bool>(nameof(IsDone), false);
    public static readonly DependencyProperty IsCurrentProperty = Register<bool>(nameof(IsCurrent), false);

    /// <summary>Position among the steps. 0 for a card that is not one of them.</summary>
    public int Number
    {
        get => (int)GetValue(NumberProperty);
        set => SetValue(NumberProperty, value);
    }

    /// <summary>What has been chosen in the card: it can be read without opening it.</summary>
    public string Summary
    {
        get => (string)GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public bool IsDone
    {
        get => (bool)GetValue(IsDoneProperty);
        set => SetValue(IsDoneProperty, value);
    }

    /// <summary>The step to do now.</summary>
    public bool IsCurrent
    {
        get => (bool)GetValue(IsCurrentProperty);
        set => SetValue(IsCurrentProperty, value);
    }

    private static DependencyProperty Register<T>(string name, T usual) =>
        DependencyProperty.Register(name, typeof(T), typeof(StepCard), new PropertyMetadata(usual));
}
