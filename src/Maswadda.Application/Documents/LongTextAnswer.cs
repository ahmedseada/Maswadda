using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Documents;

/// <summary>How a passage of a <see cref="LongTextPart"/> is named to the reader.</summary>
public enum LongTextPlace
{
    /// <summary>The part's label alone: "page 3".</summary>
    Part = 0,

    /// <summary>The label and the line the passage starts on: "File.cs:120".</summary>
    Line = 1,

    /// <summary>The label and the passage's number: "example.com, part 4".</summary>
    Passage = 2
}

/// <summary>One part of a long text: a page of a PDF, a web page, a file.</summary>
public sealed record LongTextPart(string Label, string Text, LongTextPlace Place = LongTextPlace.Part);

/// <summary>A passage the answer was written from.</summary>
/// <param name="Number">Its number in the answer, as in [2].</param>
/// <param name="Label">Where it is: "page 3" or "File.cs:120".</param>
/// <param name="Part">The index of its part in the text that was asked.</param>
/// <param name="Line">The line it starts on, for <see cref="LongTextPlace.Line"/>.</param>
/// <param name="Text">The passage.</param>
/// <param name="IsCited">Whether the answer cites it; the others were only read.</param>
public sealed record LongTextSource(int Number, string Label, int Part, int? Line, string Text, bool IsCited);

/// <summary>The answer, every passage the model read, and how the passages were found when it was not by meaning too.</summary>
public sealed record LongTextAnswer(string Text, IReadOnlyList<LongTextSource> Sources, string? Notice);

/// <summary>Answers a question from a text that is too long for a model: finds the right passages, then answers from them (S4, R4, C8).</summary>
public interface ILongTextAnswerPort
{
    /// <param name="feature">The feature that asks, for its readiness and its name in messages.</param>
    /// <param name="parts">The text. Keep the same list for the next question: its passages are then not prepared again.</param>
    /// <param name="question">The question, in Arabic or English.</param>
    /// <param name="preview">Gets what is being done, then the answer as it is written.</param>
    /// <param name="ct">Stops the work.</param>
    Task<AiResult<LongTextAnswer>> AskAsync(
        AiFeatureId feature, IReadOnlyList<LongTextPart> parts, string question, IProgress<string>? preview = null, CancellationToken ct = default);
}
