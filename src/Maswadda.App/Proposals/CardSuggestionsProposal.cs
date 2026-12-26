using Maswadda.App.Actions;
using Maswadda.App.Conversion;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Proposals;

/// <summary>"Suggest the right cards…" (W8): the ticked cards are added beside the note and linked to it. The note stays.</summary>
public sealed class CardSuggestionsProposal(ICardSuggestionsPort port, ICanvasItemRepository cards, BoardViewModel board, IDateTimeProvider clock)
{
    public const string ActionId = "ai.suggestCards";
    private const string Phone = "Phone";
    private const string Email = "Email";
    private const string Items = "Items";
    private const string Options = "Options";
    private const string Criteria = "Compare by";
    private const string Rows = "Rows";

    // Between the cells of a row in the window's text box.
    private const char Cell = '|';

    public ProposalRequest For(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        string note = card.TextContent ?? string.Empty;
        return new ProposalRequest
        {
            Title = "Suggest the right cards",
            About = card.Title,
            Hint = "Tick and edit. The cards are added beside your note, linked to it. The note itself stays as it is.",
            AcceptLabel = "Add cards",
            ProposeAsync = async (progress, ct) => (await port.SuggestAsync(note, progress, ct)).To(found => (IReadOnlyList<ProposalItem>)[.. found.Select(ToItem)]),
            AcceptAsync = async items =>
            {
                if (items.FirstOrDefault(i => KindOf(i) == SuggestedCardKind.Reminder && Reminders.For(i.Date, i.Text, clock) is null) is { } undated)
                {
                    return $"The reminder \"{undated.Text}\" needs a date that is still to come. Pick one, or untick it.";
                }

                return await NewCards.AddLinkedAsync(board, cards, card.Id, $"Cards from “{card.Title}”", [.. items.Select(ToCard)], clock.UtcNow) ? null : NewCards.SourceGone;
            }
        };
    }

    private static SuggestedCardKind KindOf(ProposalItem item) => (SuggestedCardKind)item.Tag!;

    private ProposalItem ToItem(CardSuggestion card)
    {
        ProposalDate? date = card.Kind == SuggestedCardKind.Reminder ? Reminders.DateOf(card.When, clock) : null;
        ProposalField[] fields = card.Kind switch
        {
            SuggestedCardKind.Reminder => [new("Reminder", card.Title)],
            SuggestedCardKind.Contact => [new("Name", card.Title), new(Phone, card.Phone), new(Email, card.Email)],
            SuggestedCardKind.Checklist => [new("Title", card.Title), Lines(Items, card.Items)],
            SuggestedCardKind.Table => [new("Title", card.Title), Lines(Rows, card.Rows.Select(r => string.Join($" {Cell} ", r.Select(c => c.Replace(Cell, '/')))))],
            _ => [new("Title", card.Title), Lines(Options, card.Items), Lines(Criteria, card.Criteria)]
        };
        return new ProposalItem(fields, date) { Badge = card.Kind.ToString(), Tag = card.Kind, IsTicked = date is not { Day: null } };
    }

    private NewCard ToCard(ProposalItem item)
    {
        switch (KindOf(item))
        {
            case SuggestedCardKind.Reminder:
                return Reminders.For(item.Date, item.Text, clock)!;

            case SuggestedCardKind.Contact:
                return new NewCard(CanvasItemType.Contact, item.Text,
                    new ContactElementCore(new ContactElementData { Name = item.Text, Phone = item.FieldValue(Phone), Email = item.FieldValue(Email) }).Save());

            case SuggestedCardKind.Checklist:
                return new NewCard(CanvasItemType.TaskList, item.Text, string.Join('\n', LinesOf(item, Items).Select(i => $"[ ] {i}")));

            case SuggestedCardKind.Table:
                List<List<string>> rows = [.. LinesOf(item, Rows).Select(r => r.Split(Cell).Select(c => c.Trim()).ToList())];
                int columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
                rows.ForEach(r => r.AddRange(Enumerable.Repeat(string.Empty, columns - r.Count)));
                return new NewCard(CanvasItemType.Table, item.Text, new TableElementCore(new TableElementData { HasHeaderRow = true, Cells = rows }).Save());

            default:
                // A decision: the options down, what counts across, and room to write.
                List<string> criteria = LinesOf(item, Criteria);
                List<List<string>> options = [["Option", .. criteria], .. LinesOf(item, Options).Select(o => (List<string>)[o, .. criteria.Select(_ => string.Empty)])];
                return new NewCard(CanvasItemType.Table, item.Text, new TableElementCore(new TableElementData { HasHeaderRow = true, Cells = options }).Save());
        }
    }

    private static ProposalField Lines(string label, IEnumerable<string> lines) => new(label, string.Join('\n', lines), isMultiline: true);

    private static List<string> LinesOf(ProposalItem item, string label) =>
        [.. item.FieldValue(label).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
}

/// <summary>"Suggest the right cards…" at the end of "Convert to ▸" on Text cards, and in the palette.</summary>
public sealed class CardSuggestionsActions(Action<CanvasItemViewModel> open) : ICardActionProvider
{
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(context);
        if (!context.IsAiEnabled || element.ItemType != CanvasItemType.Text || string.IsNullOrWhiteSpace(element.TextContent))
        {
            return;
        }

        var suggest = new ActionDescriptor(CardSuggestionsProposal.ActionId, "Suggest the Right Cards… (Idrak)", new RelayCommand(() => open(element)))
        {
            Group = ActionGroups.Ai,
            Placement = ActionPlacement.CommandPalette,
            ToolTip = "Idrak reads the note and proposes reminder, contact, checklist, table or decision cards. You tick and edit them; the note stays."
        };
        actions.Add(suggest);
        if (actions.Find(ConversionActions.ConvertId) is { LazyChildren: { } targets } convert)
        {
            actions.Add(convert with { LazyChildren = () => [.. targets(), .. context.Board.AiActions.Apply([suggest])] });
        }
    }
}
