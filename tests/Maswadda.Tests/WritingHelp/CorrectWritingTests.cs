using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.App.WritingHelp;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.WritingHelp;

/// <summary>W10: the corrected text is compared, then applied as one step or dropped.</summary>
public sealed class CorrectWritingTests(ITestOutputHelper output)
{
    private const string Wrong = "He go to school evry day.\r\nHe likes it.";
    private const string Right = "He goes to school every day.\nHe likes it.";

    [Fact]
    public async Task Correction_IsComparedFirst_ThenAppliedInOneStep()
    {
        var dialogs = new ScriptedDialogs(accept: true);
        await using PadWorkspaceHarness h = await WritingHelpFixture.PadAsync(dialogs);
        CanvasItemViewModel card = await WritingHelpFixture.CardAsync(h, Wrong);

        await Help(h, dialogs, new Model(AiResult<string>.Ok(Right))).CorrectAsync();

        Assert.Equal((Wrong, Right), dialogs.Compared);
        Assert.Equal(Right.ReplaceLineEndings("\r\n"), (await h.Items.GetByIdAsync(card.Id))!.TextContent);
        await h.Board.UndoAsync();
        Assert.Equal(Wrong, (await h.Items.GetByIdAsync(card.Id))!.TextContent);
    }

    [Fact]
    public async Task Discarded_Empty_Failed_OrUnchangedAnswers_ChangeNothing()
    {
        var dialogs = new ScriptedDialogs(accept: false);
        await using PadWorkspaceHarness h = await WritingHelpFixture.PadAsync(dialogs);
        CanvasItemViewModel card = await WritingHelpFixture.CardAsync(h, Wrong);
        var messages = new RecordedMessages();

        await Help(h, dialogs, new Model(AiResult<string>.Ok(Right)), messages).CorrectAsync();
        Assert.Single(dialogs.Asked);
        await Help(h, dialogs, new Model(AiResult<string>.Ok(Wrong.ReplaceLineEndings("\n") + "\n")), messages).CorrectAsync();
        Assert.Contains("nothing to correct", messages.Texts[^1], StringComparison.Ordinal);
        await Help(h, dialogs, new Model(AiResult<string>.Fail("The model returned an empty text.")), messages).CorrectAsync();
        await Help(h, dialogs, new Model(AiResult<string>.NotConfigured("No chat model.")), messages).CorrectAsync();

        Assert.Single(dialogs.Asked);
        Assert.Equal(Wrong, card.TextContent);
        Assert.Equal(Wrong, (await h.Items.GetByIdAsync(card.Id))!.TextContent);
        Assert.False(h.Board.CanUndo);
    }

    [Fact]
    public async Task Cancel_ChangesNothing_AndAsksNothing()
    {
        var dialogs = new ScriptedDialogs(accept: true);
        await using PadWorkspaceHarness h = await WritingHelpFixture.PadAsync(dialogs);
        CanvasItemViewModel card = await WritingHelpFixture.CardAsync(h, Wrong);
        var model = new Model(null);

        Task running = Help(h, dialogs, model).CorrectAsync();
        await model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(h.Board.AnswerPreviews.Items).CancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(dialogs.Asked);
        Assert.Equal(Wrong, card.TextContent);
        Assert.False(h.Board.CanUndo);
    }

