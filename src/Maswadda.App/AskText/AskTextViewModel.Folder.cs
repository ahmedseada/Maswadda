using System.IO;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.AskText;

/// <content>Folder cards: "Ask This Folder…".</content>
public sealed partial class AskTextViewModel
{
    public const string AskFolderAction = "folder.ask";

    private void AddFolderActions(FolderShortcutElementViewModel folder, ActionList actions) =>
        Add(actions, AskFolderAction, "Ask This Folder…", 10, new RelayCommand(() => OpenFor(folder)), "Ask a question; the answer names files and lines");

    private async Task<AiResult<AskedText>> LoadFolderAsync(FolderShortcutElementViewModel folder, IProgress<string> progress, CancellationToken ct)
    {
        string root = folder.TargetPath ?? string.Empty;
        AiResult<FolderFiles> read = await _folders.ReadAsync(root, progress, ct);
        return read.Value is { } files
            ? AiResult<AskedText>.Ok(new AskedText(files.Files, files.Notice, source => OpenFile(Path.Combine(root, files.Files[source.Part].Label), source.Line)))
            : AiResult<AskedText>.Fail(read.Message ?? "The folder could not be read.");
    }

    private void OpenFile(string path, int? line)
    {
        if (!ValidationEditorLauncher.IsVsCodeAvailable && FileTypeClassifier.RunsWhenOpened(path))
        {
            _ = _shell.RevealInExplorerAsync(path);
            return;
        }

        _ = ValidationEditorLauncher.OpenAsync(path, line, preferVsCode: true, _shell, _notifications);
    }
}
