using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Maswadda.App.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Web;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// Link cards of a real pad in a window far outside every screen, which never takes the keyboard. The browser has a folder of
/// its own, so the app's sign-ins and files are not touched.
/// </summary>
internal sealed class LinkPad : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaLinkPad_").FullName;
    private readonly MatrixTransform _view = new();
    private Window _window = null!;

    public SqliteBoardFixture Fixture { get; private set; } = null!;

    public Canvas Cards { get; } = new();

    public List<LinkElementViewModel> Links { get; private set; } = [];

    public static async Task<LinkPad> OpenAsync(string theme, Size size, params (string Url, Rect Place, string? Metadata)[] cards)
    {
        var pad = new LinkPad();
        var options = new MaswaddaStorageOptions { DataDirectory = Path.Combine(pad._folder, "Data") };
        CardWebView.DataFolder = Path.Combine(pad._folder, "WebView2");
        pad.Fixture = await SqliteBoardFixture.CreateAsync(linkPreviews: new HttpLinkPreviewService(options));
        await pad.Fixture.LoadPadAsync("Links", [.. cards.Select(c => (Func<Guid, CanvasItem>)(id => Card(id, c.Url, c.Place, c.Metadata)))]);
        pad.Links = [.. cards.Select(c => pad.Fixture.Board.Items.OfType<LinkElementViewModel>().First(l => l.X == c.Place.X && l.Y == c.Place.Y))];

        foreach (LinkElementViewModel link in pad.Links)
        {
            var chrome = new ElementChrome { DataContext = link };
            Canvas.SetLeft(chrome, link.X);
            Canvas.SetTop(chrome, link.Y);
            pad.Cards.Children.Add(chrome);
        }

        pad.Cards.RenderTransform = pad._view;
        Border host = ElementScreen.Host(pad.Cards);
        host.Resources = ElementScreen.LoadResources(theme);
        host.SetResourceReference(Border.BackgroundProperty, "CanvasBackgroundBrush");
        pad._window = new Window
        {
            Content = host, Width = size.Width, Height = size.Height, Left = -30_000, Top = -30_000, WindowStartupLocation = WindowStartupLocation.Manual,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false
        };
        pad._window.Show();
        return pad;
    }

    public CardWebView Browser(int index) => Find<CardWebView>(Cards.Children[index])!;

    public int Live => Enumerable.Range(0, Links.Count).Count(i => Find<CardWebView>(Cards.Children[i]) is { IsLive: true });

    public void Look(double x, double y, double zoom) => _view.Matrix = new Matrix(zoom, 0, 0, zoom, x, y);

    public static async Task UntilAsync(Func<bool> isSo, string otherwise, double seconds = 20)
    {
        for (DateTime end = DateTime.UtcNow.AddSeconds(seconds); !isSo();)
        {
            Assert.True(DateTime.UtcNow < end, otherwise);
            await Task.Delay(50);
        }
    }

    /// <summary>The longest time, in milliseconds, in which the window did not take input while <paramref name="work"/> went on.</summary>
    public static async Task<double> LongestPauseAsync(Func<Task> work)
    {
        Dispatcher ui = Dispatcher.CurrentDispatcher;
        double longest = 0;
        using var stop = new CancellationTokenSource();
        Task watch = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                long asked = Stopwatch.GetTimestamp();
                await ui.InvokeAsync(() => { }, DispatcherPriority.Input);
                longest = Math.Max(longest, Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
                await Task.Delay(2);
            }
        });
        await work();
        await stop.CancelAsync();
        await watch;
        return longest;
    }

    /// <summary>What the pad looks like, with the pages drawn as the PNG export draws them.</summary>
    public async Task<BitmapSource> DrawAsync(string? file = null, double scale = 1)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var host = (FrameworkElement)_window.Content;
        var drawing = new DrawingVisual();
        using (DrawingContext dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(new VisualBrush(host) { Stretch = Stretch.None, Viewbox = new Rect(host.RenderSize), ViewboxUnits = BrushMappingMode.Absolute }, null, new Rect(host.RenderSize));
            foreach (App.CanvasLayer.CardSnapshotSource source in App.CanvasLayer.CardSnapshotRegistry.Current.Where(s => s.Host.Dispatcher == Dispatcher.CurrentDispatcher && s.Host.IsDescendantOf(host)))
            {
                if (await source.CaptureAsync(CancellationToken.None) is { } image)
                {
                    dc.DrawImage(image, source.Host.TransformToAncestor(host).TransformBounds(new Rect(source.Host.RenderSize)));
                }
            }
        }

        var target = new RenderTargetBitmap((int)(host.ActualWidth * scale), (int)(host.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        target.Render(drawing);
        if (file is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(target) } };
            using FileStream to = File.Create(file);
            png.Save(to);
        }

        return target;
    }

    public async ValueTask DisposeAsync()
    {
        _window.Close();
        CardWebView.CloseSpareBrowsers();
        CardWebView.DataFolder = null;
        await Fixture.DisposeAsync();
        for (int attempt = 0; attempt < 40 && Directory.Exists(_folder); attempt++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100); // the browser closes its files a moment later
            }
        }
    }

    public static T? Find<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child as T is { } found || (found = Find<T>(child)!) is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static CanvasItem Card(Guid pad, string url, Rect place, string? metadata)
    {
        CanvasItem item = CanvasItem.Create(pad, CanvasItemType.Link, new Uri(url).Host, CanvasRect.Create(place.X, place.Y, place.Width, place.Height), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: url);
        item.SetMetadata(metadata, DateTimeOffset.UtcNow);
        return item;
    }
}
