using System.IO;
using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Checker;
using Maswadda.App.Elements;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.ClaudeCode;

/// <summary>
/// "Send to Claude Code…" on cards with text (context menu and command palette). On a card of a selection it takes the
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
            "Send to Claude Code…",
            new RelayCommand(() => open(cards)),
            ActionGroups.Code,
            95,
            ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Start Claude Code in a project folder with the text of this card, or of all selected cards, typed in. You press Enter yourself.");
    }
}

/// <summary>"Send this task to Claude Code…" on a row of a task list: its menu and its icon. It only opens the dialog.</summary>
public sealed class SendTaskToClaudeCodeActions(Action<CardPrompt> open) : IListRowActionProvider
{
    public const string ActionId = "claudeCode.sendTask";

    public IEnumerable<ActionDescriptor> GetRowActions(StructuredListElementViewModel list, ListRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(row);
        if (list is not TaskListElementViewModel || string.IsNullOrWhiteSpace(row.Text))
        {
            return [];
        }

        return
        [
            new ActionDescriptor(ActionId, "Send this task to Claude Code…", new RelayCommand(() =>
            {
                if (CardPrompt.BuildForTask(list, row) is { } prompt)
                {
                    open(prompt);
                }
            }))
            {
                Group = ActionGroups.Code,
                IconKey = "IconCodeAssistant",
                ToolTip = "Send this task to Claude Code, with its sub-tasks. You check the prompt first and press Enter yourself."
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
    CheckerViewModel checker)
{
    public void Attach(Window mainWindow, BoardViewModel board, Action<TerminalSession> revealTerminal)
    {
        void Open(CardPrompt prompt)
        {
            var viewModel = new SendToClaudeCodeViewModel(
                prompt,
                KnownFolders(CheckerCardSources.FolderShortcutPaths(board.Items), checker.LinkedFolders.Select(f => f.Path), settings.Current.ClaudeCodeFolder),
                launcher, terminals, clipboard, notifications, settings, revealTerminal);

            // Not modal: the user may have to answer Claude Code's trust question in the terminal while it waits.
            new SendToClaudeCodeWindow(viewModel) { Owner = mainWindow }.Show();
        }

        var cardActions = new SendToClaudeCodeActions(cards => Open(CardPrompt.Build(cards)));
        var taskActions = new SendTaskToClaudeCodeActions(Open);
        board.CardActionProviders.Add(cardActions);
        board.ListRowActionProviders.Add(taskActions);
        mainWindow.Closed += (_, _) =>
        {
            board.CardActionProviders.Remove(cardActions);
            board.ListRowActionProviders.Remove(taskActions);
        };
    }

    /// <summary>The folders to offer, each once and only while it exists: the last one used, the pad's Folder cards, the Checker's.</summary>
    public static IReadOnlyList<string> KnownFolders(IEnumerable<string> folderCards, IEnumerable<string> checkerFolders, string? lastUsed) =>
        new[] { lastUsed }.Concat(folderCards).Concat(checkerFolders)
            .Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
            .Select(f => f!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
