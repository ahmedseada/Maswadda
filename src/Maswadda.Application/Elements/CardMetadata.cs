using System.Text.Json;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>One emoji reaction on a card and how many times it was added.</summary>
public sealed record CardReaction(string Emoji, int Count);

/// <summary>How a card is framed: the standard card look, or frameless (no border or header until hovered or selected).</summary>
public enum CardFrame
{
    Standard = 0,
    Frameless = 1
}

/// <summary>
/// Common per-card metadata shared by every element, stored as JSON in <c>canvas_items.metadata</c>
/// (<see cref="Maswadda.Domain.Entities.CanvasItem.Metadata"/>). Reading never throws (empty or broken JSON gives the
/// default), and unknown properties written by newer code are kept on save.
/// </summary>
public sealed record CardMetadata
{
    public static readonly CardMetadata Empty = new();

    /// <summary>Emoji reactions in the order they were first added.</summary>
    public IReadOnlyList<CardReaction> Reactions { get; init; } = [];

    /// <summary>True hides the reaction strip on this card (reactions are kept).</summary>
    public bool ReactionsHidden { get; init; }

    /// <summary>Stored value of <see cref="Direction"/> for a right-to-left card.</summary>
    public const string RightToLeft = "rtl";

    /// <summary>Stored value of <see cref="Direction"/> for a left-to-right card.</summary>
    public const string LeftToRight = "ltr";

    /// <summary>
    /// The reading direction the user chose for this card (<see cref="RightToLeft"/> or <see cref="LeftToRight"/>),
    /// or null when it was never chosen and is detected from the text on load.
    /// </summary>
    public string? Direction { get; init; }

    /// <summary>
    /// The card's own frame, <c>"standard"</c> or <c>"frameless"</c>, overriding the element's default chrome; null (or an
    /// unknown value) follows the element's default. Use <see cref="FrameOverride"/> and <see cref="WithFrame"/>.
    /// </summary>
    public string? Frame { get; init; }

    /// <summary>Properties this version does not know about, preserved verbatim.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }

    [JsonIgnore]
    public bool HasReactions => Reactions.Count > 0;

    /// <summary>The card's frame override, or null when it follows the element's default.</summary>
    [JsonIgnore]
    public CardFrame? FrameOverride => ParseFrame(Frame);

    /// <summary>The frame actually drawn: the card's override, else <paramref name="elementDefault"/>.</summary>
    public CardFrame EffectiveFrame(CardFrame elementDefault) => FrameOverride ?? elementDefault;

    /// <summary>
    /// Sets the card's frame. A frame equal to <paramref name="elementDefault"/> clears the override, so the card keeps
    /// following its element's default and nothing extra is stored.
    /// </summary>
    public CardMetadata WithFrame(CardFrame frame, CardFrame elementDefault) =>
        this with { Frame = frame == elementDefault ? null : FrameName(frame) };

    /// <summary>
    /// A per-card on/off setting stored by name among the extra properties (e.g. a Link card's <c>"linkLivePage"</c>);
    /// false when absent. Lets elements keep small per-card settings here without a new column or schema.
    /// </summary>
    public bool GetFlag(string name) =>
        Extra is not null && Extra.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Sets or clears (false removes it) the per-card flag <paramref name="name"/>.</summary>
    public CardMetadata WithFlag(string name, bool value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var extra = Extra is null ? new Dictionary<string, JsonElement>(StringComparer.Ordinal) : new Dictionary<string, JsonElement>(Extra);
        if (value)
        {
            extra[name] = JsonSerializer.SerializeToElement(true);
        }
        else if (!extra.Remove(name))
        {
            return this;
        }

        return this with { Extra = extra.Count == 0 ? null : extra };
    }

    /// <summary>A per-card text setting stored by name among the extra properties (e.g. a template's output card id), or null.</summary>
    public string? GetText(string name) =>
        Extra is not null && Extra.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Sets or clears (null or blank removes it) the per-card text setting <paramref name="name"/>.</summary>
    public CardMetadata WithText(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var extra = Extra is null ? new Dictionary<string, JsonElement>(StringComparer.Ordinal) : new Dictionary<string, JsonElement>(Extra);
        if (!string.IsNullOrWhiteSpace(value))
        {
            extra[name] = JsonSerializer.SerializeToElement(value);
        }
        else if (!extra.Remove(name))
        {
            return this;
        }

        return this with { Extra = extra.Count == 0 ? null : extra };
    }

    /// <summary>The stored name of <paramref name="frame"/>.</summary>
    public static string FrameName(CardFrame frame) => frame == CardFrame.Frameless ? "frameless" : "standard";

    /// <summary>Parses a stored frame name (case ignored); null for blank or unknown values.</summary>
    public static CardFrame? ParseFrame(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "frameless" or "bare" => CardFrame.Frameless,
        "standard" or "framed" => CardFrame.Standard,
        _ => null
    };

    /// <summary>Parses stored metadata; null, blank or unreadable JSON returns <see cref="Empty"/>.</summary>
    public static CardMetadata Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith('{'))
        {
            return Empty;
        }

        try
        {
            CardMetadata? parsed = ElementJson.Deserialize<CardMetadata>(json);
            if (parsed is null)
            {
                return Empty;
            }

            List<CardReaction> clean = (parsed.Reactions ?? [])
                .Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Emoji) && r.Count > 0)
                .ToList();
            return parsed with { Reactions = clean };
        }
        catch (JsonException)
        {
            return Empty;
        }
        catch (NotSupportedException)
        {
            return Empty;
        }
    }

    /// <summary>JSON for storage, or null when there is nothing to store.</summary>
    public string? ToJson() =>
        Reactions.Count == 0 && !ReactionsHidden && Direction is null && FrameOverride is null && (Extra is null || Extra.Count == 0)
            ? null
            : ElementJson.Serialize(this with { Frame = FrameOverride is { } frame ? FrameName(frame) : null });

    /// <summary>Adds one <paramref name="emoji"/> (a new reaction, or +1 on an existing one).</summary>
    public CardMetadata AddReaction(string emoji)
    {
        string key = NormalizeEmoji(emoji);
        if (key.Length == 0)
        {
            return this;
        }

        List<CardReaction> list = [.. Reactions];
        int index = list.FindIndex(r => r.Emoji == key);
        if (index >= 0)
        {
            list[index] = list[index] with { Count = list[index].Count + 1 };
        }
        else
        {
            list.Add(new CardReaction(key, 1));
        }

        return this with { Reactions = list };
    }

    /// <summary>Removes one <paramref name="emoji"/> (-1; the reaction disappears at zero).</summary>
    public CardMetadata RemoveReaction(string emoji)
    {
        string key = NormalizeEmoji(emoji);
        List<CardReaction> list = [.. Reactions];
        int index = list.FindIndex(r => r.Emoji == key);
        if (index < 0)
        {
            return this;
        }

        if (list[index].Count > 1)
        {
            list[index] = list[index] with { Count = list[index].Count - 1 };
        }
        else
        {
            list.RemoveAt(index);
        }

        return this with { Reactions = list };
    }

    /// <summary>Adds the reaction when absent, removes it entirely when present.</summary>
    public CardMetadata ToggleReaction(string emoji)
    {
        string key = NormalizeEmoji(emoji);
        return Reactions.Any(r => r.Emoji == key)
            ? this with { Reactions = Reactions.Where(r => r.Emoji != key).ToList() }
            : AddReaction(key);
    }

    private static string NormalizeEmoji(string? emoji) => (emoji ?? string.Empty).Trim();
}
