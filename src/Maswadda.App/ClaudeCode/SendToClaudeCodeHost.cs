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
            ActionGroups.Element,
            95,
            ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Start Claude Code in a project folder with the text of this card, or of all selected cards, typed in. You press Enter yourself.");
    }
}

/// <summary>Adds the action to the board and opens its dialog, with the project folders the app knows.</summary>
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
        var actions = new SendToClaudeCodeActions(cards =>
        {
            var viewModel = new SendToClaudeCodeViewModel(
                CardPrompt.Build(cards),
                KnownFolders(CheckerCardSources.FolderShortcutPaths(board.Items), checker.LinkedFolders.Select(f => f.Path), settings.Current.ClaudeCodeFolder),
                launcher, terminals, clipboard, notifications, settings, revealTerminal);

            // Not modal: the user may have to answer Claude Code's trust question in the terminal while it waits.
            new SendToClaudeCodeWindow(viewModel) { Owner = mainWindow }.Show();
        });
        board.CardActionProviders.Add(actions);
        mainWindow.Closed += (_, _) => board.CardActionProviders.Remove(actions);
    }

    /// <summary>The folders to offer, each once and only while it exists: the last one used, the pad's Folder cards, the Checker's.</summary>
    public static IReadOnlyList<string> KnownFolders(IEnumerable<string> folderCards, IEnumerable<string> checkerFolders, string? lastUsed) =>
        new[] { lastUsed }.Concat(folderCards).Concat(checkerFolders)
            .Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
            .Select(f => f!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
