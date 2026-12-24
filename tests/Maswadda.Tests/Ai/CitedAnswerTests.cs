using System.Runtime.CompilerServices;
using Idrak.Abstraction.Generation;
using Idrak.Text.Retrieval;
using Maswadda.Ai.Idrak;
using Xunit;

namespace Maswadda.Tests.Ai;

[Trait("Category", "Ai")]
public sealed class CitedAnswerTests
{
    [Fact]
    public async Task CitedAnswer_GivesTheModelEverySourceNumberedInOrder_AndTheQuestion()
    {
        var model = new RecordingModel("Both say so [1][2].");

        RagAnswer answer = await IdrakCitedAnswerService.AskAsync(
            model, "What runs on CPUs?", [new("Zeta page", "Unrelated words."), new("Alpha page", "Small models run on CPUs.")], CancellationToken.None);

        Assert.Equal("Both say so [1][2].", answer.Text);
        Assert.Equal(["Zeta page", "Alpha page"], answer.Cited.Select(c => c.Label));
        string prompt = Assert.Single(model.Requests).Messages[^1].Content;
        Assert.Contains("[1] (Zeta page) Unrelated words.\n[2] (Alpha page) Small models run on CPUs.\n", prompt, StringComparison.Ordinal);
        Assert.Contains("What runs on CPUs?", prompt, StringComparison.Ordinal);
    }

    private sealed class RecordingModel(string reply) : IChatModel
    {
        public List<ChatRequest> Requests { get; } = [];

        public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await Task.Yield();
            yield return new ChatChunk(new ChatDelta(reply, string.Empty, []), Done: true, "stop", new ChatMessage("assistant", reply));
        }
    }
}
