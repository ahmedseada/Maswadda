using System.IO;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;

namespace Maswadda.App.AskText;

/// <content>Folder cards: "Ask This Folder…".</content>
public sealed partial class AskTextViewModel
{
    public const string AskFolderAction = "folder.ask";

    // Windows would run these instead of showing them.
    private static readonly HashSet<string> RunByWindows = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".com", ".hta", ".js", ".jse", ".msc", ".ps1", ".py", ".pyw", ".reg", ".url", ".vbe", ".vbs", ".wsf", ".wsh"
    };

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
        if (!ValidationEditorLauncher.IsVsCodeAvailable && RunByWindows.Contains(Path.GetExtension(path)))
        {
            _shell.RevealInExplorer(path);
            return;
        }

        ValidationEditorLauncher.Open(path, line, preferVsCode: true, _shell, _notifications);
    }
}
