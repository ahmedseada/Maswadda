using System.Windows;
using Maswadda.App.AskPads;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>S2 in the app: Quick Open's row, the panel, going to a source on another pad, and saving the answer.</summary>
[Trait("Category", "Presentation")]
public sealed class AskPadsPanelTests
{
    // The list belongs to the UI thread, as in the app: the cards of the other pads arrive there while the test reads it.
    [Fact]
    public void TypingAQuestion_OffersTheRow_AndOnlyChoosingItAsks() => ElementScreen.OnUi(async () =>
    {
        var port = new FakeAskPads();
        await using PadWorkspaceHarness h = await StartAsync(port);
        h.Main.OpenQuickOpenCommand.Execute(null);
        await UntilAsync(() => !h.Main.QuickOpen.IsLoadingCards);

        h.Main.QuickOpen.Query = "hosting";
        await h.Main.QuickOpen.PendingSearch;
        Assert.DoesNotContain(h.Main.QuickOpen.FilteredEntries, e => e.Group == "Ask my pads");
        h.Main.QuickOpen.Query = "ماذا قررنا؟";
        await h.Main.QuickOpen.PendingSearch;
        QuickOpenEntry row = Assert.Single(h.Main.QuickOpen.FilteredEntries, e => e.Group == "Ask my pads");
        Assert.Same(row, h.Main.QuickOpen.FilteredEntries[0]);
        Assert.Empty(port.Asked);

        h.Main.QuickOpen.ExecuteEntry(row);
        await UntilAsync(() => port.Asked.Count == 1);
        Assert.Equal("ماذا قررنا؟", port.Asked[0]);
        Assert.False(h.Main.QuickOpen.IsOpen);
        Assert.True(h.Main.AskPads!.IsOpen);
        port.Finish.SetResult(AiResult<PadsAnswer>.Ok(new PadsAnswer(null, [], [], null)));
        await UntilAsync(() => !h.Main.AskPads.IsAsking);
        Assert.Contains("لا يوجد", h.Main.AskPads.Message, StringComparison.Ordinal);
    });

    [Fact]
    public void WithAiOff_TheRowIsNotOffered() => ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness h = await StartAsync(new FakeAskPads(), aiOn: false);
        h.Main.OpenQuickOpenCommand.Execute(null);
        await UntilAsync(() => !h.Main.QuickOpen.IsLoadingCards);

        h.Main.QuickOpen.Query = "What about hosting?";
        await h.Main.QuickOpen.PendingSearch;