    [Fact]
    public async Task ACardEditedMeanwhile_KeepsTheUsersText()
    {
        CanvasItemViewModel? card = null;
        var dialogs = new ScriptedDialogs(accept: true, whileAsking: () =>
        {
            card!.Model.UpdateText("My new text", DateTimeOffset.UtcNow);
            card.RefreshFromModel();
        });
        await using PadWorkspaceHarness h = await WritingHelpFixture.PadAsync(dialogs);
        card = await WritingHelpFixture.CardAsync(h, Wrong);
        var messages = new RecordedMessages();

        await Help(h, dialogs, new Model(AiResult<string>.Ok(Right)), messages).CorrectAsync();

        Assert.Equal("My new text", card.TextContent);
        Assert.Contains("changed", Assert.Single(messages.Texts), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TextCardsOfferIt_InTheIdrakMenu()
    {
        var dialogs = new ScriptedDialogs(accept: true);
        await using PadWorkspaceHarness h = await WritingHelpFixture.PadAsync(dialogs);
        CanvasItemViewModel card = await WritingHelpFixture.CardAsync(h, Wrong);
        var actions = new ActionList();

        Help(h, dialogs, new Model(null)).ContributeCardActions(card, actions, null!);

        ActionDescriptor action = actions.Find(WritingHelpViewModel.CorrectId)!;
        Assert.Equal((ActionGroups.Ai, true), (action.Group, action.RequiresAi));
        Assert.Equal(Maswadda.Application.Ai.AiFeatureId.CorrectWriting, AiActionReadiness.FeatureFor(action.Id));
    }

    [Fact]
    public async Task WithoutAModel_TheAdapterSaysHowToFixIt()
    {
        await using IdrakServices idrak = await IdrakServices.CreateAsync(models: null);

        AiResult<string> result = await idrak.Get<IWritingHelpPort>().CorrectAsync(Wrong);

        Assert.Equal(AiCapabilityStatus.NotConfigured, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    /// <summary>Opt-in: what a real chat model corrects, and that a text too long for it is refused whole.</summary>
    [Theory]
    [Trait("Category", "RealModels")]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    public async Task RealModel_Corrects(string modelName)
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

        IWritingHelpPort writing = idrak.Get<IWritingHelpPort>();
        (string Text, string[] Fixed)[] cases =
        [
            ("He go to school evry day and he dont like the bus.", ["goes", "every"]),
            ("The meeting is on Monday at 10. Sara will bring the report.", ["The meeting is on Monday at 10. Sara will bring the report."]),
            ("Teh invoice was payed on 12 March.\n- cal the bank\n- send teh reciept", ["The invoice", "paid", "receipt"]),
            ("ذهبت الي المدرسه مع صديقي وكان الجو جميل جدا.", ["إلى", "المدرسة"]),
            ("سوف نجتمع يوم الأحد في المكتب لمراجعة الخطة.", ["سوف نجتمع يوم الأحد في المكتب لمراجعة الخطة."]),
            ("هاذا التقرير يحتاج الى مراجعه قبل يوم الخميس.", ["هذا", "إلى", "مراجعة"])
        ];
        int full = 0;
        foreach ((string text, string[] right) in cases)
        {
            AiResult<string> result = await writing.CorrectAsync(text);
            Assert.True(result.IsSuccess, result.Message);
            bool good = right.All(r => result.Value!.Contains(r, StringComparison.Ordinal));
            full += good ? 1 : 0;
            output.WriteLine($"{(good ? "right" : "WRONG")} | {text.ReplaceLineEndings(" / ")} => {result.Value!.ReplaceLineEndings(" / ")} | {TextDiffEngine.Compare(text, result.Value).Statistics.Summary}");
        }

        output.WriteLine($"{modelName}: {full} of {cases.Length}");
        AiResult<string> tooLong = await writing.CorrectAsync(string.Concat(Enumerable.Repeat("He go to school evry day. ", 900)));
        Assert.False(tooLong.IsSuccess);
        Assert.Contains("too long", tooLong.Message, StringComparison.Ordinal);
        if (modelName != "Qwen3-0.6B")
        {
            Assert.True(full >= 4, $"{full} of {cases.Length}");
        }
    }

    private static WritingHelpViewModel Help(PadWorkspaceHarness h, IDialogService dialogs, IWritingHelpPort model, INotificationCenter? messages = null) =>
        new(h.Board, model, dialogs, h.Bus, messages ?? h.Main.Notifications, h.Clock);

    /// <summary>Gives one answer, or (null) works until it is cancelled.</summary>
    private sealed class Model(AiResult<string>? answer) : IWritingHelpPort
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AiResult<string>> CorrectAsync(string text, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            Started.TrySetResult();
            if (answer is null)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return answer!;
        }
    }
}
