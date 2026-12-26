using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Giphy;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Presentation;
using Maswadda.Tests.Sharing;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using XamlAnimatedGif;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>Fit or Cover of picture and video cards: the choice, what is kept of it, and what is drawn.</summary>
public sealed class MediaFitTests : IDisposable
{
    private static readonly CanvasItemType[] MediaTypes = [CanvasItemType.Image, CanvasItemType.Gif, CanvasItemType.Sticker, CanvasItemType.VideoSticker, CanvasItemType.Video, CanvasItemType.Link];

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaMediaFit_").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void Defaults_AreThePresentLooks_AndOnlyMediaCardsHaveAChoice()
    {
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            MediaFit? expected = !MediaTypes.Contains(definition.Type) ? null : definition.Type == CanvasItemType.Video ? MediaFit.Cover : MediaFit.Fit;
            Assert.Equal(expected, definition.DefaultMediaFit);
            using CanvasItemViewModel card = Card(definition.Type, metadata: "{\"mediaFit\":\"stretchy\"}");
            Assert.Equal(expected, card.EffectiveMediaFit);
        }

        using CanvasItemViewModel image = Card(CanvasItemType.Image);
        image.ApplyMediaFit(MediaFit.Cover, DateTimeOffset.UnixEpoch);
        Assert.Equal((MediaFit.Cover, Stretch.UniformToFill, "cover"), (image.EffectiveMediaFit, image.MediaStretch, CardMetadata.Parse(image.Model.Metadata).GetText("mediaFit")));
        image.ApplyMediaFit(MediaFit.Fit, DateTimeOffset.UnixEpoch);
        Assert.Null(image.Model.Metadata);
    }

    [Fact]
    public async Task TheAction_SetsEverySelectedMediaCard_InOneUndoStep_AndItIsKept()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Media");
        Board other = await h.CreatePadAsync("Other");
        foreach (CanvasItemType type in MediaTypes.Append(CanvasItemType.Text))
        {
            await h.Items.SaveAsync(Item(type, pad.Id));
        }

        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        BoardViewModel board = h.Board;
        board.SelectByIds(board.Items.Select(i => i.Id));
        CanvasItemViewModel image = board.Items.Single(i => i.ItemType == CanvasItemType.Image);
        Assert.Equal([true, false], Choices(image).Select(c => c.IsChecked));
        Assert.Equal(["Fit", "Cover"], Choices(image).Select(c => c.Label));
        Assert.All(Choices(image), c => Assert.False(string.IsNullOrWhiteSpace(c.ToolTip)));

        await RunAsync(Choices(image)[1]);
        Assert.Equal([false, true], Choices(image).Select(c => c.IsChecked));
        Assert.All(board.Items, i => Assert.Equal(i.ItemType != CanvasItemType.Text, i.IsMediaCover));
        Assert.Null(board.Items.Single(i => i.ItemType == CanvasItemType.Text).Model.Metadata);

        Assert.True(await board.UndoAsync());
        Assert.Equal([CanvasItemType.Video], board.Items.Where(i => i.IsMediaCover).Select(i => i.ItemType));
        Assert.True(await board.RedoAsync());
        Assert.Equal(MediaTypes.Length, board.Items.Count(i => i.IsMediaCover));

        // A restart reads the store.
        board.LoadSnapshot((await h.Workspace.LoadBoardAsync(pad.Id))!);
        Assert.Equal(MediaTypes.Length, board.Items.Count(i => i.IsMediaCover));

        // Fit on the video is a choice of its own too; the copies keep both.
        board.SelectItem(board.Items.Single(i => i.ItemType == CanvasItemType.Video), additive: false);
        await RunAsync(Choices(board.PrimarySelectedItem!)[0]);
        board.SelectByIds(board.Items.Select(i => i.Id));
        await ((AsyncRelayCommand)board.CopySelectedToPadCommand).ExecuteAsync(other.Id);
        AssertChosen(await h.Items.GetByBoardIdAsync(other.Id));
        await ((AsyncRelayCommand)h.Main.CommandForShortcut(ShortcutCatalog.Duplicate)!).ExecuteAsync(null);
        IReadOnlyList<CanvasItem> all = await h.Items.GetByBoardIdAsync(pad.Id);
        Assert.Equal(2 * (MediaTypes.Length + 1), all.Count);
        AssertChosen(all);

        List<ActionDescriptor> Choices(CanvasItemViewModel card) =>
            [.. card.GetActions(((IElementHost)board).CreateActionContext(), ActionPlacement.Popover).Single(a => a.Id == "card.mediaFit").Children];

        static Task RunAsync(ActionDescriptor action) => ((AsyncRelayCommand)action.Command!).ExecuteAsync(action.CommandParameter);

        static void AssertChosen(IEnumerable<CanvasItem> items) => Assert.All(items, i => Assert.Equal(
            i.ItemType switch { CanvasItemType.Text => (MediaFit?)null, CanvasItemType.Video => MediaFit.Fit, _ => MediaFit.Cover }, MediaFits.Of(CardMetadata.Parse(i.Metadata))));
    }

    [Fact]
    public async Task AGuest_SeesTheOwnersChoice_AndMayChangeIt()
    {
        CanvasItem picture = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            string file = Path.Combine(f.Root, "chart.png");
            Save(Bands(48, 16), file);
            picture = await f.AddAsync("Chart", CanvasItemType.Image, file: file);
            picture.SetMetadata("{\"mediaFit\":\"cover\"}", f.Clock.UtcNow);
            await f.Items.SaveAsync(picture);
        });
        Visitor sara = await owner.EnterWithControlAsync();
        SharedCard shown = sara.Visit.Card(picture.Id)!;
        Assert.Equal("cover", shown.Fit);
        CanvasItem onScreen = SharedCards.ToItem(shown, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch, null);
        Assert.Equal(MediaFit.Cover, MediaFits.Of(CardMetadata.Parse(onScreen.Metadata)));
        Assert.Null(SharedCards.Clean(shown with { Fit = "url(x)" })!.Fit);

        Assert.Null(await sara.EditAsync([shown with { Fit = "fit" }]));
        Assert.Equal(MediaFit.Fit, MediaFits.Of(CardMetadata.Parse((await owner.Items.GetByIdAsync(picture.Id))!.Metadata)));
    }

    [Theory]
    [InlineData(CanvasItemType.Image, "Dark")]
    [InlineData(CanvasItemType.Gif, "Light")]
    [InlineData(CanvasItemType.Sticker, "Dark")]
    [InlineData(CanvasItemType.VideoSticker, "Dracula")]
    [InlineData(CanvasItemType.Video, "Light")]
    public void Drawn_FitShowsAll_CoverFillsFromTheMiddle_AndWhatLiesOverItStays(CanvasItemType type, string theme) => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        foreach (string frame in new[] { "standard", "frameless" })
        {
            foreach (bool wide in new[] { true, false })
            {
                using CanvasItemViewModel card = Card(type, wide ? new Size(220, 420) : new Size(460, 220), Picture(type, wide), $"{{\"frame\":\"{frame}\",\"mediaFit\":\"fit\"}}");
                await ShowPictureAsync(card, wide);
                var chrome = new ElementChrome { DataContext = card };
                Border pad = ElementScreen.Host(chrome);
                pad.Resources = resources;
                using var window = new HwndSource(new HwndSourceParameters("hidden") { WindowStyle = 0, Width = 500, Height = 460 }) { RootVisual = pad };
                var size = new Size(card.Width, card.Height);
                await ElementScreen.ShowAsync(pad, size);
                RoundedGrid body = Find<RoundedGrid>(chrome).Single();
                await UntilAsync(() => PictureOf(body) is { ActualWidth: > 0, Source: BitmapSource source } && IsDrawn(source));
                await ElementScreen.ShowAsync(pad, size);
                Image image = PictureOf(body)!;
                ImageSource before = image.Source;
                Animator? animator = AnimationBehavior.GetAnimator(image);
                string name = $"{type}-{frame}-{(wide ? "wide-in-tall" : "tall-in-wide")}";

                // Fit: both ends of the picture show, and the card is empty beside it.
                Rect fit = BoundsIn(image, body);
                Assert.True(new Rect(-1, -1, body.ActualWidth + 2, body.ActualHeight + 2).Contains(fit), $"{name}: {fit}");
                Color[] pixels = Draw(pad, size, name + "-fit");
                (Point first, Point last) = wide
                    ? (new Point(fit.Left + 8, fit.Top + (fit.Height / 2)), new Point(fit.Right - 8, fit.Top + (fit.Height / 2)))
                    : (new Point(fit.Left + (fit.Width / 2), fit.Top + 8), new Point(fit.Left + (fit.Width / 2), fit.Bottom - 35));
                Assert.Equal((Colors.Red, Colors.Blue), (At(pixels, first), At(pixels, last)));
                Assert.NotEqual(Colors.Lime, At(pixels, new Point(wide ? body.ActualWidth / 2 : 12, wide ? 30 : body.ActualHeight / 2)));
                List<Rect> overlays = Overlays(body, image);

                card.ApplyMediaFit(MediaFit.Cover, DateTimeOffset.UtcNow);
                await ElementScreen.ShowAsync(pad, size);
                Rect cover = BoundsIn(image, body);
                Assert.True(cover.Contains(new Rect(1, 1, body.ActualWidth - 2, body.ActualHeight - 2)), $"{name}: {cover}");
                Assert.Equal((body.ActualWidth / 2, body.ActualHeight / 2), (cover.Left + (cover.Width / 2), cover.Top + (cover.Height / 2)), new Near());
                pixels = Draw(pad, size, name + "-cover");
                foreach (Point p in new[] { new Point(12, 12), new Point(body.ActualWidth - 12, 12), new Point(3, body.ActualHeight * 0.7), new Point(body.ActualWidth - 3, body.ActualHeight * 0.7) })
                {
                    Assert.True(At(pixels, p) == Colors.Lime, $"{name}: {At(pixels, p)} at {p}");
                }

                Assert.All(new[] { new Point(1, 1), new Point(body.ActualWidth - 2, 1) }, corner => Assert.NotEqual(Colors.Lime, At(pixels, corner)));
                Assert.Equal(overlays, Overlays(body, image));

                // The same picture went on: nothing was read or started again.
                Assert.Same(animator, AnimationBehavior.GetAnimator(image));
                Assert.True(animator is not null || ReferenceEquals(before, image.Source) || type == CanvasItemType.Image);
                if (Find<MediaElement>(body).SingleOrDefault() is { } player)
                {
                    Assert.Equal(Stretch.UniformToFill, player.Stretch);
                }

                window.RootVisual = null;

                Color At(Color[] drawn, Point inBody)
                {
                    Point p = body.TranslatePoint(inBody, pad);
                    return drawn[((int)p.Y * (int)size.Width) + (int)p.X];
                }
            }
        }
    });

    [Fact]
    public void ThePopup_ShowsTheWholeGif() => ElementScreen.OnUi(async () =>
    {
        using CanvasItemViewModel card = Card(CanvasItemType.Gif, file: Picture(CanvasItemType.Gif, wide: true), metadata: "{\"mediaFit\":\"cover\"}");
        var popup = new ContentPresenter { Content = card };
        ElementChrome.SetOwner(popup, card);
        Border host = ElementScreen.Host(popup);
        host.Resources = ElementScreen.LoadResources("Dark");
        await ElementScreen.ShowAsync(host, new Size(300, 300));
        AnimatedMediaView view = Find<AnimatedMediaView>(popup).Single();
        RoundedGrid body = Find<RoundedGrid>(popup).Single();
        Assert.Equal((Stretch.UniformToFill, true), (view.Stretch, body.IsRounded));
        ElementChrome.SetIsPreview(popup, true);
        Assert.Equal((Stretch.Uniform, false), (view.Stretch, body.IsRounded));
    });

    [Fact]
    public async Task AWidePicture_IsReadSharper_WhenItCovers()
    {
        string file = Path.Combine(_folder, "panorama.png");
        Save(Bands(1600, 200), file);
        using CanvasItemViewModel card = Card(CanvasItemType.Image, file: file);
        await UntilAsync(() => card.ThumbnailSource is not null);
        Assert.Equal(480, ((BitmapSource)card.ThumbnailSource!).PixelWidth);
        card.ApplyMediaFit(MediaFit.Cover, DateTimeOffset.UtcNow);
        Assert.NotNull(card.ThumbnailSource);
        Assert.False(card.IsThumbnailLoading);
        await UntilAsync(() => card.ThumbnailSource is BitmapSource { PixelWidth: 1600 });
    }

    private static CanvasItem Item(CanvasItemType type, Guid pad, Size? size = null, string? file = null, string? metadata = null) =>
        CanvasItem.Create(pad, type, type.ToString(), CanvasRect.Create(0, 0, size?.Width ?? 300, size?.Height ?? 200), file is null ? StorageMode.Inline : StorageMode.ExternalLinked,
            DateTimeOffset.UnixEpoch, filePath: file, originalFileName: file is null ? null : Path.GetFileName(file), metadata: metadata);

    private CanvasItemViewModel Card(CanvasItemType type, Size? size = null, string? file = null, string? metadata = null) =>
        ElementRegistry.Default.CreateViewModel(Item(type, Guid.NewGuid(), size, file, metadata), new ElementServices(
            new FakeVaultStorageService(Path.Combine(_folder, "Vault")), new InlineUiDeliveryBus(), new RecordingNotificationCenter(), NullLogger.Instance));

    /// <summary>The file of the card; a video gets its poster from <see cref="ShowPictureAsync"/>.</summary>
    private string? Picture(CanvasItemType type, bool wide)
    {
        if (type == CanvasItemType.Video)
        {
            return null;
        }

        string file = Path.Combine(_folder, (wide ? "wide" : "tall") + (type == CanvasItemType.Image ? ".png" : ".gif"));
        Save(wide ? Bands(480, 160) : Bands(160, 480), file);
        return file;
    }

    private static async Task ShowPictureAsync(CanvasItemViewModel card, bool wide)
    {
        if (card.ItemType == CanvasItemType.Video)
        {
            typeof(CanvasItemViewModel).GetProperty(nameof(CanvasItemViewModel.ThumbnailSource), BindingFlags.Instance | BindingFlags.Public)!
                .GetSetMethod(nonPublic: true)!.Invoke(card, [wide ? Bands(480, 160) : Bands(160, 480)]);
            card.Model.ConvertToVaultManaged("film.mp4", null, DateTimeOffset.UtcNow); // an empty card would ask for a file
            card.RefreshFromModel();
        }
        else if (card.ItemType == CanvasItemType.Image)
        {
            await UntilAsync(() => card.ThumbnailSource is not null);
        }
    }

    /// <summary>Red, green and blue along the long side.</summary>
    private static BitmapSource Bands(int width, int height)
    {
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
        {
            Brush[] colours = [Brushes.Red, Brushes.Lime, Brushes.Blue];
            for (int i = 0; i < 3; i++)
            {
                context.DrawRectangle(colours[i], null, width > height
                    ? new Rect(i * width / 3, 0, width / 3, height)
                    : new Rect(0, i * height / 3, width, height / 3));
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Save(BitmapSource picture, string file)
    {
        BitmapEncoder encoder = Path.GetExtension(file) == ".gif" ? new GifBitmapEncoder() : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using FileStream stream = File.Create(file);
        encoder.Save(stream);
    }

    /// <summary>The card's pixels; also a PNG in the folder MASWADDA_TEST_PICTURES, when it is set, to look at.</summary>
    private static Color[] Draw(Visual visual, Size size, string name)
    {
        int width = (int)size.Width, height = (int)size.Height;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        if (Environment.GetEnvironmentVariable("MASWADDA_TEST_PICTURES") is { Length: > 0 } folder)
        {
            Save(bitmap, Path.Combine(folder, name + ".png"));
        }

        byte[] bytes = new byte[width * height * 4];
        bitmap.CopyPixels(bytes, width * 4, 0);
        return [.. bytes.Chunk(4).Select(b => Color.FromArgb(b[3], b[2], b[1], b[0]))];
    }

    private static Image? PictureOf(DependencyObject body) => Find<Image>(body).SingleOrDefault();

    /// <summary>A GIF's bitmap is there before its first frame is in it.</summary>
    private static bool IsDrawn(BitmapSource picture)
    {
        byte[] pixel = new byte[4];
        new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        return pixel[3] != 0;
    }

    private static Rect BoundsIn(FrameworkElement element, Visual body) =>
        element.TransformToAncestor(body).TransformBounds(new Rect(element.RenderSize));

    /// <summary>Where everything but the picture lies in the body.</summary>
    private static List<Rect> Overlays(Visual body, Image picture) =>
        [.. Find<FrameworkElement>(body).Where(e => e != picture && e is not MediaElement).Select(e => BoundsIn(e, body))];

    private static IEnumerable<T> Find<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (T inner in Find<T>(child))
            {
                yield return inner;
            }
        }
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(done());
    }

    /// <summary>Equal within a pixel.</summary>
    private sealed class Near : IEqualityComparer<(double X, double Y)>
    {
        public bool Equals((double X, double Y) a, (double X, double Y) b) => Math.Abs(a.X - b.X) < 1 && Math.Abs(a.Y - b.Y) < 1;

        public int GetHashCode((double X, double Y) value) => 0;
    }
}
