using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>
/// The settings of a chat's model (M11), shown by <c>ChatModelSettings</c> beside the model picker of the Chat card and of the
/// chat with the pad. The choices belong to the model, so both places show the same. A format, a context and a place count when
/// "Use" has loaded the model; the numbers for the answers count from the next message. Idrak judges, loads and converts.
/// </summary>
public sealed class ChatModelSettingsViewModel : ObservableObject
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(400);

    private readonly IChatModelSettingsPort _port;
    private readonly ISettingsService _settings;
    private readonly Func<ChatModelTarget> _target;
    private readonly IModelLeaseManagerPort? _models;
    private readonly Func<string?> _pickFolder;
    private readonly Action<Exception> _onError;
    private readonly ChatNumberField _temperature, _topP, _topK, _longest, _repeat, _seed;
    private ChatModelTarget _shown = new(null, false);
    private ChatModelFit? _fit;
    private ChatPlacement _placement;
    private ChatFormatRow? _chosen;
    private CancellationTokenSource? _reading;
    private CancellationTokenSource? _working;
    private bool _isFilling;
    private bool _isReading;
    private double? _percent;
    private string? _status;
    private bool _isProblem;
    private string _copyName = string.Empty;
    private string? _copyFolder;

    public ChatModelSettingsViewModel(
        IChatModelSettingsPort port, ISettingsService settings, Func<ChatModelTarget> target, IModelLeaseManagerPort? models = null, Func<string?>? pickFolder = null,
        Action<Exception>? onError = null)
    {
        _port = port;
        _settings = settings;
        _target = target;
        _models = models;
        _pickFolder = pickFolder ?? (() => ChatModelDownloads.PickFolder("Where to save the copy"));
        _onError = onError ?? (ex => System.Diagnostics.Trace.TraceWarning($"The settings of the model: {ex}"));
        Context = new ChatNumberField("Context, in tokens", "How much the model can read and write at once. More takes more memory.",
            t => ChatNumbers.Context(t, _fit?.MostContext ?? int.MaxValue, out _, out string? error) ? null : error);
        _temperature = new("Temperature", "0 always takes the likeliest word. Higher is more varied, and wrong more often.", t => ChatNumbers.Temperature(t, out _, out string? e) ? null : e);
        _topP = new("Top-p", "Chooses only among the likeliest words that together have this chance. 1 is off.", t => ChatNumbers.TopP(t, out _, out string? e) ? null : e);
        _topK = new("Top-k", "Chooses only among this many words. 0 is off; 1 always takes the likeliest, whatever the temperature.", t => ChatNumbers.TopK(t, out _, out string? e) ? null : e);
        _longest = new("Longest answer, in tokens", "An answer stops there. A token is about three quarters of an English word, less in Arabic.", t => ChatNumbers.LongestAnswer(t, out _, out string? e) ? null : e);
        _repeat = new("Repeat penalty", "Above 1 makes the model repeat itself less. 1 is off.", t => ChatNumbers.RepeatPenalty(t, out _, out string? e) ? null : e);
        _seed = new("Seed", "The same number gives the same answer to the same message again.", t => ChatNumbers.Seed(t, out _, out string? e) ? null : e);
        Answers = [_temperature, _topP, _topK, _longest, _repeat, _seed];
        _placement = new ChatPlacement(null, "Idrak chooses");
        PlacementChoices = [_placement, .. port.Placements.Select(ChatPlacement.Of)];
        Context.PropertyChanged += OnContextTyped;
        UseCommand = new AsyncRelayCommand(UseAsync, () => CanUse, _onError);
        CancelCommand = new RelayCommand(() => _working?.Cancel(), onError: _onError);
        CheckAgainCommand = new AsyncRelayCommand(CheckAgainAsync, () => !IsBusy, _onError);
        DefaultsCommand = new AsyncRelayCommand(UseDefaultsAsync, () => !IsBusy && _fit is not null, _onError);
        SaveCopyCommand = new AsyncRelayCommand(SaveCopyAsync, () => CanSaveCopy, _onError);
        PickFolderCommand = new RelayCommand(() => CopyFolder = _pickFolder() ?? CopyFolder, () => !IsBusy, _onError);
    }

    public ICommand UseCommand { get; }

    public ICommand CancelCommand { get; }

    /// <summary>Unloads the models nobody uses and reads the fit again.</summary>
    public ICommand CheckAgainCommand { get; }

    public ICommand DefaultsCommand { get; }

    public ICommand SaveCopyCommand { get; }

    public ICommand PickFolderCommand { get; }

    public ObservableCollection<ChatFormatRow> Formats { get; } = [];

    public ChatNumberField Context { get; }

    public IReadOnlyList<ChatPlacement> PlacementChoices { get; }

    public IReadOnlyList<ChatNumberField> Answers { get; }

    public string ModelName => _fit?.ModelName ?? string.Empty;

    /// <summary>The first reading: there is nothing to show yet.</summary>
    public bool ShowsSkeleton => _isReading && _fit is null;

    public bool HasFit => _fit is not null;

    /// <summary>There is only one place without a GPU.</summary>
    public bool ShowsPlacement => _fit?.IsGpu == true;

    public bool HasLoaded => _fit?.Loaded.Count > 0 && _models is not null;

    /// <summary>When the fit was read, and what took part of the memory then.</summary>
    public string ReadNote
    {
        get
        {
            if (_fit is not { } fit)
            {
                return string.Empty;
            }

            if (_isReading)
            {
                return "Checking again…";
            }

            string free = fit.FreeBytes is { } bytes ? $", {AiGuidance.FormatBytes(bytes)} free on {fit.Device}" : $", on {fit.Device}";
            return $"Idrak's estimate at {fit.ReadAt.ToString("t", CultureInfo.CurrentCulture)}{free}."
                + (fit.Loaded.Count > 0 ? $" In memory now: {string.Join(", ", fit.Loaded)}." : string.Empty);
        }
    }

    public ChatPlacement Placement
    {
        get => _placement;
        set
        {
            if (value is not null && SetProperty(ref _placement, value) && !_isFilling)
            {
                Changed();
                _ = ReadAsync(TimeSpan.Zero);
            }
        }
    }

    public bool IsAgent => _shown.IsAgent;

    // ---- a copy

    public bool CanCopyModel => _fit?.CanSaveCopy == true;

    public string CopyNote =>
        !CanCopyModel ? "Idrak can write a copy only of GGUF models. This one it converts again at every load, so a smaller format takes longer to load."
        : _chosen?.Format is not { Weights: not null } format ? "Choose a format above first."
        : $"{format.Name}, about {AiGuidance.FormatBytes(format.Bytes)}. Idrak does not say how far it is and cannot be stopped halfway: after Cancel it ends in the background, and the file is removed."
            + (format.IsMixed ? " It measures the whole model first, which can take much longer." : string.Empty);

    public string KeptNote => _fit?.Kept is not { } kept ? string.Empty
        : $"Idrak also keeps the GGUF models it converted, so that they load quickly the next time: now {kept.Files} {(kept.Files == 1 ? "file" : "files")}"
            + $"{(kept.Files == 0 ? string.Empty : $", {AiGuidance.FormatBytes(kept.Bytes)}")}, in {kept.Folder}. It takes at most half of the free disk space and removes the oldest by itself.";

    public string CopyName
    {
        get => _copyName;
        set
        {
            if (SetProperty(ref _copyName, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    /// <summary>Null: beside Idrak's other models.</summary>
    public string? CopyFolder
    {
        get => _copyFolder;
        private set
        {
            if (SetProperty(ref _copyFolder, value))
            {
                OnPropertyChanged(nameof(CopyPlace));
            }
        }
    }

    public string CopyPlace => _copyFolder ?? "With Idrak's other models";

    // ---- what runs

    public bool IsBusy => _working is not null;

    /// <summary>0 to 100; null while Idrak does not say.</summary>
    public double? Percent
    {
        get => _percent;
        private set
        {
            if (SetProperty(ref _percent, value))
            {
                OnPropertyChanged(nameof(IsWaiting));
            }
        }
    }

    public bool IsWaiting => IsBusy && _percent is null;

    /// <summary>How it goes or how it ended, or null.</summary>
    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool IsProblem
    {
        get => _isProblem;
        private set => SetProperty(ref _isProblem, value);
    }

    /// <summary>What is chosen differs from what the chat uses.</summary>
    public bool CanUse => !IsBusy && _fit is not null && Context.Error is null && Wanted != Saved.Load;

    public bool CanSaveCopy => !IsBusy && CanCopyModel && _chosen?.Format.Weights is not null && !string.IsNullOrWhiteSpace(_copyName);

    private ChatModelSettings Saved => ChatModelChoices.Of(_settings.Current, _fit?.ModelPath);

    // The default typed by hand is still the default.
    private int? WantedContext => ChatNumbers.Context(Context.Text, _fit?.MostContext ?? int.MaxValue, out int? tokens, out _) && tokens != _fit?.DefaultContext ? tokens : null;

    private ChatLoadSettings Wanted => new(_chosen?.Format.Weights, WantedContext, _placement.Name);

    /// <summary>The panel opens: the fit is read as it is now.</summary>
    public async Task OpenAsync()
    {
        ChatModelTarget target = _target();
        if (IsBusy)
        {
            return; // it shows how far that is
        }

        if (target != _shown)
        {
            _fit = null;
            _chosen = null;
            Formats.Clear();
        }

        _shown = target;
        Say(null);
        await ReadAsync(TimeSpan.Zero, fills: true);
    }

    /// <summary>The panel closes. A load or a copy goes on.</summary>
    public async Task CloseAsync()
    {
        _reading?.Cancel();
        await SaveAnswersAsync();
    }

    /// <summary>The chosen format. It is used only after "Use".</summary>
    public ChatFormatRow? Chosen
    {
        get => _chosen;
        set
        {
            if (value is not null && SetProperty(ref _chosen, value)) // a list that is filled again says null
            {
                CopyName = value.Format.Weights is null || _fit is null ? string.Empty : $"{_fit.ModelName}-{value.Format.Name}";
                Changed();
            }
        }
    }

    /// <summary>Saves the numbers for the answers. While one of them is wrong nothing is saved, and it says why.</summary>
    public async Task SaveAnswersAsync()
    {
        if (_fit is not { } fit || Answers.Any(a => a.Error is not null))
        {
            return;
        }

        _ = ChatNumbers.Temperature(_temperature.Text, out float? temperature, out _);
        _ = ChatNumbers.TopP(_topP.Text, out float? topP, out _);
        _ = ChatNumbers.TopK(_topK.Text, out int? topK, out _);
        _ = ChatNumbers.LongestAnswer(_longest.Text, out int? longest, out _);
        _ = ChatNumbers.RepeatPenalty(_repeat.Text, out float? repeat, out _);
        _ = ChatNumbers.Seed(_seed.Text, out int? seed, out _);
        var typed = new ChatAnswerSettings { Temperature = temperature, TopP = topP, TopK = topK, LongestAnswer = longest, RepeatPenalty = repeat, Seed = seed };
        ChatModelSettings saved = Saved;
        if (typed != (IsAgent ? saved.AgentAnswers : saved.Answers))
        {
            await SaveAsync(fit.ModelPath, IsAgent ? saved with { AgentAnswers = typed } : saved with { Answers = typed });
        }
    }

    private Task SaveAsync(string modelPath, ChatModelSettings chosen) => _settings.SaveAsync(ChatModelChoices.With(_settings.Current, modelPath, chosen));

    // ---------------------------------------------------------------- the fit

    private void OnContextTyped(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatNumberField.Text) && !_isFilling)
        {
            Changed();
            if (Context.Error is null)
            {
                _ = ReadAsync(TypingPause);
            }
        }
        else if (e.PropertyName == nameof(ChatNumberField.Error))
        {
            Refresh();
        }
    }

    private async Task ReadAsync(TimeSpan after, bool fills = false)
    {
        _reading?.Cancel();
        using var reading = new CancellationTokenSource();
        _reading = reading;
        try
        {
            await Task.Delay(after, reading.Token);
            SetReading(true);
            ChatLoadSettings load = Wanted;
            if (fills)
            {
                // The saved choice is known once the path is: the model from Settings has none here.
                load = ChatModelChoices.Of(_settings.Current, _shown.Path ?? _fit?.ModelPath).Load;
            }

            AiResult<ChatModelFit> read = await _port.ReadAsync(_shown, load.Context, load.Placement, reading.Token);
            if (fills && read.Value is { } first && ChatModelChoices.Of(_settings.Current, first.ModelPath).Load is var saved && (saved.Context, saved.Placement) != (load.Context, load.Placement))
            {
                read = await _port.ReadAsync(_shown, saved.Context, saved.Placement, reading.Token);
            }

            reading.Token.ThrowIfCancellationRequested();
            if (read.Value is { } fit)
            {
                Show(fit, fills);
            }
            else
            {
                Say(read.Message, isProblem: true);
            }
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
            // A newer reading takes its place, or the panel closed.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say(ex.Message, isProblem: true);
            _onError(ex);
        }
        finally
        {
            if (_reading == reading)
            {
                _reading = null;
                SetReading(false);
            }
        }
    }

    private void SetReading(bool isReading)
    {
        _isReading = isReading;
        OnPropertyChanged(nameof(ShowsSkeleton));
        OnPropertyChanged(nameof(ReadNote));
    }

    private void Show(ChatModelFit fit, bool fills)
    {
        _fit = fit;
        ChatModelSettings saved = Saved;
        string? chosen = fills ? saved.Load.Weights : _chosen?.Format.Weights;
        if (fills)
        {
            Fill(saved);
        }

        Formats.Clear();
        foreach (WeightFormat format in fit.Formats)
        {
            Formats.Add(new ChatFormatRow(format, format.Weights == saved.Load.Weights));
        }

        string? name = !fills && _copyName.Length > 0 ? _copyName : null; // may be typed by the user
        string? said = _status;
        bool wasProblem = _isProblem;
        Chosen = Formats.FirstOrDefault(f => f.Format.Weights == chosen) ?? Formats.FirstOrDefault();
        CopyName = name ?? _copyName;
        Say(said, wasProblem);
        Context.Recheck();
        OnPropertyChanged(string.Empty);
        Refresh();
    }

    private void Fill(ChatModelSettings saved)
    {
        _isFilling = true;
        try
        {
            Context.Usual = Text(_fit!.DefaultContext);
            Context.Text = Text(saved.Load.Context);
            Placement = PlacementChoices.FirstOrDefault(p => p.Name == saved.Load.Placement) ?? PlacementChoices[0];
            ChatAnswerSettings answers = IsAgent ? saved.AgentAnswers : saved.Answers, usual = _port.Defaults(IsAgent, _settings.Current.EnableThinkingReasoningCards);
            Set(_temperature, answers.Temperature, usual.Temperature);
            Set(_topP, answers.TopP, usual.TopP);
            Set(_topK, answers.TopK, usual.TopK);
            Set(_longest, answers.LongestAnswer, usual.LongestAnswer);
            Set(_repeat, answers.RepeatPenalty, usual.RepeatPenalty);
            Set(_seed, answers.Seed, usual.Seed);
        }
        finally
        {
            _isFilling = false;
        }

        _longest.Usual = _longest.Usual.Length > 0 ? _longest.Usual : "what is left";
        _seed.Usual = _seed.Usual.Length > 0 ? _seed.Usual : "random";

        static void Set(ChatNumberField field, IFormattable? own, IFormattable? usual) => (field.Text, field.Usual) = (Text(own), Text(usual));

        static string Text(IFormattable? number) => number?.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private async Task CheckAgainAsync()
    {
        if (_models is { } models)
        {
            await Task.Run(() => models.UnloadIdleModelsAsync());
        }

        await ReadAsync(TimeSpan.Zero);
    }

    // ---------------------------------------------------------------- loading and copying

    private async Task UseAsync()
    {
        if (_fit is not { } fit || !CanUse)
        {
            return;
        }

        ChatLoadSettings wanted = Wanted;
        string name = _chosen!.Title;
        AiResult<string>? used = await RunAsync(
            $"Loading {name}…",
            (progress, ct) => _port.UseAsync(_shown, fit.ModelPath, wanted, progress, ct));
        if (used is { IsSuccess: true })
        {
            Say($"{name} is loaded and in use.");
        }

        await ReadAsync(TimeSpan.Zero);
    }

    private async Task SaveCopyAsync()
    {
        if (_fit is not { } fit || _chosen?.Format is not { Weights: { } weights } format)
        {
            return;
        }

        var request = new ModelCopyRequest(fit.ModelPath, weights, _copyName, _copyFolder, format.Bytes);
        AiResult<string>? saved = await RunAsync($"Writing the copy in {format.Name}…", (_, ct) => _port.SaveCopyAsync(request, ct));
        if (saved is { IsSuccess: true })
        {
            Say($"Saved as {saved.Value}. It is in the list of models now.");
        }

        await ReadAsync(TimeSpan.Zero);
    }

    private async Task<AiResult<string>?> RunAsync(string doing, Func<IProgress<double>, CancellationToken, Task<AiResult<string>>> work)
    {
        using var working = new CancellationTokenSource();
        _working = working;
        Percent = null;
        Say(doing);
        Refresh();
        var progress = new Progress<double>(part =>
        {
            if (_working == working && part > 0)
            {
                Percent = part * 100;
            }
        });
        try
        {
            AiResult<string> result = await Task.Run(() => work(progress, working.Token));
            if (!result.IsSuccess)
            {
                Say(result.Message, isProblem: !working.IsCancellationRequested);
            }

            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say(ex.Message, isProblem: true);
            _onError(ex);
            return null;
        }
        finally
        {
            _working = null;
            Percent = null;
            Refresh();
        }
    }

    // The model that is loaded stays until the next message, which loads it as Idrak chooses.
    private async Task UseDefaultsAsync()
    {
        if (_fit is not { } fit)
        {
            return;
        }

        ChatModelSettings saved = Saved;
        bool loadsAgain = !saved.Load.IsDefault;
        await SaveAsync(fit.ModelPath, IsAgent ? saved with { Load = new(), AgentAnswers = new() } : saved with { Load = new(), Answers = new() });
        CopyFolder = null;
        await ReadAsync(TimeSpan.Zero, fills: true);
        Say(loadsAgain ? "Back to the defaults. The next message loads the model again." : "Back to the defaults.");
    }

    private void Say(string? words, bool isProblem = false) => (Status, IsProblem) = (words, isProblem);

    private void Changed()
    {
        if (!IsBusy)
        {
            Say(null);
        }

        Refresh();
    }

    private void Refresh()
    {
        foreach (string name in (string[])[nameof(CanUse), nameof(CanSaveCopy), nameof(CopyNote), nameof(IsBusy), nameof(IsWaiting)])
        {
            OnPropertyChanged(name);
        }

        foreach (ICommand command in (ICommand[])[UseCommand, CheckAgainCommand, DefaultsCommand, SaveCopyCommand, PickFolderCommand])
        {
            (command as INotifyCanExecute)?.NotifyCanExecuteChanged();
        }
    }
}
