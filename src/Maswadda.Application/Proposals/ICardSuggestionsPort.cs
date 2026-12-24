using Maswadda.Application.Ports;

namespace Maswadda.Application.Proposals;

/// <summary>The card types a note can be turned into (W8).</summary>
public enum SuggestedCardKind
{
    Reminder,
    Contact,
    Checklist,
    Table,
    Decision
}

/// <summary>One card proposed for a note, with what the note says for it.</summary>
/// <param name="Title">The reminder's text, the contact's name, or the card's title.</param>
public sealed record CardSuggestion(SuggestedCardKind Kind, string Title)
{
    /// <summary>A reminder's date words as the note has them.</summary>
    public string? When { get; init; }

    public string? Phone { get; init; }

    public string? Email { get; init; }

    /// <summary>A checklist's rows, or a decision's options.</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>A decision's criteria: the model's own words, without scores.</summary>
    public IReadOnlyList<string> Criteria { get; init; } = [];

    /// <summary>A table's rows, all equally long; the first is the header.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];
}

/// <summary>Proposes the cards that fit what a note says (W8). Names, numbers, dates and options that are not in the note are left out.</summary>
public interface ICardSuggestionsPort
{
    /// <param name="progress">Told which part of a long note is being read.</param>
    Task<AiResult<IReadOnlyList<CardSuggestion>>> SuggestAsync(string note, IProgress<string>? progress = null, CancellationToken ct = default);
}
