using System.Globalization;
using System.Text.RegularExpressions;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Proposals;

/// <summary>
/// "Meeting page…" (V9): the ticked lines become a summary, a decisions and a tasks card, linked to the recording: beside it,
/// or on a new pad with a copy of the recording.
/// </summary>
public sealed class MeetingPageProposal(IMeetingPagePort port, ICanvasItemRepository cards, MainViewModel main, IVaultStorageService vault, IDateTimeProvider clock)
{
    public const string ActionId = "ai.meetingPage";
    private const string Who = "Who";

    public ProposalRequest For(CanvasItemViewModel audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        string path = audio.ResolvedFilePath ?? string.Empty;
        var newPad = new ProposalOption("Put the page on a new pad", toolTip: "With a copy of the recording. Without this, the cards go beside the recording.");
        return new ProposalRequest
        {
            Title = "Meeting page",
            About = audio.Title,
            Hint = "Tick and edit. The lines become a summary, a decisions and a tasks card. A line with a time plays the recording from there.",
            AcceptLabel = "Make the page",
            Options = [newPad],
            ProposeAsync = async (progress, ct) => (await port.WriteAsync(path, progress, ct)).To(found => (IReadOnlyList<ProposalItem>)[.. found.Select(ToItem)]),
            AcceptAsync = items => AddAsync(audio.Id, items, newPad.IsOn)
        };
    }

    private ProposalItem ToItem(MeetingItem item)
    {
        bool isTask = item.Kind == MeetingItemKind.Task;
        return new ProposalItem(
            isTask ? [new ProposalField("Task", item.Text), new ProposalField(Who, item.Who)] : [new ProposalField("Text", item.Text)],
            isTask ? Reminders.DateOf(item.When, clock) : null)
        {
            Badge = item.Kind == MeetingItemKind.Point ? "Summary" : item.Kind.ToString(),
            Source = item.At is { } at ? MeetingTime.Write(at) : null,
            Tag = item
        };
    }

    private async Task<string?> AddAsync(Guid audioId, IReadOnlyList<ProposalItem> items, bool onNewPad)
    {
        await main.Board.CommitAllEditsAsync();
        if (await cards.GetByIdAsync(audioId) is not { } audio)
        {
            return NewCards.SourceGone;
        }

        if (!onNewPad)
        {
            return await NewCards.AddLinkedAsync(main.Board, cards, audioId, $"Meeting page of “{audio.Title}”", CardsFor(audio, items), clock.UtcNow) ? null : NewCards.SourceGone;
        }

        Board pad = await main.AddPadAsync($"Meeting: {audio.Title}");
        string? file = audio.StorageMode == StorageMode.VaultManaged && vault.FileExists(audio.FilePath!)
            ? await vault.CopyFileToVaultAsync(pad.Id, vault.ResolveAbsolutePath(audio.FilePath!))
            : null;
        CanvasItem copy = CanvasItemCopy.With(audio, id: Guid.NewGuid(), boardId: pad.Id, bounds: CanvasRect.Create(0, 0, audio.Bounds.Width, audio.Bounds.Height), filePath: file, updatedAt: clock.UtcNow);
        await main.ShowPadAsync(pad.Id); // first, so that undo belongs to the new pad
        return await NewCards.AddLinkedAsync(main.Board, copy, $"Meeting page of “{audio.Title}”", CardsFor(copy, items), clock.UtcNow, addSource: true) ? null : NewCards.SourceGone;
    }

    private static List<NewCard> CardsFor(CanvasItem audio, IReadOnlyList<ProposalItem> items)
    {
        string metadata = MeetingTime.Mark(audio.Id);
        return
        [
            .. new[] { (Kind: MeetingItemKind.Point, Title: "Summary"), (Kind: MeetingItemKind.Decision, Title: "Decisions"), (Kind: MeetingItemKind.Task, Title: "Tasks") }
                .Select(group => (group, Lines: items.Where(i => ((MeetingItem)i.Tag!).Kind == group.Kind).Select(Line).ToList()))
                .Where(g => g.Lines.Count > 0)
                .Select(g => new NewCard(
                    g.group.Kind == MeetingItemKind.Task ? CanvasItemType.TaskList : CanvasItemType.BulletList,
                    $"{g.group.Title}: {audio.Title}",
                    string.Join('\n', g.Lines),
                    metadata))
        ];
    }

    private static string Line(ProposalItem item)
    {
        string time = item.Source is null ? string.Empty : $" ({item.Source})";
        return (((MeetingItem)item.Tag!).Kind == MeetingItemKind.Task ? $"[ ] {ActionItemsProposal.Line(item)}{time}" : $"{item.Text}{time}").ReplaceLineEndings(" ");
    }
}

/// <summary>The moment of the recording at the end of a row, "(12:34)", and the recording a list card belongs to.</summary>
public static partial class MeetingTime
{
    private const string AudioCard = "meetingAudio";

    public static string Write(TimeSpan at) => at.ToString(at.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    /// <summary>The moment a row's text ends with, or null.</summary>
    public static TimeSpan? Read(string? row)
    {
        Match match = AtTheEnd().Match(row ?? string.Empty);
        return match.Success
            ? new TimeSpan(match.Groups["h"].Success ? int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture) : 0,
                int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture))
            : null;
    }

    public static string Mark(Guid audioCard) => CardMetadata.Empty.WithText(AudioCard, audioCard.ToString()).ToJson()!;

    /// <summary>The recording's card for a list card made by <see cref="MeetingPageProposal"/>, or null.</summary>
    public static Guid? AudioOf(string? metadata) => Guid.TryParse(CardMetadata.Parse(metadata).GetText(AudioCard), out Guid id) ? id : null;

    [GeneratedRegex(@"\((?:(?<h>\d{1,2}):)?(?<m>\d{1,2}):(?<s>[0-5]\d)\)\s*$")]
    private static partial Regex AtTheEnd();
}

/// <summary>"Meeting page…" on Audio cards; "Play from 12:34" on the rows it made.</summary>
public sealed class MeetingPageActions(Action<CanvasItemViewModel> open, Action<CanvasItemViewModel, TimeSpan> play) : ICardActionProvider, IListRowActionProvider
{
    public const string PlayId = "audio.playFrom";

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (element.ItemType != CanvasItemType.Audio)
        {
            return;
        }

        actions.Add(
            MeetingPageProposal.ActionId,
            "Meeting Page… (Idrak)",
            new RelayCommand(() => open(element)),
            ActionGroups.Ai,
            5,
            ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Summary, decisions and tasks of a recording. You tick and edit them before the cards are made.",
            requiresAi: true);
    }

    public IEnumerable<ActionDescriptor> GetRowActions(StructuredListElementViewModel list, ListRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(row);
        if (MeetingTime.Read(row.Text) is not { } at
            || MeetingTime.AudioOf(list.Model.Metadata) is not { } id
            || list.Host?.CreateActionContext().Board.Items.FirstOrDefault(i => i.Id == id) is not { } audio)
        {
            return [];
        }

        return
        [
            new ActionDescriptor(PlayId, $"Play from {MeetingTime.Write(at)}", new RelayCommand(() => play(audio, at)))
            {
                Group = ActionGroups.Element,
                IconKey = "IconPlay",
                ToolTip = $"Play the recording from {MeetingTime.Write(at)}"
            }
        ];
    }
}
