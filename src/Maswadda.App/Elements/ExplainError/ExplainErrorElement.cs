using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>Explain Error: paste an error, and the model writes its likely cause and what to try.</summary>
public sealed class ExplainErrorElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.ExplainError;
    public override string DisplayName => "Explain Error";
    public override IReadOnlyList<string> OtherNames => ["exception", "stack trace", "bug", "crash", "debug", "ai", "خطأ", "شرح خطأ", "استثناء"];
    public override string Description => "Paste an error or a stack trace: the AI model on this computer writes the likely cause and what to try";
    public override string BadgeColor => "#E11D48";
    public override string IconKey => "IconElementExplainError";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 15;
    public override Size DefaultSize => new(360, 280);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/ExplainError/ExplainErrorElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ExplainErrorElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new ExplainErrorElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new ExplainErrorElementViewModel(this, model, services);
}

/// <summary>
/// The Explain Error card. The answer comes from the Checker's service (C2) and is stored with the error. The text can hold a
/// password, so nothing here writes it, or what an exception says about it, to a log.
/// </summary>
public sealed class ExplainErrorElementViewModel : CoreElementViewModel<ExplainErrorElementCore>
{
    private const string Feature = "Explain Error";
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(400);

    private readonly CodeTaskChecker? _checker;
    private CancellationTokenSource? _running;
    private AnswerPreview? _preview;
    private string? _explaining;
    private string? _failure;
    private bool _isTyped;
    private bool _isChanged;
    private IReadOnlyList<ErrorPlace> _places = [];
    private int _look;

