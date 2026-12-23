using System.Text.Json;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>One emoji reaction on a card and how many times it was added.</summary>
public sealed record CardReaction(string Emoji, int Count);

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

    /// <summary>Properties this version does not know about, preserved verbatim.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }

    public bool HasReactions => Reactions.Count > 0;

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
        Reactions.Count == 0 && !ReactionsHidden && Direction is null && (Extra is null || Extra.Count == 0) ? null : ElementJson.Serialize(this);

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
