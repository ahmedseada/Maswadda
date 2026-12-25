using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.Application.Ai.Personas;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>One row of the persona list ("No persona", a built-in preset, or a custom one).</summary>
public sealed class AiPersonaPresetItem : ObservableObject
{
    private bool _isUsedByPad;

    public AiPersonaPresetItem(AiPersona? persona)
    {
        Persona = persona;
    }

    /// <summary>Null for "No persona".</summary>
    public AiPersona? Persona { get; }

    public string Name => Persona?.Name ?? "No persona";

    public string Badge => Persona is null ? string.Empty : Persona.IsBuiltIn ? "Built-in" : "Custom";

    public string Summary => Persona is null
        ? "AI actions use their default prompts."
        : string.Join(" · ", new[] { Persona.Tone, LanguageLabel(Persona.Language), Persona.OutputFormat }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public bool IsUsedByPad
    {
        get => _isUsedByPad;
        set => SetProperty(ref _isUsedByPad, value);
    }

    /// <summary>The persona name, also read by screen readers and UI Automation for the list row.</summary>
    public override string ToString() => Name;

    internal static string? LanguageLabel(AiPersonaLanguage language) => language switch
    {
        AiPersonaLanguage.Arabic => "Arabic",
        AiPersonaLanguage.English => "English",
        _ => null
    };
}

/// <summary>A language choice in the editor.</summary>
public sealed record AiPersonaLanguageOption(AiPersonaLanguage Value, string Label)
{
    /// <summary>The label, so the combo box's selection box shows it whatever its template does.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// The per-pad AI persona (L3.26): the toolbar chip that shows the active persona, and the self-contained editor
/// panel to choose a built-in preset, write a custom one, and apply it to the open pad.
/// </summary>
public sealed class AiPersonaViewModel : ObservableObject
{
    private const string SampleTask = "Summarize the following notes clearly as concise bullet points.";

    private readonly BoardAiPersonaService _personas;
    private readonly BoardViewModel _board;
    private readonly INotificationCenter _notifications;
    private readonly IAiTextAssistant? _textAssistant;
    private readonly IUiDeliveryBus? _deliveryBus;
    private readonly ILogger<AiPersonaViewModel> _logger;

    private bool _isEditorOpen;
    private AiPersonaPresetItem? _selectedPreset;
    private string _editName = string.Empty;
    private string _editInstructions = string.Empty;
    private string _editTone = string.Empty;
    private AiPersonaLanguageOption _editLanguage;
    private string _editOutputFormat = string.Empty;
    private string? _errorText;
    private bool _isBusy;
    private AiTextModelStatus _modelStatus = AiTextModelStatus.Unavailable("Checking the AI model…");

    public AiPersonaViewModel(
        BoardAiPersonaService personas,
        BoardViewModel board,
        INotificationCenter notifications,
        IAiTextAssistant? textAssistant = null,
        IUiDeliveryBus? deliveryBus = null,
        ILogger<AiPersonaViewModel>? logger = null)
    {
        _personas = personas;
        _board = board;
        _notifications = notifications;
        _textAssistant = textAssistant;
        _deliveryBus = deliveryBus;
        _logger = logger ?? NullLogger<AiPersonaViewModel>.Instance;
        _editLanguage = LanguageOptions[0];

        OpenEditorCommand = new AsyncRelayCommand(OpenEditorAsync, () => _board.ActiveBoard is not null, ex => Report("Open AI persona", ex));
        CloseEditorCommand = new RelayCommand(() => IsEditorOpen = false);
        ApplyToPadCommand = new AsyncRelayCommand(ApplyToPadAsync, () => !IsBusy && _board.ActiveBoard is not null, ex => Report("Apply AI persona", ex));
        SaveAsNewCommand = new AsyncRelayCommand(SaveAsNewAsync, () => !IsBusy && CanEditFields, ex => Report("Save AI persona", ex));
        SaveChangesCommand = new AsyncRelayCommand(SaveChangesAsync, () => !IsBusy && IsSelectedCustom && IsDirty, ex => Report("Save AI persona", ex));
        DeletePresetCommand = new AsyncRelayCommand(DeletePresetAsync, () => !IsBusy && IsSelectedCustom, ex => Report("Delete AI persona", ex));

        _personas.ActivePersonaChanged += OnActivePersonaChanged;
        _board.PropertyChanged += OnBoardPropertyChanged;
        if (_board.ActiveBoard is not null)
        {
            _ = SyncActiveBoardAsync();
        }
    }

