using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;

namespace Maswadda.App.Elements;

/// <summary>"When…" in the menu of every card and of every task: a hook on the card itself, without an Event and a Hook card.</summary>
public sealed class CardHooksHost : ICardActionProvider, IListRowActionProvider
{
    private const string Hint = "Choose what happens and what it does then: this card, others, the time, files, Git, agents";

    /// <summary>Shows the editor; tests replace it.</summary>
    public Action<CardHookViewModel> Show { get; set; } = _ => { };

    public void Attach(Window mainWindow, BoardViewModel board)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        ArgumentNullException.ThrowIfNull(board);
        Show = hook => new CardHookWindow(hook) { Owner = mainWindow }.Show();
        board.CardActionProviders.Add(this);
        board.ListRowActionProviders.Add(this); // without an icon: the button of a row belongs to other actions
    }

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (Entry(element, null, "card.when") is { } entry)
        {
            actions.Add(entry with { Group = "When", Placement = entry.HasChildren ? ActionPlacement.ContextMenu : ActionPlacement.MenuAndPalette });
            if (entry.HasChildren)
            {
                actions.Add(New(element, null, "card.when.new", "When…") with { Group = "When", Placement = ActionPlacement.CommandPalette }); // the palette opens no submenu
            }
        }
    }

    public IEnumerable<ActionDescriptor> GetRowActions(StructuredListElementViewModel list, ListRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(row);
        return row.Text.Trim() is { Length: > 0 } text && Entry(list, text, "row.when") is { } entry ? [entry] : [];
    }

    /// <summary>All hooks of the card, for its sign.</summary>
    public IReadOnlyList<ActionDescriptor> MenuOf(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.CanHaveHooks ? Entries(card, card.Hooks, null) : [];
    }

    private ActionDescriptor? Entry(CanvasItemViewModel card, string? row, string id)
    {
        if (!card.CanHaveHooks || CardHookViewModel.New(card, row) is null)
        {
            return null;
        }

        List<CardHook> hooks = [.. card.Hooks.Where(h => h.Row == row)];
        return hooks.Count == 0
            ? New(card, row, id, "When…")
            : new ActionDescriptor(id, "When") { ToolTip = Hint, LazyChildren = () => Entries(card, hooks, row) };
    }

    private IReadOnlyList<ActionDescriptor> Entries(CanvasItemViewModel card, IReadOnlyList<CardHook> hooks, string? row)
    {
        bool isOne = hooks.Count == 1;
        List<ActionDescriptor> entries = [.. isOne ? Of(hooks[0]) : hooks.Select(h => new ActionDescriptor($"when.{h.Id:N}", Short(card, h)) { Children = Of(h) })];
        if (card.Hooks.Count < CardHook.MaxOnCard)
        {
            entries.Add(New(card, row, "when.another", "Another…") with { Group = "New" });
        }

        return entries;

        IReadOnlyList<ActionDescriptor> Of(CardHook hook)
        {
            bool isOn = card.StateOf(hook)?.IsOn == true;
            return
            [
                Do(card, $"when.{hook.Id:N}.on", isOne ? Short(card, hook) : "On", () => card.SwitchHookAsync(hook, !isOn)) with { IsChecked = isOn, IsEnabled = isOn || hook.Missing is null, ToolTip = isOn ? "On. Click to switch it off" : "Off. Click to switch it on" },
                Do(card, $"when.{hook.Id:N}.closed", "Works While the Pad Is Closed", () => card.SaveHookAsync((hook with { Do = hook.Do with { WorksWhileClosed = !hook.Do.WorksWhileClosed } }).Ready()))
                    with { IsChecked = hook.Do.WorksWhileClosed, ToolTip = "On: it works as long as Maswadda runs. Off: only while the pad is open in a tab." },
                Do(card, $"when.{hook.Id:N}.edit", "Edit…", () => Open(card, hook)),
                Do(card, $"when.{hook.Id:N}.remove", "Remove", () => card.RemoveHookAsync(hook))
            ];
        }
    }

    private static string Short(CanvasItemViewModel card, CardHook hook) => hook.Row is { } row ? $"{card.SentenceOf(hook)} (“{(row.Length > 30 ? row[..29] + "…" : row)}”)" : card.SentenceOf(hook);

    private ActionDescriptor New(CanvasItemViewModel card, string? row, string id, string label) =>
        Do(card, id, label, () => Open(card, CardHookViewModel.New(card, row)!)) with { ToolTip = Hint, IsEnabled = card.Hooks.Count < CardHook.MaxOnCard };

    private Task Open(CanvasItemViewModel card, CardHook hook)
    {
        Show(new CardHookViewModel(card, hook));
        return Task.CompletedTask;
    }

    private static ActionDescriptor Do(CanvasItemViewModel card, string id, string label, Func<Task> run) =>
        new(id, label, new AsyncRelayCommand(run, onError: card.ReportHookProblem));
}
