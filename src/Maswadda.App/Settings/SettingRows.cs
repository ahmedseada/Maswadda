using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Settings;

/// <summary>
/// One editable row (label, explanation, editor). Rows read and write through delegates, so the same row types and
/// templates serve the Settings page (values on <c>AppSettings</c>) and the Pad ▾ popover (values on the open pad).
/// </summary>
public abstract class SettingRowViewModel : ObservableObject
{
    private bool _isEnabled = true;
    private Func<bool>? _isEnabledProvider;

    protected SettingRowViewModel(string key, string label, string description)
    {
        Key = key;
        Label = label;
        Description = description;
    }

    public string Key { get; }

    public string Label { get; }

    public string Description { get; }

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    /// <summary>Optional sub-heading the row is grouped under.</summary>
    public string? Section { get; init; }

    /// <summary>The descriptor this row was generated from (null for rows built by hand, e.g. Pad ▾).</summary>
    public SettingDescriptor? Descriptor { get; init; }

    /// <summary>Reports failures of a write (shown as a toast by the owner).</summary>
    public Action<Exception>? OnError { get; init; }

    public bool IsEnabled
    {
        get => _isEnabled;
        private set => SetProperty(ref _isEnabled, value);
    }

    /// <summary>Supplies the enabled state; evaluated on every <see cref="Refresh"/>.</summary>
    public Func<bool>? IsEnabledProvider
    {
        get => _isEnabledProvider;
        init => _isEnabledProvider = value;
    }

    /// <summary>Re-reads the value from its source. Values being typed and not committed yet are kept.</summary>
    public void Refresh()
    {
        IsEnabled = _isEnabledProvider?.Invoke() ?? true;
        RefreshValue();
    }

    protected abstract void RefreshValue();

    protected async Task WriteSafeAsync(Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (Exception ex)
        {
            OnError?.Invoke(ex);
        }
    }
}

/// <summary>Base for rows holding a typed value written straight away when it changes.</summary>
public abstract class ValueSettingRow<T> : SettingRowViewModel
{
    private readonly Func<T> _read;
    private readonly Func<T, Task> _write;
    private T _value;
    private bool _refreshing;

    protected ValueSettingRow(string key, string label, string description, Func<T> read, Func<T, Task> write)
        : base(key, label, description)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _value = read();
    }

    /// <summary>The current value. Setting it from the UI writes it through at once.</summary>
    public T Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value) && !_refreshing)
            {
                OnValueChanged();
                _ = WriteSafeAsync(() => _write(value));
            }
        }
    }

    /// <summary>Sets and writes the value, awaiting the write (used by tests and commands).</summary>
    public Task SetValueAsync(T value)
    {
        if (EqualityComparer<T>.Default.Equals(_value, value))
        {
            return Task.CompletedTask;
        }

        _value = value;
        OnPropertyChanged(nameof(Value));
        OnValueChanged();
        return _write(value);
    }

    protected override void RefreshValue()
    {
        _refreshing = true;
        try
        {
            Value = _read();
            OnValueChanged();
        }
        finally
        {
            _refreshing = false;
        }
    }

    protected virtual void OnValueChanged()
    {
    }
}

/// <summary>On/off check box row.</summary>
public sealed class ToggleSettingRow : ValueSettingRow<bool>
{
    public ToggleSettingRow(string key, string label, string description, Func<bool> read, Func<bool, Task> write)
        : base(key, label, description, read, write)
    {
    }
}

/// <summary>Drop-down (or swatch gallery) row.</summary>
public sealed class ChoiceSettingRow : ValueSettingRow<object>
{
    private ChoiceOption? _selectedOption;
    private IReadOnlyList<ChoiceOption> _options;

    public ChoiceSettingRow(
        string key,
        string label,
        string description,
        IReadOnlyList<ChoiceOption> options,
        Func<object> read,
        Func<object, Task> write)
        : base(key, label, description, read, write)
    {
        _options = options;
        _selectedOption = Find(Value);
    }

    /// <summary>The choices; replaced when they depend on this PC (the connected microphones).</summary>
    public IReadOnlyList<ChoiceOption> Options
    {
        get => _options;
        set
        {
            if (!_options.SequenceEqual(value))
            {
                _options = value;
                OnPropertyChanged();
                _selectedOption = Find(Value);
                OnPropertyChanged(nameof(SelectedOption));
            }
        }
    }

    /// <summary>True when the options carry a visual preview (rendered as a swatch gallery).</summary>
    public bool ShowsPreviews => Options.Any(o => o.Preview is not null);

    public ChoiceOption? SelectedOption
    {
        get => _selectedOption;
        set
        {
            if (value is not null && !Equals(value, _selectedOption))
            {
                _selectedOption = value;
                OnPropertyChanged();
                Value = value.Value;
            }
        }
    }

    protected override void OnValueChanged()
    {
        ChoiceOption? match = Find(Value);
        if (!Equals(match, _selectedOption))
        {
            _selectedOption = match;
            OnPropertyChanged(nameof(SelectedOption));
        }
    }

