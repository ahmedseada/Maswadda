using Maswadda.Application.Ports;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// An element core that can describe its data as neutral <see cref="ElementContent"/>. Implemented ONCE per element type,
/// on the core itself (cores built on <see cref="ElementCoreBase{TData}"/> implement it in a
/// <c>&lt;Core&gt;.Conversion.cs</c> partial file).
/// </summary>
public interface IConvertibleElementCore : IElementCore
{
    /// <summary>The element's data as neutral content (Secret returns <see cref="ElementContent.Sensitive"/>).</summary>
    ElementContent ToContent();

    /// <summary>Serialized data for <c>CanvasItem.TextContent</c> (provided by <see cref="ElementCoreBase{TData}.Save"/>).</summary>
    string Save();
}

/// <summary>
/// The static half of the contract: load a stored card for conversion and build a new core from neutral content.
/// <see cref="CoreContentAdapter{TCore}"/> turns any implementer into a registry entry without per-type glue.
/// </summary>
/// <typeparam name="TSelf">The implementing core.</typeparam>
public interface IConvertibleElementCore<TSelf> : IConvertibleElementCore
    where TSelf : class, IConvertibleElementCore<TSelf>
{
    /// <summary>Loads a card's stored <c>TextContent</c>.</summary>
    static abstract TSelf LoadForConversion(string? stored, ElementConversionContext context);

    /// <summary>Builds a core from neutral content, or explains why the content cannot become this element.</summary>
    static abstract ContentImport<TSelf> FromContent(ElementContent content, ElementConversionContext context);
}

/// <summary>Services an element may need while converting (clock for reminders, encryption for secrets).</summary>
/// <param name="Clock">Current time (reminder due dates).</param>
/// <param name="SecretProtector">Encryption for text turned into a Secret; null disables that target.</param>
/// <param name="Zone">Time zone for local date text; null means the machine's zone.</param>
/// <param name="SourceItemId">The card being converted, when there is exactly one (QR "made from link" back-reference).</param>
public sealed record ElementConversionContext(
    IDateTimeProvider Clock,
    ISecretProtector? SecretProtector = null,
    TimeZoneInfo? Zone = null,
    Guid? SourceItemId = null)
{
    public TimeZoneInfo TimeZone => Zone ?? TimeZoneInfo.Local;
}

/// <summary>Outcome of <see cref="IConvertibleElementCore{TSelf}.FromContent"/>: a core plus what was lost, or a refusal.</summary>
public sealed record ContentImport<TCore>(TCore? Core, string? Rejection, IReadOnlyList<string> Losses, string? SuggestedTitle = null)
    where TCore : class
{
    public bool IsAccepted => Core is not null && Rejection is null;

    public static ContentImport<TCore> Accept(TCore core, ConversionLosses? losses = null, string? suggestedTitle = null) =>
        new(core ?? throw new ArgumentNullException(nameof(core)), null, losses?.ToList() ?? [], suggestedTitle);

    public static ContentImport<TCore> Reject(string reason) => new(null, reason, []);
}

/// <summary>Collects the distinct, user-facing things a conversion drops (shown as the lossy-conversion warning).</summary>
public sealed class ConversionLosses
{
    private readonly List<string> _items = [];

    public int Count => _items.Count;

    public bool Any => _items.Count > 0;

    public void Add(string? loss)
    {
        if (!string.IsNullOrWhiteSpace(loss) && !_items.Contains(loss, StringComparer.Ordinal))
        {
            _items.Add(loss);
        }
    }

    public void AddRange(IEnumerable<string>? losses)
    {
        foreach (string loss in losses ?? [])
        {
            Add(loss);
        }
    }

    public IReadOnlyList<string> ToList() => _items.ToList();
}

/// <summary>Shared wording for conversion losses and refusals, so every element reports them the same way.</summary>
public static class ConversionMessages
{
    public const string CheckboxesDropped = "Ticked / unticked state is dropped.";
    public const string NestingFlattened = "Indentation is flattened to one level.";
    public const string HeadingsBecomeItems = "Headings become ordinary rows.";
    public const string HeaderRowDropped = "The table's header row is dropped.";
    public const string CodeLanguageDropped = "The code language (syntax colouring) is dropped.";
    public const string MediaDropped = "Files and media are not included (only their names).";
    public const string TextOutsideTableDropped = "Text outside the table is dropped.";
    public const string JoinedIntoOne = "Everything is joined into one text.";
    public const string SecretRefused = "Secrets never convert to other cards, and their value is never copied.";
    public const string EmptyRefused = "The card is empty.";
    public const string NoTextRefused = "This card has no text to convert.";
}
