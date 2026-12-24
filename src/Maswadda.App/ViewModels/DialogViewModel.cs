using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.ViewModels;

/// <summary>Visual severity accent for custom themed modal dialogs.</summary>
public enum DialogTone
{
    Info = 0,
    Warning = 1,
    Danger = 2
}

/// <summary>One entry of a list picker (<see cref="IDialogService.PickAsync"/>).</summary>
/// <param name="Key">Stable value returned to the caller (an id, or an action key such as "+new").</param>
/// <param name="Label">What the list shows.</param>
/// <param name="Detail">A muted second line (folder, item count…), also matched by the filter.</param>
public sealed record DialogChoice(string Key, string Label, string? Detail = null)
{
    /// <summary>Action entries ("New pad…") stay visible whatever the filter.</summary>
    public bool IsAction => Key.StartsWith('+');
}

/// <summary>The list picker's filter: case-insensitive "contains" on label and detail; action entries always stay.</summary>
public static class DialogChoiceFilter
{
    public static IReadOnlyList<DialogChoice> Apply(IReadOnlyList<DialogChoice> choices, string? query)
    {
        ArgumentNullException.ThrowIfNull(choices);
        string q = query?.Trim() ?? string.Empty;
        if (q.Length == 0)
        {
            return choices;
        }

        return choices.Where(c => c.IsAction ||
            c.Label.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
            (c.Detail?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)).ToList();
    }
}

/// <summary>Custom themed modal dialog service replacing OS <c>MessageBox</c> calls.</summary>
public interface IDialogService
{
    /// <summary>A list picker with a filter box; the chosen entry, or null when cancelled.</summary>
    Task<DialogChoice?> PickAsync(
        string title,
        string message,
        IReadOnlyList<DialogChoice> choices,
        string confirmLabel = "Choose",
        string? selectedKey = null,
        string filterPlaceholder = "Type to filter");

    Task<bool> ConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        DialogTone tone = DialogTone.Warning);

    /// <summary>Asks before <paramref name="before"/> becomes <paramref name="after"/>, showing every changed line and word.</summary>
    Task<bool> ConfirmTextChangeAsync(string title, string message, string before, string after, string confirmLabel = "Apply", string cancelLabel = "Discard") =>
        ConfirmAsync(title, $"{message}\n\n{after}", confirmLabel, cancelLabel, DialogTone.Info);

    /// <summary>Asks before a new card is added, showing its formatted Markdown.</summary>
    Task<bool> ConfirmDocumentAsync(string title, string message, string markdown, string confirmLabel, string cancelLabel) =>
        ConfirmAsync(title, $"{message}\n\n{markdown}", confirmLabel, cancelLabel, DialogTone.Info);

    Task<string?> PromptAsync(
        string title,
        string message,
        string initialValue = "",
        string placeholder = "",
        string confirmLabel = "Save",
        string cancelLabel = "Cancel");

    Task AlertAsync(
        string title,
        string message,
        string buttonLabel = "OK",
        DialogTone tone = DialogTone.Info);
}

/// <summary>
/// ViewModel backing <c>CustomDialogOverlay</c>, routing confirm, alert, and prompt modals
/// through a single generic <see cref="ShowModalAsync{TResult}"/> pipeline.
/// </summary>
public sealed class DialogViewModel : ObservableObject, IDialogService
{
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly SemaphoreSlim _modalGate = new(1, 1);

    private bool _isOpen;
    private string _title = string.Empty;
    private string _message = string.Empty;
    private string _confirmLabel = "Confirm";
    private string _cancelLabel = "Cancel";
    private bool _showCancel = true;
    private bool _isPromptMode;
    private string _promptText = string.Empty;
    private string _promptPlaceholder = string.Empty;
    private DialogTone _tone = DialogTone.Info;
    private TaskCompletionSource<object?>? _activeCompletion;
    private bool _isChoiceMode;
    private IReadOnlyList<DialogChoice> _allChoices = [];
    private DialogChoice? _selectedChoice;
    private IReadOnlyList<DiffInlineLineViewModel> _changes = [];
    private FlowDirection _changesDirection;
    private string? _document;

    public DialogViewModel(IUiDeliveryBus deliveryBus)
    {
        _deliveryBus = deliveryBus;
        ConfirmCommand = new RelayCommand(Confirm, () => !IsChoiceMode || SelectedChoice is not null);
        CancelCommand = new RelayCommand(Cancel);
    }