        Assert.DoesNotContain(h.Main.QuickOpen.FilteredEntries, e => e.Group == "Ask my pads");
    });

    [Fact]
    public async Task TheAnswerGrows_ItsSourceOpensTheOtherPad_AndSavingIsOneUndoStep()
    {
        var port = new FakeAskPads();
        await using PadWorkspaceHarness h = await StartAsync(port);
        Board far = await h.CreatePadAsync("Website");
        CanvasItem card = CanvasItem.Create(far.Id, CanvasItemType.Text, "Hosting", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, h.Clock.UtcNow, textContent: "Frankfurt");
        await h.Items.SaveAsync(card);
        Guid here = h.Board.ActiveBoard!.Id;
        await h.Main.InitializeAsync(); // lists the new pad, and may open it
        await h.Main.OpenPadAsync(here);
        AskPadsViewModel ask = h.Main.AskPads!;

        Task run = ask.AskAsync("Where is the hosting?");
        await UntilAsync(() => port.Asked.Count == 1);
        port.Preview!.Report("In Fra");
        await UntilAsync(() => ask.Answer!.HasText);
        Assert.Null(ask.Message);
        Assert.False(ask.CanSave);
        Assert.Empty(h.Board.Items);

        var source = new PadsAnswerSource(1, far.Id, card.Id, "Hosting", "Frankfurt");
        port.Finish.SetResult(AiResult<PadsAnswer>.Ok(new PadsAnswer("In Frankfurt [1].", [source], [source], "keyword search only")));
        await run;
        await UntilAsync(() => ask.Answer!.Text == "In Frankfurt [1].");
        Assert.Equal("keyword search only", ask.Notice);
        Assert.Equal("Website", Assert.Single(ask.Sources).PadName);
        Assert.Empty(h.Board.Items); // nothing is written before the user asks for it

        await ((AsyncRelayCommand)ask.SaveCommand).ExecuteAsync();
        CanvasItemViewModel saved = Assert.Single(h.Board.Items);
        Assert.Equal("In Frankfurt [1].\n\nSources:\n[1] Hosting (Website)", saved.TextContent);
        await h.Board.UndoAsync();
        Assert.Empty(h.Board.Items);

        await ((AsyncRelayCommand)ask.Sources[0].OpenCommand).ExecuteAsync();
        Assert.Equal(far.Id, h.Board.ActiveBoard!.Id);
        Assert.Equal(card.Id, h.Board.PrimarySelectedItem!.Id);
        Assert.True(ask.IsOpen);
    }

    [Fact]
    public async Task Stop_EndsTheAnswer_WhichThenCannotBeSaved()
    {
        var port = new FakeAskPads();
        await using PadWorkspaceHarness h = await StartAsync(port);
        AskPadsViewModel ask = h.Main.AskPads!;
        Task run = ask.AskAsync("Where is the hosting?");
        await UntilAsync(() => port.Asked.Count == 1);
        port.Preview!.Report("In Fra");
        await UntilAsync(() => ask.Answer!.HasText);

        ask.StopCommand.Execute(null);
        await run;

        Assert.True(port.Token.IsCancellationRequested);
        Assert.Contains("Stopped", ask.Message, StringComparison.Ordinal);
        Assert.False(ask.CanSave);
        Assert.False(ask.IsAsking);
        Assert.Empty(ask.Sources);
    }

    [Fact]
    public async Task ANewQuestion_DropsTheOneBefore()
    {
        var port = new FakeAskPads();
        await using PadWorkspaceHarness h = await StartAsync(port);
        AskPadsViewModel ask = h.Main.AskPads!;
        Task first = ask.AskAsync("First question?");
        await UntilAsync(() => port.Asked.Count == 1);
        CancellationToken before = port.Token;

        port.Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task second = ask.AskAsync("Second question?");
        await UntilAsync(() => port.Asked.Count == 2);
        await first;
        Assert.True(before.IsCancellationRequested);
        Assert.True(ask.IsAsking);
        port.Finish.SetResult(AiResult<PadsAnswer>.Fail("The model returned an empty answer."));
        await second;

        Assert.Equal("The model returned an empty answer.", ask.Message);
        Assert.False(ask.CanSave);
    }

    [Fact]
    public async Task WithoutAModel_ThePanelSaysHowToFixIt()
    {
        var port = new FakeAskPads();
        await using PadWorkspaceHarness h = await StartAsync(port);
        port.Finish.SetResult(AiResult<PadsAnswer>.NotConfigured("Download a chat model in Settings."));

        await h.Main.AskPads!.AskAsync("Where is the hosting?");

        Assert.Equal("Download a chat model in Settings.", h.Main.AskPads.Message);
        Assert.False(h.Main.AskPads.CanSave);
    }

    private static async Task<PadWorkspaceHarness> StartAsync(FakeAskPads port, bool aiOn = true)
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(askPads: port);
        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = aiOn });
        Board pad = await h.CreatePadAsync("Here");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        return h;
    }

    internal static async Task UntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    /// <summary>Records the question and answers when told, or when it is cancelled.</summary>
    private sealed class FakeAskPads : IAskPadsPort
    {
        public List<string> Asked { get; } = [];

        public IProgress<string>? Preview { get; private set; }

        public CancellationToken Token { get; private set; }

        public TaskCompletionSource<AiResult<PadsAnswer>> Finish { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AiResult<PadsAnswer>> AskAsync(string question, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            (Preview, Token) = (preview, ct);
            Task<AiResult<PadsAnswer>> answer = Finish.Task.WaitAsync(ct);
            Asked.Add(question);
            return answer;
        }
    }
}
