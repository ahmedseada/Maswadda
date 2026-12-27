using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Checker;
using Maswadda.App.Elements;
using Maswadda.App.ProjectFolders;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.ClaudeCode;

/// <summary>
/// "Send to Agent…" on cards with text (context menu and command palette). On a card of a selection it takes the
/// whole selection. It only opens the dialog.
/// </summary>
public sealed class SendToClaudeCodeActions(Action<IReadOnlyList<CanvasItemViewModel>> open) : ICardActionProvider
{
    public const string ActionId = "claudeCode.send";

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(context);
        IReadOnlyList<CanvasItemViewModel> cards = element.IsSelected ? context.Board.GetSelectedItems() : [element];
        if (!CardPrompt.HasText(cards))
        {
            return;
        }

        actions.Add(
            ActionId,
            "Send to Agent…",
            new RelayCommand(() => open(cards)),
            ActionGroups.Code,
            95,
            ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Start an AI agent (Claude Code, agy, codex…) in a project folder with the text of this card, or of all selected cards, typed in. You press Enter yourself.");
    }
}

/// <summary>"Send this task to Agent…" on a row of a task list: its menu and its icon. It only opens the dialog.</summary>
public sealed class SendTaskToClaudeCodeActions(Action<CardPrompt, TaskListElementViewModel, ListRowViewModel> open) : IListRowActionProvider
{
    public const string ActionId = "claudeCode.sendTask";

    public IEnumerable<ActionDescriptor> GetRowActions(StructuredListElementViewModel list, ListRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(row);
        if (list is not TaskListElementViewModel tasks || string.IsNullOrWhiteSpace(row.Text))
        {
            return [];
        }

        return
        [
            new ActionDescriptor(ActionId, "Send this task to Agent…", new RelayCommand(() =>
            {
                if (CardPrompt.BuildForTask(list, row) is { } prompt)
                {
                    open(prompt, tasks, row);
                }
            }))
            {
                Group = ActionGroups.Code,
                IconKey = "IconCodeAssistant",
                ToolTip = "Send this task to an AI agent (Claude Code, agy, codex…), with its sub-tasks. You check the prompt first and press Enter yourself."
            }
        ];
    }
}

/// <summary>Adds the actions to the board and opens its dialog, with the project folders the app knows.</summary>
public sealed class SendToClaudeCodeHost(
    ClaudeCodeReviewLauncher launcher,
    TerminalSessionService terminals,
    IClipboardPort clipboard,
    INotificationCenter notifications,
    ISettingsService settings,
    CheckerViewModel checker,
    ProjectFileFinder fileFinder,
    ITokenCounterPort tokens,
    RelatedCardFinder cardFinder,
    TerminalAgentEnds ends)
{
    public void Attach(Window mainWindow, BoardViewModel board, Action<TerminalSession> revealTerminal)
    {
        void Open(CardPrompt prompt, IReadOnlyList<CanvasItemViewModel> cards, ListRowViewModel? task = null)
        {
            Guid? pad = board.ActiveBoard?.Id;
            var viewModel = new SendToClaudeCodeViewModel(
                prompt,
                KnownFolders(board, cards, settings.Current.ClaudeCodeFolder, checker.LinkedFolders.Where(f => f.IsRemovable).Select(f => f.Path)),
                launcher, terminals, clipboard, notifications, settings, revealTerminal, fileFinder, tokens, cardFinder, CardPrompt.IdsOf(cards),
                CliAgent.For(board.AgentCommand, settings.Current.DefaultAgentCommand),
                (session, agent, text) =>
                {
                    if (pad is { } of)
                    {
                        ends.Follow(session, of, agent, WorkIn(text, cards, task));
                    }
                });

            // Not modal: the user may have to answer the agent's trust question in the terminal while it waits.
            new SendToClaudeCodeWindow(viewModel) { Owner = mainWindow }.Show();
        }

        var cardActions = new SendToClaudeCodeActions(cards => Open(CardPrompt.Build(cards), cards));
        var taskActions = new SendTaskToClaudeCodeActions((prompt, list, row) => Open(prompt, [list], row));
        board.CardActionProviders.Add(cardActions);
        board.ListRowActionProviders.Add(taskActions);
        mainWindow.Closed += (_, _) =>
        {
            board.CardActionProviders.Remove(cardActions);
            board.ListRowActionProviders.Remove(taskActions);
        };
    }

    /// <summary>What the prompt is about: the cards, and of a task list the open tasks that still stand in the prompt as they are in the list.</summary>
    /// <param name="task">Only this task was sent, with those under it.</param>
    public static IReadOnlyList<AgentWork> WorkIn(string prompt, IReadOnlyList<CanvasItemViewModel> cards, ListRowViewModel? task = null)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(cards);
        HashSet<string> lines = [.. prompt.Split('\n').Select(l => l.Trim())];
        return [.. cards.DistinctBy(c => c.Id).Select(c => c is TaskListElementViewModel list
            ? list.WorkFor(task, line => ClaudeReviewPrompt.ToPasteText(line).Split('\n').All(l => lines.Contains(l.Trim())))
            : AgentWork.On(c.Id))];
    }

    /// <summary>The folders to offer, the default first: the cards' own and the pad's, the last one used, then the pad's other Folder cards and those added in the Checker.</summary>
    public static IReadOnlyList<string> KnownFolders(BoardViewModel board, IReadOnlyList<CanvasItemViewModel> cards, string? lastUsed, IEnumerable<string> checkerFolders) =>
        ProjectFolderOrder.For(board, cards, [lastUsed, .. CheckerCardSources.FolderShortcutPaths(board.Items), .. checkerFolders]);
}