    /// <summary>True while the dialog is a list picker (<see cref="PickAsync"/>): the prompt box filters the list.</summary>
    public bool IsChoiceMode
    {
        get => _isChoiceMode;
        private set => SetProperty(ref _isChoiceMode, value);
    }

    /// <summary>The changed lines of <see cref="ConfirmTextChangeAsync"/>; empty in every other dialog.</summary>
    public IReadOnlyList<DiffInlineLineViewModel> Changes
    {
        get => _changes;
        private set
        {
            if (SetProperty(ref _changes, value))
            {
                OnPropertyChanged(nameof(HasChanges));
            }
        }
    }

    public bool HasChanges => Changes.Count > 0;

    public FlowDirection ChangesDirection
    {
        get => _changesDirection;
        private set => SetProperty(ref _changesDirection, value);
    }

    /// <summary>The Markdown of <see cref="ConfirmDocumentAsync"/>; null in every other dialog.</summary>
    public string? Document
    {
        get => _document;
        private set => SetProperty(ref _document, value);
    }

    /// <summary>The picker's entries that match the filter (the prompt text).</summary>
    public ObservableCollection<DialogChoice> FilteredChoices { get; } = [];

    public DialogChoice? SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            if (SetProperty(ref _selectedChoice, value))
            {
                ((RelayCommand)ConfirmCommand).NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Moves the picker selection by <paramref name="delta"/> rows (arrow keys in the filter box).</summary>
    public void MoveSelection(int delta)
    {
        if (!IsChoiceMode || FilteredChoices.Count == 0)
        {
            return;
        }

        int index = SelectedChoice is null ? -1 : FilteredChoices.IndexOf(SelectedChoice);
        SelectedChoice = FilteredChoices[Math.Clamp(index + delta, 0, FilteredChoices.Count - 1)];
    }

    private void RefilterChoices()
    {
        if (!IsChoiceMode)
        {
            return;
        }

        DialogChoice? keep = SelectedChoice;
        FilteredChoices.Clear();
        foreach (DialogChoice choice in DialogChoiceFilter.Apply(_allChoices, PromptText))
        {
            FilteredChoices.Add(choice);
        }

        SelectedChoice = keep is not null && FilteredChoices.Contains(keep)
            ? keep
            : FilteredChoices.FirstOrDefault(c => !c.IsAction) ?? FilteredChoices.FirstOrDefault();
    }

    public ICommand ConfirmCommand { get; }
    public ICommand CancelCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public string ConfirmLabel
    {
        get => _confirmLabel;
        private set => SetProperty(ref _confirmLabel, value);
    }

    public string CancelLabel
    {
        get => _cancelLabel;
        private set => SetProperty(ref _cancelLabel, value);
    }

    public bool ShowCancel
    {
        get => _showCancel;
        private set => SetProperty(ref _showCancel, value);
    }

    public bool IsPromptMode
    {
        get => _isPromptMode;
        private set => SetProperty(ref _isPromptMode, value);
    }

    public string PromptText
    {
        get => _promptText;
        set
        {
            if (SetProperty(ref _promptText, value))
            {
                RefilterChoices();
            }
        }
    }

    public string PromptPlaceholder
    {
        get => _promptPlaceholder;
        private set => SetProperty(ref _promptPlaceholder, value);
    }

    public DialogTone Tone
    {
        get => _tone;
        private set
        {
            if (SetProperty(ref _tone, value))
            {
                OnPropertyChanged(nameof(IsDanger));
                OnPropertyChanged(nameof(ToneBadgeText));
            }
        }
    }

    public bool IsDanger => Tone == DialogTone.Danger;

    public string ToneBadgeText => Tone switch
    {
        DialogTone.Danger => "!",
        DialogTone.Warning => "⚠",
        _ => "i"
    };

    public Task<bool> ConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        DialogTone tone = DialogTone.Warning) =>
        ShowModalAsync(
            title,
            message,
            confirmLabel,
            cancelLabel,
            showCancel: true,
            isPrompt: false,
            initialPrompt: string.Empty,
            placeholder: string.Empty,
            tone,
            defaultResult: false,
            resultSelector: confirmed => confirmed);

