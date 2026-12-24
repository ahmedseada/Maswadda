using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Proposals;

/// <summary>"Find action items…" (W9): the ticked items become one linked Task List card, and a Reminder card for each date.</summary>
public sealed class ActionItemsProposal(IActionItemsPort port, ICanvasItemRepository cards, BoardViewModel board, IDateTimeProvider clock)
{
    public const string ActionId = "ai.actionItems";
    private const string Who = "Who";

    public ProposalRequest For(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        string note = card.TextContent ?? string.Empty;
        var reminders = new ProposalOption("Also add a Reminder card for each date", isOn: true, "At 9:00 when the note names no time. A date in the past gets none.");
        return new ProposalRequest
        {
            Title = "Find action items",
            About = card.Title,
            Hint = "Tick and edit. A date stays empty when the note is not clear about it. The ticked items become a task list linked to the card.",
            AcceptLabel = "Add tasks",
            Options = [reminders],
            ProposeAsync = async (progress, ct) => (await port.FindAsync(note, progress, ct)).To(found => (IReadOnlyList<ProposalItem>)[.. found.Select(ToItem)]),
            AcceptAsync = async items =>
            {
                var made = new List<NewCard> { new(CanvasItemType.TaskList, $"Tasks: {card.Title}", string.Join('\n', items.Select(i => $"[ ] {Line(i)}"))) };
                if (reminders.IsOn)
                {
                    made.AddRange(items.Select(i => Reminders.For(i.Date, WithWho(i), clock)).OfType<NewCard>());
                }

                return await NewCards.AddLinkedAsync(board, cards, card.Id, $"Action items of “{card.Title}”", made, clock.UtcNow) ? null : NewCards.SourceGone;
            }
        };
    }

    private ProposalItem ToItem(ActionItem item) => new(
        [new ProposalField("What", item.What), new ProposalField(Who, item.Who)],
        Reminders.DateOf(item.When, clock));

    internal static string Line(ProposalItem item)
    {
        string details = string.Join(", ", new[] { item.FieldValue(Who), item.Date?.Display }.Where(d => !string.IsNullOrEmpty(d)));
        return Flat(details.Length == 0 ? item.Text : $"{item.Text} ({details})");
    }

    private static string WithWho(ProposalItem item) => Flat(item.FieldValue(Who) is { Length: > 0 } who ? $"{item.Text} ({who})" : item.Text);

    private static string Flat(string text) => text.ReplaceLineEndings(" ");
}

/// <summary>Reminder cards from a proposal's date.</summary>
internal static class Reminders
{
    /// <summary>The note's date words as a date to correct; empty when they are not clear.</summary>
    public static ProposalDate DateOf(string? words, IDateTimeProvider clock)
    {
        ReadDate? date = DateWords.Read(words, clock.UtcNow.ToLocalTime().DateTime);
        return new ProposalDate(date?.Value, date?.HasTime ?? false, words);
    }

    /// <summary>A Reminder card, or null without a date that is still to come.</summary>
    public static NewCard? For(ProposalDate? date, string text, IDateTimeProvider clock)
    {
        if (date?.Day is not { } day)
        {
            return null;
        }

        ReminderElementCore reminder = ReminderElementCore.CreateNew(text, clock);
        reminder.RescheduleLocal(day + (date.Time ?? TimeSpan.FromHours(ReminderElementCore.MorningHour)));
        return reminder.IsDue ? null : new NewCard(CanvasItemType.Reminder, text, reminder.Save());
    }
}

/// <summary>"Find action items…" on Text cards, with the card's other Idrak actions.</summary>
public sealed class ActionItemsActions(Action<CanvasItemViewModel> open) : ICardActionProvider
{
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (element.ItemType != CanvasItemType.Text || string.IsNullOrWhiteSpace(element.TextContent))
        {
            return;
        }

        actions.Add(
            ActionItemsProposal.ActionId,
            "Find Action Items… (Idrak)",
            new RelayCommand(() => open(element)),
            ActionGroups.Ai,
            45,
            ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Who does what by when, from this note. You tick and edit the list before anything is added.",
            requiresAi: true);
    }
}
