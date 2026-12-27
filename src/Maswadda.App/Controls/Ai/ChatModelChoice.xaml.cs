using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels.Ai;

namespace Maswadda.App.Controls.Ai;

/// <summary>Picks an installed chat model for one use of a feature.</summary>
public partial class ChatModelChoice : UserControl
{
    public static readonly DependencyProperty IsQuietProperty = DependencyProperty.Register(
        nameof(IsQuiet), typeof(bool), typeof(ChatModelChoice), new PropertyMetadata(false));

    public ChatModelChoice() => InitializeComponent();

    /// <summary>Only the model's name with its arrow, in the colour of the place it is in.</summary>
    public bool IsQuiet
    {
        get => (bool)GetValue(IsQuietProperty);
        set => SetValue(IsQuietProperty, value);
    }

    /// <summary>The open list of a card ends where the card ends, on the side with more room; what does not fit wraps or scrolls.</summary>
    private static void KeepInCard(ComboBox list)
    {
        const double Edge = 10;
        const double Enough = 160;
        DependencyObject? up = list;
        while (up is not (null or ElementChrome))
        {
            up = VisualTreeHelper.GetParent(up);
        }

        if (up is not ElementChrome card || list.Template?.FindName("PART_Popup", list) is not Popup { Child: FrameworkElement drop } popup)
        {
            return;
        }

        Point at = list.TranslatePoint(default, card);
        double below = card.ActualHeight - at.Y - list.ActualHeight - Edge;
        double above = at.Y - Edge;
        bool isBelow = below >= Enough || below >= above;
        popup.Placement = isBelow ? PlacementMode.Bottom : PlacementMode.Top;
        drop.MaxWidth = Math.Max(card.ActualWidth - at.X - Edge, list.ActualWidth);
        drop.MaxHeight = Math.Min(list.MaxDropDownHeight, Math.Max(isBelow ? below : above, Enough));
    }

    private void OnClosed(object? sender, EventArgs e) => (DataContext as ChatModelChoiceViewModel)?.Close();

    // A row that does something is not chosen, and the list stays open.
    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(e.OriginalSource) is { Content: ChatModelRow { IsAction: true } row } item && !IsIn<ButtonBase>(e.OriginalSource) && !IsIn<TextBoxBase>(e.OriginalSource))
        {
            e.Handled = true;
            if (row is not ChatModelGetRow) // a download needs its button
            {
                Act(row, item);
            }
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RowOf(e.OriginalSource) is { Content: ChatModelRow { IsAction: true } row } item)
        {
            e.Handled = true;
            if (IsIn<TextBoxBase>(e.OriginalSource))
            {
                Run(c => c.GetOtherAsync());
            }
            else
            {
                Act(row, item);
            }
        }
    }

    private void OnGetOther(object sender, RoutedEventArgs e) => Run(c => c.GetOtherAsync());

    private void Act(ChatModelRow row, ComboBoxItem item)
    {
        switch (row)
        {
            case ChatModelMoreRow:
                Run(c => c.ToggleMoreAsync());
                break;
            case ChatModelGetRow { Download: { IsDone: false } download }:
                download.ActionCommand.Execute(null);
                break;
            case ChatModelLinkRow:
                Run(c => c.LinkFolderAsync());
                break;
            case ChatModelOtherRow:
                BoxIn(item)?.Focus();
                break;
        }
    }

    private async void Run(Func<ChatModelChoiceViewModel, Task> action)
    {
        try
        {
            await (DataContext is ChatModelChoiceViewModel choice ? action(choice) : Task.CompletedTask);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"The list of models could not do that: {ex}");
        }
    }

    private static TextBox? BoxIn(DependencyObject at) =>
        at as TextBox ?? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(at)).Select(i => BoxIn(VisualTreeHelper.GetChild(at, i))).FirstOrDefault(b => b is not null);

    private static ComboBoxItem? RowOf(object source) => Up<ComboBoxItem>(source);

    private static bool IsIn<T>(object source) where T : DependencyObject => Up<T>(source) is not null;

    private static T? Up<T>(object source) where T : DependencyObject
    {
        var at = source as DependencyObject;
        while (at is not (null or T or ComboBox))
        {
            at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
        }

        return at as T;
    }

    // The words on how each model fits come when somebody looks at them.
    private async void OnOpened(object? sender, EventArgs e)
    {
        if (sender is ComboBox list)
        {
            KeepInCard(list);
        }

        try
        {
            if (DataContext is ChatModelChoiceViewModel choice)
            {
                await Task.WhenAll(choice.OpenAsync(), choice.ListAsync(withFits: true));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The names stay; the next opening tries again.
            System.Diagnostics.Trace.TraceWarning($"The installed models could not be read: {ex}");
        }
    }
}
