using Maswadda.App.Actions;
using Maswadda.App.CodeHelp;
using Maswadda.App.Elements;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.CodeHelp;

/// <summary>"Improve This Code…" (C14).</summary>
[Trait("Category", "Ai")]
[OneAtATime]
public sealed class ImproveCodeTests
{
    private const string Code = "int Add(int a, int b)\r\n{\r\n    return a + b;\r\n}\r\n";

    [Theory]
    [InlineData(true, "Add a short doc comment")]
    [InlineData(false, "Add no new comments")]
    public async Task DocComments_AreAskedFor_OnlyWhenTheUserWantsThem(bool docComments, string asked)
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        var chat = new ScriptedCodeHelp.Chat("```csharp\nint Add(int a, int b) => a + b;\n```");

        AiResult<CodeHelpAnswer> result = await new ScriptedCodeHelp(ai.Context, chat).ImproveAsync(Code, "C#", docComments);

        Assert.Equal("int Add(int a, int b) => a + b;", result.Value!.Text);
        Assert.Contains(asked, Assert.Single(chat.Questions).System, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingChanges_BeforeTheUserTakesIt_AndOneUndoRestoresTheOriginal()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        (CodeElementViewModel card, CodeHelpViewModel window) = await OpenAsync(harness);

        Assert.False(window.StartsAtOnce);
        window.Options.Single().IsOn = true;
        await window.AskAsync();
        Assert.True(window.ShowsDifference);
        Assert.Equal((2, 4), (window.Difference.Count(l => l.Kind == DiffLineKind.Added), window.Difference.Count(l => l.Kind == DiffLineKind.Removed)));
        Assert.Contains("not run or tested", window.Warning, StringComparison.Ordinal);
        Assert.Equal(Code, await StoredAsync());

        await window.AcceptCommand.ExecuteAsync();
        const string Improved = "/// <summary>Adds.</summary>\r\nint Add(int a, int b) => a + b;\r\n";
        Assert.Null(window.ProblemText);
        Assert.Equal((Improved, Improved), (await StoredAsync(), harness.Board.Items.Single().TextContent));

        await harness.Board.UndoAsync();
        Assert.Equal((Code, Code), (await StoredAsync(), harness.Board.Items.Single().TextContent));

        async Task<string?> StoredAsync() => (await harness.Items.GetByIdAsync(card.Id))!.TextContent;
    }

    [Fact]
    public async Task ACardThatChangedMeanwhile_IsLeftAlone()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        (CodeElementViewModel card, CodeHelpViewModel window) = await OpenAsync(harness);
        await window.AskAsync();

        card.Model.UpdateText("mine", harness.Clock.UtcNow);
        card.RefreshFromModel();
        await harness.Items.SaveAsync(card.Model);
        await window.AcceptCommand.ExecuteAsync();

        Assert.Contains("changed", window.ProblemText, StringComparison.Ordinal);
        Assert.Equal("mine", (await harness.Items.GetByIdAsync(card.Id))!.TextContent);
    }

    private static async Task<(CodeElementViewModel Card, CodeHelpViewModel Window)> OpenAsync(PadWorkspaceHarness harness)
    {
        CodeElementViewModel card = await TranslateCodeTests.CardAsync(harness, Code);
        var opened = new List<CodeHelpRequest>();
        var actions = new ActionList();
        TranslateCodeTests.Provider(harness, opened.Add).ContributeCardActions(card, actions, card.Host!.CreateActionContext());
        actions.Find(ImproveCode.ActionId)!.Command!.Execute(null);
        return (card, new CodeHelpViewModel(Assert.Single(opened), harness.Bus));
    }
}
