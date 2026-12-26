using System.IO;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>Save-file prompt used by element commands (Save PNG, Export .vcf). Resolved from app services; WPF by default.</summary>
public interface IElementFilePicker
{
    /// <summary>Asks where to save; null when cancelled.</summary>
    string? PickSaveFile(string title, string filter, string suggestedFileName);

    /// <summary>Asks which file to read; null when cancelled.</summary>
    string? PickOpenFile(string title, string filter) => null;
}

/// <summary>The default <see cref="IElementFilePicker"/>: the Windows save dialog over the main window.</summary>
public sealed class WpfElementFilePicker : IElementFilePicker
{
    public static WpfElementFilePicker Instance { get; } = new();

    public string? PickSaveFile(string title, string filter, string suggestedFileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = suggestedFileName,
            AddExtension = true,
            OverwritePrompt = true
        };

        System.Windows.Window? owner = System.Windows.Application.Current?.MainWindow;
        bool? result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return result == true && !string.IsNullOrWhiteSpace(dialog.FileName) ? dialog.FileName : null;
    }

    public string? PickOpenFile(string title, string filter)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        System.Windows.Window? owner = System.Windows.Application.Current?.MainWindow;
        bool? result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return result == true && !string.IsNullOrWhiteSpace(dialog.FileName) ? dialog.FileName : null;
    }
}

