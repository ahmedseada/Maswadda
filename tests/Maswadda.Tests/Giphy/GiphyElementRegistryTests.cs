using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Giphy;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Giphy;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Giphy;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Giphy;

/// <summary>The GIPHY elements on F's registry (H's bridge replaced): definitions, view model, actions and settings rows.</summary>
public sealed class GiphyElementRegistryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Registry_HasGifStickerAndVideoSticker_WithTheirPersistedValues_AndOneSliderEntry()
    {
        Assert.Equal(46, (int)CanvasItemType.Gif);
        Assert.Equal(47, (int)CanvasItemType.Sticker);
        Assert.Equal(48, (int)CanvasItemType.VideoSticker);

        ElementDefinition gif = ElementRegistry.Default.Get(CanvasItemType.Gif);
        ElementDefinition sticker = ElementRegistry.Default.Get(CanvasItemType.Sticker);
        ElementDefinition video = ElementRegistry.Default.Get(CanvasItemType.VideoSticker);
        Assert.IsType<GifElementDefinition>(gif);
        Assert.IsType<StickerElementDefinition>(sticker);
        Assert.IsType<VideoStickerElementDefinition>(video);

        Assert.Equal(ElementChromeMode.Frameless, sticker.ChromeMode);
        Assert.Equal(ElementChromeMode.Standard, gif.ChromeMode);
        Assert.Equal(ElementChromeMode.Standard, video.ChromeMode);
        Assert.All(new[] { gif, sticker, video }, d => Assert.Equal("Elements/Giphy/GiphyElements.xaml", d.ResourceDictionaryPath));
        Assert.All(new[] { gif, sticker, video }, d => Assert.Equal(ElementCategory.Media, d.Category));

        // One "GIF / Sticker" entry opens the picker (tabs for all three kinds); Quick Open "New …" uses the same list.
        Assert.Contains(gif, ElementRegistry.Default.SliderEntries);
        Assert.Equal("GIF / Sticker", gif.DisplayName);
        Assert.DoesNotContain(sticker, ElementRegistry.Default.SliderEntries);
        Assert.DoesNotContain(video, ElementRegistry.Default.SliderEntries);
    }

    [Fact]
    public void TheTemporaryBridge_IsGone()
    {
        System.Reflection.Assembly app = typeof(GiphyPickerLauncher).Assembly;
        Assert.Null(app.GetType("Maswadda.App.Giphy.GiphyElementRegistration"));
        Assert.Null(app.GetType("Maswadda.App.Giphy.GiphyElementFieldConverter"));
        Assert.Null(app.GetType("Maswadda.App.Giphy.GiphyItemTypeToVisibilityConverter"));
        Assert.DoesNotContain(typeof(MainViewModel).GetProperties(), p => p.Name == "GiphyPicker");
    }

    [Fact]
    public void GiphyCard_ReadsTheCore_CopiesThroughIt_AndSharesOnlyItsTitleWithAi()
    {
        var data = new GiphyElementData
        {
            Kind = GiphyMediaKind.VideoSticker,
            GiphyId = "abc",
            Title = "Dancing cat",
            PageUrl = "https://giphy.com/clips/abc",
            MediaUrl = "https://media.giphy.com/abc.mp4",
            Username = "catlover",
            HasSound = true,
            SearchPhrase = "dancing cat"
        };
        string json = ElementJson.Serialize(data);
        using CanvasItemViewModel vm = Create(CanvasItemType.VideoSticker, "Dancing cat", json);

        GiphyMediaElementViewModel giphy = Assert.IsType<GiphyMediaElementViewModel>(vm);
        Assert.Equal(GiphyMediaKind.VideoSticker, giphy.Kind);
        Assert.True(giphy.HasSound);
        Assert.Equal("via GIPHY · @catlover", giphy.Attribution);
        Assert.False(giphy.CanEditText);
        Assert.False(giphy.CanEditCaption);
        Assert.Equal("Dancing cat", giphy.AiContextText);
        Assert.Contains("dancing cat", giphy.SearchText, StringComparison.Ordinal);

        GiphyElementCore core = GiphyElementCore.Load(json);
        Assert.Equal(core.ToPlainText(), vm.ToPlainText());
        Assert.Equal(core.ToMarkdown("Dancing cat"), vm.ToMarkdown());

        using CanvasItemViewModel sticker = Create(CanvasItemType.Sticker, "Me", ElementJson.Serialize(new GiphyElementData { Kind = GiphyMediaKind.Sticker, Source = GiphyElementData.SourceCutout }));
        Assert.True(sticker.IsFrameless);
        Assert.Null(Assert.IsType<GiphyMediaElementViewModel>(sticker).Attribution);
    }

    [Fact]
    public async Task WithThePicker_ReactWithAGif_IsOnEveryCard_AndMakeASticker_IsInsideTheImageWorkflows()
    {
        ElementBoardHarness harness = await ElementBoardHarness.CreateAsync((board, sp) =>
            new DictionaryServiceProvider(sp).Add(CreateLauncher(board, sp)));
        string png = Path.Combine(Path.GetTempPath(), $"giphy-registry-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(png, [1, 2, 3, 4]);
        try
        {
            await harness.OpenPadAsync(
                pad => CanvasItem.Create(pad, CanvasItemType.Text, "Note", CanvasRect.Create(0, 0, 200, 120), StorageMode.Inline, Now, textContent: "hello"),
                pad => CanvasItem.Create(pad, CanvasItemType.Image, "Photo", CanvasRect.Create(300, 0, 200, 120), StorageMode.ExternalLinked, Now, filePath: png));
            BoardViewModel board = harness.Board;
            ElementActionContext context = board.CreateActionContext();
            CanvasItemViewModel note = board.Items.Single(i => i.ItemType == CanvasItemType.Text);
            CanvasItemViewModel photo = board.Items.Single(i => i.ItemType == CanvasItemType.Image);

            ActionDescriptor react = note.GetActions(context, ActionPlacement.ContextMenu).Single(a => a.Id == "card.reactGif");
            Assert.True((react.Placement & ActionPlacement.Popover) != 0);
            Assert.Same(note, react.CommandParameter);
            Assert.True(react.Command!.CanExecute(react.CommandParameter));
            Assert.Contains(photo.GetActions(context), a => a.Id == "card.reactGif");

            ActionDescriptor vision = photo.GetActions(context).Single(a => a.Id == "image.vision");
            ActionDescriptor makeSticker = vision.Children.Single(c => c.Id == "image.vision.makeSticker");
            Assert.Equal("Make a Sticker from This Image", makeSticker.Label);
            Assert.Same(photo, makeSticker.CommandParameter);
            Assert.DoesNotContain(note.GetActions(context), a => a.Id == "image.vision.makeSticker" || a.Children.Any(c => c.Id == "image.vision.makeSticker"));
        }
        finally
        {
            await harness.DisposeAsync();
            try
            {
                File.Delete(png);
            }
            catch (IOException)
            {
                // The thumbnail decoder may still hold the file for a moment; it is in the temp folder.
            }
        }
    }

    [Fact]
    public async Task WithoutThePicker_NoGiphyActionsAreOffered()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(pad => CanvasItem.Create(pad, CanvasItemType.Text, "Note", CanvasRect.Create(0, 0, 200, 120), StorageMode.Inline, Now, textContent: "hello"));

        Assert.DoesNotContain(harness.Board.Items[0].GetActions(harness.Board.CreateActionContext()), a => a.Id == "card.reactGif");
    }

    [Fact]
    public void Settings_Integrations_HasTheGiphyKeyRatingAndLanguageRows()
    {
        Assert.Contains(SettingsCatalog.Categories, c => c.Id == SettingCategory.Integrations);
        List<SettingDescriptor> rows = SettingsCatalog.All.Where(d => d.Category == SettingCategory.Integrations).ToList();

        Assert.Contains(rows, d => d is ActionSettingDescriptor { Key: SettingsCatalog.SetGiphyKeyAction });
        Assert.Contains(rows, d => d is ActionSettingDescriptor { Key: SettingsCatalog.RemoveGiphyKeyAction });
        Assert.Contains(rows, d => d is ActionSettingDescriptor { Key: SettingsCatalog.GetGiphyKeyAction });
        var rating = Assert.IsType<ChoiceSettingDescriptor>(rows.Single(d => d.Key == nameof(AppSettings.GiphyContentRating)));
        var language = Assert.IsType<ChoiceSettingDescriptor>(rows.Single(d => d.Key == nameof(AppSettings.GiphyLanguage)));
        Assert.Equal(GiphyContentOptions.Ratings, rating.Options.Select(o => (string)o.Value).ToList());
        Assert.Equal(GiphyContentOptions.Languages, language.Options.Select(o => (string)o.Value).ToList());

        AppSettings updated = rating.Set(AppSettings.Default, "pg-13");
        Assert.Equal("pg-13", updated.GiphyContentRating);
        Assert.Equal("pg", rating.Set(AppSettings.Default, "nonsense").GiphyContentRating);
        Assert.True(SettingsCatalog.Find(SettingsCatalog.SetGiphyKeyAction)!.Matches("giphy api key"));

        // The protected key is never a bindable row.
        Assert.DoesNotContain(SettingsCatalog.All, d => d.Key == nameof(AppSettings.GiphyApiKeyProtected));
    }

    [Fact]
    public void Dpapi_SecretProtector_IsRegisteredOnce()
    {
        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaDpapiOnce_{Guid.NewGuid():N}");
        try
        {
            ServiceCollection services = new();
            services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = root });
            services.AddMaswaddaGiphy();

            Assert.Single(services, d => d.ServiceType == typeof(ISecretProtector));
            Assert.Single(services, d => d.ServiceType == typeof(IGiphyApiKeyStore));
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Serilog may still hold the log file; best effort.
            }
        }
    }

    private static GiphyPickerLauncher CreateLauncher(BoardViewModel board, IServiceProvider sp)
    {
        var settings = new GiphyFakeSettings();
        var client = new FakeGiphyClient();
        var picker = new GiphyPickerViewModel(client, new FakeGiphyKeyStore(), new GiphySuggestionService(null, settings), settings);
        var inserter = new GiphyInsertService(client, sp.GetRequiredService<IVaultStorageService>(), sp.GetRequiredService<ICanvasItemRepository>(), new FakeDateTimeProvider());
        return new GiphyPickerLauncher(board, picker, inserter, new RecordingNotificationCenter(), sp.GetRequiredService<IOperationTracker>());
    }

    private static CanvasItemViewModel Create(CanvasItemType type, string title, string? text) =>
        ElementRegistry.Default.CreateViewModel(
            CanvasItem.Create(Guid.NewGuid(), type, title, CanvasRect.Create(0, 0, 300, 300), StorageMode.VaultManaged, Now, textContent: text),
            new ElementServices(new FakeVaultStorageService(Path.GetTempPath()), new InlineUiDeliveryBus(), new RecordingNotificationCenter(), NullLogger.Instance));
}
