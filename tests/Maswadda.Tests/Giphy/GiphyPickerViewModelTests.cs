using Maswadda.App.Giphy;
using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;
using Xunit;

namespace Maswadda.Tests.Giphy;

public sealed class GiphyPickerViewModelTests
{
    private static GiphyPickerViewModel Create(
        FakeGiphyClient client,
        FakeGiphyKeyStore keys,
        IAiTextAssistant? assistant = null,
        GiphyFakeSettings? settings = null)
    {
        settings ??= new GiphyFakeSettings();
        return new GiphyPickerViewModel(client, keys, new GiphySuggestionService(assistant, settings), settings);
    }

    [Fact]
    public async Task WithoutAKey_ShowsTheAddYourKeyPanel_AndNeverCallsGiphy()
    {
        var client = new FakeGiphyClient();
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore(key: null));

        await vm.OpenAsync(GiphyPickerContext.Empty);

        Assert.True(vm.IsKeyMissing);
        Assert.True(vm.ShowKeyPanel);
        Assert.False(vm.ShowResults);
        Assert.Contains("developers.giphy.com", vm.KeyPanelMessage);
        Assert.Empty(client.Queries);
        Assert.Empty(vm.Results);
    }

    [Fact]
    public async Task SavingAKey_StartsWithTrending()
    {
        var client = new FakeGiphyClient();
        var keys = new FakeGiphyKeyStore(key: null);
        using GiphyPickerViewModel vm = Create(client, keys);
        await vm.OpenAsync(GiphyPickerContext.Empty);

        vm.ApiKeyInput = "  my-new-key ";
        await ((Maswadda.App.ViewModels.AsyncRelayCommand)vm.SaveKeyCommand).ExecuteAsync();

        Assert.Equal("my-new-key", keys.Key);
        Assert.False(vm.ShowKeyPanel);
        GiphyQuery query = Assert.Single(client.Queries);
        Assert.True(query.IsTrending);
        Assert.Equal(2, vm.Results.Count);
    }

    [Fact]
    public async Task OpeningWithoutSelection_ShowsTrendingGifs_AndSelectsTheFirst()
    {
        var client = new FakeGiphyClient();
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore());

        await vm.OpenAsync(GiphyPickerContext.Empty);

        GiphyQuery query = Assert.Single(client.Queries);
        Assert.True(query.IsTrending);
        Assert.Equal(GiphyMediaKind.Gif, query.Kind);
        Assert.Equal("pg", query.Rating);
        Assert.Equal("Trending GIFs", vm.HeaderText);
        Assert.Same(vm.Results[0], vm.SelectedTile);
        Assert.Equal("fixed_width_small", vm.SelectedTile!.Preview!.Name);
    }

    [Fact]
    public async Task SwitchingTabs_SearchesTheNewKind()
    {
        var client = new FakeGiphyClient();
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore());
        await vm.OpenAsync(GiphyPickerContext.Empty);

        vm.IsStickerKind = true;
        await vm.RefreshAsync();

        Assert.Equal(GiphyMediaKind.Sticker, vm.SelectedKind);
        Assert.Equal(GiphyMediaKind.Sticker, client.Queries[^1].Kind);
        Assert.Equal("Trending Stickers", vm.HeaderText);
    }

    [Fact]
    public async Task OpeningWithSelectedCards_PreSearchesTheFirstSuggestedPhrase_NotTheCardText()
    {
        var client = new FakeGiphyClient();
        var settings = new GiphyFakeSettings();
        await settings.SaveAsync(settings.Current with { EnableAiFeatures = true });
        var assistant = new FakeTextAssistant(AiResult<string>.Ok("PHRASES: mind blown | wow\nMOOD: surprised"));
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore(), assistant, settings);
        const string cardText = "Benchmark results: the new parser is 40x faster than the old one on the 2 GB customer log.";

        await vm.OpenAsync(new GiphyPickerContext([cardText], 1));

        Assert.Equal(["mind blown", "wow"], vm.SuggestedPhrases);
        Assert.Equal("Mood: surprised", vm.MoodLabel);
        Assert.Equal("mind blown", vm.Query);
        await Task.Delay(50);
        Assert.Contains(client.Queries, q => q.Text == "mind blown");
        Assert.DoesNotContain(client.Queries, q => (q.Text ?? string.Empty).Contains("Benchmark", StringComparison.Ordinal));
        Assert.Equal(cardText, Assert.Single(assistant.Calls).Text);
    }

    [Fact]
    public async Task Insert_RaisesTheRequestWithThePhraseAndContext()
    {
        var client = new FakeGiphyClient();
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore());
        var reaction = new GiphyPickerContext(["hello"], 1, Guid.NewGuid(), "Card A");
        GiphyInsertRequestedEventArgs? raised = null;
        vm.InsertRequested += (_, e) => raised = e;
        await vm.OpenAsync(reaction with { SourceTexts = [], SourceCardCount = 0 });
        vm.Query = "wave";
        await vm.RefreshAsync();

        vm.InsertCommand.Execute(vm.Results[1]);

        Assert.NotNull(raised);
        Assert.Equal("b", raised!.Item.Id);
        Assert.Equal("wave", raised.SearchPhrase);
        Assert.Equal(reaction.ReactToItemId, raised.Context.ReactToItemId);
        Assert.True(vm.IsInserting);
        Assert.False(vm.InsertCommand.CanExecute(vm.Results[0])); // no double inserts while saving
        vm.ReportInsertFailure("disk full");
        Assert.Equal("disk full", vm.ErrorMessage);
        Assert.False(vm.IsInserting);
    }

    [Fact]
    public async Task RejectedKey_ReopensTheKeyPanelWithTheFix()
    {
        var client = new FakeGiphyClient { Responder = _ => GiphyResult<GiphyPage>.Fail(GiphyStatus.InvalidKey) };
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore());

        await vm.OpenAsync(GiphyPickerContext.Empty);

        Assert.True(vm.ShowKeyPanel);
        Assert.Equal(GiphyMessages.InvalidKey, vm.KeyPanelMessage);
    }

    [Fact]
    public async Task NetworkErrors_AreShownWithTryAgain_AndNoticesAreKept()
    {
        var client = new FakeGiphyClient { Responder = _ => GiphyResult<GiphyPage>.Fail(GiphyStatus.NetworkError) };
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore());
        await vm.OpenAsync(GiphyPickerContext.Empty);

        Assert.True(vm.HasError);
        Assert.Equal(GiphyMessages.NetworkError, vm.ErrorMessage);
        Assert.False(vm.IsEmptyResults);

        client.Responder = q => GiphyResult<GiphyPage>.Ok(new GiphyPage([GiphyTestItems.Gif("v", GiphyMediaKind.VideoSticker)], 0, 1, GiphyMessages.ClipsNotApproved));
        await vm.RefreshAsync();

        Assert.False(vm.HasError);
        Assert.Equal(GiphyMessages.ClipsNotApproved, vm.Notice);
    }

    [Fact]
    public async Task Paging_LoadsTheNextOffset_AndSkipsDuplicates()
    {
        var client = new FakeGiphyClient
        {
            Responder = q => GiphyResult<GiphyPage>.Ok(q.Offset == 0
                ? new GiphyPage([GiphyTestItems.Gif("a"), GiphyTestItems.Gif("b")], 0, 100)
                : new GiphyPage([GiphyTestItems.Gif("b"), GiphyTestItems.Gif("c")], q.Offset, 100))
        };
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore());
        await vm.OpenAsync(GiphyPickerContext.Empty);
        Assert.True(vm.HasMore);

        await vm.LoadMoreAsync();

        Assert.Equal(2, client.Queries[^1].Offset);
        Assert.Equal(["a", "b", "c"], vm.Results.Select(r => r.Item.Id));
    }

    [Fact]
    public async Task RatingAndLanguage_ArePersisted()
    {
        var settings = new GiphyFakeSettings();
        var client = new FakeGiphyClient();
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore(), settings: settings);
        await vm.OpenAsync(GiphyPickerContext.Empty);

        vm.Rating = "g";
        vm.Language = "ar";
        await Task.Delay(50);

        Assert.Equal("g", settings.Current.GiphyContentRating);
        Assert.Equal("ar", settings.Current.GiphyLanguage);
        Assert.Equal("g", client.Queries[^1].Rating);
    }

    [Fact]
    public async Task Tiles_LoadTheirPreviewOnce()
    {
        var client = new FakeGiphyClient();
        using GiphyPickerViewModel vm = Create(client, new FakeGiphyKeyStore());
        await vm.OpenAsync(GiphyPickerContext.Empty);

        await vm.EnsurePreviewsAsync(vm.Results);
        await vm.EnsurePreviewsAsync(vm.Results);

        Assert.All(vm.Results, t => Assert.True(t.HasPreview));
    }
}
