using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

public sealed class MenuLookTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void AMenu_LinesItsTextsUp_AndItsSeparatorsAreThin(string theme) => HiddenDesktop.Run(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var window = new Window { Resources = resources, Width = 400, Height = 500, WindowStyle = WindowStyle.None, ShowInTaskbar = false };
        window.Show();
        var menu = new ContextMenu { Resources = resources, PlacementTarget = window, Placement = PlacementMode.Relative };
        try
        {
            ActionMenuBuilder.Populate(menu,
            [
                new ActionDescriptor("rename", "Rename Card") { Group = "1", Shortcut = "F2" },
                new ActionDescriptor("copy", "Copy") { Group = "2", Children = [new ActionDescriptor("text", "Text")] },
                new ActionDescriptor("fit", "Fit Selection") { Group = "2", IconKey = "IconFitSelection", Shortcut = "Alt+0" },
                new ActionDescriptor("wrap", "Wrap Lines") { Group = "2", IsChecked = true },
                new ActionDescriptor("delete", "Delete Card") { Group = "3", IconKey = "IconTrash", IsDestructive = true, Shortcut = "Del" }
            ]);
            menu.IsOpen = true;
            await HiddenDesktop.SettleAsync();

            var root = (FrameworkElement)VisualTreeHelper.GetChild(menu, 0);
            CardPictures.Save(root, $"menu-{theme}", 2);
            Assert.Single(menu.Items.OfType<MenuItem>().Select(i => Math.Round(Text(i).TranslatePoint(new Point(), root).X)).Distinct());

            Separator[] separators = [.. menu.Items.OfType<Separator>()];
            Assert.Equal(2, separators.Length);
            Assert.All(separators, s =>
            {
                Assert.Same(menu.FindResource("BorderSubtleBrush"), s.Background);
                double left = s.TranslatePoint(new Point(), root).X;
                Assert.Equal(left, root.ActualWidth - left - s.ActualWidth, 1.0);
            });
        }
        finally
        {
            menu.IsOpen = false;
            window.Close();
        }
    });

    private static TextBlock Text(MenuItem item) => Children(item).OfType<TextBlock>().First(t => t.Text == (string)item.Header);

    private static IEnumerable<DependencyObject> Children(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (DependencyObject below in Children(child))
            {
                yield return below;
            }
        }
    }
}
