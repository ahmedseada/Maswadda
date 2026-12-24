using Maswadda.App.Proposals;
using Maswadda.Application.Ports;
using Xunit;

namespace Maswadda.Tests.Proposals;

/// <summary>The shared window of the proposal features: cancel, failure, ticks and edits.</summary>
[Trait("Category", "Ai")]
public sealed class ProposalWindowTests
{
    private readonly List<string> _made = [];

    [Fact]
    public async Task Closing_StopsTheModel_AndNothingIsShownOrMade()
    {
        CancellationToken seen = default;
        var answer = new TaskCompletionSource<AiResult<IReadOnlyList<ProposalItem>>>();
        ProposalViewModel window = Window((_, ct) =>
        {
            seen = ct;
            return answer.Task;
        });

        Task asking = window.AskAsync();
        Assert.True(window.IsBusy);
        Assert.False(window.AcceptCommand.CanExecute(null));
        window.Stop();
        answer.SetResult(Items("late"));
        await asking;

        Assert.True(seen.IsCancellationRequested);
        Assert.Empty(window.Items);
        Assert.Empty(_made);
    }

    [Fact]
    public async Task AFailure_IsShown_AndAskingAgainReplacesIt()
    {
        var answers = new Queue<AiResult<IReadOnlyList<ProposalItem>>>([AiResult<IReadOnlyList<ProposalItem>>.NotConfigured("Get a model in Settings."), Items("one")]);
        ProposalViewModel window = Window((_, _) => Task.FromResult(answers.Dequeue()));

        await window.AskAsync();
        Assert.Equal("Get a model in Settings.", window.ProblemText);
        Assert.False(window.HasItems || window.AcceptCommand.CanExecute(null));

        await window.AgainCommand.ExecuteAsync();
        Assert.Null(window.ProblemText);
        Assert.True(window.HasItems && window.AcceptCommand.CanExecute(null));
    }

    [Fact]
    public async Task OnlyTickedItemsWithText_AreMade_AsTheUserLeftThem()
    {
        ProposalViewModel window = Window((_, _) => Task.FromResult(Items("one", "two", "three")));
        bool closed = false;
        window.CloseRequested += (_, _) => closed = true;

        await window.AskAsync();
        window.Items[0].Fields[0].Text = " ";
        window.Items[1].IsTicked = false;
        window.Items[2].Fields[0].Text = "3";
        Assert.Empty(_made);
        await window.AcceptCommand.ExecuteAsync();

        Assert.Equal(["3"], _made);
        Assert.True(closed);
    }

    [Fact]
    public async Task ATimeThatCannotBeRead_KeepsTheWindowOpen()
    {
        ProposalViewModel window = Window((_, _) => Task.FromResult(AiResult<IReadOnlyList<ProposalItem>>.Ok(
            [new ProposalItem([new ProposalField("What", "one")], new ProposalDate(new DateTime(2026, 12, 31, 9, 0, 0), true, "Thursday"))])));

        await window.AskAsync();
        window.Items[0].Date!.TimeText = "late";
        await window.AcceptCommand.ExecuteAsync();

        Assert.Contains("is not a time", window.ProblemText, StringComparison.Ordinal);
        Assert.Empty(_made);
    }

    private ProposalViewModel Window(Func<IProgress<string>, CancellationToken, Task<AiResult<IReadOnlyList<ProposalItem>>>> propose) => new(new ProposalRequest
    {
        Title = "Title",
        About = "About",
        Hint = "Hint",
        AcceptLabel = "Add",
        ProposeAsync = propose,
        AcceptAsync = items =>
        {
            _made.AddRange(items.Select(i => i.Text));
            return Task.FromResult<string?>(null);
        }
    });

    private static AiResult<IReadOnlyList<ProposalItem>> Items(params string[] texts) =>
        AiResult<IReadOnlyList<ProposalItem>>.Ok([.. texts.Select(t => new ProposalItem([new ProposalField("What", t)]))]);
}
