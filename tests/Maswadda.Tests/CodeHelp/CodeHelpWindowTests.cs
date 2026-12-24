using Maswadda.App.CodeHelp;
using Maswadda.App.Services;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.CodeHelp;

/// <summary>The shared window of the code helpers: writing, stop, failure, edits, the difference and the picture.</summary>
[Trait("Category", "Ai")]
public sealed class CodeHelpWindowTests
{
    private readonly List<string> _accepted = [];
    private string? _acceptProblem;

    [Fact]
    public async Task Stop_StopsTheModel_AndItsLateAnswerIsDropped()
    {
        CancellationToken seen = default;
        var started = new TaskCompletionSource();
        var answer = new TaskCompletionSource<AiResult<CodeHelpAnswer>>();
        CodeHelpViewModel window = Window((_, ct) =>
        {
            seen = ct;
            started.SetResult();
            return answer.Task;
        });

        Task asking = window.AskAsync();
        await started.Task;
        Assert.True(window.IsBusy);
        Assert.False(window.StartCommand.CanExecute(null) || window.AcceptCommand.CanExecute(null));
        window.StopCommand.Execute(null);
        Assert.False(window.IsBusy);
        answer.SetResult(Ok("late"));
        await asking;

        Assert.True(seen.IsCancellationRequested);
        Assert.False(window.HasAnswer);
        Assert.Contains("Stopped", window.ProblemText, StringComparison.Ordinal);
        Assert.Equal("Try again", window.StartLabel);
    }

    [Fact]
    public async Task TheAnswer_IsShownWhileItIsWritten()
    {
        var go = new TaskCompletionSource();
        CodeHelpViewModel window = Window(async (preview, _) =>
        {
            preview.Report("x =");
            await go.Task;
            return Ok("x = 1");
        });

        Task asking = window.AskAsync();
        await UntilAsync(() => window.Preview?.Text == "x =");
        go.SetResult();
        await asking;

        Assert.Equal((false, "x = 1", "Written by Test-Model."), (window.IsBusy, window.Answer, window.WrittenBy));
    }

    [Fact]
    public async Task AFailure_IsShown_AndTheUsersEditsAreUsed()
    {
        var answers = new Queue<AiResult<CodeHelpAnswer>>([AiResult<CodeHelpAnswer>.NotConfigured("Get a model in Settings."), Ok("x = 1")]);
        CodeHelpViewModel window = Window((_, _) => Task.FromResult(answers.Dequeue()));

        await window.AskAsync();
        Assert.Equal(("Get a model in Settings.", false), (window.ProblemText, window.AcceptCommand.CanExecute(null)));

        await window.StartCommand.ExecuteAsync();
        window.Answer = "x = 2";
        _acceptProblem = "The card was deleted.";
        await window.AcceptCommand.ExecuteAsync();
        Assert.Equal("The card was deleted.", window.ProblemText);

        bool closed = false;
        window.CloseRequested += (_, _) => closed = true;
        _acceptProblem = null;
        await window.AcceptCommand.ExecuteAsync();
        Assert.True(closed);
        Assert.Equal(["x = 2", "x = 2"], _accepted);
    }

    [Fact]
    public async Task WithAnOriginal_TheDifferenceIsShown_AndNoDifferenceCannotBeAccepted()
    {
        var answers = new Queue<string>(["a\nB\n", "a\nb"]);
        CodeHelpViewModel window = Window((_, _) => Task.FromResult(Ok(answers.Dequeue())), original: "a\nb");

        await window.AskAsync();
        Assert.True(window.ShowsDifference && !window.ShowsText);
        Assert.Equal([DiffLineKind.Context, DiffLineKind.Removed, DiffLineKind.Added], window.Difference.Select(l => l.Kind));

        await window.AskAsync();
        Assert.Equal(("The model changed nothing.", false), (window.ProblemText, window.AcceptCommand.CanExecute(null)));
    }

    [Fact]
    public async Task ADiagramThatCannotBeDrawn_SaysSo_AndIsDrawnAgainWhenItIsEdited()
    {
        var drawn = new List<string>();
        CodeHelpViewModel window = Window((_, _) => Task.FromResult(Ok("flowchart oops")), draw: (text, _) =>
        {
            drawn.Add(text);
            return Task.FromResult(MermaidRenderResult.Failure(text.Contains("oops", StringComparison.Ordinal) ? "Parse error" : "other"));
        });

        await window.AskAsync();
        Assert.True(window.ShowsPicture && window.ShowsText && window.AcceptCommand.CanExecute(null));
        Assert.Contains("Parse error", window.PictureProblem, StringComparison.Ordinal);

        window.Answer = "flowchart TD";
        await UntilAsync(() => drawn.Count == 2);
        Assert.Equal(["flowchart oops", "flowchart TD"], drawn);
    }

    private CodeHelpViewModel Window(
        Func<IProgress<string>, CancellationToken, Task<AiResult<CodeHelpAnswer>>> ask,
        string? original = null,
        Func<string, CancellationToken, Task<MermaidRenderResult>>? draw = null) =>
        new(
            new CodeHelpRequest
            {
                Title = "Test",
                About = "Card",
                Warning = "Not tested.",
                AcceptLabel = "Use",
                AskAsync = ask,
                Original = original,
                DrawAsync = draw,
                AcceptAsync = text =>
                {
                    _accepted.Add(text);
                    return Task.FromResult(_acceptProblem);
                }
            },
            new SynchronousUiDeliveryBus());

    private static AiResult<CodeHelpAnswer> Ok(string text) => AiResult<CodeHelpAnswer>.Ok(new CodeHelpAnswer(text, "Test-Model"));

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }
}
