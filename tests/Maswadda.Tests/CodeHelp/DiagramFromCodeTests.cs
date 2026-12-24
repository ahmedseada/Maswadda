using Maswadda.App.Actions;
using Maswadda.App.CodeHelp;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.CodeHelp;

/// <summary>"Diagram from Code…" (C11).</summary>
[Trait("Category", "Ai")]
public sealed class DiagramFromCodeTests
{
    /// <summary>The app's renderer without a main window: it draws nothing and says so, and opens no browser.</summary>
    internal static MermaidRenderService NoRenderer { get; } =
        new(new MaswaddaStorageOptions { DataDirectory = Path.Combine(Path.GetTempPath(), "MaswaddaNoRenderer") }, NullLogger<MermaidRenderService>.Instance);

    [Fact]
    public async Task OnlyTheDiagramsText_ComesBack()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        var chat = new ScriptedCodeHelp.Chat("The diagram:\n```mermaid\nflowchart TD\n    A[\"اقرأ الملف\"] --> B[\"End\"]\n```");

        AiResult<CodeHelpAnswer> result = await new ScriptedCodeHelp(ai.Context, chat).DrawDiagramAsync("void Read() { }", "C#");

        Assert.Equal("flowchart TD\n    A[\"اقرأ الملف\"] --> B[\"End\"]", result.Value!.Text);
        Assert.Contains("Mermaid diagram of C# code", Assert.Single(chat.Questions).System, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheEditedDiagram_BecomesALinkedMermaidCard_EvenWhenItCannotBeDrawn()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        CodeElementViewModel card = await TranslateCodeTests.CardAsync(harness, "void Run() { }");
        var opened = new List<CodeHelpRequest>();
        var actions = new ActionList();
        TranslateCodeTests.Provider(harness, opened.Add).ContributeCardActions(card, actions, card.Host!.CreateActionContext());
        actions.Find(DiagramFromCode.ActionId)!.Command!.Execute(null);
        var window = new CodeHelpViewModel(Assert.Single(opened), harness.Bus);

        Assert.True(window.StartsAtOnce);
        await window.AskAsync();
        Assert.Contains("cannot be shown as a diagram", window.PictureProblem, StringComparison.Ordinal);
        window.Answer = "flowchart TD\n  A --> C";
        await window.AcceptCommand.ExecuteAsync();

        CanvasItem added = (await harness.Items.GetByBoardIdAsync(card.Model.BoardId)).Single(i => i.Id != card.Id);
        Assert.Equal((CanvasItemType.Mermaid, "Diagram: Sum"), (added.ItemType, added.Title));
        Assert.Equal("flowchart TD\n  A --> C", harness.Board.Items.OfType<MermaidElementViewModel>().Single().Source);
        Assert.Equal((card.Id, added.Id), (await harness.ReloadConnectionsAsync(card.Model.BoardId)).Select(c => (c.SourceItemId, c.TargetItemId)).Single());

        await harness.Board.UndoAsync();
        Assert.Single(await harness.Items.GetByBoardIdAsync(card.Model.BoardId));
    }
}
