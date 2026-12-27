using Maswadda.App.Actions;
using Maswadda.App.CodeHelp;
using Maswadda.App.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.CodeHelp;

/// <summary>"Translate Code…" (C10), and what every code helper that returns code shares.</summary>
[Trait("Category", "Ai")]
public sealed class TranslateCodeTests
{
    private const string Code = "// يجمع رقمين\nint Add(int a, int b) => a + b;";

    [Fact]
    public async Task TheWholeCode_AndBothLanguages_AreAsked_AndOnlyTheCodeComesBack()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        var chat = new ScriptedCodeHelp.Chat("Here it is:\n```python\n# يجمع رقمين\ndef add(a, b):\n    return a + b\n```\nDone.");

        AiResult<CodeHelpAnswer> result = await new ScriptedCodeHelp(ai.Context, chat).TranslateAsync(Code, "C#", "Python");

        Assert.Equal("# يجمع رقمين\ndef add(a, b):\n    return a + b", result.Value!.Text);
        Assert.Equal(("Test-Model", null), (result.Value.Model, result.Value.Notice));
        (string system, string user) = Assert.Single(chat.Questions);
        Assert.Contains("C# code to Python", system, StringComparison.Ordinal);
        Assert.Contains(Code, user, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CodeThatIsTooLong_IsRefused_BeforeTheModelIsAsked()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        var chat = new ScriptedCodeHelp.Chat();

        AiResult<CodeHelpAnswer> result = await new ScriptedCodeHelp(ai.Context, chat).TranslateAsync(string.Join(' ', Enumerable.Repeat("word", 900)), "C#", "Python");

        Assert.False(result.IsSuccess);
        Assert.Contains("too long", result.Message, StringComparison.Ordinal);
        Assert.Contains("900 tokens", result.Message, StringComparison.Ordinal);
        Assert.Empty(chat.Questions);
    }

    [Fact]
    public async Task AnAnswerThatWasCut_IsNeverShownAsCode()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();

        AiResult<CodeHelpAnswer> result = await new ScriptedCodeHelp(ai.Context, new ScriptedCodeHelp.Chat("```python\ndef add(") { DoneReason = "length" }).TranslateAsync(Code, "C#", "Python");

        Assert.False(result.IsSuccess);
        Assert.Contains("not whole", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AModelWithoutAChatTemplate_IsNamed()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();

        AiResult<CodeHelpAnswer> answered = await new ScriptedCodeHelp(ai.Context, new ScriptedCodeHelp.Chat("x = 1") { Template = false }).TranslateAsync(Code, "C#", "Python");
        AiResult<CodeHelpAnswer> failed = await new ScriptedCodeHelp(ai.Context, new ScriptedCodeHelp.Chat(string.Empty) { Template = false }).TranslateAsync(Code, "C#", "Python");

        Assert.Contains("no chat template", answered.Value!.Notice, StringComparison.Ordinal);
        Assert.Contains("no chat template", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAModel_OrWithAiOff_ItSaysWhatToDo()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync(withModel: false);

        AiResult<CodeHelpAnswer> missing = await ai.Get<ICodeHelpPort>().TranslateAsync(Code, "C#", "Python");
        await ai.Get<ISettingsService>().SaveAsync(ai.Get<ISettingsService>().Current with { EnableAiFeatures = false });
        AiResult<CodeHelpAnswer> off = await ai.Get<ICodeHelpPort>().TranslateAsync(Code, "C#", "Python");

        Assert.Equal((AiCapabilityStatus.NotConfigured, AiCapabilityStatus.NotConfigured), (missing.Status, off.Status));
        Assert.Contains("chat or coder", missing.Message, StringComparison.Ordinal);
        Assert.Contains("Settings", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accepting_AddsALinkedCardInThatLanguage_AndTheOriginalStays()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        CodeElementViewModel card = await CardAsync(harness, Code);
        CodeHelpRequest request = new TranslateCode(new FixedCodeHelp(), harness.Items, harness.Board, harness.Clock).For(card);
        var window = new CodeHelpViewModel(request, harness.Bus);

        Assert.Equal("From C# to", request.Choice!.Label);
        Assert.DoesNotContain(request.Choice.Options, o => o.Label == "C#");
        request.Choice.Selected = request.Choice.Options.Single(o => o.Label == "Python");
        Assert.Equal("Start", window.StartLabel);
        await window.AskAsync();
        request.Choice.Selected = request.Choice.Options.Single(o => o.Label == "Java"); // not asked again
        await window.AcceptCommand.ExecuteAsync();

        Assert.Null(window.ProblemText);
        IReadOnlyList<CanvasItem> stored = await harness.Items.GetByBoardIdAsync(card.Model.BoardId);
        CanvasItem added = stored.Single(i => i.Id != card.Id);
        Assert.Equal((CanvasItemType.Code, "python", "Sum (Python)", "C# > Python"), (added.ItemType, added.CodeLanguage, added.Title, added.TextContent));
        Assert.Equal(Code, stored.Single(i => i.Id == card.Id).TextContent);
        CanvasConnection line = Assert.Single(await harness.ReloadConnectionsAsync(card.Model.BoardId));
        Assert.Equal((card.Id, added.Id), (line.SourceItemId, line.TargetItemId));

        await harness.Board.UndoAsync();
        Assert.Single(await harness.Items.GetByBoardIdAsync(card.Model.BoardId));
    }

    [Theory]
    [InlineData("csharp", true, true)]
    [InlineData("markdown", true, false)]
    [InlineData("jinja", true, false)]
    [InlineData("csharp", false, false)]
    public async Task ItIsOffered_ForCodeCards_WhenAiIsOn(string language, bool aiOn, bool offered)
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        CodeElementViewModel card = await CardAsync(harness, Code, language, aiOn);
        var opened = new List<CodeHelpRequest>();
        var actions = new ActionList();
        Provider(harness, opened.Add).ContributeCardActions(card, actions, card.Host!.CreateActionContext());

        ActionDescriptor? action = actions.Find(TranslateCode.ActionId);
        Assert.Equal(offered, action is not null);
        if (action is not null)
        {
            Assert.Equal(ActionGroups.Code, action.Group);
            action.Command!.Execute(null);
            Assert.Equal("Sum", Assert.Single(opened).About);
        }
    }

    internal static CodeHelpActions Provider(PadWorkspaceHarness harness, Action<CodeHelpRequest> open) =>
        new(
            harness.Board,
            open,
            new TranslateCode(new FixedCodeHelp(), harness.Items, harness.Board, harness.Clock),
            new DiagramFromCode(new FixedCodeHelp(), harness.Items, harness.Board, harness.Clock, DiagramFromCodeTests.NoRenderer),
            new ImproveCode(new FixedCodeHelp(), harness.Board, harness.Clock),
            new WriteDocs(new FixedCodeHelp(), AskText.AskFolderTests.Reader, harness.Items, harness.Board, harness.Clock));

    internal static async Task<CodeElementViewModel> CardAsync(PadWorkspaceHarness harness, string code, string? language = null, bool aiOn = true)
    {
        Board pad = await harness.CreatePadAsync("Pad");
        CanvasItem card = CanvasItem.Create(pad.Id, CanvasItemType.Code, "Sum", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, harness.Clock.UtcNow, code, codeLanguage: language);
        await harness.Items.SaveAsync(card);
        await harness.Settings.SaveAsync(harness.Settings.Current with { EnableAiFeatures = aiOn });
        await harness.Main.InitializeAsync();
        await harness.Main.OpenPadAsync(pad.Id);
        return harness.Board.Items.OfType<CodeElementViewModel>().Single();
    }
}
