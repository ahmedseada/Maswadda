using Idrak.Abstraction.Retrieval;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;

namespace Maswadda.Ai.Idrak;

/// <summary>A text cut to the room of one question by Idrak's <see cref="Chunker"/>, counted with the model's own tokenizer.</summary>
internal static class TextParts
{
    /// <summary>The text whole when it fits <paramref name="room"/> tokens, else the parts Idrak splits it into.</summary>
    public static IReadOnlyList<string> Of(string text, int room, Func<string, int> countTokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(countTokens);
        int tokens = countTokens(text);
        if (tokens <= room)
        {
            return [text];
        }

        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        for (int size = Math.Max(1, (int)((long)words * room / tokens)); ; size = Math.Max(1, size * 3 / 4))
        {
            IReadOnlyList<Chunk> parts = Chunker.Split([new Document("text", text)], ChunkUnit.Words, size, overlap: 0);
            if (size == 1 || parts.All(p => countTokens(p.Text) <= room))
            {
                return [.. parts.Select(p => p.Text)];
            }
        }
    }

    /// <summary>The same for text whose lines matter (a diff): <see cref="Chunker"/> joins words with spaces, so each line end is a word on the way.</summary>
    public static IReadOnlyList<string> OfLines(string text, int room, Func<string, int> countTokens)
    {
        const string LineEnd = "⏎";
        ArgumentNullException.ThrowIfNull(text);
        return countTokens(text) <= room
            ? [text]
            : [.. Of(text.ReplaceLineEndings($" {LineEnd} "), room, countTokens).Select(p => p.Replace($" {LineEnd} ", "\n", StringComparison.Ordinal).Trim(LineEnd[0], ' '))];
    }
}
