using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;

namespace Maswadda.App.Elements;

/// <summary>How the way between two stops of an app's pipeline is drawn. Its word and its hint say the same.</summary>
public enum DeployWayState
{
    /// <summary>Both ends have the same version, or it is not known. A click does it once more.</summary>
    Quiet,

    /// <summary>Something waits to move over it.</summary>
    Waiting,

    /// <summary>It goes on now.</summary>
    Running,

    /// <summary>It begins by itself when what is before it is done.</summary>
    Next,

    /// <summary>There is nothing that could move yet.</summary>
    Blocked,

    /// <summary>The last try failed; what was at its end before is still there.</summary>
    Failed
}

/// <summary>A stop of an app's pipeline, or the way to the next one.</summary>
public enum DeployPlaceInLine
{
    None,
    Source,
    Publish,
    Published,
    Deploy,
    Live
}

/// <summary>Where an app stands in the list: what needs something comes first.</summary>
public enum DeployRank
{
    /// <summary>It does not run, or its last publish or deploy failed.</summary>
    Failed,

    /// <summary>Something waits, goes on, or has to be read.</summary>
    Needing,
    Stopped,
    Calm
}

/// <summary>What is at a stop. A click opens what belongs to it.</summary>
/// <param name="Detail">The small line under it; empty for none.</param>
/// <param name="IsNew">What is here waits to go on.</param>
/// <param name="FullName">For a screen reader.</param>
public sealed record DeployStop(string Text, string Detail, DeployTone Tone, bool IsNew, bool IsOpen, string Tip, string FullName, ICommand Command)
{
    /// <summary>Before it is known.</summary>
    internal static DeployStop Empty { get; } = new(string.Empty, string.Empty, DeployTone.None, false, false, string.Empty, string.Empty, new ViewModels.RelayCommand(() => { }));
}

/// <summary>The way between two stops: the action that moves something over it.</summary>
/// <param name="IsOnly">Nothing else on the card waits, so it is the one thing to do.</param>
public sealed record DeployWay(string Text, DeployWayState State, string Tip, bool IsOnly, string FullName, ICommand Command)
{
    internal static DeployWay Empty { get; } = new(string.Empty, DeployWayState.Blocked, string.Empty, false, string.Empty, DeployStop.Empty.Command);
}

/// <summary>What is wrong with an app, or has to be read once, at the stop or way that it is about, with what helps.</summary>
/// <param name="Fix">The first thing to try; null when nothing stands out.</param>
public sealed record DeployTrouble(DeployPlaceInLine At, string Text, ActionDescriptor? Fix, IReadOnlyList<ActionDescriptor> Others, bool IsBad)
{
    /// <summary>All that is seen of it: with the same one the buttons under the mouse stay.</summary>
    internal string Key { get; } = $"{At}|{Text}|{Fix?.Label}|{IsBad}|{string.Join('|', Others.Select(o => o.Label))}";
}

/// <summary>A line of a stop's sheet: a value that a click changes, and what can be done with it.</summary>
/// <param name="Command">Runs when the value is clicked; null when it opens <paramref name="Choices"/> or can't be changed.</param>
public sealed record DeployFact(string Label, string Value, string Tip, ICommand? Command, Func<IReadOnlyList<ActionDescriptor>>? Choices, IReadOnlyList<ActionDescriptor> Actions) : IDeployMenu
{
    /// <summary>Set for a folder in IIS, which is typed.</summary>
    public DeployIisFolderBox? Box { get; init; }

    public bool CanChange => Command is not null || Choices is not null;

    public string FullName => $"{Label}: {Value}";

    internal string Key => $"{Label}|{Value}|{Box?.GetHashCode()}|{Tip}|{Command is not null}|{Choices is not null}|{string.Join('|', Actions.Select(a => $"{a.Label}{a.ToolTip}{a.IsEnabled}"))}";

    public IReadOnlyList<ActionDescriptor> BuildMenu() => Choices?.Invoke() ?? [];
}

