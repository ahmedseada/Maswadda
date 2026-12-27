using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Idrak.Abstraction.Generation;
using Maswadda.Application.Ai;
using Maswadda.Application.Databases;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary><see cref="IAskDatabasePort"/> on the chat model the user chose (Idrak's <c>ChatGenerator.StreamAsync</c>).</summary>
public sealed class IdrakAskDatabaseService(IdrakAiContext ai) : IdrakAiServiceBase(ai), IAskDatabasePort
{
    private const int MaxTokens = 600;

    // Room for the chat template and the words around the tables.
    private const int Reserve = 96;

    /// <inheritdoc />
    public Task<AiResult<AskDatabaseReply>> WriteQueryAsync(AskDatabaseRequest request, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IdrakChatCardService.IsGone(request.ModelPath))
        {
            return Task.FromResult(AiResult<AskDatabaseReply>.Fail("The model chosen here is not installed any more. Choose another one."));
        }

        return RunAsync(AiFeatureId.AskDatabase, null, async run =>
        {
            using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync(request.ModelPath).ConfigureAwait(false);
            string system = AskDatabasePrompt.System(request.Kind);
            ITokenizer tokenizer = lease.Model.CreateGenerator().Tokenizer;
            int room = Math.Min(IdrakModelHost.ContextLength, lease.Model.MaxPositions) - MaxTokens - Reserve
                - tokenizer.Encode(system).Count - tokenizer.Encode(AskDatabasePrompt.CleanQuestion(request.Question)).Count;
            IReadOnlyList<string> tables = Fitting(request, text => tokenizer.Encode(text).Count, room, run.Token);
            if (tables.Count == 0)
            {
                return AiResult<AskDatabaseReply>.Fail("The names of the tables do not fit into this model's context. Choose a model with a larger one.");
            }

            run.Report(50, "Writing the query");
            (string text, string? ending) = await GenerateReplyAsync(lease.Model, lease.Name, system, AskDatabasePrompt.User(request.Question, tables), MaxTokens, 0f, run.Token,
                preview: preview is null ? null : new CodeOnly(preview)).ConfigureAwait(false);
            string sql = ModelOutputCleaner.CleanFim(text).Trim();
            return ending is "length" or "repetition" ? AiResult<AskDatabaseReply>.Fail("The model did not finish the query. Ask in other words, or choose another model.")
                : sql.Length == 0 ? AiResult<AskDatabaseReply>.Fail("The model wrote no query.")
                : AiResult<AskDatabaseReply>.Ok(new AskDatabaseReply(sql, tables.Count, lease.Name));
        }, ct, hasOwnModel: request.ModelPath is not null);
    }

    /// <summary>The lines of the tables the model gets, in the database's order: all when they fit, else the most important ones.</summary>
    internal static IReadOnlyList<string> Fitting(AskDatabaseRequest request, Func<string, int> count, int room, CancellationToken ct)
    {
        var lines = new Dictionary<DatabaseTable, string>(ReferenceEqualityComparer.Instance);
        foreach (DatabaseTable table in AskDatabasePrompt.ByImportance(request.Tables, request.Question))
        {
            ct.ThrowIfCancellationRequested();
            if (AskDatabasePrompt.Describe(table, request.Kind) is not { } line)
            {
                continue;
            }

            int size = count(line) + 1; // the line break
            if (size <= room)
            {
                room -= size;
                lines.Add(table, line);
            }
        }

        return [.. request.Tables.Where(lines.ContainsKey).Select(t => lines[t])];
    }

    /// <summary>Passes on the query so far without the marks of a code block.</summary>
    private sealed class CodeOnly(IProgress<string> to) : IProgress<string>
    {
        public void Report(string value) => to.Report(ModelOutputCleaner.CleanFim(value));
    }
}
