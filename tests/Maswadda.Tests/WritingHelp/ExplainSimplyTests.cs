using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.App.WritingHelp;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.WritingHelp;

/// <summary>L5: a simpler explanation, reviewed, then added as a linked card in one step.</summary>
public sealed class ExplainSimplyTests(ITestOutputHelper output)
{
    private const string English =
        "Photosynthesis is the process by which plants convert light energy into chemical energy, producing glucose and oxygen from carbon dioxide and water.";

    private const string Arabic = "التضخم هو ارتفاع مستمر في المستوى العام للأسعار يؤدي إلى انخفاض القوة الشرائية للنقود.";

    [Theory]
    [InlineData(English, "Plants eat light.\nExample: a tree in the sun.", "Simply: Note")]
    [InlineData(Arabic, "الأسعار ترتفع.\nمثال: الخبز أغلى.", "ببساطة: Note")]
    public async Task Explanation_BecomesALinkedCard_InOneStep(string text, string answer, string title)
    {
        var dialogs = new ScriptedDialogs(accept: true);
        await using PadWorkspaceHarness h = await WritingHelpFixture.PadAsync(dialogs);
        CanvasItemViewModel card = await WritingHelpFixture.CardAsync(h, text);

        await Help(h, dialogs, new ScriptedWritingModel(AiResult<string>.Ok(answer))).ExplainAsync();

        Assert.Contains(answer, Assert.Single(dialogs.Asked).Message, StringComparison.Ordinal);
        CanvasItemViewModel added = Assert.Single(h.Board.Items, i => i.Id != card.Id);
        Assert.Equal((title, answer), (added.Title, added.TextContent));
        Assert.Equal(text, card.TextContent);
        Assert.Single(await h.ReloadConnectionsAsync(card.BoardId));

        await h.Board.UndoAsync();
        Assert.Single(await h.Items.GetByBoardIdAsync(card.BoardId));
        Assert.Empty(await h.ReloadConnectionsAsync(card.BoardId));
    }

    [Fact]
    public async Task Discarded_Failed_OrCancelled_AddsNothing()
    {
        var dialogs = new ScriptedDialogs(accept: false);
        await using PadWorkspaceHarness h = await WritingHelpFixture.PadAsync(dialogs);
        await WritingHelpFixture.CardAsync(h, English);

        await Help(h, dialogs, new ScriptedWritingModel(AiResult<string>.Ok("Plants eat light."))).ExplainAsync();
        await Help(h, dialogs, new ScriptedWritingModel(AiResult<string>.Fail("The model returned an empty explanation."))).ExplainAsync();
        await Help(h, dialogs, new ScriptedWritingModel(AiResult<string>.NotConfigured("No chat model."))).ExplainAsync();
        var model = new ScriptedWritingModel(null);
        Task running = Help(h, dialogs, model).ExplainAsync();
        await model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(h.Board.AnswerPreviews.Items).CancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(dialogs.Asked);
        Assert.Single(h.Board.Items);
        Assert.False(h.Board.CanUndo);
    }

    [Fact]
    public async Task WithoutAModel_TheAdapterSaysHowToFixIt_AndTheActionIsReadinessChecked()
    {
        await using IdrakServices idrak = await IdrakServices.CreateAsync(models: null);

        Assert.Equal(AiCapabilityStatus.NotConfigured, (await idrak.Get<IWritingHelpPort>().ExplainSimplyAsync(English)).Status);
        Assert.Equal(Maswadda.Application.Ai.AiFeatureId.ExplainSimply, AiActionReadiness.FeatureFor(WritingHelpViewModel.ExplainId));
    }

    /// <summary>Opt-in: what real chat models explain, in the text's language and with an example.</summary>
    [Theory]
    [Trait("Category", "RealModels")]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    public async Task RealModel_Explains(string modelName)
    {
        if (IdrakServices.RealModels is not { } models)
        {
            return;
        }

        await using IdrakServices idrak = await IdrakServices.CreateAsync(models);
        if (!await idrak.UseChatModelAsync(modelName, output))
        {
            return;
        }

        foreach (string text in new[] { English, Arabic })
        {
            AiResult<string> result = await idrak.Get<IWritingHelpPort>().ExplainSimplyAsync(text);

            Assert.True(result.IsSuccess, result.Message);
            output.WriteLine($"{modelName}: {result.Value}\n");
            Assert.Equal(ScriptDriftGuard.IsPrimarilyArabic(text), ScriptDriftGuard.IsPrimarilyArabic(result.Value));
            Assert.Contains(text == Arabic ? "مثال" : "Example", result.Value, StringComparison.Ordinal);
        }
    }

    private static WritingHelpViewModel Help(PadWorkspaceHarness h, IDialogService dialogs, IWritingHelpPort model) =>
        new(h.Board, model, dialogs, h.Bus, h.Main.Notifications, h.Clock);
}
