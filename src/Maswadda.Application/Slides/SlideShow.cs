using Maswadda.Application.Ports;

namespace Maswadda.Application.Slides;

/// <summary>One slide after the title slide.</summary>
/// <param name="Cards">The cards it is made from, in the order the model named them. They may be gone by now.</param>
public sealed record Slide(string Title, IReadOnlyList<string> Points, IReadOnlyList<Guid> Cards);

/// <summary>A pad as slides: a title slide, then one slide for each part.</summary>
public sealed record SlideShow(string Title, IReadOnlyList<Slide> Slides);

/// <summary>A card as the model reads it.</summary>
/// <param name="Text">What is on it, without the title; empty for a picture without a caption.</param>
public sealed record SlideCard(Guid Id, string Title, string Text);

/// <summary>The language of the slides.</summary>
public enum SlideLanguage
{
    /// <summary>The one most of the cards are written in.</summary>
    OfTheCards = 0,
    English = 1,
    Arabic = 2
}

/// <param name="PadTitle">The title slide when the model gives none that fits the cards.</param>
/// <param name="Cards">In reading order.</param>
public sealed record SlidesRequest(string PadTitle, IReadOnlyList<SlideCard> Cards, SlideLanguage Language = SlideLanguage.OfTheCards);

/// <param name="NotShown">Titles of the cards that no slide is made from.</param>
/// <param name="DroppedPoints">Points that were left out, because their words or numbers are not on the cards.</param>
/// <param name="Notice">Something else the user should know, or null.</param>
public sealed record WrittenSlides(SlideShow Show, IReadOnlyList<string> NotShown, int DroppedPoints, string? Notice);

/// <summary>
/// "Slides…" (W17) on the chosen chat model. It only shortens and orders what is on the cards: a point that has no word of them,
/// or a number that is not on them, is left out, and only cards that exist can be named.
/// </summary>
public interface ISlidesPort
{
    /// <param name="soFar">Gets the slides that are finished, after each new one.</param>
    /// <param name="progress">Gets what is being done now.</param>
    Task<AiResult<WrittenSlides>> WriteAsync(SlidesRequest request, IProgress<SlideShow>? soFar = null, IProgress<string>? progress = null, CancellationToken ct = default);
}
