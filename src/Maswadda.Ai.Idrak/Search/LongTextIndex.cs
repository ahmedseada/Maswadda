using System.Globalization;
using Idrak.Abstraction.Retrieval;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Search;

/// <summary>
/// The passages of one long text in Idrak's <see cref="RetrievalIndex"/>: found by words (BM25), and by meaning as well with
/// an embedder. Cut like the cards of <see cref="HybridSearchIndex"/>, so that a passage fits the embedding model.
/// </summary>
public sealed class LongTextIndex
{
    private const int PassageWords = 60;
    private const int PassageOverlap = 12;

    private readonly IReadOnlyList<LongTextPart> _parts;
    private readonly RetrievalIndex _index;

    private LongTextIndex(IReadOnlyList<LongTextPart> parts, RetrievalIndex index) => (_parts, _index) = (parts, index);

    /// <param name="parts">The text.</param>
    /// <param name="embedder">The embedding model, or null for words only.</param>
    /// <param name="progress">Gets how many passages the embedding model has read, and of how many.</param>
    /// <param name="ct">Stops between two batches.</param>
    public static async Task<LongTextIndex> BuildAsync(IReadOnlyList<LongTextPart> parts, IEmbedder? embedder, CancellationToken ct, Action<int, int>? progress = null)
    {
        IReadOnlyList<Chunk> passages = Chunker.Split(parts.Select((p, i) => new Document($"{i}", p.Text)), ChunkUnit.Words, PassageWords, PassageOverlap);
        RetrievalIndexBuilder builder = RetrievalIndex.Create().Add(passages).Bm25();
        if (embedder is not null)
        {
            builder = builder.Embeddings(progress is null ? embedder : new ReportingEmbedder(embedder, n => progress(n, passages.Count)), batchSize: 32).Fusion(HybridSearchIndex.FusionK, 50);
        }

        return new LongTextIndex(parts, await builder.BuildAsync(ct).ConfigureAwait(false));
    }

    /// <summary>The <paramref name="top"/> best passages for <paramref name="question"/>, numbered from 1, none cited yet.</summary>
    public async Task<IReadOnlyList<LongTextSource>> FindAsync(string question, int top, CancellationToken ct)
    {
        IReadOnlyList<RetrievedChunk> hits = await _index.SearchAsync(HybridSearchIndex.WithoutStopWords(question), top, ct).ConfigureAwait(false);
        return [.. hits.Select((h, i) => Source(i + 1, h.Chunk))];
    }

    private LongTextSource Source(int number, Chunk passage)
    {
        int index = int.Parse(passage.DocumentId, CultureInfo.InvariantCulture);
        LongTextPart part = _parts[index];
        int? line = part.Place == LongTextPlace.Line ? LineOfWord(part.Text, passage.Position * (PassageWords - PassageOverlap)) : null;
        string label = part.Place switch
        {
            LongTextPlace.Line => $"{part.Label}:{line}",
            LongTextPlace.Passage => $"{part.Label}, part {passage.Position + 1}",
            _ => part.Label
        };
        return new LongTextSource(number, label, index, line, passage.Text, IsCited: false);
    }

    // The line (from 1) of a word counted from 0: Idrak's passages are counted in words and do not keep the lines.
    private static int LineOfWord(string text, int word)
    {
        int line = 1;
        bool inWord = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                inWord = false;
                line += c == '\n' ? 1 : 0;
            }
            else if (!inWord)
            {
                inWord = true;
                if (word-- == 0)
                {
                    break;
                }
            }
        }

        return line;
    }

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