    public ObservableCollection<AiPersonaPresetItem> Presets { get; } = [];

    public IReadOnlyList<AiPersonaLanguageOption> LanguageOptions { get; } =
    [
        new(AiPersonaLanguage.MatchInput, "Match the input language"),
        new(AiPersonaLanguage.Arabic, "Arabic"),
        new(AiPersonaLanguage.English, "English")
    ];

    public ICommand OpenEditorCommand { get; }
    public ICommand CloseEditorCommand { get; }
    public ICommand ApplyToPadCommand { get; }
    public ICommand SaveAsNewCommand { get; }
    public ICommand SaveChangesCommand { get; }
    public ICommand DeletePresetCommand { get; }

    public string ActivePersonaName => _personas.ActivePersona?.Name ?? "None";

    public bool HasActivePersona => _personas.ActivePersona is not null;

    /// <summary>Toolbar chip text: "Persona: Teacher".</summary>
    public string ChipLabel => $"Persona: {ActivePersonaName}";

    public string ChipToolTip => HasActivePersona
        ? $"AI persona for this pad: {ActivePersonaName}. Every AI action on this pad (summarize, rewrite, bullets, translate, auto-title, mind map, branch chat, auto-tag, code pipeline) uses it as part of its system prompt. Click to change or edit it."
        : "AI persona for this pad: none. Choose a prompt preset (Concise, Formal Arabic, Teacher, Code reviewer, Brainstormer or your own) that every AI action on this pad will use.";

    public string PadTitle => _board.ActiveBoard?.Title ?? "this pad";

    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        set => SetProperty(ref _isEditorOpen, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommands();
            }
        }
    }

