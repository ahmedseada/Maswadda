using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Git;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>The Repository card on a real board (SQLite in a temp folder), with fake services.</summary>
public sealed class RepositoryCardTests : IAsyncLifetime
{
    private const string Secret = "hidden-token";
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));
    private readonly FakePort _gitHub = new(RepositoryService.GitHub);
    private readonly FakePort _azure = new(RepositoryService.AzureDevOps);
    private ElementBoardHarness _harness = null!;
    private RepositoryElementViewModel _card = null!;

    public async Task InitializeAsync()
    {
        _harness = await ElementBoardHarness.CreateAsync((_, _) => new DictionaryServiceProvider()
            .Add<IDateTimeProvider>(_clock).Add<IEnumerable<IRepositoryPort>>([_gitHub, _azure]));
        await _harness.OpenPadAsync(id => CanvasItem.Create(id, CanvasItemType.Repository, "Repository", CanvasRect.Create(0, 0, 440, 480), StorageMode.Inline, _clock.UtcNow, textContent: new RepositoryElementCore().Save()));
        _card = Assert.IsType<RepositoryElementViewModel>(_harness.Board.Items.Single());
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task TheCard_AsksOnlyAfterAClick_AndStoresNoTokenAndNoAnswer()
    {
        Assert.True(_card.IsChoosing);
        _card.Address = "https://example.com/octo/tools";
        await Run(_card.ShowAddressCommand);
        Assert.Contains("not the address", _card.Notice, StringComparison.Ordinal);
        Assert.Empty(_gitHub.Calls);

        await ShowAsync();
        Assert.Equal(["Issues Open False "], _gitHub.Calls);
        Assert.Equal(["Crash"], _card.Items.Select(i => i.Title));
        await Run(_card.OpenItemCommand, _card.Items[0]);
        Assert.Equal("Private words", _card.Open!.Details.Text);

        CanvasItem stored = (await _harness.Items.GetByIdAsync(_card.Id))!;
        Assert.Equal("""{"address":"https://github.com/octo/tools","tab":0,"filter":0,"buildFilter":2,"mine":false}""", stored.TextContent);
        string everything = string.Join('\n', stored.TextContent, stored.Title, _card.Address, _card.ToPlainText(), _card.ToMarkdown(), _card.SearchText, _card.AiContextText,
            new ElementPlainTextPort(ElementRegistry.Default).PlainTextOf(stored), DefaultCardPlainTextProvider.Instance.GetPlainText(stored), CardView.From(stored).Text);
        Assert.All((string[])[Secret, "Crash", "Private"], word => Assert.DoesNotContain(word, everything, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TabsFiltersAndParts()
    {
        _gitHub.Next = "2";
        await ShowAsync();
        Assert.True(_card.HasMore);
        _gitHub.Next = null;
        _gitHub.Items = [Item("7", "Crash"), Item("6", "Older")];
        await Run(_card.MoreCommand);
        Assert.Equal(["Crash", "Older"], _card.Items.Select(i => i.Title));
        Assert.False(_card.HasMore);

        await Run(_card.SelectTabCommand, _card.Tabs[2]);
        Assert.Equal(("All", "Started by me"), (_card.Filter!.Label, _card.MineLabel));
        _card.Filter = _card.Filters[1];
        await WaitAsync(() => _gitHub.Calls.Count == 4 && !_card.IsLoading);
        _card.Mine = true;
        await WaitAsync(() => _gitHub.Calls.Count == 5 && !_card.IsLoading);
        Assert.Equal(["Issues Open False ", "Issues Open False 2", "Builds All False ", "Builds Open False ", "Builds Open True "], _gitHub.Calls);

        _card.Address = "https://dev.azure.com/fabrikam/Shop/_git/web";
        await Run(_card.ShowAddressCommand);
        Assert.Equal("Work items", _card.Tabs[0].Label);
        Assert.False(_card.CanShowMine);
        Assert.Equal(["Builds Open False "], _azure.Calls);
    }

    [Fact]
    public async Task AProblem_KeepsTheRowsOnMore_AndCancelStopsTheCall()
    {
        _gitHub.Next = "2";
        await ShowAsync();
        _gitHub.Problem = RepositoryProblem.TokenRefused;
        await Run(_card.MoreCommand);
        Assert.Equal(("Not now.", true, 1), (_card.Notice, _card.CanOpenSettings, _card.Items.Count));

        _gitHub.Problem = RepositoryProblem.None;
        _gitHub.Wait = true;
        Task load = Run(_card.LoadCommand);
        await WaitAsync(() => _gitHub.Calls.Count == 3);
        Assert.True(_card.IsLoading);
        _card.CancelCommand.Execute(null);
        await load;
        Assert.False(_card.IsLoading);
        Assert.Single(_card.Items);
    }

    [Fact]
    public async Task ATaskAndANote_CopyTitleNumberAddressAndStart_AndTheBrowserOpensByAClick()
    {
        List<string> opened = [];
        _card.OpenAddress = opened.Add;
        await ShowAsync();
        await Run(_card.OpenItemCommand, _card.Items[0]);
        Assert.Empty(opened);
        _card.OpenInBrowserCommand.Execute(null);
        Assert.Equal(["https://github.com/octo/tools/issues/7"], opened);

        await Run(_card.MakeTaskCommand);
        await Run(_card.MakeNoteCommand);
        CanvasItem[] made = [.. (await _harness.Items.GetByBoardIdAsync(_card.BoardId)).Where(i => i.Id != _card.Id)];
        Assert.Equal(2, made.Length);
        Assert.All(made, m => Assert.Equal(("Crash", "Crash\nIssue #7\nhttps://github.com/octo/tools/issues/7\n\nPrivate words"), (m.Title, m.TextContent)));
        Assert.Single(made, m => m.IsTask);
    }

    [Fact]
    public async Task ThePadsFolder_GivesTheRepository_WithoutItsToken_AndWithoutAskingTheService()
    {
        using var repo = new GitSandbox();
        Assert.Contains("no remote", (await repo.Repository.ReadOriginAsync(repo.Path)).Error, StringComparison.Ordinal);
        repo.Git("remote", "add", "origin", $"https://someone:{Secret}@github.com/octo/tools.git");
        _card.ReadOrigin = folder => repo.Repository.ReadOriginAsync(folder);
        await Run(_card.UsePadFolderCommand);
        Assert.Contains("no project folder", _card.Notice, StringComparison.Ordinal);

        CanvasItemViewModel? folder = await _harness.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 600, 0, title: "Work", textContent: repo.Path, enterEditMode: false);
        _harness.Board.SelectItem(folder!, additive: false);
        await Run(_card.UsePadFolderCommand);
        Assert.Equal("octo/tools", _card.RepositoryLabel);
        Assert.True(_card.IsWaiting);
        Assert.Empty(_gitHub.Calls);
        Assert.DoesNotContain(Secret, (await _harness.Items.GetByIdAsync(_card.Id))!.TextContent, StringComparison.Ordinal);
    }

    private static RepositoryItem Item(string id, string title) =>
        new(id, $"#{id}", "Issue", title, "Open", RepositoryTone.Good, "sara", null, [], $"https://github.com/octo/tools/issues/{id}");

    private Task ShowAsync()
    {
        _card.Address = $"https://someone:{Secret}@github.com/octo/tools.git";
        return Run(_card.ShowAddressCommand);
    }

    private static Task Run(System.Windows.Input.ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    private static async Task WaitAsync(Func<bool> done)
    {
        for (int i = 0; i < 300 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }

    private sealed class FakePort(RepositoryService service) : IRepositoryPort
    {
        public List<string> Calls { get; } = [];

        public RepositoryService Service => service;

        public IReadOnlyList<RepositoryItem> Items { get; set; } = [Item("7", "Crash")];

        public string? Next { get; set; }

        public RepositoryProblem Problem { get; set; }

        public bool Wait { get; set; }

        public bool CanShowMine(RepositoryTab tab) => service == RepositoryService.GitHub || tab == RepositoryTab.Issues;

        public async Task<RepositoryResult<RepositoryPage>> GetPageAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct = default)
        {
            Calls.Add($"{query.Tab} {query.Filter} {query.Mine} {query.Start}");
            if (Wait)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return Problem == RepositoryProblem.None ? new(new RepositoryPage(Items, Next)) : new(null, Problem, "Not now.");
        }

        public Task<RepositoryResult<RepositoryDetails>> GetDetailsAsync(RepositoryAddress repository, RepositoryTab tab, string id, CancellationToken ct = default) =>
            Task.FromResult(new RepositoryResult<RepositoryDetails>(new RepositoryDetails(Items.First(i => i.Id == id), "Private words", false, [], [], string.Empty)));
    }
}
