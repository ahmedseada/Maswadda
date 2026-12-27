using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Proposals;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.CodeHelp;

/// <summary>"What Changed…" (C9): the folder's uncommitted changes as a linked card with a commit message to copy. The folder is only read.</summary>
public sealed class WhatChanged(
    ICodeHelpPort port, FolderChangesReader reader, ICanvasItemRepository cards, BoardViewModel board, IDateTimeProvider clock, IClipboardPort clipboard, INotificationCenter notifications)
{
    public const string ActionId = "ai.whatChanged";
    private const string Name = "What Changed";
    private const string Mark = "commitMessage";

    public CodeHelpRequest For(FolderShortcutElementViewModel folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Guid id = folder.Id;
        string title = folder.Title;
        string path = folder.TargetPath ?? string.Empty;
        return new CodeHelpRequest
        {
            Title = "What changed?",
            About = title,
            Warning = "The model can be wrong: check the changes before you commit. Nothing in the folder was touched. You can edit the text.",
            AcceptLabel = "Add as card",
            CopyLabel = "Copy commit message",
            Copy = Copy,
            AskAsync = async (preview, ct) =>
            {
                AiResult<FolderChanges> changes = await reader.ReadAsync(path, preview, ct);
                return changes.IsSuccess
                    ? (await port.SummarizeChangesAsync(changes.Value!, preview, ct)).To(s => new CodeHelpAnswer(ChangeCardText.Write(s), s.Model, s.Notice))
                    : AiResult<CodeHelpAnswer>.Fail(changes.Message!);
            },
            AcceptAsync = async text => await NewCards.AddLinkedAsync(
                board, cards, id, $"What changed in “{title}”",
                [new NewCard(CanvasItemType.Text, $"What changed: {title}", text, CardMetadata.Empty.WithText(Mark, "yes").ToJson())], clock.UtcNow) ? null : NewCards.SourceGone
        };
    }

    /// <summary>Whether <paramref name="card"/> was made here and still ends with a commit message.</summary>
    public static bool HasMessage(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.ItemType == CanvasItemType.Text
            && CardMetadata.Parse(card.Model.Metadata).GetText(Mark) is not null
            && ChangeCardText.CommitMessageOf(card.TextContent) is not null;
    }

    public void CopyMessageOf(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        Copy(card.TextContent ?? string.Empty);
    }

    private void Copy(string text)
    {
        if (ChangeCardText.CommitMessageOf(text) is not { } message)
        {
            notifications.Publish(Name, "The text has no commit message any more. It is what follows the line “Commit message:”.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        clipboard.SetText(message);
        notifications.Publish(Name, "The commit message was copied.", ToastSeverity.Success, NotificationCategory.Feature);
    }
}

/// <summary>"What Changed…" and "Write Docs…" on Folder cards, and "Copy Commit Message" on the cards it made.</summary>
public sealed class WhatChangedActions(Action<FolderShortcutElementViewModel> open, Action<CanvasItemViewModel> copy, Action<FolderShortcutElementViewModel> writeDocs) : ICardActionProvider
{
    public const string CopyId = "code.copyCommitMessage";

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (element is FolderShortcutElementViewModel folder)
        {
            actions.Add(WhatChanged.ActionId, "What Changed…", new RelayCommand(() => open(folder)), ActionGroups.Ai, 30, ActionPlacement.Popover | ActionPlacement.CommandPalette,
                toolTip: "Tell what changed in this folder since the last commit, with a commit message to copy. The folder is only read (Idrak)", requiresAi: true);
            actions.Add(WriteDocs.FolderActionId, "Write Docs…", new RelayCommand(() => writeDocs(folder)), ActionGroups.Ai, 31, ActionPlacement.Popover | ActionPlacement.CommandPalette,
                toolTip: "A README, or a page about the classes and methods of this project, as a linked Markdown card. The folder is only read (Idrak)", requiresAi: true);
        }
        else if (WhatChanged.HasMessage(element))
        {
            actions.Add(CopyId, "Copy Commit Message", new RelayCommand(() => copy(element)), ActionGroups.Element, 1, ActionPlacement.Popover | ActionPlacement.CommandPalette,
                toolTip: "Copy the text after “Commit message:”");
        }
    }
}
