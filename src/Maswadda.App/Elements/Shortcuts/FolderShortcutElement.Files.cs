using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Proposals;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>What the Folder card does with the files and folders it lists. It never deletes, renames, moves or runs one.</summary>
public sealed partial class FolderShortcutElementViewModel
{
    private bool _isOpeningFile;

    public Task OpenFolderAsync(FolderRow folder) => OpenInWindowsAsync(folder.Path, isFolder: true);

    public IReadOnlyList<ActionDescriptor> ActionsFor(FolderRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var actions = new ActionList();
        ICommand Do(Func<Task> work) => new AsyncRelayCommand(work, onError: ex => Notifications.ReportCrash(row.Name, ex));
        actions.Add("row.open", "Open", Do(() => Tree?.OpenAsync(row) ?? Task.CompletedTask), ActionGroups.Open, 0);
        if (!row.IsFolder && IsText(row.Name))
        {
            actions.Add("row.code", "Open in Code Card", Do(() => OpenInCodeCardAsync(row, isDoubleClick: false)), ActionGroups.Open, 1, iconKey: "IconCode");
        }

        if (row.IsFolder || !FileTypeClassifier.RunsWhenOpened(row.Name))
        {
            actions.Add("row.windows", "Open in Windows", Do(() => OpenInWindowsAsync(row.Path, row.IsFolder)), ActionGroups.Open, 2, iconKey: "IconExternal");
        }

        actions.Add("row.reveal", "Show in Explorer", Do(() => RevealAsync(row.Path)), ActionGroups.Open, 3, iconKey: "IconFolder");
        if (row.IsFolder)
        {
            actions.Add("row.terminal", "Open in Terminal", Do(() => OpenInTerminalAsync(row.Path)), ActionGroups.Open, 4);
        }

        actions.Add("row.copyPath", "Copy Path", new RelayCommand(() => GetAppService<IClipboardPort>()?.SetText(row.Path), onError: ex => Notifications.ReportCrash("Copy Path", ex)),
            ActionGroups.Edit, 0);
        actions.Add("row.add", "Add to This Pad", Do(() => AddToPadAsync(row)), ActionGroups.Edit, 1, toolTip: "Make a card of it");
        return actions.Build();
    }

    /// <summary>
    /// Text goes to a Code card, the rest to its program in Windows. A program or a script is never started: its text opens in a
    /// card too, and one without text is shown in Explorer.
    /// </summary>
    public Task OpenFileAsync(FolderRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return FileTypeClassifier.RunsWhenOpened(row.Name) || IsText(row.Name) ? OpenInCodeCardAsync(row, isDoubleClick: true) : OpenInWindowsAsync(row.Path, isFolder: false);
    }

    private static bool IsText(string name) =>
        FileTypeClassifier.ClassifyFile(name).Type is not (CanvasItemType.Image or CanvasItemType.Audio or CanvasItemType.Video or CanvasItemType.Pdf);

    private async Task OpenInCodeCardAsync(FolderRow row, bool isDoubleClick)
    {
        if (Host is not BoardViewModel board || Tree is not { } tree || _isOpeningFile)
        {
            return;
        }

        if (CardOf(board, row.Path) is { } open)
        {
            board.SelectByIds([open.Id]);
            board.CenterOnItem(open.Id);
            return;
        }

        _isOpeningFile = true;
        try
        {
            tree.Notice = null;
            long limit = ItemCaptureService.TextLimit(Tools?.Settings?.Current);
            Task<TextFileRead> reading = FolderDisk.RunAsync(() => Disk.ReadText(row.Path, limit, CancellationToken.None));
            if (await Task.WhenAny(reading, Task.Delay(300)) != reading)
            {
                tree.Notice = new FolderNotice($"Opening {row.Name}…");
            }

            TextFileRead file;
            try
            {
                file = await reading.WaitAsync(FolderDisk.Patience);
            }
            catch (TimeoutException)
            {
                file = new TextFileRead(TextFileProblem.Unreadable, string.Empty, null, $"{row.Name} can't be read: the folder does not answer.");
            }

            tree.Notice = null;
            if (file is { Problem: TextFileProblem.None, Format: { } format })
            {
                await AddCodeCardAsync(board, row, file.Text, format);
            }
            else if (FileTypeClassifier.RunsWhenOpened(row.Name))
            {
                await ShowProgramAsync(tree, row);
            }
            else if (isDoubleClick && file.Problem == TextFileProblem.Binary)
            {
                await OpenInWindowsAsync(row.Path, isFolder: false);
            }
            else
            {
                tree.Notice = new FolderNotice(file.Message, "Open in Windows", new AsyncRelayCommand(() => OpenInWindowsAsync(row.Path, isFolder: false), onError: ex => Notifications.ReportCrash("Open in Windows", ex)));
            }
        }
        finally
        {
            _isOpeningFile = false;
        }
    }

