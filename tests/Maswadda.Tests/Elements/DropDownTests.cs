using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using DatePicker = System.Windows.Controls.DatePicker;

namespace Maswadda.Tests.Elements;

/// <summary>Every dropdown of the app has room for its text, says when it cuts it, and shows one text at a time.</summary>
public sealed partial class DropDownTests
{
    private const string LongText = "A choice that is much longer than any box of the app";

    /// <summary>Reads the boxes from the screens themselves, so a new one is covered on the day it is added.</summary>
    [Fact]
    public void EveryBox_HasRoomForItsTextAndPadding_AndCutsLongTextWithDots() => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources("Light");
        List<(string Where, ComboBox Box)> boxes = Declared();
        Assert.True(boxes.Count >= 40, $"only {boxes.Count} were found");
        foreach ((string where, ComboBox box) in boxes)
        {
            box.DisplayMemberPath = string.Empty;
            box.ItemsSource = new[] { "gyp", LongText };
            box.SelectedIndex = 1;
            var panel = new StackPanel { Resources = resources, Children = { box } };
            await ElementScreen.ShowAsync(panel, new Size(260, 200));

            FrameworkElement text = box.IsEditable ? Part<TextBox>(box, "PART_EditableTextBox") : Assert.Single(In<TextBlock>(Part<ContentPresenter>(box, "ContentSite")));
            double needed = text.ActualHeight + box.Padding.Top + box.Padding.Bottom;
            Assert.True(box.Padding.Top >= 2 && text.ActualHeight > 10 && box.ActualHeight >= needed, $"{where}: {box.ActualHeight} high, its text needs {needed}");
            if (text is TextBlock shown)
            {
                Assert.Equal(TextTrimming.CharacterEllipsis, shown.TextTrimming);
                Assert.True(shown.TranslatePoint(new Point(shown.ActualWidth, 0), box).X <= box.ActualWidth - 26, $"{where}: the text runs under the arrow");
            }

            double full = box.ActualHeight;
            box.SelectedIndex = -1;
            await ElementScreen.ShowAsync(panel, new Size(260, 200));
            Assert.Equal(full, box.ActualHeight, 0.6);
        }
    });

    [Theory]
    [InlineData(CanvasItemType.Mermaid)]
    [InlineData(CanvasItemType.Timer)]
    public void ABoxThatActsOnAPick_DoesIt_ShowsOnlyItsPromptAgain_AndTakesTheSamePickTwice(CanvasItemType type) => ElementScreen.OnUi(async () =>
    {
        using CanvasItemViewModel card = Card(type);
        Border host = ElementScreen.Host(new ContentControl { Content = card, Focusable = false });
        host.Resources = ElementScreen.LoadResources("Dark");
        await ElementScreen.ShowAsync(host, new Size(500, 400));
        ComboBox box = In<ComboBox>(host).Single(b => DropDownPrompt.GetText(b) is not null);
        string before = card.TextContent ?? string.Empty;

        box.SelectedIndex = 1;
        await ElementScreen.ShowAsync(host, new Size(500, 400));
        string picked = card.TextContent ?? string.Empty;
        Assert.NotEqual(before, picked);
        Assert.Equal((-1, null), (box.SelectedIndex, box.SelectedItem));
        TextBlock shown = Assert.Single(In<TextBlock>(box), t => t.IsVisibleInBox() && t.Text.Length > 0);
        Assert.Equal(type == CanvasItemType.Mermaid ? "Templates…" : "Pomodoro 50 / 10", shown.Text);

        box.SelectedIndex = 0;
        await ElementScreen.ShowAsync(host, new Size(500, 400));
        Assert.NotEqual(picked, card.TextContent);
        box.SelectedIndex = 1;
        await ElementScreen.ShowAsync(host, new Size(500, 400));
        Assert.Equal(picked, card.TextContent);
    });

    [Fact]
    public void AClosedActingBox_OpensForTheKeysThatWouldPick_AndLeavesTheOthers()
    {
        Assert.All([Key.Down, Key.Up, Key.Home, Key.End, Key.Enter, Key.Space], k => Assert.True(DropDownPrompt.Opens(k)));
        Assert.All([Key.Tab, Key.Escape, Key.Delete, Key.F4], k => Assert.False(DropDownPrompt.Opens(k)));
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("Dracula")]
    public void TheDateBox_AndItsCalendar_WearTheTheme(string theme) => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var date = new DatePicker { SelectedDate = new DateTime(2026, 12, 24), Width = 122 };
        var calendar = new System.Windows.Controls.Calendar { DisplayDate = new DateTime(2026, 12, 1) };
        var panel = new StackPanel { Resources = resources, Children = { date, calendar } };
        await ElementScreen.ShowAsync(panel, new Size(400, 500));

        Assert.Equal(ColorOf(resources["SurfaceSubtleBrush"]), ColorOf(date.Background));
        DatePickerTextBox text = Assert.Single(In<DatePickerTextBox>(date));
        Assert.Equal(ColorOf(resources["TextPrimaryBrush"]), ColorOf(text.Foreground));
        Assert.Equal(Colors.Transparent, ColorOf(text.Background));
        Assert.Contains("2026", text.Text, StringComparison.Ordinal);
        Assert.True(date.ActualHeight >= text.ActualHeight + 10);

        List<CalendarDayButton> days = [.. In<CalendarDayButton>(calendar)];
        Assert.Equal(42, days.Count);
        Assert.All(days, d => Assert.Contains(ColorOf(d.Foreground), new[] { ColorOf(resources["TextPrimaryBrush"]), ColorOf(resources["TextMutedBrush"]) }));
        Assert.Equal(7, In<TextBlock>(calendar).Count(t => t.DataContext is string && t.Text.Length is > 0 and < 4 && !char.IsDigit(t.Text[0])));

        calendar.DisplayMode = CalendarMode.Year;
        await ElementScreen.ShowAsync(panel, new Size(400, 500));
        Assert.All(In<CalendarButton>(calendar), b => Assert.NotEqual(ColorOf(resources["SurfaceElevatedBrush"]), ColorOf(b.Foreground)));
        calendar.DisplayMode = CalendarMode.Month;
    });

    private static List<(string, ComboBox)> Declared()
    {
        string root = Path.GetDirectoryName(RepoPaths.File("src/Maswadda.App/App.xaml"))!;
        var boxes = new List<(string, ComboBox)>();
        foreach (string file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\", StringComparison.Ordinal) && !f.Contains(@"\bin\", StringComparison.Ordinal)))
        {
            foreach (Match tag in BoxTag().Matches(File.ReadAllText(file)))
            {
                // Its own sizes and paddings stay; what needs the rest of the screen goes.
                string xaml = Handler().Replace(AttachedOrBound().Replace(tag.Value, string.Empty), string.Empty).TrimEnd('>', '/') + "/>";
                xaml = xaml.Replace("<ComboBox", "<ComboBox xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"", StringComparison.Ordinal);
                boxes.Add((Path.GetFileName(file), (ComboBox)XamlReader.Parse(xaml)));
            }
        }

        return boxes;
    }

    private static CanvasItemViewModel Card(CanvasItemType type)
    {
        ElementDefinition definition = ElementRegistry.Default.Get(type);
        CanvasItem item = CanvasItem.Create(Guid.NewGuid(), type, "Card", CanvasRect.Create(0, 0, 500, 400), StorageMode.Inline, DateTimeOffset.UnixEpoch, definition.LoadCore(null)?.Save());
        return ElementRegistry.Default.CreateViewModel(item, new ElementServices(
            new FakeVaultStorageService(Path.GetTempPath()), new InlineUiDeliveryBus(), new RecordingNotificationCenter(), NullLogger.Instance, new DictionaryServiceProvider(null)));
    }

    private static T Part<T>(Control control, string name) where T : class => Assert.IsAssignableFrom<T>(control.Template.FindName(name, control));

    private static Color ColorOf(object? brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    private static IEnumerable<T> In<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (T deeper in In<T>(child))
            {
                yield return deeper;
            }
        }
    }

    [GeneratedRegex(@"<ComboBox\s[^>]*>")]
    private static partial Regex BoxTag();

    [GeneratedRegex(@"\s\w+=""On[A-Z]\w*""")]
    private static partial Regex Handler();

    [GeneratedRegex("""\s([\w.:]+="\{[^"]*"|[\w]+[.:][\w.]+="[^"]*")""")]
    private static partial Regex AttachedOrBound();
}

file static class Shown
{
    /// <summary>Off-screen nothing is <c>IsVisible</c>: asks the elements themselves.</summary>
    public static bool IsVisibleInBox(this UIElement element)
    {
        for (DependencyObject? at = element; at is not null and not ComboBox; at = VisualTreeHelper.GetParent(at))
        {
            if (at is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }
}
