using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>A pad offered by the pad picker.</summary>
public sealed record PadPickerEntry(Guid Id, string Title, bool IsPinned, string? FolderName = null);

/// <summary>
/// The pad list picker used by Pad Portal cards (create and "Change Target Pad…", elements-qa D22): every other pad,
/// pinned first then by name, with a "New pad…" entry; replaces the old free-text prompt that fell back silently.
/// </summary>
public static class PadPicker
{
    public const string NewPadKey = "+new-pad";

    public static IReadOnlyList<DialogChoice> BuildChoices(IEnumerable<PadPickerEntry> pads, Guid? excludeBoardId)
    {
        ArgumentNullException.ThrowIfNull(pads);
        var choices = new List<DialogChoice> { new(NewPadKey, "＋ New pad…", "Create an empty pad and link to it") };
        choices.AddRange(pads
            .Where(p => p.Id != excludeBoardId)
            .OrderByDescending(p => p.IsPinned)
            .ThenBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new DialogChoice(
                p.Id.ToString("D"),
                p.Title,
                string.Join(" · ", new[] { p.IsPinned ? "Pinned" : null, p.FolderName }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } detail ? detail : null)));
        return choices;
    }

    /// <summary>The pad behind a picked entry (null for "New pad…", cancel, or an unknown key).</summary>
    public static ElementBoardChoice? Resolve(DialogChoice? picked, IEnumerable<PadPickerEntry> pads)
    {
        if (picked is null || picked.Key == NewPadKey || !Guid.TryParse(picked.Key, out Guid id))
        {
            return null;
        }

        return pads.FirstOrDefault(p => p.Id == id) is { } pad ? new ElementBoardChoice(pad.Id, pad.Title) : null;
    }
}
