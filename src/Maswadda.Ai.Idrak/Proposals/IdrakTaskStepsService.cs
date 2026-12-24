using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak.Proposals;

/// <summary>"Break into steps…" (O11) on the user's chat model.</summary>
public partial class IdrakTaskStepsService(IdrakAiContext ai) : IdrakProposalServiceBase(ai), ITaskStepsPort
{
    private const int MaxTokens = 400;
    private const int MaxSteps = 10;

    // Small models answer in the language of the example, so there is one for each.
    private const string English =
        """
        Example for the task "Paint the bedroom":
        {"steps":["Choose the colour","Buy paint and brushes","Cover the furniture","Paint the walls"]}
        Write the steps in the language of the task.
        """;

    private const string Arabic =
        """
        Example for the task "دهان غرفة النوم":
        {"steps":["اختيار اللون","شراء الدهان والفرش","تغطية الأثاث","دهان الجدران"]}
        Write every step in Arabic, like the task.
        """;

    private const string Rules =
        """
        Break the user's task into 3 to 7 small steps, in the order to do them. Each step is one short action that starts with a verb.
        Use only what the task says: no invented names, dates or numbers. Answer with JSON only.
        """;

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<string>>> ProposeStepsAsync(string task, string? context, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(task))
        {
            return Task.FromResult(AiResult<IReadOnlyList<string>>.Fail("The task has no text."));
        }

        return RunAsync(AiFeatureId.TaskSteps, task, async run =>
        {
            using ProposalChat chat = await OpenAsync(run).ConfigureAwait(false);
            run.Report(50, "Writing the steps");
            string example = ScriptDriftGuard.IsPrimarilyArabic(task) ? Arabic : English;
            string question = string.IsNullOrWhiteSpace(context) ? $"Task: {task.Trim()}" : $"About: {context.Trim()}\nTask: {task.Trim()}";
            List<string> found = await AskListAsync(chat, $"{Rules}\n{example}", question, MaxTokens, ReadStep).ConfigureAwait(false);
            List<string> steps = [.. found
                .Where(s => !string.Equals(s, task.Trim(), StringComparison.OrdinalIgnoreCase) && !example.Contains($"\"{s}\"", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxSteps)];
            return steps.Count > 0
                ? AiResult<IReadOnlyList<string>>.Ok(steps)
                : AiResult<IReadOnlyList<string>>.Fail($"The model gave no usable steps for this task. {TryAnother}");
        }, ct);
    }

    private static string? ReadStep(JsonNode entry)
    {
        string? text = TextOf(entry) ?? TextOf(entry, "step", "text", "title", "action", "task");
        return text is null ? null : Numbering().Replace(text, string.Empty) is { Length: > 0 } step ? step.ReplaceLineEndings(" ") : null;
    }

    [GeneratedRegex(@"^\s*(\d+\s*[.)\-:]|[-*•])\s*")]
    private static partial Regex Numbering();
}
