using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.Elements;

/// <summary>
/// The file a Code card was made from (<see cref="CodeFileLink"/>): "Save to File" writes the text back. Nothing else writes to
/// it, a copy of the card has no file, and a guest's card has none either.
/// </summary>
public sealed partial class CodeElementViewModel
{
    private ICommand? _saveToFileCommand;
    private CodeFileLink? _saved;
    private bool _isDifferentFromFile;
    private int _compareRound;

    /// <summary>The card's file. The last save counts, also after an undo brought the card's earlier state back.</summary>
    public CodeFileLink? SourceFile => _saved ?? CodeFileLink.Of(Model);

    public ICommand SaveToFileCommand =>
        _saveToFileCommand ??= new AsyncRelayCommand(SaveToFileAsync, onError: ex => Notifications.ReportCrash("Save to File", ex));

    /// <summary>The text is not what the file held when it was opened or saved last.</summary>
    public bool IsDifferentFromFile { get => _isDifferentFromFile; private set => SetProperty(ref _isDifferentFromFile, value); }

    public string? SaveToFileToolTip => SourceFile is { } file ? $"Write this text to {file.Path}" : null;

    public async Task SaveToFileAsync()
    {
        if (SourceFile is not { } file)
        {
            return;
        }

        string name = Path.GetFileName(file.Path);
        string text = TextContent ?? string.Empty;
        TextFileSave save = await WriteAsync(file, text, replace: false);
        if (save.Result is TextFileSaveResult.Changed or TextFileSaveResult.Missing)
        {
            bool isGone = save.Result == TextFileSaveResult.Missing;
            bool replace = Tools?.Dialogs is { } dialogs && await dialogs.ConfirmAsync(
                isGone ? "File Not There" : "File Changed",
                isGone ? $"{name} is no longer in its folder. Write it there again?" : $"{name} was changed by another program since this card read it. Replace it with the text of this card?",
                isGone ? "Write File" : "Replace File",
                isGone ? "Cancel" : "Keep File");
            if (!replace)
            {
                return;
            }

            save = await WriteAsync(file, text, replace: true);
        }

        if (save is not { Result: TextFileSaveResult.Saved, Format: { } format })
        {
            Notifications.Publish("Not Saved", save.Message, ToastSeverity.Warning);
            return;
        }

        _saved = CodeFileLink.For(Id, file.Path, text, format);
        await StoreSavedAsync();
        CompareWithFileSoon();
        Notifications.Publish("Saved", $"{name} has the text of this card.", ToastSeverity.Success);
    }

    private async Task<TextFileSave> WriteAsync(CodeFileLink file, string text, bool replace)
    {
        IFolderDisk disk = GetAppService<IFolderDisk>() ?? FolderDisk.Instance;
        try
        {
            return await FolderDisk.RunAsync(() => disk.WriteText(file.Path, text, file.Format, replace)).WaitAsync(FolderDisk.Patience);
        }
        catch (TimeoutException)
        {
            return new TextFileSave(TextFileSaveResult.Failed, Message: $"The folder of {Path.GetFileName(file.Path)} does not answer, so it is not sure that the file was saved. Try again later.");
        }
    }

    /// <summary>Keeps the file's new state in the card. It is no change of the card, so there is nothing to undo.</summary>
    private async Task StoreSavedAsync()
    {
        if (_saved is { } saved && CodeFileLink.Of(Model) != saved)
        {
            Model.SetMetadata(saved.In(CardMetadata.Parse(Model.Metadata)).ToJson(), Model.UpdatedAt);
            ApplyMetadata(CardMetadata.Parse(Model.Metadata));
            if (GetAppService<ICanvasItemRepository>() is { } cards)
            {
                await cards.SaveAsync(Model);
            }
        }
    }

    private void ContributeFileActions(ActionList actions)
    {
        if (SourceFile is not null)
        {
            actions.Add("code.saveToFile", "Save to File", SaveToFileCommand, ActionGroups.Element, 8, ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, toolTip: SaveToFileToolTip);
        }
    }

    /// <summary>After a pause, off the window's thread: a long text is not compared on every letter.</summary>
    private async void CompareWithFileSoon()
    {
        int round = ++_compareRound;
        if (SourceFile is not { } file)
        {
            IsDifferentFromFile = false;
            return;
        }

        try
        {
            await Task.Delay(300);
            if (round != _compareRound)
            {
                return;
            }

            string? text = TextContent;
            bool isSame = await Task.Run(() => file.IsSameText(text));
            if (round == _compareRound)
            {
                IsDifferentFromFile = !isSame;
                OnPropertyChanged(nameof(SaveToFileToolTip));
                await StoreSavedAsync(); // an undo brings back what was known before the save
            }
        }
        catch (Exception ex)
        {
            Notifications.ReportCrash("Compare with File", ex);
        }
    }
}