/// <summary>The one thing to do with an app that is a line only.</summary>
public sealed record DeployLineAct(string Text, string FullName, string Tip, ICommand Command);

/// <summary>
/// Lays its children out in as many columns of the same width as fit, each one under the shortest column, so that no column ends far above
/// the others. While somebody points at the list or has the keyboard in it, everything stays in its column.
/// </summary>
public sealed class DeployColumns : Panel
{
    public static readonly DependencyProperty ColumnFromProperty = DependencyProperty.Register(nameof(ColumnFrom), typeof(double), typeof(DeployColumns), new FrameworkPropertyMetadata(370d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FillsProperty = DependencyProperty.Register(nameof(Fills), typeof(bool), typeof(DeployColumns), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private const double Gap = 8;

    private Dictionary<UIElement, int> _columnOf = [];
    private int _columns;

    /// <summary>The least width of a column when there are several.</summary>
    public double ColumnFrom
    {
        get => (double)GetValue(ColumnFromProperty);
        set => SetValue(ColumnFromProperty, value);
    }

    /// <summary>A few children share the whole width, instead of leaving columns empty.</summary>
    public bool Fills
    {
        get => (bool)GetValue(FillsProperty);
        set => SetValue(FillsProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? ColumnFrom : availableSize.Width;
        (int columns, double each) = Columns(width);
        bool isSteady = columns == _columns && ItemsControl.GetItemsOwner(this) is { } owner && (owner.IsMouseOver || owner.IsKeyboardFocusWithin);
        _columns = columns;
        double[] heights = new double[columns];
        Dictionary<UIElement, int> next = [];
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(each, double.PositiveInfinity));
            int column = isSteady && _columnOf.TryGetValue(child, out int known) ? known : Array.IndexOf(heights, heights.Min());
            next[child] = column;
            heights[column] += child.DesiredSize.Height;
        }

        _columnOf = next;
        return new Size(width, heights.Max());
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        (int columns, double each) = Columns(finalSize.Width);
        double[] heights = new double[Math.Max(columns, _columns)];
        foreach (UIElement child in InternalChildren)
        {
            int column = _columnOf.GetValueOrDefault(child);
            child.Arrange(new Rect(column * (each + Gap), heights[column], each, child.DesiredSize.Height));
            heights[column] += child.DesiredSize.Height;
        }

        return finalSize;
    }

    private (int Count, double Each) Columns(double width)
    {
        int count = Math.Max(1, Math.Min((int)((width + Gap) / (ColumnFrom + Gap)), Fills ? InternalChildren.Count : int.MaxValue));
        double dots = VisualTreeHelper.GetDpi(this).DpiScaleX, gap = Math.Ceiling(Gap * dots) / dots;
        return (count, Math.Max(0, Math.Floor((width - (gap * (count - 1))) / count * dots) / dots)); // in whole dots: a child rounds up what it needs, and would be cut off otherwise
    }
}

/// <summary>How long something goes on: "0:42". It counts only while it can be seen.</summary>
public sealed class DeployClock : TextBlock
{
    public static readonly DependencyProperty SinceProperty = DependencyProperty.Register(nameof(Since), typeof(DateTimeOffset?), typeof(DeployClock), new PropertyMetadata(null, (d, _) => ((DeployClock)d).Tick()));

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    public DeployClock()
    {
        _timer.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => Tick();
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>Null when nothing goes on.</summary>
    public DateTimeOffset? Since
    {
        get => (DateTimeOffset?)GetValue(SinceProperty);
        set => SetValue(SinceProperty, value);
    }

    private void Tick()
    {
        _timer.IsEnabled = Since is not null && IsVisible;
        Text = Since is { } since ? Took(DateTimeOffset.Now - since) : string.Empty;
    }

    internal static string Took(TimeSpan time) => time < TimeSpan.Zero ? "0:00" : time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
}