    public Task<bool> ConfirmTextChangeAsync(string title, string message, string before, string after, string confirmLabel = "Apply", string cancelLabel = "Discard") =>
        ShowModalAsync(
            title,
            message,
            confirmLabel,
            cancelLabel,
            showCancel: true,
            isPrompt: false,
            initialPrompt: string.Empty,
            placeholder: string.Empty,
            DialogTone.Info,
            defaultResult: false,
            resultSelector: confirmed => confirmed,
            configure: () =>
            {
                Changes = TextDiffElementViewModel.BuildInline(TextDiffEngine.Compare(before, after).SideBySide);
                ChangesDirection = ScriptDriftGuard.IsPrimarilyArabic(after) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            });

    public Task<bool> ConfirmDocumentAsync(string title, string message, string markdown, string confirmLabel, string cancelLabel) =>
        ShowModalAsync(
            title,
            message,
            confirmLabel,
            cancelLabel,
            showCancel: true,
            isPrompt: false,
            initialPrompt: string.Empty,
            placeholder: string.Empty,
            DialogTone.Info,
            defaultResult: false,
            resultSelector: confirmed => confirmed,
            configure: () => Document = markdown);

    public Task<string?> PromptAsync(
        string title,
        string message,
        string initialValue = "",
        string placeholder = "",
        string confirmLabel = "Save",
        string cancelLabel = "Cancel") =>
        ShowModalAsync<string?>(
            title,
            message,
            confirmLabel,
            cancelLabel,
            showCancel: true,
            isPrompt: true,
            initialPrompt: initialValue,
            placeholder,
            DialogTone.Info,
            defaultResult: null,
            resultSelector: confirmed => confirmed ? PromptText : null);

    public Task<DialogChoice?> PickAsync(
        string title,
        string message,
        IReadOnlyList<DialogChoice> choices,
        string confirmLabel = "Choose",
        string? selectedKey = null,
        string filterPlaceholder = "Type to filter")
    {
        ArgumentNullException.ThrowIfNull(choices);
        return ShowModalAsync<DialogChoice?>(
            title,
            message,
            confirmLabel,
            "Cancel",
            showCancel: true,
            isPrompt: true,
            initialPrompt: string.Empty,
            filterPlaceholder,
            DialogTone.Info,
            defaultResult: null,
            resultSelector: confirmed => confirmed ? SelectedChoice : null,
            configure: () =>
            {
                _allChoices = choices;
                IsChoiceMode = true;
                RefilterChoices();
                if (selectedKey is not null && FilteredChoices.FirstOrDefault(c => c.Key == selectedKey) is { } preselected)
                {
                    SelectedChoice = preselected;
                }
            });
    }

    public Task AlertAsync(
        string title,
        string message,
        string buttonLabel = "OK",
        DialogTone tone = DialogTone.Info) =>
        ShowModalAsync(
            title,
            message,
            buttonLabel,
            cancelLabel: string.Empty,
            showCancel: false,
            isPrompt: false,
            initialPrompt: string.Empty,
            placeholder: string.Empty,
            tone,
            defaultResult: true,
            resultSelector: _ => true);

    public void Confirm() => CompleteActive(confirmed: true);
    public void Cancel() => CompleteActive(confirmed: false);

    private async Task<TResult> ShowModalAsync<TResult>(
        string title,
        string message,
        string confirmLabel,
        string cancelLabel,
        bool showCancel,
        bool isPrompt,
        string initialPrompt,
        string placeholder,
        DialogTone tone,
        TResult defaultResult,
        Func<bool, TResult> resultSelector,
        Action? configure = null)
    {
        if (System.Windows.Application.Current is null)
        {
            return defaultResult;
        }

        await _modalGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            await _deliveryBus.RunOnUiAsync(() =>
            {
                _activeCompletion = tcs;
                Title = title;
                Message = message;
                ConfirmLabel = confirmLabel;
                CancelLabel = cancelLabel;
                ShowCancel = showCancel;
                IsPromptMode = isPrompt;
                PromptText = initialPrompt;
                PromptPlaceholder = placeholder;
                Tone = tone;
                IsChoiceMode = false;
                _allChoices = [];
                FilteredChoices.Clear();
                SelectedChoice = null;
                Changes = [];
                Document = null;
                configure?.Invoke();
                IsOpen = true;
            }).ConfigureAwait(false);

            object? raw = await tcs.Task.ConfigureAwait(false);
            bool confirmed = raw is true;
            return resultSelector(confirmed);
        }
        finally
        {
            _modalGate.Release();
        }
    }

    private void CompleteActive(bool confirmed)
    {
        TaskCompletionSource<object?>? tcs = _activeCompletion;
        _activeCompletion = null;
        IsOpen = false;
        tcs?.TrySetResult(confirmed);
    }
}
