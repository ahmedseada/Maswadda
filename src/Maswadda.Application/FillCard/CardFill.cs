using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.FillCard;

/// <summary>What an answer becomes in its card.</summary>
/// <param name="Stored">The text to store; null when the answer does not fit.</param>
/// <param name="Problem">Why it does not fit, for the user; null when it does.</param>
/// <param name="Note">Something that was left out of a fitting answer, or null.</param>
public sealed record FillResult(string? Stored, string? Problem, string? Note = null)
{
    public static FillResult Fits(string stored, string? note = null) => new(stored, null, note);

    public static FillResult DoesNotFit(string problem) => new(null, problem);
}

/// <summary>One kind of card that ✦ fills: what the model is told, and the plain rules that turn its answer into the card's own data.</summary>
public sealed class CardFill
{
    public required CanvasItemType Type { get; init; }

    /// <summary>The card in the words of the prompt ("a task list").</summary>
    public required string What { get; init; }

    /// <summary>One short instruction about its form.</summary>
    public required string Instruction { get; init; }

    public FillForm Form { get; init; }

    /// <summary>The stored text as the model reads and writes it.</summary>
    public required Func<string?, string> Read { get; init; }

    /// <summary>The stored text (first) with the answer (second) in it.</summary>
    public required Func<string?, string, IDateTimeProvider, FillResult> Write { get; init; }

    /// <summary>What the card shows of a stored text; null for <see cref="Read"/> itself.</summary>
    public Func<string?, string>? Shown { get; init; }

    /// <summary>More that the model must know, from the card itself, or null.</summary>
    public Func<string?, string?>? About { get; init; }

    /// <summary>Why such a card cannot be filled yet, or null.</summary>
    public Func<string?, string?>? NotYet { get; init; }

    /// <summary>The answer is put beside what is there, so the model does not get that and nothing is taken away.</summary>
    public bool OnlyAdds { get; init; }

    /// <summary>Nothing that is in the card goes to a model, as for every other AI feature.</summary>
    public bool IsPrivate => PrivateCards.Has(Type);

    /// <summary>The answer may be edited as text before it is taken.</summary>
    public bool IsText => Form != FillForm.Json;

    public string? WhyNotYet(string? stored) => NotYet?.Invoke(stored);

    /// <summary>The content for the user to compare.</summary>
    public string Show(string? stored) => (Shown ?? Read)(stored);

    /// <param name="isEmpty">The card holds only what a new one has.</param>
    public FillCardRequest Ask(string prompt, string title, string? stored, bool isEmpty, string? modelPath) =>
        new(prompt, What, Instruction, Form, IsPrivate ? null : title, IsPrivate || isEmpty || OnlyAdds ? null : Read(stored), About?.Invoke(stored), modelPath);

    /// <summary>Turns an answer into the card's data, or says why it does not fit. Nothing of the answer is changed silently.</summary>
    public FillResult Take(string? stored, string? answer, IDateTimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (string.IsNullOrWhiteSpace(answer))
        {
            return FillResult.DoesNotFit("The model wrote nothing.");
        }

        try
        {
            return Write(stored, answer.ReplaceLineEndings("\n"), clock);
        }
        catch (FillFieldException ex)
        {
            return FillResult.DoesNotFit(ex.Message);
        }
    }
}
