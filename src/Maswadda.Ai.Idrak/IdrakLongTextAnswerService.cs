using Idrak.Abstraction.Retrieval;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.Ai;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// <see cref="ILongTextAnswerPort"/> on Idrak: <see cref="LongTextIndex"/> finds the passages, by meaning too when search by
/// meaning can run, and Idrak's <see cref="Rag"/> answers from them with the user's chat model.
/// </summary>
public sealed class IdrakLongTextAnswerService(IdrakAiContext ai) : IdrakAiServiceBase(ai), ILongTextAnswerPort
{
    private const int PassagesRead = 8;

    // The text asked last: the next question about it only searches.
    private volatile Prepared? _last;

    /// <inheritdoc />
    public Task<AiResult<LongTextAnswer>> AskAsync(
        AiFeatureId feature, IReadOnlyList<LongTextPart> parts, string question, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0 || string.IsNullOrWhiteSpace(question))
        {
            return Task.FromResult(AiResult<LongTextAnswer>.Fail("There is nothing to answer from."));
        }

        return RunAsync(feature, question, run => Task.Run(async () =>
        {
            preview?.Report("Finding the right passages…");
            Prepared text = await PrepareAsync(parts, preview, run).ConfigureAwait(false);
            IReadOnlyList<LongTextSource> sources = await text.Index.FindAsync(question, PassagesRead, run.Token).ConfigureAwait(false);
            if (sources.Count == 0)
            {
                return AiResult<LongTextAnswer>.Fail($"No passage has the words of the question. Try words that are in the text. {text.Notice}".TrimEnd());
            }

            preview?.Report(string.Empty);
            RagAnswer answer = await IdrakCitedAnswerService.AnswerAsync(
                this, run, question, [.. sources.Select(s => new AnswerSource(s.Label, s.Text))], preview).ConfigureAwait(false);
            return Result(answer, sources, text.Notice);
        }, run.Token), ct);
    }

    /// <summary>The answer with the passages it cites marked; an empty answer is a failure.</summary>
    public static AiResult<LongTextAnswer> Result(RagAnswer answer, IReadOnlyList<LongTextSource> sources, string? notice)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(sources);
        HashSet<int> cited = [.. answer.Cited.Select(c => c.Number)];
        return string.IsNullOrWhiteSpace(answer.Text)
            ? AiResult<LongTextAnswer>.Fail("The model returned an empty answer.")
            : AiResult<LongTextAnswer>.Ok(new LongTextAnswer(answer.Text.Trim(), [.. sources.Select(s => s with { IsCited = cited.Contains(s.Number) })], notice));
    }

    private async Task<Prepared> PrepareAsync(IReadOnlyList<LongTextPart> parts, IProgress<string>? preview, AiRun run)
    {
        (IEmbedder? embedder, string? embedderId, _, string? notice) = ResolveEmbedder(AiFeatureId.HybridSearch);
        if (_last is { } last && ReferenceEquals(last.Parts, parts) && last.EmbedderId == embedderId)
        {
            return last;
        }

        Prepared text;
        try
        {
            IEmbedder? reporting = embedder is null ? null : new ReportingEmbedder(embedder, n => preview?.Report($"Reading the text for its meaning: {n} passages so far…"));
            text = new Prepared(parts, embedderId, await LongTextIndex.BuildAsync(parts, reporting, run.Token).ConfigureAwait(false),
                embedder is null ? $"Found by words only. {notice}" : null);
        }
        catch (Exception ex) when (embedder is not null && ex is InsufficientMemoryException or (not OperationCanceledException and not OutOfMemoryException))
        {
            Logger.LogWarning(ex, "Finding passages by meaning failed; using words only.");
            text = new Prepared(parts, null, await LongTextIndex.BuildAsync(parts, null, run.Token).ConfigureAwait(false),
                $"Found by words only: search by meaning failed ({IdrakErrors.Reason(ex).TrimEnd('.')}).");
        }

        _last = text;
        return text;
    }

    private sealed record Prepared(IReadOnlyList<LongTextPart> Parts, string? EmbedderId, LongTextIndex Index, string? Notice);

    private sealed class ReportingEmbedder(IEmbedder inner, Action<int> report) : IEmbedder
    {
        private int _done;

        public async ValueTask<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            float[][] vectors = await inner.EmbedAsync(texts, cancellationToken).ConfigureAwait(false);
            report(_done += texts.Count);
            return vectors;
        }
    }
}