    /// <summary>The card on this pad that shows the file.</summary>
    private static CanvasItemViewModel? CardOf(BoardViewModel board, string path) =>
        board.Items.FirstOrDefault(i => string.Equals(CodeFileLink.Of(i.Model)?.Path, path, StringComparison.OrdinalIgnoreCase));

    private async Task AddCodeCardAsync(BoardViewModel board, FolderRow row, string text, TextFileFormat format)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CanvasItem card = NewCards.Create(board, Model, [new NewCard(CanvasItemType.Code, row.Name, text, CodeLanguage: CodeLanguageDetector.FromExtension(row.Name))], now)[0];
        card.SetMetadata(CodeFileLink.For(card.Id, row.Path, text, format).In(CardMetadata.Parse(card.Metadata)).ToJson(), now);
        if (await board.CommitGraphEditAsync(new CardGraphEdit($"Open “{row.Name}”", [card], [], [], []), syncView: true) is not null)
        {
            board.SelectByIds([card.Id]);
        }
    }

    private async Task ShowProgramAsync(FolderTreeViewModel tree, FolderRow row)
    {
        if (await RevealAsync(row.Path))
        {
            tree.Notice = new FolderNotice($"{row.Name} is a program, so it was not started. It is shown in Explorer.");
        }
    }

    private async Task AddToPadAsync(FolderRow row)
    {
        if (Host is BoardViewModel board)
        {
            System.Windows.Point place = board.FreeSpotBeside(this, row.IsFolder ? CanvasItemType.FolderShortcut : FileTypeClassifier.ClassifyFile(row.Path).Type);
            await board.ImportFilesAtAsync([row.Path], place.X, place.Y);
        }
    }

    private async Task OpenInWindowsAsync(string path, bool isFolder)
    {
        if (!isFolder && FileTypeClassifier.RunsWhenOpened(path))
        {
            await RevealAsync(path);
            return;
        }

        // With "\" at its end Windows can't take the name for the program "name.exe" beside the folder.
        string target = isFolder && !Path.EndsInDirectorySeparator(path) ? path + Path.DirectorySeparatorChar : path;
        await AskWindowsAsync(shell => shell.OpenInDefaultApp(target), $"{NameOf(path)} could not be opened.");
    }

    private Task<bool> RevealAsync(string path) => AskWindowsAsync(shell => shell.RevealInExplorer(path), $"{NameOf(path)} is no longer there.");

    /// <summary>Windows looks at the disk before it opens something, which can take long.</summary>
    private async Task<bool> AskWindowsAsync(Func<IShellLauncherPort, bool> ask, string failure)
    {
        if (GetAppService<IShellLauncherPort>() is not { } shell)
        {
            return false;
        }

        bool done;
        try
        {
            done = await FolderDisk.RunAsync(() => ask(shell)).WaitAsync(FolderDisk.Patience);
        }
        catch (TimeoutException)
        {
            done = false;
        }

        if (!done)
        {
            Notifications.Publish("Could Not Open", failure, ToastSeverity.Warning);
        }

        return done;
    }

    private async Task OpenInTerminalAsync(string path)
    {
        if (!await IsFolderAsync(path))
        {
            Notifications.Publish("Could Not Open", $"{NameOf(path)} is not there.", ToastSeverity.Warning);
        }
        else if (System.Windows.Application.Current?.MainWindow is { } window)
        {
            TerminalCommands.OpenFolder.Execute(path, window);
        }
    }
}
