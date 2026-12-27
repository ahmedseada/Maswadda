using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Xml.Linq;
using Maswadda.App.Behaviors;
using Maswadda.Domain.Entities;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>No window, dialog or panel may leave the user without a way to close it.</summary>
public sealed class WindowControlsTests
{
    [Theory]
    [InlineData(1536, 816, 1228, 652)] // a laptop at 125 %, where the wanted size nearly filled the screen
    [InlineData(2560, 1400, 1420, 880)]
    public void TheRestoredMainWindow_IsClearlySmallerThanTheScreen(double width, double height, double expectedWidth, double expectedHeight)
    {
        Size normal = Maswadda.App.MainWindow.NormalSize(new Size(1420, 880), new Size(width, height));
        Assert.Equal((expectedWidth, expectedHeight), (Math.Floor(normal.Width), Math.Floor(normal.Height)));
    }

    [Fact]
    public void Fit_ShrinksAWindowTallerThanTheScreen_AndBringsItsTitleBarBack()
    {
        // The staged-changes window (1320 x 880) on a 1920 x 1080 screen at 125 %: it opened at -32.
        var workArea = new Rect(0, 0, 1536, 816);
        Assert.Equal(new Rect(108, 0, 1320, 816), WindowFit.Fit(new Rect(108, -32, 1320, 880), workArea));

        // A window that fits is left alone; one on a second screen stays on that screen.
        Assert.Equal(new Rect(100, 50, 800, 600), WindowFit.Fit(new Rect(100, 50, 800, 600), workArea));
        Assert.Equal(new Rect(-1536, 100, 800, 700), WindowFit.Fit(new Rect(-1600, 200, 800, 700), new Rect(-1536, 0, 1536, 800)));
    }

    [Fact]
    public void ARealWindowLargerThanTheScreen_OpensInsideIt()
    {
        Rect bounds = default;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                WindowFit.Register();
                var window = new TallWindow
                {
                    Width = 20000, Height = 20000, MinHeight = 15000, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0, ShowActivated = false, ShowInTaskbar = false
                };
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                bounds = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
                window.Close();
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
        Assert.True(bounds.Top >= SystemParameters.VirtualScreenTop, $"The title bar is above the screen: {bounds}");
        Assert.True(bounds.Height <= SystemParameters.VirtualScreenHeight, $"The window is taller than the screen: {bounds}");
    }

    [Fact]
    public void EveryWindow_HasTheAppsOwnTitleBar_WithACloseButton()
    {
        // These draw their own title bar: MainWindow.xaml, and GiphyPickerPanel.xaml inside GiphyPickerWindow. A slide show fills the screen and Escape ends it.
        string app = AppFolder();
        XElement[] windows = Directory.GetFiles(app, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => XDocument.Load(f).Root!)
            .Where(root => root.Name.LocalName == "Window")
            .ToArray();
        string[] ownBar = windows.Where(w => w.Attribute("WindowStyle")?.Value == "None").Select(NameOf).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["GiphyPickerWindow", "MainWindow", "SlideShowWindow"], ownBar);
        // Every other window has the same bar as the main window: none shows the standard Windows one.
        Assert.All(windows.Where(w => !ownBar.Contains(NameOf(w))), w => Assert.Equal("{StaticResource ThemedWindowStyle}", w.Attribute("Style")?.Value));
        Assert.Contains("controls:WindowButtons", File.ReadAllText(Path.Combine(app, "MainWindow.xaml")));
        Assert.Contains("controls:WindowButtons", File.ReadAllText(Path.Combine(app, "Themes", "WindowStyles.xaml")));
        Assert.Contains("Close GIF picker", File.ReadAllText(Path.Combine(app, "Giphy", "GiphyPickerPanel.xaml")));
        Assert.Contains("Close dialog", File.ReadAllText(Path.Combine(app, "Controls", "CustomDialogOverlay.xaml")));
    }

    [Fact]
    public async Task Escape_ClosesAPanelTheMainViewModelDoesNotKnow_BeforeTheSelectionIsCleared()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Escape");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        await h.Board.CreateTextNoteWithContentAsync(0, 0, "Note", "text");
        h.Board.SelectItem(h.Board.Items.Single(), additive: false);
        bool open = true;
        h.Main.EscapeHandlers.Add(() =>
        {
            bool wasOpen = open;
            open = false;
            return wasOpen;
        });

        h.Main.HandleEscape();
        Assert.False(open);
        Assert.NotNull(h.Board.PrimarySelectedItem);

        h.Main.HandleEscape();
        Assert.Null(h.Board.PrimarySelectedItem);
    }

    private static string NameOf(XElement window) =>
        window.Attributes().Single(a => a.Name.LocalName == "Class").Value.Split('.')[^1];

    private static string AppFolder()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Maswadda.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder!.FullName, "src", "Maswadda.App");
    }

    private sealed class TallWindow : Window;
}
