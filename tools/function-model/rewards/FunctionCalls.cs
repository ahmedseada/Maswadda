using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Plugins;
using Idrak.Abstraction.Reinforcement;
using Idrak.Text;
using Idrak.Text.Abstractions;
using Idrak.Text.Reinforcement;

[assembly: IdrakPlugin(typeof(Maswadda.FunctionModel.FunctionCallsPlugin))]

namespace Maswadda.FunctionModel;

public sealed class FunctionCallsPlugin : IIdrakPlugin
{
    public IReadOnlyList<object> Provided { get; } = [new FunctionCalls()];
}

/// <summary>
/// "idrak reinforce --env function-calls": one reply to a conversation with tools, rewarded by comparing its calls with those of the
/// conversation's last message. Idrak's own "prompts" kind scores the text of a reply only, and a call is not in the text.
/// The rule: 0 when the functions are not the same; else 0.4, and 0.6 more for the share of values that are the same.
/// Without a call in the key: 1 for an answer without a call, else 0.
/// </summary>
public sealed class FunctionCalls : IPromptDataEnvironmentKind
{
    private IReadOnlyList<ChatTranscript> _tasks = [];

    public string Name => "function-calls";

    public string? DataKey => "data";

    public Type ObservationType => typeof(ChatObservation);

    public Type ActionType => typeof(ChatMessage);

    public IEnvironmentKind WithTasks(IReadOnlyList<ChatTranscript> conversations, ITokenizer? tokenizer) => new FunctionCalls { _tasks = [.. conversations] };

    public IEnvironment Create(EnvironmentRequest request) => new Episode(_tasks);

    public static float Reward(ChatMessage key, ChatMessage reply)
    {
        IReadOnlyList<ToolCall> want = key.ToolCalls ?? [], have = reply.ToolCalls ?? [];
        if (want.Count == 0)
        {
            return have.Count == 0 && reply.Content.Trim().Length > 0 ? 1 : 0;
        }

        if (!want.Select(c => c.Name).Order().SequenceEqual(have.Select(c => c.Name).Order()))
        {
            return 0;
        }

        List<ToolCall> left = [.. have];
        double right = 0, all = 0;
        foreach (ToolCall call in want)
        {
            ToolCall best = left.Where(c => c.Name == call.Name).MaxBy(c => Same(call, c))!;
            left.Remove(best);
            right += Same(call, best);
            all += call.Arguments.Select(a => a.Key).Union(best.Arguments.Select(a => a.Key)).Count();
        }

        return all == 0 ? 1 : (float)(0.4 + (0.6 * right / all));
    }

    private static int Same(ToolCall want, ToolCall have) =>
        want.Arguments.Count(a => have.Arguments.TryGetPropertyValue(a.Key, out JsonNode? value) && (a.Key is "query" || Plain(a.Value) == Plain(value)));

    private static string Plain(JsonNode? value) => value is JsonArray list ? string.Join(',', list.Select(Plain).Order(StringComparer.Ordinal))
        : string.Join(' ', (value?.ToString() ?? string.Empty).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');

    private sealed class Episode(IReadOnlyList<ChatTranscript> tasks) : IEnvironment<ChatObservation, ChatMessage>
    {
        private ChatTranscript? _task;

        public Space ObservationSpace => Space.Conversation;

        public Space ActionSpace => Space.Conversation;

        public ChatObservation Reset(int seed)
        {
            _task = tasks[new Random(seed).Next(tasks.Count)];
            return Seen();
        }

        public ValueTask<EnvironmentStep<ChatObservation>> StepAsync(ChatMessage action, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new EnvironmentStep<ChatObservation>(Seen(), Reward(_task!.Messages[^1], action), true, false));

        public void Dispose()
        {
        }

        private ChatObservation Seen() => new([.. _task!.Messages.Take(_task.Messages.Count - 1)], _task.Tools, false);
    }
}