    public ExplainErrorElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _checker = GetAppService<CodeTaskChecker>();
        ModelChoice = new ChatModelChoiceViewModel(GetAppService<ChatModelListing>(), feature: AiFeatureId.CodeChecker);
        ModelChoice.PropertyChanged += OnModelChosen;
        PropertyChanged += OnSelfChanged;
        ExplainCommand = new AsyncRelayCommand(ExplainAsync, () => HasError && !IsWriting, OnError);
        StopCommand = new RelayCommand(Stop, onError: OnError);
        PasteCommand = new AsyncRelayCommand<PastedError>(PasteAsync, onError: OnError, allowReentrancy: true);
        ToggleArabicCommand = new AsyncRelayCommand(ToggleArabicAsync, onError: OnError);
        OpenPlaceCommand = new AsyncRelayCommand<ErrorPlace>(OpenAsync, onError: OnError);
        CopyCommand = new RelayCommand<object>(code => CopyText(code as string, "The code"), onError: OnError);
    }

    public ChatModelChoiceViewModel ModelChoice { get; }

    public ICommand ExplainCommand { get; }

    /// <summary>Ends the answer; what is written stays.</summary>
    public ICommand StopCommand { get; }

    /// <summary>Takes a pasted error in and explains it at once.</summary>
    public ICommand PasteCommand { get; }

    public ICommand ToggleArabicCommand { get; }

    /// <summary>Opens a file the error names as a Code card. Only then is it read, and no model gets it.</summary>
    public ICommand OpenPlaceCommand { get; }

    /// <summary>Copies the code of a block in the answer.</summary>
    public ICommand CopyCommand { get; }

    public string ErrorText
    {
        get => ElementCore.Data.ErrorText;
        set
        {
            if (value != ElementCore.Data.ErrorText)
            {
                _isChanged = true;
                _isTyped |= !ElementCore.HasError;
                ElementCore.SetError(value);
                OnPropertyChanged();
                NotifyAnswer();
                _ = LookForFilesAsync(TypingPause);
            }
        }
    }

    public bool HasError => ElementCore.HasError;

    public bool IsWriting => _running is not null;

    /// <summary>The model is being loaded or reads the error.</summary>
    public bool IsWaiting => IsWriting && _preview is not { HasText: true };

    /// <summary>The answer, also while it is written.</summary>
    public string ShownAnswer => IsWriting ? _preview?.Text ?? string.Empty : ElementCore.Data.Answer;

    public bool HasShownAnswer => ShownAnswer.Length > 0;

    public FlowDirection AnswerDirection => ScriptDriftGuard.IsPrimarilyArabic(ShownAnswer) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>Why there is no answer, such as a missing model.</summary>
    public string? Failure
    {
        get => _failure;
        private set => SetProperty(ref _failure, value);
    }

    public string? Note => IsWriting || !ElementCore.HasAnswer ? null
        : (ElementCore.Data.IsStopped, AnswerDirection == FlowDirection.RightToLeft) switch
        {
            (false, false) => "A guess from the text of the error",
            (false, true) => "تخمين من نص الخطأ",
            (true, false) => "Stopped. A guess from the text of the error",
            (true, true) => "توقّفت الكتابة. تخمين من نص الخطأ"
        };

    /// <summary>The error has no answer yet, or was changed after it.</summary>
    public bool CanExplain => HasError && !IsWriting && (!ElementCore.HasAnswer || _isChanged);

    /// <summary>There is something below the error, so the error takes less room.</summary>
    public bool ShowsAnswerPart => IsWriting || ElementCore.HasAnswer || Failure is not null;

    /// <summary>The files the error names that are on this PC.</summary>
    public IReadOnlyList<ErrorPlace> Places
    {
        get => _places;
        private set => SetProperty(ref _places, value);
    }

    /// <summary>The last look for them, for tests.</summary>
    public Task Looking { get; private set; } = Task.CompletedTask;

    protected override string ContentName => ElementCore.HasAnswer ? "the error and its answer" : "the error";

    protected override string? ClearNote => "The model stays.";

    protected override string? EmptyContent => ElementCore.Emptied();

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        base.ApplyBoardSettings(settings);
        _ = ListModelsAsync(withFits: false);
    }

    protected override void OnCoreReloaded()
    {
        if (_running is not null && ElementCore.Data.ErrorText != _explaining)
        {
            End(); // an undo or another change of the card took the error away
        }

        _isTyped = _isChanged = false;
        Failure = null;
        if (ElementCore.Data.ModelPath is { } path)
        {
            ModelChoice.Keep(path, ElementCore.Data.ModelName);
        }
        else
        {
            ModelChoice.Selected = ModelChoice.Options[0];
        }

        OnPropertyChanged(nameof(ErrorText));
        NotifyAnswer();
        _ = LookForFilesAsync(TimeSpan.Zero);
    }

    protected override void StopWork()
    {
        base.StopWork();
        End();
        Failure = null;
    }

    protected override void OnDisposing()
    {
        End();
        _look++;
        base.OnDisposing();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("error.explain", ElementCore.HasAnswer ? "Explain Again" : "Explain", ExplainCommand, ActionGroups.Element, 0, ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Writes the likely cause and what to try. It replaces the answer that is there");
        actions.Add(new ActionDescriptor("error.arabic", "Answer in Arabic", ToggleArabicCommand)
        {
            Group = ActionGroups.Element, Order = 1, Placement = ActionPlacement.ContextMenu, IsChecked = ElementCore.AnswersInArabic, IsEnabled = !IsHeld,
            ToolTip = "On by itself when you write a question in Arabic beside the error"
        });
    }

    // ---------------------------------------------------------------- the answer

    // What the user typed before the first paste, such as a question, stays with it. Later a new paste is a new error.
    private async Task PasteAsync(PastedError? pasted)
    {
        if (pasted is null || string.IsNullOrWhiteSpace(pasted.Text))
        {
            return;
        }

        string text = _isTyped && !IsWriting && !ElementCore.HasAnswer ? pasted.Whole : pasted.Text;
        End();
        ElementCore.Replace(text);
        OnCoreReloaded();
        // A long text is laid out first, so that it, the saving and the request are not one long stop of the window.
        await Dispatcher.Yield(DispatcherPriority.Background);
        await PersistAsync();
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (ErrorText.Length > 0 && !IsWriting && !IsDisposed)
        {
            await ExplainAsync();
        }
    }

    public async Task ExplainAsync()
    {
        if (!HasError || IsHeld)
        {
            return;
        }

        End();
        using var running = new CancellationTokenSource();
        using var preview = new Follow(this, new AnswerPreview(Feature, DeliveryBus, _ => running.Cancel()));
        (_running, _preview, _explaining, _isChanged, _isTyped) = (running, preview.Answer, ErrorText, false, false);
        Failure = null;
        NotifyAnswer();

        (string text, bool inArabic, string? model) = (ErrorText, ElementCore.AnswersInArabic, ModelChoice.SelectedPath);
        string? answer = null;
        string? failure = null;
        bool isStopped = false;
        try
        {
            AiResult<CodeModelReply> reply = _checker is null
                ? AiResult<CodeModelReply>.Fail("The local AI layer (Idrak) is not installed.")
                : await Task.Run(() => _checker.ExplainErrorAsync(text, inArabic, model, running.Token, preview.Answer), CancellationToken.None);
            answer = reply.Value?.Text;
            failure = reply.IsSuccess ? null : reply.Message ?? "The model gave no answer.";
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            (answer, isStopped) = (preview.Answer.Text.Trim(), true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.LogError("Explain Error failed: {Error}", ex.GetType().Name); // not its message: that can quote the text
            failure = "The model could not answer.";
        }

        if (_running != running || IsDisposed)
        {
            return; // another error, a clear or an undo came between
        }

        (_running, _preview, _explaining) = (null, null, null);
        Failure = failure;
        if (!string.IsNullOrWhiteSpace(answer))
        {
            ElementCore.SetAnswer(answer, isStopped);
            NotifyAnswer();
            await PersistAsync();
        }

        NotifyAnswer();
    }

    private void Stop()
    {
        _preview?.Close();
        _running?.Cancel();
    }

    /// <summary>Drops a running answer.</summary>
    private void End()
    {
        CancellationTokenSource? running = _running;
        (_running, _preview, _explaining) = (null, null, null);
        running?.Cancel();
        if (running is not null)
        {
            NotifyAnswer();
        }
    }

    private void NotifyAnswer()
    {
        Notify(nameof(HasError), nameof(IsWriting), nameof(IsWaiting), nameof(ShownAnswer), nameof(HasShownAnswer), nameof(AnswerDirection), nameof(Note), nameof(CanExplain), nameof(ShowsAnswerPart));
        RaiseCanExecute(ExplainCommand);
    }

    private async Task ToggleArabicAsync()
    {
        bool again = IsWriting || ElementCore.HasAnswer;
        await ApplyAsync(core => core.SetLanguage(!core.AnswersInArabic), reload: false);
        if (again)
        {
            await ExplainAsync();
        }
    }

    // ---------------------------------------------------------------- the model

    private void OnSelfChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsSelected) && IsSelected)
        {
            _ = ListModelsAsync(withFits: true);
        }
    }

    private void OnModelChosen(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatModelChoiceViewModel.SelectedPath) && ModelChoice.SelectedPath != ElementCore.Data.ModelPath)
        {
            Failure = null;
            NotifyAnswer();
            _ = KeepModelAsync(ModelChoice.SelectedPath, ModelChoice.SelectedPath is null ? null : ModelChoice.Selected.Name);
        }
    }

    private async Task KeepModelAsync(string? path, string? name)
    {
        try
        {
            await ApplyAsync(core => core.SetModel(path, name), reload: false);
            await ModelChoice.UnloadOthersAsync(GetAppService<IModelLeaseManagerPort>(), OnError);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnError(ex);
        }
    }

    private async Task ListModelsAsync(bool withFits)
    {
        try
        {
            await ModelChoice.ListAsync(withFits);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnError(ex);
        }
    }

    // ---------------------------------------------------------------- the files it names

    private Task LookForFilesAsync(TimeSpan after) => Looking = LookAsync(after, ++_look);

    private async Task LookAsync(TimeSpan after, int look)
    {
        await Task.Delay(after);
        if (look != _look)
        {
            return;
        }

        string text = ErrorText;
        IReadOnlyList<ErrorPlace> found = await Task.Run(() => (IReadOnlyList<ErrorPlace>)[.. ExplainErrorElementCore.PlacesIn(text).Where(p => QuickDisk.FileExists(p.Path))]);
        await DeliveryBus.RunOnUiAsync(() =>
        {
            if (look == _look)
            {
                Places = found;
            }

            return Task.CompletedTask;
        });
    }

    private async Task OpenAsync(ErrorPlace? place)
    {
        if (place is null || Host is not BoardViewModel board || CodeFileCards.Show(board, place.Path))
        {
            return;
        }

        string name = System.IO.Path.GetFileName(place.Path);
        long limit = ItemCaptureService.TextLimit(GetAppService<ISettingsService>()?.Current);
        TextFileRead file;
        try
        {
            file = await FolderDisk.RunAsync(() => FolderDisk.Instance.ReadText(place.Path, limit, CancellationToken.None)).WaitAsync(FolderDisk.Patience);
        }
        catch (TimeoutException)
        {
            file = new TextFileRead(TextFileProblem.Unreadable, string.Empty, null, $"{name} can't be read: the disk does not answer.");
        }

        if (file is { Problem: TextFileProblem.None, Format: { } format })
        {
            await CodeFileCards.AddAsync(board, Model, name, place.Path, file.Text, format);
        }
        else
        {
            Notifications.Publish("Could Not Open", file.Message, ToastSeverity.Warning);
        }
    }

    private void OnError(Exception ex)
    {
        Logger.LogError("Explain Error failed: {Error}", ex.GetType().Name);
        Notifications.Publish(Feature, "That did not work. Try again.", ToastSeverity.Warning);
    }

    /// <summary>Shows the preview on the card until it is disposed.</summary>
    private sealed class Follow : IDisposable
    {
        private readonly ExplainErrorElementViewModel _card;

        public Follow(ExplainErrorElementViewModel card, AnswerPreview answer)
        {
            (_card, Answer) = (card, answer);
            answer.PropertyChanged += OnChanged;
        }

        public AnswerPreview Answer { get; }

        public void Dispose()
        {
            Answer.Close();
            Answer.PropertyChanged -= OnChanged;
        }

        private void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AnswerPreview.Text) && _card._preview == Answer)
            {
                _card.Notify(nameof(IsWaiting), nameof(ShownAnswer), nameof(HasShownAnswer), nameof(AnswerDirection));
            }
        }
    }
}
