using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Maswadda.App.ViewModels;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>The AI settings page: closed lists show the item's name.</summary>
[Trait("Category", "Presentation")]
public sealed class AiSettingsScreenTests
{
    [Fact]
    public void AClosedList_ShowsTheItemsLabel_NotItsCodeText()
    {
        string? shown = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var styles = (ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/Maswadda.App;component/Themes/Styles.xaml", UriKind.Relative));
                var list = new ComboBox
                {
                    Style = (Style)styles[typeof(ComboBox)],
                    ItemsSource = new[] { new DeviceOptionRow("global", "Use the global choice") },
                    DisplayMemberPath = nameof(DeviceOptionRow.Label),
                    SelectedIndex = 0
                };
                list.Measure(new Size(300, 40));
                list.Arrange(new Rect(0, 0, 300, 40));
                list.UpdateLayout();
                shown = Texts(list).SingleOrDefault();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal("Use the global choice", shown);
    }

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock text)
            {
                yield return text.Text;
            }

            foreach (string inner in Texts(child))
            {
                yield return inner;
            }
        }
    }
}