    private ChoiceOption? Find(object? value) =>
        _options?.FirstOrDefault(o => Equals(o.Value, value));
}

/// <summary>
/// Number box row. Typing only edits <see cref="Text"/>; the value is validated and written when committed (Enter or
/// leaving the box), so intermediate text such as "1" on the way to "16", or "0." on the way to "0.2", is never rejected.
/// </summary>
public sealed class NumberSettingRow : SettingRowViewModel
{
    private readonly Func<double> _read;
    private readonly Func<double, Task> _write;
    private double _committedValue;
    private string _text;
    private string? _error;

    public NumberSettingRow(string key, string label, string description, NumberRange range, Func<double> read, Func<double, Task> write)
        : base(key, label, description)
    {
        Range = range ?? throw new ArgumentNullException(nameof(range));
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _committedValue = read();
        _text = range.Format(_committedValue);
        CommitCommand = new AsyncRelayCommand(() => CommitAsync(), onError: ex => OnError?.Invoke(ex), allowReentrancy: true);
        RevertCommand = new RelayCommand(Revert);
    }

    public NumberRange Range { get; }

    public string RangeHint => Range.Hint;

    public string? Unit => Range.Unit;

    /// <summary>Text in the box; editing it never writes the setting.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty) && Error is not null)
            {
                Error = null;
            }
        }
    }

    public double CommittedValue => _committedValue;

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    public ICommand CommitCommand { get; }

    public ICommand RevertCommand { get; }

    /// <summary>Validates <see cref="Text"/>; on success writes the value and normalizes the text, otherwise shows <see cref="Error"/>.</summary>
    public async Task<bool> CommitAsync()
    {
        if (!Range.TryParse(Text, out double value, out string? error))
        {
            Error = error;
            return false;
        }

        Error = null;
        _text = Range.Format(value);
        OnPropertyChanged(nameof(Text));
        if (Math.Abs(value - _committedValue) < 1e-9)
        {
            return true;
        }

        _committedValue = value;
        OnPropertyChanged(nameof(CommittedValue));
        await _write(value);
        return true;
    }

    /// <summary>Drops uncommitted text and shows the stored value again.</summary>
    public void Revert()
    {
        Error = null;
        Text = Range.Format(_committedValue);
    }

    protected override void RefreshValue()
    {
        double stored = _read();
        if (Math.Abs(stored - _committedValue) < 1e-9)
        {
            return;
        }

        _committedValue = stored;
        OnPropertyChanged(nameof(CommittedValue));
        Error = null;
        Text = Range.Format(stored);
    }
}

/// <summary>Text (or folder path) row, written when committed.</summary>
public sealed class TextSettingRow : SettingRowViewModel
{
    private readonly Func<string?> _read;
    private readonly Func<string?, Task> _write;
    private string? _committed;
    private string _text;
    private string? _error;

    public TextSettingRow(string key, string label, string description, Func<string?> read, Func<string?, Task> write)
        : base(key, label, description)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _committed = read();
        _text = _committed ?? string.Empty;
        CommitCommand = new AsyncRelayCommand(() => CommitAsync(), onError: ex => OnError?.Invoke(ex), allowReentrancy: true);
        RevertCommand = new RelayCommand(Revert);
    }

    public bool IsPath { get; init; }

    public string? Placeholder { get; init; }

    /// <summary>What is wrong with a typed text, or null when it can be saved.</summary>
    public Func<string, string?>? Check { get; init; }

    /// <summary>Opens a folder picker and commits the choice (path rows only).</summary>
    public ICommand? BrowseCommand { get; init; }

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                Error = null;
            }
        }
    }

    /// <summary>Why the text was not saved; the saved one stays in use.</summary>
    public string? Error { get => _error; private set => SetProperty(ref _error, value); }

    public ICommand CommitCommand { get; }

    public ICommand RevertCommand { get; }

    public async Task<bool> CommitAsync()
    {
        string? normalized = TextSettingDescriptor.Normalize(Text);
        Text = normalized ?? string.Empty;
        if (normalized is not null && Check?.Invoke(normalized) is { } problem)
        {
            Error = problem;
            return false;
        }

        Error = null;
        if (string.Equals(normalized, _committed, StringComparison.Ordinal))
        {
            return true;
        }

        _committed = normalized;
        await _write(normalized);
        return true;
    }

    /// <summary>Drops uncommitted text and shows the stored value again.</summary>
    public void Revert()
    {
        Error = null;
        Text = _committed ?? string.Empty;
    }

    protected override void RefreshValue()
    {
        string? stored = _read();
        if (string.Equals(stored, _committed, StringComparison.Ordinal))
        {
            return;
        }

        _committed = stored;
        Text = stored ?? string.Empty;
    }
}

/// <summary>Button row with an optional live status line.</summary>
public sealed class ActionSettingRow : SettingRowViewModel
{
    private readonly Func<string?>? _status;
    private string? _statusText;

