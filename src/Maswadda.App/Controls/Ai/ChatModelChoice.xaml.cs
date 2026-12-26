using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

    // The words on how each model fits come when somebody looks at them.
    private async void OnOpened(object? sender, EventArgs e)
    {
        if (sender is ComboBox list)
        {
            KeepInCard(list);
        }

        try
        {
            await ((DataContext as ChatModelChoiceViewModel)?.ListAsync(withFits: true) ?? Task.CompletedTask);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The names stay; the next opening tries again.
            System.Diagnostics.Trace.TraceWarning($"The installed models could not be read: {ex}");
        }
    }
}
