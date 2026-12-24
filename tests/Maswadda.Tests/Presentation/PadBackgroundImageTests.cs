using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Presentation;

[Trait("Category", "Presentation")]
public sealed class PadBackgroundImageTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaBgTests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [Fact]
    public void Spec_PatternOnly_IsStoredAsTheBareIdLikeBefore()
    {
        var spec = new CanvasBackgroundSpec { PatternId = "Dots" };

        Assert.Equal("Dots", spec.Serialize());
        Assert.Equal("Dots", CanvasBackgroundSpec.Parse("Dots").PatternId);
        Assert.False(CanvasBackgroundSpec.Parse("Dots").HasImage);

        // Old and unknown values still open.
        Assert.Equal("Doodle", CanvasBackgroundSpec.Parse(null).PatternId);
        Assert.Equal("Doodle", CanvasBackgroundSpec.Parse("NoSuchStyle").PatternId);
        Assert.Equal("Doodle", CanvasBackgroundSpec.Parse("spec:{not json").PatternId);
    }

    [Fact]
    public void Spec_WithImage_RoundTripsEveryOption_AndClampsRanges()
    {
        var spec = new CanvasBackgroundSpec
        {
            PatternId = "Grid",
            ImageKey = "bg:abc.jpg",
            Fit = BackgroundImageFit.Tile,
            Opacity = 0.6,
            Dim = 0.4,
            Blur = 8,
            PatternOverImage = true,
            MovesWithCanvas = true
        };

        string stored = spec.Serialize();
        Assert.StartsWith(CanvasBackgroundSpec.SpecPrefix, stored, StringComparison.Ordinal);
        Assert.Equal(spec, CanvasBackgroundSpec.Parse(stored));
        Assert.True(CanvasBackgroundSpec.Parse(stored).ShowsPattern);

        CanvasBackgroundSpec wild = new CanvasBackgroundSpec { ImageKey = "bg:x.png", Opacity = 7, Dim = -1, Blur = 500 }.Normalized();
        Assert.Equal(1.0, wild.Opacity);
        Assert.Equal(0.0, wild.Dim);
        Assert.Equal(30.0, wild.Blur);
        Assert.False(new CanvasBackgroundSpec { ImageKey = "bg:x.png" }.ShowsPattern);
    }

    [Theory]
    [InlineData(BackgroundImageFit.Fill, 0, -200, 1000, 1000)]
    [InlineData(BackgroundImageFit.Fit, 200, 0, 600, 600)]
    [InlineData(BackgroundImageFit.Stretch, 0, 0, 1000, 600)]
    [InlineData(BackgroundImageFit.Center, 400, 200, 200, 200)]
    [InlineData(BackgroundImageFit.Tile, 0, 0, 200, 200)]
    public void Layout_PlacesTheImageForEachFillMode(BackgroundImageFit fit, double x, double y, double w, double h)
    {
        Rect area = new(0, 0, 1000, 600);

        Rect result = BackgroundImageLayout.Compute(area, new Size(200, 200), fit);

        Assert.Equal(new Rect(x, y, w, h), result);
    }

    [Fact]
    public void Layout_MovingWithCanvas_FollowsPanAndZoom_AndHandlesEmptyInput()
    {
        Rect centered = BackgroundImageLayout.ComputeWorldAnchored(new Size(400, 200), BackgroundImageFit.Fill, panX: 100, panY: 50, zoom: 2);
        Assert.Equal(new Rect(-300, -150, 800, 400), centered);

        Rect tile = BackgroundImageLayout.ComputeWorldAnchored(new Size(64, 64), BackgroundImageFit.Tile, 10, 20, 0.5);
        Assert.Equal(new Rect(10, 20, 32, 32), tile);

        Assert.True(BackgroundImageLayout.Compute(Rect.Empty, new Size(10, 10), BackgroundImageFit.Fill).IsEmpty);
        Assert.True(BackgroundImageLayout.Compute(new Rect(0, 0, 10, 10), new Size(0, 10), BackgroundImageFit.Fill).IsEmpty);
    }

    [Fact]
    public void ImageStore_CopiesIntoTheVaultOnce_DownscalesLargeImages_AndListsRecents()
    {
        RunSta(() =>
        {
            string library = Path.Combine(_tempRoot, "Vault", "_backgrounds");
            var store = new BackgroundImageStore(library);
            string source = Path.Combine(_tempRoot, "photo.png");
            Directory.CreateDirectory(_tempRoot);
            WritePng(source, 3000, 1500);

            string key = store.ImportFile(source);
            string? stored = store.ResolvePath(key);

            Assert.StartsWith(BackgroundImageStore.LibraryKeyPrefix, key, StringComparison.Ordinal);
            Assert.NotNull(stored);
            Assert.True(File.Exists(stored));
            Assert.StartsWith(library, stored, StringComparison.OrdinalIgnoreCase);

            // The pad no longer depends on the original file.
            File.Delete(source);
            BitmapFrame copy = BitmapFrame.Create(new Uri(stored!), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Assert.Equal(BackgroundImageStore.MaxDimension, Math.Max(copy.PixelWidth, copy.PixelHeight));
            Assert.Equal(1280, copy.PixelHeight);

            // Same picture again: stored once.
            string again = store.ImportBytes(EncodePng(3000, 1500));
            Assert.Equal(key, again);
            Assert.Single(Directory.GetFiles(library));
            Assert.Equal(key, store.Recent().Single().Key);

            Assert.Throws<NotSupportedException>(() => store.ImportBytes([1, 2, 3, 4]));
            Assert.NotNull(store.Load(BackgroundImageStore.BuiltInWallpapers[0].Key));
            Assert.Null(store.ResolvePath("builtin:Dawn"));
        });
    }

    [Fact]
    public void DownscaleFactor_OnlyShrinksImagesOverTheLimit()
    {
        Assert.Equal(1.0, BackgroundImageStore.DownscaleFactor(800, 600, 2560));
        Assert.Equal(0.5, BackgroundImageStore.DownscaleFactor(5120, 1000, 2560));
        Assert.Equal(0.5, BackgroundImageStore.DownscaleFactor(1000, 5120, 2560));
    }

    [Fact]
    public async Task PadBackgroundWithImage_PersistsPerPad_AndReloads()
    {
        var options = new MaswaddaStorageOptions { DataDirectory = _tempRoot };
        string stored = new CanvasBackgroundSpec { PatternId = "Dots", ImageKey = "bg:0123.jpg", Fit = BackgroundImageFit.Fit, Dim = 0.5 }.Serialize();
        Guid boardId;

        await using (ServiceProvider first = await BuildProviderAsync(options))
        {
            BoardWorkspaceService workspace = first.GetRequiredService<BoardWorkspaceService>();
            Board board = await workspace.CreateBoardAsync("Photo pad");
            boardId = board.Id;
            await workspace.SetCanvasBackgroundAsync(boardId, stored);
        }

        SqliteConnection.ClearAllPools();
        await using ServiceProvider second = await BuildProviderAsync(options);
        Board? reloaded = (await second.GetRequiredService<BoardWorkspaceService>().LoadBoardAsync(boardId))?.Board;
        CanvasBackgroundSpec spec = CanvasBackgroundSpec.Parse(reloaded?.CanvasBackgroundStyle);

        Assert.Equal("bg:0123.jpg", spec.ImageKey);
        Assert.Equal(BackgroundImageFit.Fit, spec.Fit);
        Assert.Equal(0.5, spec.Dim);
        Assert.Equal("Dots", spec.PatternId);
    }

    [Theory]
    [InlineData("Solid", false, false)]
    [InlineData("Dots", false, false)]
    [InlineData("Dots", true, true)]
    [InlineData("Solid", true, false)]
    public async Task PickingAPattern_ReplacesTheImage_UnlessThePatternIsDrawnOverIt(string pattern, bool overImage, bool keepsImage)
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        using PadOptionsViewModel options = await OpenPadWithImageAsync(h, overImage);

        await ((AsyncRelayCommand<BackgroundPresetOptionViewModel>)options.SelectBackgroundCommand)
            .ExecuteAsync(options.Backgrounds.Single(b => b.Id == pattern));

        Assert.Equal(keepsImage, options.HasImage);
        CanvasBackgroundSpec saved = CanvasBackgroundSpec.Parse((await h.ReloadAsync(h.Board.ActiveBoard!.Id)).CanvasBackgroundStyle);
        Assert.Equal((pattern, keepsImage), (saved.PatternId, saved.HasImage));
    }

    [Fact]
    public async Task RemoveImage_LeavesOnlyThePattern()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        using PadOptionsViewModel options = await OpenPadWithImageAsync(h, overImage: false);

        Assert.True(options.RemoveImageCommand.CanExecute(null));
        await ((AsyncRelayCommand)options.RemoveImageCommand).ExecuteAsync(null);

        Assert.False(options.HasImage);
        Assert.False(options.RemoveImageCommand.CanExecute(null));
        Assert.Equal("Grid", (await h.ReloadAsync(h.Board.ActiveBoard!.Id)).CanvasBackgroundStyle);
    }

    private async Task<PadOptionsViewModel> OpenPadWithImageAsync(PadWorkspaceHarness h, bool overImage)
    {
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        var spec = new CanvasBackgroundSpec { PatternId = "Grid", ImageKey = BackgroundImageStore.BuiltInWallpapers[0].Key, PatternOverImage = overImage };
        await ((AsyncRelayCommand<string>)h.Board.SetCanvasBackgroundStyleCommand).ExecuteAsync(spec.Serialize());
        var options = new PadOptionsViewModel(h.Board, h.Main.Settings, imageStore: new BackgroundImageStore(Path.Combine(_tempRoot, "bg")));
        Assert.True(options.HasImage);
        return options;
    }

    [Fact]
    public async Task ImageOptionRows_AreGeneratedFromDescriptors_AndWriteTheSpec()
    {
        CanvasBackgroundSpec spec = new() { ImageKey = "bg:a.jpg" };
        var rows = PadOptionsViewModel.ImageOptionDescriptors
            .Select(d => SettingRowFactory.CreateValueRow<CanvasBackgroundSpec>(d, () => spec, change =>
            {
                spec = change(spec);
                return Task.CompletedTask;
            }))
            .ToList();

        Assert.All(rows, Assert.NotNull);
        var opacity = (NumberSettingRow)rows.Single(r => r!.Key == "ImageOpacity")!;
        Assert.Equal("100", opacity.Text);
        opacity.Text = "40";
        Assert.True(await opacity.CommitAsync());
        Assert.Equal(0.4, spec.Opacity, 6);

        opacity.Text = "5";
        Assert.False(await opacity.CommitAsync());
        Assert.Equal(0.4, spec.Opacity, 6);

        var fit = (ChoiceSettingRow)rows.Single(r => r!.Key == "ImageFit")!;
        await fit.SetValueAsync(BackgroundImageFit.Tile);
        Assert.Equal(BackgroundImageFit.Tile, spec.Fit);

        var moves = (ToggleSettingRow)rows.Single(r => r!.Key == "MovesWithCanvas")!;
        await moves.SetValueAsync(true);
        Assert.True(spec.MovesWithCanvas);
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException($"STA test failed: {failure}");
        }
    }

    private static byte[] EncodePng(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(i % 251);
            pixels[i + 1] = 120;
            pixels[i + 2] = 200;
            pixels[i + 3] = 255;
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void WritePng(string path, int width, int height) => File.WriteAllBytes(path, EncodePng(width, height));

    private static async Task<ServiceProvider> BuildProviderAsync(MaswaddaStorageOptions options)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(options);
        services.AddSingleton<IClipboardPort>(new FakeClipboardPort());
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }
}
