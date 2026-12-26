using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Texts, links and pictures the user put there; a click copies one back.</summary>
public sealed class ClipboardShelfElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.ClipboardShelf;
    public override string DisplayName => "Clipboard Shelf";
    public override IReadOnlyList<string> OtherNames => ["clipboard", "clips", "snippets", "paste", "copy", "الحافظة", "رف", "نسخ"];
    public override string Description => "Paste or drop texts, links and pictures on it, and copy each back with one click. It never reads the clipboard by itself";
    public override string BadgeText => "SHELF";
    public override string BadgeColor => "#7C3AED";
    public override string IconKey => "IconElementClipboardShelf";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 14;
    public override Size DefaultSize => new(280, 240);
    public override string? ResourceDictionaryPath => "Elements/ClipboardShelf/ClipboardShelfElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ClipboardShelfElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new ClipboardShelfElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new ClipboardShelfElementViewModel(this, model, services);
}

/// <summary>What was dropped on the shelf.</summary>
public sealed record ShelfDrop(IReadOnlyList<string> Files, string? Text = null, bool IsSensitive = false);

/// <summary>The rows of the shelf. The clipboard is read only in <see cref="PasteAsync"/>, which only the user's Ctrl+V or menu calls.</summary>
public sealed class ClipboardShelfElementViewModel : CoreElementViewModel<ClipboardShelfElementCore>, IPasteTarget
{
    public const string SensitiveNotice = "This is marked as a password or secret, so it was not kept. A Secret card can hold it.";

    private string? _notice;
    private int _saving;

