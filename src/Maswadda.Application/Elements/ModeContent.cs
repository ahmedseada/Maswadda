using System.Globalization;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements;

/// <summary>What the modes of one element hold: modes with the same name show the same content.</summary>
public static class ModeContent
{
    /// <summary>The name in a card's metadata for the content that its mode does not show now.</summary>
    public static string NameOf(CanvasItemType mode) => mode switch
    {
        CanvasItemType.BulletList or CanvasItemType.TaskList or CanvasItemType.TreeView => "mode.Rows",
        CanvasItemType.Calendar or CanvasItemType.Agenda => "mode.Events",
        _ => $"mode.{mode}"
    };

    /// <summary>The content of the other modes that a card keeps, each with the mode it belongs to (Calendar for the events).</summary>
    public static IEnumerable<(CanvasItemType Mode, string Text)> Kept(CanvasItemType shown, string? metadata)
    {
        CardMetadata kept = CardMetadata.Parse(metadata);
        return new[] { CanvasItemType.Timer, CanvasItemType.Reminder, CanvasItemType.Calendar }
            .Where(mode => NameOf(mode) != NameOf(shown))
            .Select(mode => (mode, kept.GetText(NameOf(mode)) ?? string.Empty))
            .Where(k => k.Item2.Length > 0);
    }

    /// <summary>Changes the content of <paramref name="mode"/>, in the card's text or where it waits. False when the card has none of it.</summary>
    public static bool Write(CanvasItem card, CanvasItemType mode, string? text, DateTimeOffset now)
    {
        CardMetadata metadata = CardMetadata.Parse(card.Metadata);
        if (NameOf(mode) == NameOf(card.ItemType))
        {
            card.UpdateText(text, now);
        }
        else if (metadata.GetText(NameOf(mode)) is not null)
        {
            card.SetMetadata(metadata.WithText(NameOf(mode), text).ToJson(), now);
        }
        else
        {
            return false;
        }

        return true;
    }

    /// <summary>Notes when a reminder was new in a card that is older than it.</summary>
    public static CardMetadata AsNew(CardMetadata metadata, DateTimeOffset now) => metadata.WithText("mode.since", now.ToString("O", CultureInfo.InvariantCulture));

    public static DateTimeOffset? NewSince(CardMetadata metadata) =>
        DateTimeOffset.TryParse(metadata.GetText("mode.since"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset since) ? since : null;
}