    public AiPersonaPresetItem? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (SetProperty(ref _selectedPreset, value))
            {
                LoadFields(value?.Persona);
                OnPropertyChanged(nameof(IsNoneSelected));
                OnPropertyChanged(nameof(IsSelectedBuiltIn));
                OnPropertyChanged(nameof(IsSelectedCustom));
                OnPropertyChanged(nameof(CanEditFields));
                OnPropertyChanged(nameof(SelectionHint));
                RefreshCommands();
            }
        }
    }

    public bool IsNoneSelected => SelectedPreset?.Persona is null;

    public bool IsSelectedBuiltIn => SelectedPreset?.Persona?.IsBuiltIn == true;

    public bool IsSelectedCustom => SelectedPreset?.Persona is { IsBuiltIn: false };

    public bool CanEditFields => !IsNoneSelected;

    public string SelectionHint => SelectedPreset?.Persona switch
    {
        null => "With no persona, AI actions on this pad use their default prompts.",
        { IsBuiltIn: true } => "Built-in preset. Edit the fields to make your own version: “Use for this pad” saves it as a custom preset.",
        _ => "Custom preset. “Save changes” updates it on every pad that uses it."
    };

    public string EditName
    {
        get => _editName;
        set => SetField(ref _editName, value);
    }

    public string EditInstructions
    {
        get => _editInstructions;
        set => SetField(ref _editInstructions, value);
    }

    public string EditTone
    {
        get => _editTone;
        set => SetField(ref _editTone, value);
    }

    public AiPersonaLanguageOption EditLanguage
    {
        get => _editLanguage;
        set => SetField(ref _editLanguage, value ?? LanguageOptions[0]);
    }

    public string EditOutputFormat
    {
        get => _editOutputFormat;
        set => SetField(ref _editOutputFormat, value);
    }

    /// <summary>What the model would receive for a sample "Summarize" action with the persona as edited.</summary>
    public string PromptPreview => AiPromptComposer.BuildSystemPrompt(SampleTask, IsNoneSelected ? null : BuildEditedPersona(), AiPromptKind.Prose);

    public string? ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetProperty(ref _errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool ModelCanRun => _modelStatus.CanRun;

    /// <summary>"can run / can't run" line: the persona applies only when a model can run, and is kept until then.</summary>
    public string ModelStatusText => _modelStatus.CanRun
        ? $"Can run on this machine: {_modelStatus.Message}"
        : $"Can't run AI on this machine yet: {_modelStatus.Message} The persona is saved and applies as soon as a model is available.";

    /// <summary>True when the edited fields differ from the selected preset.</summary>
    public bool IsDirty
    {
        get
        {
            AiPersona? source = SelectedPreset?.Persona;
            if (source is null)
            {
                return false;
            }

            return !string.Equals(source.Name, EditName.Trim(), StringComparison.Ordinal)
                || !string.Equals(source.Instructions, EditInstructions.Trim(), StringComparison.Ordinal)
                || !string.Equals(source.Tone ?? string.Empty, EditTone.Trim(), StringComparison.Ordinal)
                || source.Language != EditLanguage.Value
                || !string.Equals(source.OutputFormat ?? string.Empty, EditOutputFormat.Trim(), StringComparison.Ordinal);
        }
    }

    private async Task OpenEditorAsync()
    {
        ErrorText = null;
        _ = RefreshModelStatusAsync();
        await ReloadPresetsAsync(selectId: _personas.ActivePersona?.Id);
        OnPropertyChanged(nameof(PadTitle));
        IsEditorOpen = true;
    }

    private async Task ApplyToPadAsync()
    {
        if (_board.ActiveBoard is not { } board)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            AiPersona? persona = SelectedPreset?.Persona;
            if (persona is not null && IsDirty)
            {
                persona = await SaveEditedAsync(asNew: persona.IsBuiltIn);
                if (persona is null)
                {
                    return;
                }
            }

            await _personas.SetBoardPersonaAsync(board.Id, persona?.Id);
            IsEditorOpen = false;
            _notifications.Publish(
                "AI persona",
                persona is null ? $"“{board.Title}” has no AI persona now." : $"AI actions on “{board.Title}” now use the “{persona.Name}” persona.",
                ToastSeverity.Success,
                NotificationCategory.Feature);
        });
    }

    private Task SaveAsNewAsync() => RunBusyAsync(async () =>
    {
        AiPersona? saved = await SaveEditedAsync(asNew: true);
        if (saved is not null)
        {
            _notifications.Publish("AI persona", $"Saved the custom persona “{saved.Name}”.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    });

    private Task SaveChangesAsync() => RunBusyAsync(async () =>
    {
        AiPersona? saved = await SaveEditedAsync(asNew: false);
        if (saved is not null)
        {
            _notifications.Publish("AI persona", $"Updated “{saved.Name}”.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    });

    private Task DeletePresetAsync() => RunBusyAsync(async () =>
    {
        if (SelectedPreset?.Persona is not { IsBuiltIn: false } persona)
        {
            return;
        }

        await _personas.DeleteCustomPresetAsync(persona.Id);
        await ReloadPresetsAsync(selectId: _personas.ActivePersona?.Id);
        _notifications.Publish("AI persona", $"Deleted “{persona.Name}”. Pads that used it now have no persona.", ToastSeverity.Info, NotificationCategory.Feature);
    });

    /// <summary>Saves the edited fields as a custom preset (a new one, or an update of the selected custom one).</summary>
    private async Task<AiPersona?> SaveEditedAsync(bool asNew)
    {
        AiPersona edited = BuildEditedPersona();
        if (asNew)
        {
            string name = edited.Name;
            if (SelectedPreset?.Persona is { } source && string.Equals(source.Name, name, StringComparison.CurrentCultureIgnoreCase))
            {
                name = $"{name} (custom)";
            }

            edited = edited with { Id = string.Empty, Name = name };
        }

        string? problem = edited.Normalized().Validate();
        if (problem is not null)
        {
            ErrorText = problem;
            return null;
        }

        AiPersona saved = await _personas.SaveCustomPresetAsync(edited);
        await ReloadPresetsAsync(selectId: saved.Id);
        return saved;
    }

    private AiPersona BuildEditedPersona() => new()
    {
        Id = SelectedPreset?.Persona?.Id ?? string.Empty,
        Name = EditName,
        Instructions = EditInstructions,
        Tone = EditTone,
        Language = EditLanguage.Value,
        OutputFormat = EditOutputFormat,
        IsBuiltIn = SelectedPreset?.Persona?.IsBuiltIn ?? false
    };

    private async Task ReloadPresetsAsync(string? selectId)
    {
        IReadOnlyList<AiPersona> all = await _personas.GetAllPresetsAsync();
        Presets.Clear();
        Presets.Add(new AiPersonaPresetItem(null));
        foreach (AiPersona persona in all)
        {
            Presets.Add(new AiPersonaPresetItem(persona));
        }

        string? activeId = _personas.ActivePersona?.Id;
        foreach (AiPersonaPresetItem item in Presets)
        {
            item.IsUsedByPad = item.Persona?.Id == activeId;
        }

        SelectedPreset = Presets.FirstOrDefault(p => p.Persona?.Id == selectId) ?? Presets[0];
    }

    private void LoadFields(AiPersona? persona)
    {
        _editName = persona?.Name ?? string.Empty;
        _editInstructions = persona?.Instructions ?? string.Empty;
        _editTone = persona?.Tone ?? string.Empty;
        _editLanguage = LanguageOptions.FirstOrDefault(o => o.Value == (persona?.Language ?? AiPersonaLanguage.MatchInput)) ?? LanguageOptions[0];
        _editOutputFormat = persona?.OutputFormat ?? string.Empty;
        ErrorText = null;
        OnPropertyChanged(nameof(EditName));
        OnPropertyChanged(nameof(EditInstructions));
        OnPropertyChanged(nameof(EditTone));
        OnPropertyChanged(nameof(EditLanguage));
        OnPropertyChanged(nameof(EditOutputFormat));
        OnPropertyChanged(nameof(PromptPreview));
        OnPropertyChanged(nameof(IsDirty));
    }

    private void SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            ErrorText = null;
            OnPropertyChanged(nameof(PromptPreview));
            OnPropertyChanged(nameof(IsDirty));
            RefreshCommands();
        }
    }

    private async Task RefreshModelStatusAsync()
    {
        try
        {
            _modelStatus = _textAssistant is { } assistant
                ? await Task.Run(assistant.GetTextModelStatus)
                : AiTextModelStatus.Unavailable("No AI text assistant is available in this build.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _modelStatus = AiTextModelStatus.Unavailable($"The model could not be checked: {ex.Message}");
        }

        OnPropertyChanged(nameof(ModelCanRun));
        OnPropertyChanged(nameof(ModelStatusText));
    }

    private async Task RunBusyAsync(Func<Task> work)
    {
        IsBusy = true;
        try
        {
            await work();
        }
        catch (ArgumentException ex)
        {
            ErrorText = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            ErrorText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.ActiveBoard))
        {
            IsEditorOpen = false;
            _ = SyncActiveBoardAsync();
            ((AsyncRelayCommand)OpenEditorCommand).NotifyCanExecuteChanged();
        }
    }

    private async Task SyncActiveBoardAsync()
    {
        try
        {
            await _personas.SetActiveBoardAsync(_board.ActiveBoard?.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load the AI persona of the open pad.");
        }
    }

    private void OnActivePersonaChanged(object? sender, EventArgs e)
    {
        void Refresh()
        {
            OnPropertyChanged(nameof(ActivePersonaName));
            OnPropertyChanged(nameof(HasActivePersona));
            OnPropertyChanged(nameof(ChipLabel));
            OnPropertyChanged(nameof(ChipToolTip));
            OnPropertyChanged(nameof(PadTitle));
        }

        if (_deliveryBus is null)
        {
            Refresh();
        }
        else
        {
            _ = _deliveryBus.RunOnUiAsync(Refresh);
        }
    }

    private void RefreshCommands() =>
        NotifyCommands(ApplyToPadCommand, SaveAsNewCommand, SaveChangesCommand, DeletePresetCommand);

    private void Report(string context, Exception ex)
    {
        _logger.LogError(ex, "{Context} failed.", context);
        _notifications.ReportCrash(context, ex);
    }
}
