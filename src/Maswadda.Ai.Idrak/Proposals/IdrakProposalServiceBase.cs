using System.Text.Json.Nodes;
using Idrak.Abstraction.Retrieval;
using Idrak.Text.Abstractions;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;
using Maswadda.Application.Ai.Prompts;

namespace Maswadda.Ai.Idrak.Proposals;

/// <summary>
/// What every "the model proposes, the user ticks" feature shares: ask the chat model for a JSON list, let Idrak read it
/// (<see cref="JsonRepairs"/>), keep the entries that are usable, and let Idrak split a text that is too long for one
/// question (<see cref="Chunker"/>).
/// </summary>
public abstract class IdrakProposalServiceBase(IdrakAiContext ai) : IdrakAiServiceBase(ai)
{
    /// <summary>Added to a message when the model's answer could not be used.</summary>
    protected const string TryAnother = "Try again, or choose another chat model in Settings → AI & Models.";

    /// <summary>Loads the model for the run; tests answer from a script instead.</summary>
    protected virtual async Task<ProposalChat> OpenAsync(AiRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new LeasedProposalChat(
            await run.LeaseTextAsync().ConfigureAwait(false),
            (model, name, system, user, maxTokens) => GenerateGuardedAsync(
                model, name, system, user, referenceText: null, expectedScript: null, maxTokens, temperature: 0.2f, run.Token, AiPromptKind.Structured));
    }

    /// <summary>One question whose answer is a JSON list; entries <paramref name="read"/> cannot use are left out.</summary>
    protected async Task<List<T>> AskListAsync<T>(ProposalChat chat, string system, string user, int maxTokens, Func<JsonNode, T?> read)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(read);
        string raw = await chat.AskAsync(system, user, maxTokens).ConfigureAwait(false);
        var found = new List<T>();
        foreach (JsonNode entry in Entries(JsonRepairs.Parse(raw)?.Json))
        {
            if (read(entry) is { } value)
            {
                found.Add(value);
            }
        }

        Logger.LogAnswer(raw, found.Count);
        return found;
    }

    /// <summary>Asks about the text part by part, with progress for the window and the progress list.</summary>
    protected static async Task ForEachPartAsync(AiRun run, ProposalChat chat, string text, string system, int maxTokens, IProgress<string>? progress, Func<string, Task> ask)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(ask);
        IReadOnlyList<string> parts = PartsOf(chat, text, system, maxTokens);
        for (int i = 0; i < parts.Count; i++)
        {
            run.Token.ThrowIfCancellationRequested();
            string step = parts.Count == 1 ? "Reading…" : $"Reading part {i + 1} of {parts.Count}…";
            run.Report(45 + (50.0 * i / parts.Count), step);
            progress?.Report(step);
            await ask(parts[i]).ConfigureAwait(false);
        }
    }

    /// <summary>The text whole when it fits one question, else the parts Idrak splits it into.</summary>
    private static IReadOnlyList<string> PartsOf(ProposalChat chat, string text, string system, int maxTokens)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(text);
        int room = chat.RoomFor(system, maxTokens);
        int tokens = chat.CountTokens(text);
        if (tokens <= room)
        {
            return [text];
        }

        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        for (int size = Math.Max(1, (int)((long)words * room / tokens)); ; size = Math.Max(1, size * 3 / 4))
        {
            IReadOnlyList<Chunk> parts = Chunker.Split([new Document("text", text)], ChunkUnit.Words, size, overlap: 0);
            if (size == 1 || parts.All(p => chat.CountTokens(p.Text) <= room))
            {
                return [.. parts.Select(p => p.Text)];
            }
        }
    }

    /// <summary>The entry's text under the first of <paramref name="names"/> that has one, or null.</summary>
    protected static string? TextOf(JsonNode? entry, params string[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Select(name => (entry as JsonObject)?[name]).Select(TextOf).FirstOrDefault(t => t is not null);
    }

    /// <summary>A JSON text or number as trimmed text; null when it is empty or something else.</summary>
    protected static string? TextOf(JsonNode? node)
    {
        string? text = node is JsonValue value ? value.ToString().Trim() : null;
        return string.IsNullOrEmpty(text) || text.ToUpperInvariant() is "NULL" or "NONE" or "N/A" ? null : text;
    }

    // {"items":[…]} as asked, a bare list, or one entry without a list around it.
    private static IEnumerable<JsonNode> Entries(JsonNode? json) => json switch
    {
        JsonArray list => list.OfType<JsonNode>(),
        JsonObject answer => answer.Select(p => p.Value).OfType<JsonArray>().FirstOrDefault()?.OfType<JsonNode>() ?? [answer],
        _ => []
    };
}