    public ClipboardShelfElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        PasteCommand = new AsyncRelayCommand(PasteHereAsync, () => !IsHeld, ex => Notifications.ReportCrash("Paste on the Shelf", ex));
        DropCommand = new AsyncRelayCommand<ShelfDrop>(DropAsync, d => d is not null && !IsHeld, ex => Notifications.ReportCrash("Drop on the Shelf", ex), allowReentrancy: true);
        ReorderCommand = new AsyncRelayCommand<DropRequest>(ReorderAsync, r => r is { Payload: ShelfRow from, Target: ShelfRow to } && from.Shelf == this && to.Shelf == this && !IsHeld,
            ex => Notifications.ReportCrash("Reorder the Shelf", ex));
    }

    public ICommand PasteCommand { get; }

    public ICommand DropCommand { get; }

    public ICommand ReorderCommand { get; }

    public ObservableCollection<ShelfRow> Rows { get; } = [];

    public bool IsEmpty => Rows.Count == 0 && !IsSaving;

    /// <summary>A picture is on its way into the vault.</summary>
    public bool IsSaving => _saving > 0;

    /// <summary>Why the last thing was not kept.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => _notice is not null;

    // Kept as copied; a brace in it says nothing about the card.
    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    protected override string ContentName => Counted(Rows.Count, "one entry", "entries");

    /// <summary>What somebody once copied is private: no model and no agent reads it.</summary>
    public override string? AiContextText => null;

    protected override void OnCoreReloaded()
    {
        IReadOnlyList<ShelfEntry> entries = ElementCore.Entries;
        Dictionary<string, ShelfRow> known = Rows.ToDictionary(r => r.Id);
        for (int i = 0; i < entries.Count; i++)
        {
            if (i < Rows.Count && Rows[i].Shows(entries[i]))
            {
                continue;
            }

            if (known.TryGetValue(entries[i].Id, out ShelfRow? row) && row.Shows(entries[i]))
            {
                Rows.Move(Rows.IndexOf(row), i);
            }
            else
            {
                Rows.Insert(i, new ShelfRow(this, entries[i]));
            }
        }

        while (Rows.Count > entries.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }

        Notify(nameof(IsEmpty));
    }

    protected override void StopWork()
    {
        base.StopWork();
        Notice = null;
    }

    // ---------------------------------------------------------------- putting something on it

    public async Task<bool> PasteAsync()
    {
        if (IsHeld || GetAppService<IClipboardPort>() is not { } clipboard || await clipboard.GetCardsAsync() is not null)
        {
            return false;
        }

        ClipboardPayload clip = await clipboard.InspectClipboardAsync();
        if (clip.IsSensitive)
        {
            Notice = SensitiveNotice;
            return true;
        }

        switch (clip.Kind)
        {
            case ClipboardPayloadKind.Text:
                await AddTextAsync(clip.Text);
                return true;
            case ClipboardPayloadKind.ImagePng when clip.ImagePngBytes is { Length: > 0 } png:
                await AddPicturesAsync([($"Picture {clip.ImageWidth} × {clip.ImageHeight}", () => Vault.SaveBytesAsync(BoardId, ".png", png))]);
                return true;
            case ClipboardPayloadKind.Files when clip.FilePaths?.Any(IsPicture) == true:
                await DropAsync(new ShelfDrop(clip.FilePaths));
                return true;
            default:
                return false;
        }
    }

    private async Task PasteHereAsync()
    {
        if (!await PasteAsync())
        {
            Notice = "The clipboard has no text, link or picture.";
        }
    }

    private async Task DropAsync(ShelfDrop? drop)
    {
        if (drop is null)
        {
            return;
        }

        if (drop.IsSensitive)
        {
            Notice = SensitiveNotice;
        }
        else if (drop.Files.Count > 0)
        {
            await AddPicturesAsync([.. drop.Files.Where(IsPicture).Select(path => (System.IO.Path.GetFileName(path), (Func<Task<string>>)(() => Vault.CopyFileToVaultAsync(BoardId, path))))]);
            if (Notice is null && !drop.Files.All(IsPicture))
            {
                Notice = "Only the pictures were kept: the shelf takes texts, links and pictures.";
            }
        }
        else
        {
            await AddTextAsync(drop.Text);
        }
    }

    /// <summary>By its name, so that nothing is asked of the disk while something is dragged.</summary>
    public static bool IsPicture(string path) => FileTypeClassifier.ClassifyFile(path).Type == CanvasItemType.Image;

    private async Task AddTextAsync(string? text)
    {
        Notice = ElementCore.AddText(text);
        if (Notice is null)
        {
            await ApplyAsync(_ => { });
        }
    }

    private async Task AddPicturesAsync(IReadOnlyList<(string Name, Func<Task<string>> Save)> pictures)
    {
        Notice = ElementCore.IsFull ? ClipboardShelfElementCore.FullNotice : null;
        if (Notice is not null)
        {
            return;
        }

        SetSaving(+1);
        try
        {
            foreach ((string name, Func<Task<string>> save) in pictures.Reverse()) // each goes on top, so the first ends up first
            {
                try
                {
                    string file = await Task.Run(save);
                    if (ElementCore.AddPicture(file, name) is { } full)
                    {
                        Notice = full;
                        break;
                    }
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    Notice = $"“{name}” could not be read.";
                }
            }
        }
        finally
        {
            SetSaving(-1);
        }

        await ApplyAsync(_ => { });
    }

    private void SetSaving(int change)
    {
        _saving += change;
        Notify(nameof(IsSaving), nameof(IsEmpty));
    }

    // ---------------------------------------------------------------- rows

    internal bool Copy(ShelfRow row)
    {
        if (GetAppService<IClipboardPort>() is not { } clipboard)
        {
            return false;
        }

        Notice = null;
        if (row.IsPicture)
        {
            clipboard.SetImageFromFile(PathOf(row));
        }
        else
        {
            clipboard.SetText(row.Text);
        }

        return true;
    }

    internal string PathOf(ShelfRow row) => Vault.ResolveAbsolutePath(row.File!);

    internal Task RemoveAsync(ShelfRow row) => IsHeld ? Task.CompletedTask : ApplyAsync(core => core.Remove(row.Id));

    /// <param name="by">-1 for up, 1 for down.</param>
    internal Task MoveAsync(ShelfRow row, int by)
    {
        int at = Rows.IndexOf(row);
        int target = at + by;
        return IsHeld || at < 0 || target < 0 || target >= Rows.Count ? Task.CompletedTask : ApplyAsync(core => core.Move(row.Id, by > 0 ? target + 1 : target));
    }

    private Task ReorderAsync(DropRequest? request) => request is { Payload: ShelfRow from, Target: ShelfRow to } && from != to
        ? ApplyAsync(core => core.Move(from.Id, Rows.IndexOf(to) + (request.Placement == DropPlacement.After ? 1 : 0)))
        : Task.CompletedTask;

    internal ICommand RowCommand(Func<Task> work, string name) => new AsyncRelayCommand(work, onError: ex => Notifications.ReportCrash(name, ex));

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("shelf.paste", "Paste on the Shelf", PasteCommand, ActionGroups.Element, 0,
            ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, iconKey: "IconPaste", toolTip: "Keep what is on the clipboard now", shortcut: "Ctrl+V");
    }
}