    public ActionSettingRow(string key, string label, string description, string buttonLabel, ICommand command, Func<string?>? status = null)
        : base(key, label, description)
    {
        ButtonLabel = buttonLabel;
        Command = command ?? throw new ArgumentNullException(nameof(command));
        _status = status;
        _statusText = status?.Invoke();
    }

    public string ButtonLabel { get; }

    public ICommand Command { get; }

    public string? StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value, () => OnPropertyChanged(nameof(IsLoading)));
    }

    /// <summary>The row has a status and it is still being read.</summary>
    public bool IsLoading => _status is not null && StatusText is null;

    protected override void RefreshValue() => StatusText = _status?.Invoke();
}

/// <summary>Read-only row (version, folder, keyboard shortcut).</summary>
public sealed class InfoSettingRow : SettingRowViewModel
{
    private readonly Func<string> _value;
    private string _valueText;

    public InfoSettingRow(string key, string label, string description, Func<string> value)
        : base(key, label, description)
    {
        _value = value ?? throw new ArgumentNullException(nameof(value));
        _valueText = value();
    }

    public bool IsShortcut { get; init; }

    /// <summary>Badge colour when the value is a status (model verdicts, AI Doctor checks).</summary>
    public BadgeTone Tone { get; init; }

    public bool IsBadge => IsShortcut || Tone != BadgeTone.Neutral;

    public string ValueText
    {
        get => _valueText;
        private set => SetProperty(ref _valueText, value);
    }

    protected override void RefreshValue() => ValueText = _value();
}

/// <summary>A titled group of rows on the page (a section of a category, or a category when searching).</summary>
public sealed class SettingsSectionViewModel
{
    public SettingsSectionViewModel(string title, string? subtitle, IReadOnlyList<SettingRowViewModel> rows)
    {
        Title = title;
        Subtitle = subtitle;
        Rows = rows;
    }

    public string Title { get; }

    public string? Subtitle { get; }

    public bool HasTitle => !string.IsNullOrWhiteSpace(Title);

    public IReadOnlyList<SettingRowViewModel> Rows { get; }
}

/// <summary>An entry of the left-hand category list.</summary>
public sealed class SettingsCategoryViewModel
{
    public SettingsCategoryViewModel(SettingCategoryInfo info, int rowCount)
    {
        Info = info;
        RowCount = rowCount;
    }

    public SettingCategoryInfo Info { get; }

    public SettingCategory Id => Info.Id;

    public string Title => Info.Title;

    public string Description => Info.Description;

    public string IconKey => Info.IconKey;

    public int RowCount { get; }
}

/// <summary>
/// Builds the row for a value descriptor of any model: the read delegate supplies the current model, the update
/// delegate applies a change (<c>model =&gt; descriptor.Set(model, value)</c>) and persists it. The Settings page and the
/// Pad ▾ popover both use it, so validation, commit and refresh behave the same everywhere.
/// </summary>
public static class SettingRowFactory
{
    public static SettingRowViewModel? CreateValueRow<TModel>(
        SettingDescriptor descriptor,
        Func<TModel> current,
        Func<Func<TModel, TModel>, Task> update,
        Func<bool>? isEnabled = null,
        Action<Exception>? onError = null,
        Func<TextSettingRow, ICommand?>? browseCommand = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(update);

        switch (descriptor)
        {
            case ToggleSettingDescriptor<TModel> toggle:
                return new ToggleSettingRow(toggle.Key, toggle.Label, toggle.Description,
                    () => toggle.Get(current()), v => update(m => toggle.Set(m, v)))
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = isEnabled, OnError = onError };

            case NumberSettingDescriptor<TModel> number:
                return new NumberSettingRow(number.Key, number.Label, number.Description, number.Range,
                    () => number.Get(current()), v => update(m => number.Set(m, v)))
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = isEnabled, OnError = onError };

            case ChoiceSettingDescriptor<TModel> choice:
                return new ChoiceSettingRow(choice.Key, choice.Label, choice.Description, choice.Options,
                    () => choice.Get(current()), v => update(m => choice.Set(m, v)))
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = isEnabled, OnError = onError };

            case TextSettingDescriptor<TModel> text:
                TextSettingRow? row = null;
                row = new TextSettingRow(text.Key, text.Label, text.Description,
                    () => text.Get(current()), v => update(m => text.Set(m, v)))
                {
                    Descriptor = descriptor,
                    Section = descriptor.Section,
                    IsEnabledProvider = isEnabled,
                    OnError = onError,
                    IsPath = text.IsPath,
                    Placeholder = text.Placeholder,
                    Check = text.Check,
                    BrowseCommand = text.IsPath && browseCommand is not null ? new LazyCommand(() => browseCommand(row!)) : null
                };
                return row;

            default:
                return null;
        }
    }

    /// <summary>Defers building a command until the row it needs exists.</summary>
    private sealed class LazyCommand(Func<ICommand?> factory) : ICommand
    {
        private ICommand? _inner;

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        private ICommand? Inner => _inner ??= factory();

        public bool CanExecute(object? parameter) => Inner?.CanExecute(parameter) ?? false;

        public void Execute(object? parameter) => Inner?.Execute(parameter);
    }
}