/// <summary>
/// Base of elements whose data lives in a UI-free core (<see cref="IPersistedElementCore"/>, JSON in TextContent):
/// one "change the core → refresh the view → persist" cycle, reload on outside text changes (undo, AI, refresh)
/// but not on the element's own saves (so a focused editor keeps its caret), and the small services element commands
/// share (clipboard with a toast, save dialog, shell). Elements: DataViewer, TextDiff, ColorPalette,
/// Counter, QrCode, Contact.
/// </summary>
/// <typeparam name="TCore">The element's core type returned by its definition's <c>LoadCore</c>.</typeparam>
public abstract class CoreElementViewModel<TCore> : CanvasItemViewModel
    where TCore : class, IPersistedElementCore
{
    private bool _writing;

    protected CoreElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        PersistCommand = new AsyncRelayCommand(PersistAsync, onError: ex => Notifications.ReportCrash($"Save {Definition.DisplayName}", ex), allowReentrancy: true);
        DoneEditingCommand = new AsyncRelayCommand(CommitEditsAsync, onError: ex => Notifications.ReportCrash($"Save {Definition.DisplayName}", ex), allowReentrancy: true);
        StartEditingCommand = new RelayCommand(() => IsEditing = true, onError: ex => Notifications.ReportCrash($"Edit {Definition.DisplayName}", ex));
    }

    /// <summary>Saves the element without leaving edit mode (bound to editors' LostFocus when a card has several fields).</summary>
    public ICommand PersistCommand { get; }

    /// <summary>Leaves edit mode and saves ("Done").</summary>
    public ICommand DoneEditingCommand { get; }

    /// <summary>Enters edit mode ("Edit").</summary>
    public ICommand StartEditingCommand { get; }

    /// <summary>The element's core (definitions always load a tolerant default, so it is never null).</summary>
    protected TCore ElementCore =>
        PersistedCore as TCore ?? throw new InvalidOperationException($"{Definition.DisplayName} has no {typeof(TCore).Name}.");

    /// <summary>True while the element writes its own core into TextContent.</summary>
    protected bool IsWritingCore => _writing;

    /// <summary>Re-reads the whole element from <see cref="ElementCore"/>: rebuild rows, raise property changes.</summary>
    protected abstract void OnCoreReloaded();

    protected override void LoadElementData() => OnCoreReloaded();

    protected override void WriteElementData()
    {
        _writing = true;
        try
        {
            base.WriteElementData();
        }
        finally
        {
            _writing = false;
        }
    }

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        if (!_writing)
        {
            OnCoreReloaded();
        }
    }

    /// <summary>Changes the core, refreshes the view (unless <paramref name="reload"/> is false) and persists.</summary>
    protected async Task ApplyAsync(Action<TCore> change, bool reload = true)
    {
        ArgumentNullException.ThrowIfNull(change);
        change(ElementCore);
        if (reload)
        {
            OnCoreReloaded();
        }

        await PersistAsync();
    }

    /// <summary>Saves the core into TextContent and persists it, without leaving edit mode.</summary>
    protected async Task PersistAsync()
    {
        WriteElementData();
        if (Host is not null)
        {
            await Host.CommitElementEditAsync(this);
        }
    }

    /// <summary>A body/action command that changes the core and persists (re-entrant, so quick clicks all count).</summary>
    protected ICommand CoreCommand(Action<TCore> change, string operation, Func<bool>? canExecute = null) =>
        new AsyncRelayCommand(() => ApplyAsync(change), canExecute, ex => Notifications.ReportCrash(operation, ex), allowReentrancy: true);

    /// <summary>A parameterized <see cref="CoreCommand"/> (ignored when the parameter is missing or of another type).</summary>
    protected ICommand CoreCommand<TParameter>(Action<TCore, TParameter> change, string operation)
        where TParameter : class =>
        new AsyncRelayCommand<TParameter>(
            p => p is null ? Task.CompletedTask : ApplyAsync(core => change(core, p)),
            onError: ex => Notifications.ReportCrash(operation, ex),
            allowReentrancy: true);

    /// <summary>Re-queries CanExecute of the given commands (the app's RelayCommand / AsyncRelayCommand).</summary>
    protected static void RaiseCanExecute(params ICommand?[] commands)
    {
        foreach (ICommand? command in commands)
        {
            switch (command)
            {
                case RelayCommand relay:
                    relay.NotifyCanExecuteChanged();
                    break;
                case AsyncRelayCommand async:
                    async.NotifyCanExecuteChanged();
                    break;
            }
        }
    }

    /// <summary>Raises <see cref="System.ComponentModel.INotifyPropertyChanged.PropertyChanged"/> for each name.</summary>
    protected void Notify(params string[] propertyNames)
    {
        foreach (string name in propertyNames)
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>Copies <paramref name="text"/> and confirms with a toast; false when there is nothing to copy or no clipboard.</summary>
    protected bool CopyText(string? text, string what)
    {
        if (string.IsNullOrEmpty(text) || GetAppService<IClipboardPort>() is not { } clipboard)
        {
            return false;
        }

        clipboard.SetText(text);
        Notifications.Publish("Copied", $"{what} copied to the clipboard.", ToastSeverity.Success, NotificationCategory.Feature);
        return true;
    }

    /// <summary>Copies a PNG image (written to a temporary file the clipboard reads at once).</summary>
    protected bool CopyPng(byte[]? png, string what)
    {
        if (png is not { Length: > 0 } || GetAppService<IClipboardPort>() is not { } clipboard)
        {
            return false;
        }

        string folder = Path.Combine(Path.GetTempPath(), "Maswadda", "clipboard");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"{Definition.Type.ToString().ToLowerInvariant()}-{Id:N}.png");
        File.WriteAllBytes(path, png);
        clipboard.SetImageFromFile(path);
        Notifications.Publish("Copied", $"{what} copied to the clipboard.", ToastSeverity.Success, NotificationCategory.Feature);
        return true;
    }

    /// <summary>Asks where to save and writes the bytes; false when cancelled or failed (a toast explains failures).</summary>
    protected async Task<bool> SaveFileAsync(byte[] content, string title, string filter, string suggestedFileName, string what)
    {
        ArgumentNullException.ThrowIfNull(content);
        IElementFilePicker picker = GetAppService<IElementFilePicker>() ?? WpfElementFilePicker.Instance;
        string? path = picker.PickSaveFile(title, filter, suggestedFileName);
        if (path is null)
        {
            return false;
        }

        try
        {
            await File.WriteAllBytesAsync(path, content);
            Notifications.Publish("Saved", $"{what} saved to {Path.GetFileName(path)}.", ToastSeverity.Success, NotificationCategory.Feature);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.LogWarning(ex, "Saving {What} to {Path} failed.", what, path);
            Notifications.Publish("Save failed", $"Could not save {what}: {ex.Message}", ToastSeverity.Warning, NotificationCategory.Feature);
            return false;
        }
    }

    /// <summary>Opens a link with the shell (callers pass only vetted http/https, mailto: or tel: URIs).</summary>
    protected bool OpenUri(Uri? uri)
    {
        if (uri is null || GetAppService<IShellLauncherPort>() is not { } shell)
        {
            return false;
        }

        _ = shell.OpenInDefaultAppAsync(uri.AbsoluteUri);
        return true;
    }
}
