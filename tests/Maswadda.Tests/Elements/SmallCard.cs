using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Tests.TestDoubles;

namespace Maswadda.Tests.Elements;

/// <summary>What the tests of the small cards (Calc, Clipboard Shelf, Command) share: a card in a window nobody sees, and its pictures.</summary>
internal static class SmallCard
{
    public static async Task<(Window Window, ElementChrome Chrome)> ShowAsync(CanvasItemViewModel card, string theme = "Light")
    {
        var chrome = new ElementChrome { DataContext = card, Width = card.Width, Height = card.Height };
        var window = new Window { Resources = ElementScreen.LoadResources(theme), Content = ElementScreen.Host(chrome), Width = 700, Height = 600, Left = 20, Top = 10 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return (window, chrome);
    }

    /// <summary>The cards side by side as the pad draws them, saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    public static async Task<Border> DrawAsync(string name, string theme, params CanvasItemViewModel[] cards)
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var row = new WrapPanel();
        foreach (CanvasItemViewModel card in cards)
        {
            row.Children.Add(new Border { Child = ElementScreen.Host(new ElementChrome { DataContext = card, Width = card.Width, Height = card.Height }), Margin = new Thickness(14) });
        }

        var stage = new Border { Child = row, Resources = resources, Background = (Brush)resources["CanvasBackgroundBrush"] };
        double width = cards.Sum(c => c.Width + 28);
        stage.Measure(new Size(width, double.PositiveInfinity));
        await ElementScreen.ShowAsync(stage, new Size(width, stage.DesiredSize.Height));
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(stage, $"{name}-{theme}", scale: 1.5);
        return stage;
    }

    public static IEnumerable<T> In<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T inner in In<T>(child))
            {
                yield return inner;
            }
        }
    }
}
