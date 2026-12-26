using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;

namespace Maswadda.App.Variables;

/// <summary>One line of the list.</summary>
/// <param name="IsHidden">A shared variable that this pad doesn't get, because its own has the same name.</param>
public sealed record VariableRow(PadVariable Variable, int Cards, bool IsHidden)
{
    public string Name => Variable.Name;
    public string Value { get; } = StartOf(Variable);
    public FlowDirection ValueDirection => DirectionOf(Value);
    public string Scope => Variable.BoardId is null ? "Whole app" : "This pad";
    public string Kind => Variable.IsQuickWord ? $"Quick word · {Scope}" : Scope;
    public string Used => IsHidden ? "Hidden by this pad's own" : Cards switch { 0 => "Not used here", 1 => "1 card", _ => $"{Cards} cards" };
    public string ToolTip => Variable.Description ?? "{{" + Name + "}}";

    /// <summary>What a line of a list can show of the value.</summary>
    public static string StartOf(PadVariable variable) =>
        variable.IsSecret ? "••••••••" : (variable.Stored.Length > 400 ? variable.Stored[..400] + "…" : variable.Stored).ReplaceLineEndings(" ");

    public static FlowDirection DirectionOf(string value) => TextDirectionRules.IsPrimarilyArabic(value) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}

/// <summary>A card of the open pad that uses the selected variable.</summary>
public sealed record VariableUseRow(Guid CardId, string Title, string Kind, int Count)
{
    public string Times => Count == 1 ? Kind : $"{Kind} · {Count} times";
}

/// <summary>The Variables window: the variables the open pad can use, an editor for one, and where that one is used.</summary>
public sealed class VariablesViewModel : ObservableObject, IDisposable
{
    private readonly PadVariables _store;
    private readonly BoardViewModel _board;
    private VariableRow? _selected;
    private PadVariable? _editing;
    private string _name = string.Empty;
    private string _description = string.Empty;
    private string? _value;
    private bool _isSecret;
    private bool _isQuickWord;
    private bool _isShared;
    private bool _isRevealed;
    private string? _message;
    private string? _question;
    private string _yesText = string.Empty;
    private string _noText = string.Empty;
    private TaskCompletionSource<bool>? _answer;
    private TaskCompletionSource<string?>? _fromSelection;

