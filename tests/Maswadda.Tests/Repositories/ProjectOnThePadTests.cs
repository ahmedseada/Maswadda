using System.Net.Http;
using System.Windows;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Repositories;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;
using static Maswadda.Tests.Repositories.AccountsOnThePadTests;

namespace Maswadda.Tests.Repositories;

/// <summary>The Project card on a pad in a temp folder, against an Azure DevOps in memory.</summary>
[Collection(PauseTests.Name)]
[OneAtATime]
public sealed class ProjectOnThePadTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Root = AzureDevOpsKit.Root;
    private readonly AzureDevOpsKit _kit = new();
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private PadWorkspaceHarness? _open;

    private PadWorkspaceHarness H => _open!;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_open is not null)
        {
            await _open.DisposeAsync();
        }

        _kit.Dispose();
    }

    [Fact]
    public async Task ThePastedAddress_ShowsTheSprint_AndChangesOnlyWhenAllowed()
    {
        ProjectElementViewModel card = await CardAsync(null);
        Assert.True(card.IsChoosing);
        card.Address = "https://example.com/x";
        await Run(card.ShowAddressCommand);
        Assert.Contains("not the address of a project", card.Notice, StringComparison.Ordinal);
        await Run(card.ListMineCommand);
        Assert.Contains("For Azure DevOps, paste the address", card.Notice, StringComparison.Ordinal);
        card.Address = $"https://me:made-up-password@{Root["https://".Length..]}";
        await Run(card.ShowAddressCommand);
        Assert.Equal(["#7", "#6"], card.Items.Select(i => i.Item.Number));
        Assert.Equal("fabrikam/My Project", card.ProjectLabel);
        Assert.Equal(["Every state", "New", "To Do", "Doing", "Done"], card.Columns.Select(c => c.Label));
        Assert.True(card.Items[0].Dragged is { CanBeTask: true } dragged && dragged.Text.Contains("/_workitems/edit/7", StringComparison.Ordinal));

        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.False(card.CanMove || card.CanAssign || card.CanComment || card.CanCreate);
        card.ToggleControlCommand.Execute(null);
        Assert.True(card is { CanMove: true, CanAssign: true, CanComment: true, CanCreate: true });
        _kit.Web.On(HttpMethod.Patch, $"{Root}/_apis/wit/workitems/7?", _ => FakeGitHub.Json("{}"));
        card.Column = card.Columns[1];
        await Eventually.TrueAsync(() => card.IsShown && !card.IsLoading);
        await Run(card.OpenItemCommand, card.Items[0]);

        // After the move the row has left the column that is shown.
        const string Moved = """{"id":7,"rev":5,"fields":{"System.WorkItemType":"Bug","System.Title":"Crash","System.State":"Doing"}}""";
        _kit.Web.On(HttpMethod.Patch, $"{Root}/_apis/wit/workitems/7?", _ =>
        {
            _kit.Web.Get($"{Root}/_apis/wit/workitems/7?", Moved);
            return FakeGitHub.Json("{}");
        });
        await Run(Assert.Single(card.MoveChoices).Command!);
        Assert.Contains("State: New → Doing", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);
        Assert.DoesNotContain(card.Items, i => i.Item.Id == "7");
        Assert.Equal("Doing", card.Open?.Row.Item.State);

        await Run(card.MakeTaskCommand);
        Assert.Contains(H.Board.Items, i => i.Model.IsTask && i.Model.TextContent!.Contains("/_workitems/edit/7", StringComparison.Ordinal));

        string stored = (await H.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.Equal(new ProjectElementData { Address = $"{Root}/_sprints", Column = "s:New" }, ProjectElementCore.Load(stored).Data);
        Assert.All([.. AzureDevOpsKit.Secrets, "made-up-password", "Crash"], s => Assert.DoesNotContain(s, stored + card.ToMarkdown() + card.SearchText + _kit.Log.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ANewWorkItem_GoesIntoTheSprint_AndAnotherProjectTurnsChangesOff()
    {
        ProjectElementViewModel card = await CardAsync($"{Root}/_sprints");
        await Run(card.LoadCommand);
        card.ToggleControlCommand.Execute(null);
        _kit.Web.Get($"{Root}/_apis/wit/workitemtypecategories/Microsoft.RequirementCategory?", """{"defaultWorkItemType":{"name":"Bug"}}""");
        _kit.Web.Post($"{Root}/_apis/wit/workitems/$Bug?", """{"id":9}""");
        card.NewCommand.Execute(null);
        card.Form!.Title = "Write the notes";
        await Run(card.SubmitFormCommand);
        Assert.Contains("Sprint: Web\\Sprint 12", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);
        Assert.False(card.HasForm, card.Notice);

        card.Address = "https://dev.azure.com/fabrikam/Other";
        await Run(card.ShowAddressCommand);
        Assert.False(card.IsControlOn);
        Assert.False(card.IsShown);
        Assert.Contains("did not find this", card.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void ASlowService_DoesNotStopTheWindow() => ElementScreen.OnUi(async () =>
    {
        ProjectElementViewModel card = await CardAsync($"{Root}/_sprints");

        // Hangs the calling thread, as a stalled proxy lookup would.
        _kit.Web.Wait = async ct =>
        {
            Thread.Sleep(150);
            await Task.Delay(150, ct);
        };
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            await Run(card.LoadCommand);
            card.ToggleControlCommand.Execute(null);
            await Run(card.OpenItemCommand, card.Items[0]);
            _kit.Web.On(HttpMethod.Patch, $"{Root}/_apis/wit/workitems/7?", _ => FakeGitHub.Json("{}"));
            await Run(card.AssignToMeCommand);
            card.Search = "crash";
            await Run(card.SearchCommand);
            Task cancelled = Run(card.LoadCommand);
            card.CancelCommand.Execute(null);
            await cancelled;
        });
        output.WriteLine($"Longest pause of the window: {pause.TotalMilliseconds:F0} ms");
        Assert.True(pause < TimeSpan.FromMilliseconds(100), $"{pause.TotalMilliseconds:F0} ms");
        Assert.False(card.IsLoading);
        card.Dispose();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheCard_IsDrawn(string theme) => HiddenDesktop.Run(async () =>
    {
        ProjectElementViewModel empty = await CardAsync(null);
        Assert.Contains("Paste the address of a project", await DrawAsync(empty, "project-empty", theme), StringComparison.Ordinal);
        ProjectElementViewModel card = await CardAsync($"{Root}/_sprints");
        await Run(card.LoadCommand);
        Assert.Contains("Sprint 12", await DrawAsync(card, "project-list", theme), StringComparison.Ordinal);
        await DrawAsync(card, "project-arabic", theme, FlowDirection.RightToLeft);
        card.ToggleControlCommand.Execute(null);
        await Run(card.OpenItemCommand, card.Items[0]);
        Assert.Contains("Move to", await DrawAsync(card, "project-item", theme), StringComparison.Ordinal);
        card.BackCommand.Execute(null);
        for (int i = 100; i < 600; i++)
        {
            card.Items.Add(new RepositoryRowViewModel(card.Items[0].Item with { Id = $"{i}", Number = $"#{i}" }, System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.InRange((await DrawAsync(card, "project-long", theme)).Count(c => c == '#'), 5, 60); // only the rows in view are made
        foreach (CanvasItemViewModel drawn in (CanvasItemViewModel[])[card, empty])
        {
            drawn.Dispose(); // on the thread that drew it
        }
    });

    /// <summary>Opens the pad inside the test, so that its background steps end on the test's own thread.</summary>
    private async Task<ProjectElementViewModel> CardAsync(string? address)
    {
        if (_open is null)
        {
            await _kit.SignInAsync();
            _open = await PadWorkspaceHarness.CreateAsync(tools: new ElementTools(dialogs: _dialogs), appServices: h => new DictionaryServiceProvider(h.Services)
                .Add<IDateTimeProvider>(_kit.Clock).Add<IEnumerable<IProjectPort>>([new AzureDevOpsProject(_kit.Api), new GitHubProject(_kit.Api), new GitLabProject(_kit.Api)]).Add(_kit.Control)
                .Add<ISettingsService>(_kit.Settings).Add<IClipboardPort>(h.Clipboard));
            H.Bus.Window = WindowOrNone();
            Board pad = await H.CreatePadAsync("Pad");
            await H.Main.InitializeAsync();
            await H.Main.OpenPadAsync(pad.Id);
            ProjectServicesTests.SprintOf(_kit.Web);
        }

        return Assert.IsType<ProjectElementViewModel>(
            await H.Board.CreateElementAtAsync(CanvasItemType.Project, 0, 0, textContent: new ProjectElementCore(new ProjectElementData { Address = address }).Save(), enterEditMode: false));
    }
}
