using Maswadda.App.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The file with a card's variables follows the card: copied, kept for an undo, and gone after that.</summary>
public sealed class VariableFilesTests : IAsyncLifetime
{
    private const string Secret = "planted-secret-9";
    private readonly VariableBench _b = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private Board _other = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync();
        _pad = await _h.CreatePadAsync("Pad");
        _other = await _h.CreatePadAsync("Other");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        _b.Dispose();
    }

    private DeployVariableFiles Files() => new(_h.Items, _b.Store, _b.Setter, _h.History, NullLogger<DeployVariableFiles>.Instance);

    private bool Holds(Guid card) => _b.Store.Has(card);

    private async Task<CanvasItem> AddAsync(params DeployProject[] projects)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Deploy, "Deploy", CanvasRect.Create(0, 0, 480, 260), StorageMode.Inline, _h.Clock.UtcNow, new DeployElementCore(new DeployElementData { Projects = projects }).Save());
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return item;
    }

    private Task<DeployVariables> SetAsync(Guid card, Guid project) => _b.Store.ChangeAsync(card, v => v
        .With(string.Empty, null, new StoredVariable("ALL", VariableState.Set, "1", null, false, _h.Clock.UtcNow))
        .With(string.Empty, project, new StoredVariable("KEY", VariableState.Set, null, Secret, true, _h.Clock.UtcNow)));

    [Fact]
    public async Task ACopy_GetsItsOwnValues_ForItsOwnProjects()
    {
        using DeployVariableFiles files = Files();
        var shop = new DeployProject { Name = "Shop", Source = @"C:\x" };
        CanvasItem card = await AddAsync(shop);
        await SetAsync(card.Id, shop.Id);
        _h.Board.SelectByIds([card.Id]);
        await ((AsyncRelayCommand)_h.Board.CopySelectedToPadCommand).ExecuteAsync(_other.Id);
        CanvasItem copy = Assert.Single(await _h.Items.GetByBoardIdAsync(_other.Id));
        await Eventually.TrueAsync(() => Holds(copy.Id));

        Guid project = Assert.Single(DeployElementCore.Load(copy.TextContent).Data.Projects).Id;
        Assert.NotEqual(shop.Id, project);
        DeployVariables there = await _b.Store.ReadAsync(copy.Id);
        Assert.Equal(("1", Secret), (there.OfCard(string.Empty, "ALL")!.Value, there.OfProject(project, "KEY")!.Protected));

        // They are two: a change of one leaves the other, also when the copying is asked for again.
        await _b.Store.ChangeAsync(copy.Id, v => v.Without(string.Empty, null, "ALL"));
        await _b.Setter.CopyAsync(card.Id, copy.Id, new Dictionary<Guid, Guid> { [project] = shop.Id });
        Assert.Null((await _b.Store.ReadAsync(copy.Id)).OfCard(string.Empty, "ALL"));
        Assert.NotNull((await _b.Store.ReadAsync(card.Id)).OfCard(string.Empty, "ALL"));
    }

    [Fact]
    public async Task ADeletedCard_KeepsThemForUndo_AndTheNextStartTakesThem()
    {
        var shop = new DeployProject { Name = "Shop", Source = @"C:\x" };
        var admin = new DeployProject { Name = "Admin", Source = @"C:\y" };
        CanvasItem gone = await AddAsync(shop), cleared = await AddAsync(), smaller = await AddAsync(admin), kept = await AddAsync(shop with { Id = Guid.NewGuid() });
        foreach (CanvasItem card in new[] { gone, cleared, smaller })
        {
            await SetAsync(card.Id, shop.Id);
        }

        await SetAsync(kept.Id, DeployElementCore.Load(kept.TextContent).Data.Projects[0].Id);
        _h.Board.SelectByIds([gone.Id]);
        await ((AsyncRelayCommand)_h.Board.DeleteSelectedCommand).ExecuteAsync();
        Assert.True(Holds(gone.Id));
        Assert.True(await _h.Board.UndoAsync());
        Assert.NotNull((await _b.Store.ReadAsync(gone.Id)).OfProject(shop.Id, "KEY"));
        _h.Board.SelectByIds([gone.Id]);
        await ((AsyncRelayCommand)_h.Board.DeleteSelectedCommand).ExecuteAsync();

        await Task.Delay(50);
        using DeployVariableFiles next = Files();
        await next.CleanUpAsync();
        Assert.Equal((false, false, true, true), (Holds(gone.Id), Holds(cleared.Id), Holds(smaller.Id), Holds(kept.Id)));
        string[] with = [.. Directory.EnumerateFiles(_b.Options.DataDirectory, "*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains(Secret, StringComparison.Ordinal))];
        Assert.Equal(Path.Combine(_b.Options.DataDirectory, Maswadda.Infrastructure.Deploy.VariableStore.PlaceOf(kept.Id)), Assert.Single(with)); // also not of a project that was removed
    }
}