    public VariablesViewModel(PadVariables store, BoardViewModel board, Action<Exception> onError)
    {
        _store = store;
        _board = board;
        NewCommand = new RelayCommand(() => New(string.Empty));
        SaveCommand = new AsyncRelayCommand(SaveAsync, onError: onError);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, onError: onError);
        RevealCommand = new RelayCommand(ToggleReveal);
        GoToCommand = new RelayCommand<VariableUseRow>(use => _board.CenterOnItem(use!.CardId));
        YesCommand = new RelayCommand(() => _answer?.TrySetResult(true));
        NoCommand = new RelayCommand(() => _answer?.TrySetResult(false));
        store.Changed += OnStoreChanged;
        board.PropertyChanged += OnBoardChanged;
        Refresh();
        Select(Rows.FirstOrDefault());
    }

    public ObservableCollection<VariableRow> Rows { get; } = [];

    public ObservableCollection<VariableUseRow> Uses { get; } = [];

    public ICommand NewCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand RevealCommand { get; }
    public ICommand GoToCommand { get; }
    public ICommand YesCommand { get; }
    public ICommand NoCommand { get; }

    /// <summary>Raised when the name box should get the keyboard (a new variable).</summary>
    public event Action? NameWanted;

    public string PadTitle => _board.ActiveBoard?.Title ?? "No pad is open";

    public bool HasPad => _board.ActiveBoard is not null;

    public bool IsEmpty => Rows.Count == 0;

    public VariableRow? Selected
    {
        get => _selected;
        set
        {
            if (value is not null && !ReferenceEquals(value, _selected))
            {
                Select(value);
            }
        }
    }

    public string Name { get => _name; set => SetProperty(ref _name, value ?? string.Empty); }

    public string Description { get => _description; set => SetProperty(ref _description, value ?? string.Empty); }

    /// <summary>The value in the box; null while a kept secret has not been typed over or shown.</summary>
    public string? Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                OnPropertyChanged(nameof(IsKept));
                OnPropertyChanged(nameof(ValueDirection));
            }
        }
    }

    public FlowDirection ValueDirection => TextDirectionRules.IsPrimarilyArabic(_value) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public bool IsSecret
    {
        get => _isSecret;
        set
        {
            if (SetProperty(ref _isSecret, value))
            {
                if (!value && IsKept)
                {
                    // The value is about to be readable: show it, so what gets saved is what is seen.
                    ShowKept();
                }

                IsQuickWord &= !value;
                OnPropertyChanged(nameof(CanBeQuickWord));
                NotifyValueBox();
            }
        }
    }

    public bool IsQuickWord { get => _isQuickWord; set => SetProperty(ref _isQuickWord, value); }

    public bool CanBeQuickWord => !IsSecret;

    public bool IsShared
    {
        get => _isShared;
        set
        {
            if (SetProperty(ref _isShared, value))
            {
                OnPropertyChanged(nameof(IsPadOnly));
            }
        }
    }

    public bool IsPadOnly { get => !_isShared; set => IsShared = !value; }

    public bool IsRevealed { get => _isRevealed; private set => SetProperty(ref _isRevealed, value); }

    public bool ShowsPlainValue => !IsSecret || IsRevealed;

    public bool IsKept => _value is null && _editing is { IsSecret: true };

    public string RevealText => IsRevealed ? "Hide" : "Show";

    public bool IsNew => _editing is null;

    public string EditorTitle => IsNew ? "New variable" : "{{" + _editing!.Name + "}}";

    public string? Message { get => _message; private set => SetProperty(ref _message, value); }

    public string? Question { get => _question; private set => SetProperty(ref _question, value); }

    public string YesText { get => _yesText; private set => SetProperty(ref _yesText, value); }

    public string NoText { get => _noText; private set => SetProperty(ref _noText, value); }

    /// <summary>Starts a new variable with this value (a selection on a card) or name (typed after "{{") and waits until it is saved or given up.</summary>
    public Task<string?> NewFromSelectionAsync(string value, string name = "", bool isQuickWord = false)
    {
        New(value);
        Name = name;
        IsQuickWord = isQuickWord;
        _fromSelection = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _fromSelection.Task;
    }

    /// <summary>Reads the cards of the pad again; they may have changed while the window was in the background.</summary>
    public void Refresh()
    {
        Guid board = _board.ActiveBoard?.Id ?? Guid.Empty;
        Guid? selected = _selected?.Variable.Id;
        IReadOnlyDictionary<string, int> cards = _board.CardsPerVariable();
        Rows.Clear();
        foreach (PadVariable variable in _store.For(board))
        {
            bool hidden = variable.BoardId is null && _store.InScope(variable.Name, board) is not null;
            Rows.Add(new VariableRow(variable, hidden ? 0 : cards.GetValueOrDefault(variable.Name), hidden));
        }

        _selected = Rows.FirstOrDefault(r => r.Variable.Id == selected);
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(PadTitle));
        OnPropertyChanged(nameof(HasPad));
        RefreshUses();
    }

    public void Dispose()
    {
        _store.Changed -= OnStoreChanged;
        _board.PropertyChanged -= OnBoardChanged;
        _answer?.TrySetResult(false);
        _fromSelection?.TrySetResult(null);
        _value = null;
    }

    private void OnStoreChanged() => System.Windows.Application.Current?.Dispatcher.InvokeAsync(Refresh);

    private void OnBoardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.ActiveBoard))
        {
            Refresh();
            if (_selected is null)
            {
                Select(Rows.FirstOrDefault());
            }
        }
    }

    private void New(string value)
    {
        Select(null);
        Value = value;
        NameWanted?.Invoke();
    }

    private void Select(VariableRow? row)
    {
        _answer?.TrySetResult(false);
        _fromSelection?.TrySetResult(null);
        _fromSelection = null;
        _selected = row;
        _editing = row?.Variable;
        _isRevealed = false;
        _isSecret = _editing?.IsSecret ?? false;
        _value = _editing is null ? string.Empty : _editing.IsSecret ? null : _editing.Stored;
        Name = _editing?.Name ?? string.Empty;
        Description = _editing?.Description ?? string.Empty;
        IsQuickWord = _editing?.IsQuickWord ?? false;
        IsShared = _editing is null ? !HasPad : _editing.BoardId is null;
        Message = null;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsSecret));
        OnPropertyChanged(nameof(CanBeQuickWord));
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(EditorTitle));
        NotifyValueBox();
        RefreshUses();
    }

    private void NotifyValueBox()
    {
        OnPropertyChanged(nameof(IsRevealed));
        OnPropertyChanged(nameof(RevealText));
        OnPropertyChanged(nameof(ShowsPlainValue));
        OnPropertyChanged(nameof(IsKept));
        OnPropertyChanged(nameof(ValueDirection));
        OnPropertyChanged(nameof(Value));
    }

    private void RefreshUses()
    {
        Uses.Clear();
        if (_editing is not null && _selected?.IsHidden != true)
        {
            foreach ((CanvasItemViewModel card, int count) in _board.UsesOf(_editing.Name))
            {
                Uses.Add(new VariableUseRow(card.Id, string.IsNullOrWhiteSpace(card.Title) ? "Untitled" : card.Filled(card.Title), card.Definition.DisplayName, count));
            }
        }
    }

    private void ToggleReveal()
    {
        if (!_isRevealed && IsKept && !ShowKept())
        {
            return;
        }

        _isRevealed = !_isRevealed;
        NotifyValueBox();
    }

    private bool ShowKept()
    {
        if (_store.Reveal(_editing!) is not { } plain)
        {
            Message = "This Windows user can't read the value. Type it again.";
            return false;
        }

        Value = plain;
        return true;
    }

    private async Task SaveAsync()
    {
        Message = null;
        string name = Name.Trim();
        if (!VariableSyntax.IsName(name))
        {
            Message = $"A name starts with a letter and has only letters, digits, \"_\", \"-\" and \".\", up to {VariableSyntax.MaxName}.";
            return;
        }

        if (IsQuickWord && name.Length < 2)
        {
            Message = "A quick word needs a name of at least 2 letters.";
            return;
        }

        PadVariable? before = _editing;
        Guid? scope = IsShared ? null : _board.ActiveBoard?.Id;
        if (!IsShared && scope is null)
        {
            Message = "Open a pad first, or share it with the whole app.";
            return;
        }

        PadVariable? other = _store.InScope(name, scope);
        bool replace = other is not null && other.Id != before?.Id;
        if (replace && !await AskAsync(
                scope is null ? $"The whole app already has a variable named {name}. Replace it for all pads?" : $"This pad already has a variable named {name}. Replace it?",
                "Replace it", "Cancel"))
        {
            return;
        }

        if (before is { BoardId: null } && scope is not null &&
            !await AskAsync("Only this pad will have it. Cards on other pads that use it will show its name.", "Only this pad", "Cancel"))
        {
            return;
        }

        // The uses are counted under the old name, before the cards see the new one.
        int uses = before is null || string.Equals(before.Name, name, StringComparison.OrdinalIgnoreCase) || _selected?.IsHidden == true
            ? 0
            : _board.UsesOf(before.Name).Count;
        PadVariable saved;
        try
        {
            saved = await _store.SaveAsync(
                (before ?? new PadVariable { Name = name }) with { Name = name, BoardId = scope, Description = Description, IsSecret = IsSecret, IsQuickWord = IsQuickWord },
                IsKept ? null : Value ?? string.Empty, replace);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Message = ex.Message;
            return;
        }

        TaskCompletionSource<string?>? fromSelection = _fromSelection;
        _fromSelection = null;
        Refresh();
        Select(Rows.FirstOrDefault(r => r.Variable.Id == saved.Id));
        Message = "Saved.";
        fromSelection?.TrySetResult(saved.Name);

        if (uses > 0 && await AskAsync(
                $"{(uses == 1 ? "1 card" : $"{uses} cards")} on this pad still {(uses == 1 ? "says" : "say")} {{{{{before!.Name}}}}}. Change to {{{{{name}}}}}? Undo brings the old name back."
                + (scope is null ? " Other pads are not changed." : string.Empty),
                "Change", "Leave"))
        {
            int changed = await _board.RenameVariableInCardsAsync(before.Name, name);
            Refresh();
            Message = changed == 1 ? "1 card changed." : $"{changed} cards changed.";
        }
    }

    private async Task DeleteAsync()
    {
        if (_editing is not { } variable)
        {
            return;
        }

        int uses = Uses.Count;
        string used = uses switch
        {
            0 => string.Empty,
            1 => $" 1 card on this pad uses it and will show {{{{{variable.Name}}}}}.",
            _ => $" {uses} cards on this pad use it and will show {{{{{variable.Name}}}}}."
        };
        string others = variable.BoardId is null ? " Cards on other pads may use it too." : string.Empty;
        if (await AskAsync($"Delete {variable.Name}? This can't be undone.{used}{others}", "Delete", "Keep"))
        {
            await _store.DeleteAsync(variable.Id);
            Refresh();
            Select(Rows.FirstOrDefault());
            Message = $"{variable.Name} was deleted.";
        }
    }

    private async Task<bool> AskAsync(string question, string yes, string no)
    {
        _answer?.TrySetResult(false);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = answer;
        YesText = yes;
        NoText = no;
        Question = question;
        try
        {
            return await answer.Task;
        }
        finally
        {
            if (ReferenceEquals(_answer, answer))
            {
                _answer = null;
                Question = null;
            }
        }
    }
}
