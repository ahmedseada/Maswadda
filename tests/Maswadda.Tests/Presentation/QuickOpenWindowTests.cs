using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Controls;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>The real Quick Open in a window that is never shown, used with key messages.</summary>
[Trait("Category", "Presentation")]
public sealed class QuickOpenWindowTests
{
    private const string OwnProcess = "MASWADDA_QUICK_OPEN_WINDOW";

    /// <summary>
    /// The overlay finds its converters only through an <c>Application</c>, and other tests count on there being none: so
    /// this test runs itself in a process of its own.
    /// </summary>
    [Fact]
    public async Task TheList_MakesOnlyTheRowsInView_FollowsTheKeys_AndEnterTakesTheNewText()
    {
        if (Environment.GetEnvironmentVariable(OwnProcess) is not null)
        {
            HiddenDesktop.Run(UseAsync);
            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(QuickOpenWindowTests).Assembly.Location, "--filter", "FullyQualifiedName~" + nameof(QuickOpenWindowTests) })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[OwnProcess] = "1";
        using Process process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, output + await errors);
    }

    private static async Task UseAsync()
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
        var ran = new List<string>();
        var catalog = new QuickOpenCatalog
        {
            Commands = Enumerable.Range(1, 100).Select(n => new ActionDescriptor($"c{n}", $"Command {n}", new RelayCommand(() => ran.Add($"Command {n}")))).ToList(),
            Pads = [Pad("Meeting"), Pad("Monday")],
            OpenPad = pad => ran.Add(pad.Title)
        };
        var quickOpen = new QuickOpenViewModel(new NoNotifications());
        var overlay = new QuickOpenOverlay { DataContext = quickOpen };
        var window = new Window { Content = overlay, Width = 900, Height = 700, ShowInTaskbar = false };
        window.Show();
        window.Activate();

        quickOpen.Open(catalog, commandMode: true);
        await HiddenDesktop.SettleAsync();
        TextBox box = In<TextBox>(overlay).First();
        Assert.True(box.IsKeyboardFocused);
        Assert.Equal(100, quickOpen.FilteredEntries.Count);
        Assert.InRange(In<ListBoxItem>(overlay).Count(), 5, 40);
        ListBox list = In<ListBox>(overlay).First(l => l.Name == "ResultsListBox");
        Assert.True(list.ActualHeight <= 460);

        for (int i = 1; i < 30; i++)
        {
            await HiddenDesktop.PressAsync(window, Key.Down);
            AssertSelectedInView(list, $"Command {i + 1}");
        }

        await HiddenDesktop.PressAsync(window, Key.Up);
        AssertSelectedInView(list, "Command 29");
        for (int i = 28; i > 0; i--)
        {
            await HiddenDesktop.PressAsync(window, Key.Up);
        }

        AssertSelectedInView(list, "Command 1");
        Assert.InRange(In<ScrollViewer>(list).First().VerticalOffset, 0, 1); // with the name of its group
        await HiddenDesktop.PressAsync(window, Key.Up);
        AssertSelectedInView(list, "Command 100");

        // New results are read from the top.
        await HiddenDesktop.TypeAsync(window, "c");
        Assert.Equal(">c", box.Text);
        await quickOpen.PendingSearch;
        await HiddenDesktop.SettleAsync();
        AssertSelectedInView(list, "Command 1");
        Assert.InRange(In<ScrollViewer>(list).First().VerticalOffset, 0, 1);
        Assert.True(box.IsKeyboardFocused);

        // Enter right after the last letter.
        quickOpen.Open(catalog);
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.TypeAsync(window, "m");
        await quickOpen.PendingSearch;
        await HiddenDesktop.TypeAsync(window, "o");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await quickOpen.PendingSearch;
        Assert.Equal(["Monday"], ran);
        Assert.False(quickOpen.IsOpen);

        // A click; and a press on a row that is no longer there when the button goes up.
        quickOpen.Open(catalog, initialQuery: "m");
        await quickOpen.PendingSearch;
        await HiddenDesktop.SettleAsync();
        Click(Row(list, "Monday"), Row(list, "Meeting"));
        Assert.Single(ran);
        Click(Row(list, "Meeting"), Row(list, "Meeting"));
        Assert.Equal(["Monday", "Meeting"], ran);
        window.Close();
    }

    private static QuickOpenPad Pad(string title) => new(Guid.NewGuid(), title, false, null, DateTimeOffset.UnixEpoch, false);

    private static ListBoxItem Row(ListBox list, string title) => In<ListBoxItem>(list).Single(r => (r.DataContext as QuickOpenEntry)?.Title == title);

    private static void Click(ListBoxItem down, ListBoxItem up)
    {
        down.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        up.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent });
    }

    private static void AssertSelectedInView(ListBox list, string title)
    {
        ListBoxItem row = Row(list, title);
        Assert.True(row.IsSelected);
        Rect place = row.TransformToAncestor(list).TransformBounds(new Rect(row.RenderSize));
        Assert.True(place.Top >= -1 && place.Bottom <= list.ActualHeight + 1, $"{title} is at {place.Top:F0} to {place.Bottom:F0} of {list.ActualHeight:F0}");
    }

    private static IEnumerable<T> In<T>(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (T below in In<T>(child))
            {
                yield return below;
            }
        }
    }

    private sealed class NoNotifications : INotificationCenter
    {
        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null)
        {
        }

        public void ReportCrash(string context, Exception exception) => throw exception;
    }
}
