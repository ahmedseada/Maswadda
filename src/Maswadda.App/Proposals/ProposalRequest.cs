using Maswadda.Application.Ports;

namespace Maswadda.App.Proposals;

/// <summary>What a feature gives the proposal window: how to get the list, and how to make what the user ticked.</summary>
public sealed record ProposalRequest
{
    public required string Title { get; init; }

    /// <summary>What the list is about (the card's or the task's name).</summary>
    public required string About { get; init; }

    /// <summary>What accepting does, above the list.</summary>
    public required string Hint { get; init; }

    public required string AcceptLabel { get; init; }

    /// <summary>Asks the model; reports what it is doing.</summary>
    public required Func<IProgress<string>, CancellationToken, Task<AiResult<IReadOnlyList<ProposalItem>>>> ProposeAsync { get; init; }

    /// <summary>Makes the ticked items; returns null when done, else what is wrong (the window stays open).</summary>
    public required Func<IReadOnlyList<ProposalItem>, Task<string?>> AcceptAsync { get; init; }

    public IReadOnlyList<ProposalOption> Options { get; init; } = [];
}
