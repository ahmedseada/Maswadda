using System.Text;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Elements;

/// <summary>A card an answer was given; <paramref name="Number"/> is its [n] in the answer.</summary>
public sealed record ChatSourceData(int Number, Guid ItemId, bool Cited);

/// <summary>One question and its answer. Without an answer it failed (the notice says why) or never finished.</summary>
public sealed record ChatTurnData
{
    public Guid Id { get; init; }

    public string Question { get; init; } = string.Empty;

    public string? Answer { get; init; }

    public string? Reasoning { get; init; }

    public string? Notice { get; init; }

    /// <summary>The user stopped the answer: it is only the first part.</summary>
    public bool Stopped { get; init; }

    public IReadOnlyList<ChatSourceData> Sources { get; init; } = [];

    /// <summary>The agent answered: <see cref="Steps"/> says what it changed, and the cited sources are the cards it changed.</summary>
    public bool ByAgent { get; init; }

    /// <summary>What the agent did, and what the user did not want.</summary>
    public IReadOnlyList<ChatStepData> Steps { get; init; } = [];

    /// <summary>What the agent found on other pads.</summary>
    public IReadOnlyList<ChatElsewhereData> Elsewhere { get; init; } = [];
}

/// <summary>A card on another pad, with the names it and its pad had when it was found.</summary>
public sealed record ChatElsewhereData(Guid PadId, Guid ItemId, string Title, string Pad);

/// <summary>A change the agent asked for; <paramref name="Outcome"/> is null when it was made, or says why not.</summary>
/// <param name="Back">How to put it back when Ctrl+Z on the pad does not; null for a change of the pad.</param>
public sealed record ChatStepData(string Text, string? Outcome = null, string? Back = null);

/// <summary>Persisted data of a Chat card.</summary>
public sealed record ChatElementData
{
    public IReadOnlyList<ChatTurnData> Turns { get; init; } = [];

    /// <summary>The cards chosen with @.</summary>
    public IReadOnlyList<Guid> Mentions { get; init; } = [];

    /// <summary>Whether cards of the pad are searched when none is chosen.</summary>
    public bool UsePad { get; init; } = true;

    /// <summary>The agent is on: a message may ask to change cards of the pad.</summary>
    public bool UseAgent { get; init; }

    /// <summary>The installed model of this card; null is the one from Settings.</summary>
    public string? ModelPath { get; init; }

    /// <summary>The same for the agent of this card; null is the one from Settings, or without one the model of the chat.</summary>
    public string? AgentModelPath { get; init; }

    /// <summary>True when the oldest turns were left out to keep the card small.</summary>
    public bool Dropped { get; init; }

    /// <summary>Set by Clear, so that an undo or redo of exactly that clear is known from one of something else.</summary>
    public Guid? ClearId { get; init; }
}

/// <summary>The conversation of a Chat card, kept within <see cref="MaxTurns"/> and <see cref="MaxCharacters"/>: the oldest turns go first.</summary>
public sealed class ChatElementCore(ChatElementData? data = null) : ElementCoreBase<ChatElementData>(data ?? new ChatElementData())
{
    public const int MaxTurns = 50;
    public const int MaxCharacters = 200_000;

    public static ChatElementCore Load(string? stored) => new(LoadData(stored, () => new ChatElementData()));

    /// <summary>Adds a question without an answer yet.</summary>
    public ChatTurnData Ask(string question)
    {
        var turn = new ChatTurnData { Id = Guid.NewGuid(), Question = question };
        Data = Data with { Turns = [.. Data.Turns, turn] };
        Trim();
        return turn;
    }

    /// <summary>Puts the end of a turn in its place; false when the turn is gone (a new chat, or tried again).</summary>
    public bool Finish(ChatTurnData finished)
    {
        ArgumentNullException.ThrowIfNull(finished);
        if (Data.Turns.All(t => t.Id != finished.Id))
        {
            return false;
        }

        Data = Data with { Turns = [.. Data.Turns.Select(t => t.Id == finished.Id ? finished : t)] };
        Trim();
        return true;
    }

    public void RemoveLastTurn() => Data = Data with { Turns = [.. Data.Turns.SkipLast(1)] };

    /// <summary>Forgets the conversation; the chosen cards and the model stay.</summary>
    public void StartAgain() => Data = Data with { Turns = [], Dropped = false };

    /// <summary>Forgets the conversation and the chosen cards; the model and the switches stay.</summary>
    public void Clear() => Data = Data with { Turns = [], Mentions = [], Dropped = false, ClearId = Guid.NewGuid() };

    public void Mention(Guid card) => Data = Data.Mentions.Contains(card) ? Data : Data with { Mentions = [.. Data.Mentions, card] };

    public void ForgetMention(Guid card) => Data = Data with { Mentions = [.. Data.Mentions.Where(id => id != card)] };

    public void SetUsePad(bool usePad) => Data = Data with { UsePad = usePad };

    public void SetUseAgent(bool useAgent) => Data = Data with { UseAgent = useAgent };

    public void SetModel(string? path) => Data = Data with { ModelPath = path };

    public void SetAgentModel(string? path) => Data = Data with { AgentModelPath = path };

    /// <summary>The turns with an answer, as the model gets them.</summary>
    public IReadOnlyList<ConversationTurnInput> History() =>
        [.. Data.Turns.Where(t => t.Answer is not null).SelectMany(t => new[] { new ConversationTurnInput("user", t.Question), new ConversationTurnInput("assistant", t.Answer!) })];

    /// <summary>For a copied card: cards that were copied too are named by their copies. The others stay, and are not shown on a pad without them. False when nothing changed.</summary>
    public bool PointAtCopies(IReadOnlyDictionary<Guid, Guid> copyOf)
    {
        ArgumentNullException.ThrowIfNull(copyOf);
        if (!Data.Mentions.Concat(Data.Turns.SelectMany(t => t.Sources).Select(s => s.ItemId)).Any(copyOf.ContainsKey))
        {
            return false;
        }

        Data = Data with
        {
            Mentions = [.. Data.Mentions.Select(id => copyOf.GetValueOrDefault(id, id))],
            Turns = [.. Data.Turns.Select(t => t with { Sources = [.. t.Sources.Select(s => s with { ItemId = copyOf.GetValueOrDefault(s.ItemId, s.ItemId) })] })]
        };
        return true;
    }

    /// <inheritdoc />
    public override string ToPlainText()
    {
        var text = new StringBuilder();
        foreach (ChatTurnData turn in Data.Turns)
        {
            text.Append(text.Length == 0 ? string.Empty : "\n\n").Append(turn.Question);
            if (turn.Answer is not null)
            {
                text.Append("\n\n").Append(turn.Answer);
            }
        }

        return text.ToString();
    }

    /// <inheritdoc />
    public override string ToMarkdown(string title) =>
        MarkdownBlocks.Heading(title) + string.Join("\n\n", Data.Turns.Select(t => $"**{t.Question.ReplaceLineEndings(" ")}**\n\n{t.Answer}".TrimEnd()));

    private void Trim()
    {
        int keep = 0;
        int characters = 0;
        foreach (ChatTurnData turn in Data.Turns.Reverse())
        {
            characters += turn.Question.Length + (turn.Answer?.Length ?? 0) + (turn.Reasoning?.Length ?? 0);
            if (keep > 0 && (keep == MaxTurns || characters > MaxCharacters))
            {
                break;
            }

            keep++;
        }

        if (keep < Data.Turns.Count)
        {
            Data = Data with { Turns = [.. Data.Turns.TakeLast(keep)], Dropped = true };
        }
    }
}
