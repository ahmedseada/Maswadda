using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Maswadda.Ai.Idrak.AgenticCode;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.Arena;
using Maswadda.Application.Ports;
using Maswadda.Tests.Presentation;

namespace Maswadda.Tests.AgenticCode;

/// <summary>The real worker with Idrak's real coding agent and tools; only the model is pretended.</summary>
internal sealed class PretendModels : ICodeModelWorkers
{
    public static readonly ArenaModelInfo Small = Model("Qwen3-1.7B", "Chat", 1_700_000_000, MachineFitVerdict.Fits);
    public static readonly ArenaModelInfo Tested = Model("Qwen3-8B-Q4_K_M", "Chat", 8_200_000_000, MachineFitVerdict.Fits);
    public static readonly ArenaModelInfo Coder = Model("qwen2.5-coder-7b-instruct-q4_k_m", "Coding", 7_600_000_000, MachineFitVerdict.Fits);
    public static readonly ArenaModelInfo Huge = Model("Qwen3-235B-A22B", "Chat", 235_000_000_000, MachineFitVerdict.DoesNotFit);

    public List<string> Created { get; } = [];

    public PretendModel Model1 { get; } = new();

    /// <summary>Holds the loading of the model.</summary>
    public TaskCompletionSource? Loading { get; set; }

    public string? LoadError { get; set; }

    public IModelRunner Installed { get; } = new Listed();

    public ICodeWorker Create(string modelPath, string name)
    {
        Created.Add(modelPath);
        return new IdrakCodeWorker(name, async (work, _, ct) =>
        {
            await (Loading?.Task.WaitAsync(ct) ?? Task.CompletedTask);
            if (LoadError is { } error)
            {
                throw new CodeRunException(error);
            }

            await work(Model1, new GenerationOptions());
        });
    }

    private static ArenaModelInfo Model(string name, string role, long parameters, MachineFitVerdict fit) =>
        new($@"D:\models\{name}", name, role, false, parameters, parameters, 0, "CPU", fit, "Reason.");

    private sealed class Listed : IModelRunner
    {
        private readonly ChatModelChoiceTests.Installed _chat = new(Huge, Small, Tested);
        private readonly ChatModelChoiceTests.Installed _coders = new(Coder);

        public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListInstalledAsync(ArenaTaskKind task, CancellationToken ct = default) => Of(task).ListInstalledAsync(task, ct);

        public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListModelsAsync(ArenaTaskKind task, CancellationToken ct = default) => Of(task).ListModelsAsync(task, ct);

        public Task<AiResult<ModelRunOutput>> GenerateAsync(string modelId, string systemPrompt, string userPrompt, ModelRunOptions options, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<ModelRunOutput>> FillInMiddleAsync(string modelId, string prefix, string suffix, string? language, ModelRunOptions options, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<ModelRunOutput>> TranscribeAsync(string modelId, string audioPath, ModelRunOptions options, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<ModelRunOutput>> ReadImageTextAsync(string modelId, string imagePath, ModelRunOptions options, CancellationToken ct = default) => throw new NotSupportedException();

        public Task ReleaseAsync(CancellationToken ct = default) => Task.CompletedTask;

        private ChatModelChoiceTests.Installed Of(ArenaTaskKind task) => task == ArenaTaskKind.FillInMiddle ? _coders : _chat;
    }
}

/// <summary>Answers with prepared replies, one for each request.</summary>
internal sealed class PretendModel : IChatModel
{
    public Queue<PretendReply> Replies { get; } = [];

    public List<ChatRequest> Requests { get; } = [];

    /// <summary>Reached with each request.</summary>
    public Action<int>? Asked { get; set; }

    public void Says(string text) => Replies.Enqueue(new PretendReply(text, []));

    public void Calls(string tool, params (string Name, string Value)[] arguments) =>
        Replies.Enqueue(new PretendReply(string.Empty, [new ToolCall(tool, new JsonObject(arguments.Select(a => KeyValuePair.Create(a.Name, (JsonNode?)a.Value))))]));

    public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        Requests.Add(request);
        Asked?.Invoke(Requests.Count);
        PretendReply reply = Replies.TryDequeue(out PretendReply? next) ? next : new PretendReply("Done.", []);
        if (reply.IsEndless)
        {
            for (int i = 0; ; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ChatChunk(new ChatDelta($"word {i} ", string.Empty, []), false, null, null);
                await Task.Delay(1, cancellationToken);
            }
        }

        foreach (string piece in reply.Text.Chunk(12).Select(c => new string(c)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatChunk(new ChatDelta(piece, string.Empty, []), false, null, null);
        }

        yield return new ChatChunk(new ChatDelta(string.Empty, string.Empty, reply.Calls), true, "stop", new ChatMessage("assistant", reply.Text, ToolCalls: reply.Calls));
    }
}

internal sealed record PretendReply(string Text, IReadOnlyList<ToolCall> Calls)
{
    public bool IsEndless { get; init; }
}
