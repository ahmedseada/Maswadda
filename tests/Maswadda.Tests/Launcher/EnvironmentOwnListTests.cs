using System.Windows;
using System.Windows.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Launcher;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Maswadda.Tests.Launcher.EnvironmentTestKit;

namespace Maswadda.Tests.Launcher;

/// <summary>Two Environment cards on one pad: what is done on one is not done on the other.</summary>
public sealed class EnvironmentOwnListTests : IAsyncLifetime
{
    private const string AllServices = """{"environmentId":null}""";

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaOwnList_").FullName;
    private readonly FakeLauncherProcesses _processes = new();
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private LauncherRunner _runner = null!;

    private LauncherCatalog Catalog => _h.Services.GetRequiredService<LauncherCatalog>();

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, appServices: h =>
        {
            _runner ??= new LauncherRunner(h.Services.GetRequiredService<LauncherCatalog>(), h.Services.GetRequiredService<ILauncherRepository>(), _processes, new FakeShellLauncher(), h.Clock);
            return new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock).Add(_runner).Add<ILauncherProcessPort>(_processes).Add<IShortcutReader>(new WindowsShortcutReader());
        }, tools: new ElementTools(dialogs: _dialogs));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        _runner?.Dispose();
        await _h.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ANewCard_IsEmpty_AndWhatIsAddedToOne_IsNotOnTheOther()
    {
        EnvironmentElementViewModel old = await CardAsync("Old", AllServices);
        await old.AddAsync([Folder("Api")]);
        EnvironmentElementViewModel first = await CardAsync();
        EnvironmentElementViewModel second = await CardAsync("Shop");
        Assert.True(first.IsEmpty && second.IsEmpty);
        Assert.Empty(Catalog.Data.Environments); // an empty card makes none

        await first.AddAsync([Folder("Web")]);
        await second.AddAsync([Folder("Orders"), Folder("Api")]);
        Assert.Equal(["Web"], Names(first));
        Assert.Equal(["Orders", "Api"], Names(second));
        Assert.Equal(["Environment", "Shop"], Catalog.Data.Environments.Select(e => e.Name));
        EnvironmentElementViewModel third = await CardAsync();
        await third.AddAsync([Folder("Web")]);
        Assert.Equal(("Environment 2", 3), (third.EnvironmentName, Catalog.Data.Apps.Count)); // the same service, not a second one

        // A card from before shows all services, as it did.
        Assert.Equal(["Api", "Web", "Orders"], Names(old));
        Assert.Equal(AllServices, (await StoredAsync(old)).TextContent);
        Assert.Empty(_processes.Started);

        // All of it is still so after the pad was opened again.
        _h.Board.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);
        var again = (EnvironmentElementViewModel)_h.Board.Items.Single(i => i.Id == second.Id);
        await again.Loading;
        await WaitAsync(() => again.Rows.Count == 2);
        Assert.Equal(["Orders", "Api"], Names(again));
    }

    [Fact]
    public async Task TwoAddsAtOnce_MakeOneEnvironment()
    {
        EnvironmentElementViewModel card = await CardAsync();
        await Task.WhenAll(card.AddAsync([Folder("A")]), card.AddAsync([Folder("B")]));
        await WaitAsync(() => card.Rows.Count == 2);
        Assert.Equal(2, Assert.Single(Catalog.Data.Environments).Apps.Count);
    }

    [Fact]
    public async Task Clear_EmptiesOnlyItsCard_AndCtrlZBringsTheListBack()
    {
        EnvironmentElementViewModel old = await CardAsync("Old", AllServices);
        EnvironmentElementViewModel first = await CardAsync();
        EnvironmentElementViewModel second = await CardAsync();
        await first.AddAsync([Folder("A"), Folder("B")]);
        await second.AddAsync([Folder("C")]);
        await SetCommandsAsync();
        await RunAsync(first.StartAllCommand);
        await RunAsync(second.StartAllCommand);
        LauncherData before = Catalog.Data;

        await RunAsync(second.ClearContentCommand);
        await WaitAsync(() => second.IsEmpty);
        Assert.Contains("Only this card is emptied", _dialogs.Asked[^1].Message, StringComparison.Ordinal);
        Assert.Equal(["A", "B"], Names(first));
        Assert.Equal(3, old.Rows.Count);
        Assert.Equal((before.Apps.Count, before.Environments.Count), (Catalog.Data.Apps.Count, Catalog.Data.Environments.Count));
        Assert.All(before.Apps, a => Assert.True(_runner.StatusOf(a.Id).IsAlive));

        await _h.Board.UndoAsync();
        await WaitAsync(() => second.Rows.Count == 1);
        Assert.Equal(["C"], Names(second));

        // A card that showed all services is emptied too, and only that card.
        await RunAsync(old.ClearContentCommand);
        await WaitAsync(() => old.IsEmpty);
        Assert.Equal((2, 1), (first.Rows.Count, second.Rows.Count));
        await _h.Board.UndoAsync();
        await WaitAsync(() => old.Rows.Count == 3);
        Assert.Equal(AllServices, (await StoredAsync(old)).TextContent);
    }

    [Fact]
    public async Task StopAll_LeavesTheOtherCard_AlsoWhileItIsStartingItsServices()
    {
        EnvironmentElementViewModel first = await CardAsync();
        EnvironmentElementViewModel second = await CardAsync();
        await first.AddAsync([Folder("A"), Folder("B"), Folder("C")]);
        await second.AddAsync([Folder("D"), Folder("B")]);
        await SetCommandsAsync();
        await RunAsync(second.Rows[0].StartCommandAction);
        _processes.StartsAs = LauncherState.Starting;
        Task starting = RunAsync(first.StartAllCommand);
        await WaitAsync(() => first.Rows[0].IsAlive && second.Rows[0].IsAlive);

        await RunAsync(second.StopAllCommand);
        await WaitAsync(() => !second.HasAlive);
        Assert.True(first.Rows[0].IsAlive);
        Assert.False(starting.IsCompleted);

        // B is on both cards and was stopped on one, so it is left out; the rest of the first card goes on.
        _processes.StartsAs = LauncherState.Ready;
        _processes.BecomeReady(first.Rows[0].RunId!.Value);
        await starting.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(["D", "A", "C"], _processes.Started.Select(s => Catalog.Data.App(s.AppId)!.Name));
        await WaitAsync(() => first.CountText == "2 of 3 ready");

        await RunAsync(second.StartAllCommand);
        await RunAsync(second.RestartAllCommand);
        Assert.Equal(["D", "B", "D", "B"], _processes.Started.Skip(3).Select(s => Catalog.Data.App(s.AppId)!.Name));
    }

    [Fact]
    public async Task StopAll_EndsTheStartAllOfItsOwnCard()
    {
        EnvironmentElementViewModel card = await CardAsync();
        await card.AddAsync([Folder("A"), Folder("B")]);
        await SetCommandsAsync();
        _processes.StartsAs = LauncherState.Starting;
        Task starting = RunAsync(card.StartAllCommand);
        await WaitAsync(() => card.Rows[0].IsAlive);
        await RunAsync(card.StopAllCommand);
        await starting.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Single(_processes.Started);
        await WaitAsync(() => !card.HasAlive);
    }

    [Fact]
    public async Task TheServicesOfAnEmptyCard_AreChosen_AndRemovedFromItAlone()
    {
        EnvironmentElementViewModel first = await CardAsync();
        EnvironmentElementViewModel second = await CardAsync();
        Assert.DoesNotContain(second.EnvironmentChoices, c => c.Id == "environment.choose"); // nothing to choose from
        await first.AddAsync([Folder("A"), Folder("B"), Folder("C")]);
        second.EnvironmentChoices.Single(c => c.Id == "environment.choose").Command!.Execute(null);
        Assert.Equal([false, false, false], second.Rows.Select(r => r.IsChosen));
        second.Rows[2].IsChosen = true;
        second.Rows[0].IsChosen = true;
        await WaitAsync(() => second.Rows.Count(r => r.IsChosen) == 2);
        second.DoneChoosingCommand.Execute(null);
        Assert.Equal(["C", "A"], Names(second));
        Assert.Equal(2, Catalog.Data.Environments.Count);

        await RunAsync(first.Rows[0].RemoveCommand);
        await WaitAsync(() => first.Rows.Count == 2);
        Assert.Equal(["B", "C"], Names(first));
        Assert.Equal(["C", "A"], Names(second));
        await RunAsync(second.Rows[0].DeleteCommand); // this one goes everywhere
        await WaitAsync(() => first.Rows.Count == 1 && second.Rows.Count == 1);
        Assert.Contains("every card", _dialogs.Asked[^1].Message, StringComparison.Ordinal);

        // A card can still show the list of another one, or all services, on purpose.
        second.EnvironmentChoices.Single(c => c.Label == first.EnvironmentName).Command!.Execute(null);
        await WaitAsync(() => second.Rows is [{ Name: "B" }]);
        await RunAsync(second.EnvironmentChoices.Single(c => c.Id == "environment.all").Command!);
        await WaitAsync(() => second.EnvironmentName == "All services" && second.Rows.Count == 2);
    }

    [Fact]
    public async Task ACopiedCard_HasTheSameServices_InAListOfItsOwn()
    {
        EnvironmentElementViewModel card = await CardAsync();
        await card.AddAsync([Folder("A"), Folder("B")]);
        await CardWrites.OneByOneAsync(_h.Items, () => Task.CompletedTask);
        EnvironmentElementViewModel copy = await DuplicateAsync(card);
        await WaitAsync(() => copy.Rows.Count == 2);
        await RunAsync(copy.Rows[0].RemoveCommand);
        await copy.AddAsync([Folder("C")]);
        await WaitAsync(() => copy.Rows.Count == 2);
        Assert.Equal(["B", "C"], Names(copy));
        Assert.Equal(["A", "B"], Names(card));

        // "All services" is meant to be the same everywhere, also on a copy.
        EnvironmentElementViewModel all = await DuplicateAsync(await CardAsync("Old", AllServices));
        await WaitAsync(() => all.Rows.Count == 3);
        Assert.Equal(AllServices, (await StoredAsync(all)).TextContent);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        EnvironmentElementViewModel nothing = await CardAsync();
        await SmallCard.DrawAsync("own-list-first", theme, nothing);
        EnvironmentElementViewModel first = await CardAsync("Shop");
        await first.AddAsync([Folder("Orders API"), Folder("Web")]);
        await SetCommandsAsync();
        EnvironmentElementViewModel second = await CardAsync("المتجر");
        await second.AddAsync([Folder("خدمة الطلبات"), Folder("الموقع")]);
        await SetCommandsAsync();
        await RunAsync(first.StartAllCommand);
        EnvironmentElementViewModel empty = await CardAsync();
        EnvironmentElementViewModel arabic = await CardAsync("بيئة جديدة");
        await WaitAsync(() => first.CountText == "2 of 2 ready" && second.Rows.Count == 2);
        await SmallCard.DrawAsync("own-list-two", theme, first, second);
        Border stage = await SmallCard.DrawAsync("own-list-empty", theme, empty, arabic);
        Assert.Equal(2, SmallCard.In<Button>(stage).Count(b => b.Visibility == Visibility.Visible && b.Content is "Choose from your services"));
    });

    private static string[] Names(EnvironmentElementViewModel card) => [.. card.Rows.Select(r => r.Name)];

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_folder, name)).FullName;

    private async Task SetCommandsAsync()
    {
        foreach (LauncherApp app in Catalog.Data.Apps)
        {
            await Catalog.SaveAppAsync(app with { StartCommand = "run" });
        }
    }

    private async Task<CanvasItem> StoredAsync(CanvasItemViewModel card) => (await _h.Items.GetByIdAsync(card.Id))!;

    private async Task<EnvironmentElementViewModel> CardAsync(string? title = null, string? stored = null)
    {
        var card = (EnvironmentElementViewModel)(await _h.Board.CreateElementAtAsync(CanvasItemType.Environment, 100, 100, title: title, textContent: stored, enterEditMode: false))!;
        await card.Loading;
        await WaitAsync(() => card.IsEmpty || card.Rows.Count > 0);
        return card;
    }

    private async Task<EnvironmentElementViewModel> DuplicateAsync(EnvironmentElementViewModel card)
    {
        HashSet<Guid> before = [.. _h.Board.Items.Select(i => i.Id)];
        _h.Board.SelectByIds([card.Id]);
        await RunAsync(_h.Board.DuplicateSelectedCommand);
        var copy = (EnvironmentElementViewModel)_h.Board.Items.Single(i => !before.Contains(i.Id));
        await copy.Loading;
        return copy;
    }
}
