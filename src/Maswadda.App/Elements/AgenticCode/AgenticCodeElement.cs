using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Checker;
using Maswadda.App.ProjectFolders;
using Maswadda.App.StagedWriting;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Workspaces;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>A coding agent on the pad: it does a job in a safe copy of a folder, and the user applies or discards the changes.</summary>
public sealed class AgenticCodeElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.AgenticCode;
    public override string DisplayName => "Agentic Code";
    public override string? SettingsKey => nameof(AppSettings.DefaultAgentCommand);
    public override IReadOnlyList<string> OtherNames => ["agent", "coding agent", "claude", "fix", "برمجة", "وكيل برمجة"];
    public override string Description => "Gives a coding job to your agent, or to a model on this PC. It works in a safe copy, Maswadda runs the tests, and you apply or discard the changes";
    public override string BadgeColor => "#7C3AED";
    public override string IconKey => "IconElementAgenticCode";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 17;
    public override Size DefaultSize => new(440, 360);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/AgenticCode/AgenticCodeElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => AgenticCodeElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new AgenticCodeElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new AgenticCodeElementViewModel(this, model, services);
}

/// <summary>A card with a line into this one, offered as part of the job.</summary>
public sealed class JobPartViewModel(CanvasItemViewModel card, bool isAdded) : ObservableObject
{
    private bool _isAdded = isAdded;

    public CanvasItemViewModel Card { get; } = card;

    public string Title => Card.Title;

    public bool IsAdded
    {
        get => _isAdded;
        set => SetProperty(ref _isAdded, value);
    }
}

/// <summary>A changed file in the list. Its difference is made when it is opened.</summary>
public sealed class ChangedFileViewModel(string path, string counts, StagedFileDiff? diff)
{
    public string Path { get; } = path;

    public string Counts { get; } = counts;

    /// <summary>Null after the run is over: the card does not store it.</summary>
    public StagedFileDiff? Diff { get; } = diff;

    public string? Warning => Diff?.CredentialReason is { } reason ? "Not shown: " + reason : null;
}

/// <summary>
/// The job, the steps, the differences and the two decisions. Only the buttons of the card start or change something: loading, pasting,
/// undo and copying change only the text. The run itself is in <see cref="AgenticCodeRuns"/>, so it goes on while another pad is open.
/// </summary>
public sealed class AgenticCodeElementViewModel : CoreElementViewModel<AgenticCodeElementCore>
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(200);

    private readonly HashSet<Guid> _added = [];
    private readonly ChatModelOption _agentOption = new(null, "Your agent", string.Empty);
    private BoardViewModel? _board;
    private ISettingsService? _settings;
    private AgenticCodeRun? _run;
    private CodeRunView? _view;
    private ChangedFileViewModel? _selectedFile;
    private string? _notice;
    private string? _lastPrompt;
    private string _message = string.Empty;
    private bool _wantsDraft;
    private bool _isStarting;
    private bool _isDeciding;
    private bool _isReadingFile;

    public AgenticCodeElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ModelChoice = new ChatModelChoiceViewModel(GetAppService<ChatModelListing>()?.WithCoders, _agentOption, CodeModelTrials.Of);
        ModelChoice.PropertyChanged += OnWorkerChosen;
        RunCommand = Command(RunAsync, () => CanRun);
        StopCommand = Command(StopAsync, () => IsBusy, allowReentrancy: true);
        FinishCommand = Command(() => { _run?.Finish(); return Task.CompletedTask; }, () => CanFinish);
        SendCommand = Command(SendAsync, () => IsOpen);
        ApplyCommand = Command(ApplyAsync, () => CanDecide && Files.Count > 0);
        DiscardCommand = Command(DiscardAsync, () => CanDecide);
        ChooseFolderCommand = Command(ChooseFolderAsync, () => IsIdle && !IsHeld);
        CopyJobCommand = Command(CopyJobAsync, () => _lastPrompt is not null || !ElementCore.IsEmpty);
        CopyStepsCommand = new RelayCommand<System.Collections.IList>(
            lines => CopyText(string.Join(Environment.NewLine, lines is { Count: > 0 } ? Steps.Where(s => lines.Contains(s)) : Steps), "The steps"), onError: OnError);
    }

    public ICommand RunCommand { get; }

    /// <summary>Ends the agent, the tests and all they started.</summary>
    public ICommand StopCommand { get; }

    /// <summary>The agent is done: look at the changes and run the tests.</summary>
    public ICommand FinishCommand { get; }

    /// <summary>A note while it works, the next request after it.</summary>
    public ICommand SendCommand { get; }

    public ICommand ApplyCommand { get; }

    public ICommand DiscardCommand { get; }

    public ICommand ChooseFolderCommand { get; }

    public ICommand CopyJobCommand { get; }

    public ICommand CopyStepsCommand { get; }

    // ---------------------------------------------------------------- what is shown

    public string JobText
    {
        get => ElementCore.Data.Job;
        set
        {
            if (value == ElementCore.Data.Job || IsHeld || !IsIdle)
            {
                return;
            }

            ElementCore.Data.Job = value;
            Notice = null;
            Notify(nameof(JobText), nameof(CanRun), nameof(CanShowRun));
            RaiseCanExecute(RunCommand);
        }
    }

    /// <summary>The first line, over the steps.</summary>
    public string JobLine => ElementCore.Job.Split('\n')[0].Trim();

    /// <summary>The note, or the next request.</summary>
    public string Message
    {
        get => _message;
        set => SetProperty(ref _message, value ?? string.Empty);
    }

    public string MessageHint => IsBusy ? "Add a note" : "What next?";

    public IReadOnlyList<JobPartViewModel> Parts { get; private set; } = [];

    public bool HasParts => Parts.Count > 0;

    /// <summary>The command name of the agent, from the pad or from Settings.</summary>
    private string Agent => CliAgent.For(_board?.AgentCommand, _settings?.Current.DefaultAgentCommand);

    /// <summary>The user's own agent, the default, or an installed model.</summary>
    public ChatModelChoiceViewModel ModelChoice { get; }

    public bool CanChooseWorker => IsIdle && IsMine;

    private string? ModelName => ModelChoice.SelectedPath is null ? null : ModelChoice.Selected.Name ?? ModelChoice.Selected.Label;

    public string WorkerName => _run is { IsOpen: true } run ? run.WorkerName : ModelName ?? CliAgent.Label(Agent);

    /// <summary>Where the code goes, in plain words.</summary>
    public string WorkerNote => ModelName is { } model
        ? $"{model} works on this PC, so your code stays here. In our small test: {CodeModelTrials.Of(model)}. Look at every change before you apply it."
        : $"{WorkerName} gets this job and can read the whole copy, so your code goes to its service.";

    /// <summary>The folder it works on a copy of; null: a draft around the code of a joined card, or nothing yet.</summary>
    private string? Folder => _wantsDraft ? null : ElementCore.Data.Folder ?? _board?.ProjectFolder;

    public string FolderName => Folder is { } folder ? Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : folder
        : UsesDraft ? "Draft project" : "Choose a folder";

    public string FolderText => Folder is { } folder ? $"Works in a safe copy of {folder}"
        : UsesDraft ? "Works in a draft project around the code of the joined card" : "Choose the folder it works on. It gets a safe copy of it";

    private CodeElementViewModel? DraftCard => _run is null || !_run.IsOpen ? Parts.Select(p => p.Card).OfType<CodeElementViewModel>().FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.TextContent)) : null;

    private bool UsesDraft => Folder is null && DraftCard is not null;

    public IReadOnlyList<ActionDescriptor> FolderChoices
    {
        get
        {
            List<ActionDescriptor> choices = [];
            if (_board is { } board)
            {
                if (board.ProjectFolder is { Length: > 0 } pad)
                {
                    choices.Add(Choice("pad", "This Pad's Folder", pad, null, !_wantsDraft && ElementCore.Data.Folder is null));
                }

                foreach (string folder in ProjectFolderOrder.For(board, [this], CheckerCardSources.FolderShortcutPaths(board.Items)).Where(f => !string.Equals(f, board.ProjectFolder?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)).Take(8))
                {
                    choices.Add(Choice(folder, Path.GetFileName(folder), folder, folder, !_wantsDraft && string.Equals(folder, ElementCore.Data.Folder, StringComparison.OrdinalIgnoreCase)));
                }

                if (DraftCard is { } card)
                {
                    choices.Add(new ActionDescriptor("agentic.draft", $"Draft Project of \"{card.Title}\"", Command(() => SetFolderAsync(null, draft: true))) { IsChecked = UsesDraft });
                }
            }

            choices.Add(new ActionDescriptor("agentic.choose", "Choose Folder…", ChooseFolderCommand) { IconKey = "IconFolder" });
            return choices;

            ActionDescriptor Choice(string id, string label, string path, string? stored, bool isChecked) =>
                new("agentic.folder." + id, label, Command(() => SetFolderAsync(stored))) { ToolTip = path, IsChecked = isChecked };
        }
    }

    /// <summary>The newest steps, at most <see cref="AgenticCodeRun.MaxSteps"/>.</summary>
    public EnvironmentOutputLines Steps { get; } = [];

    public IReadOnlyList<ChangedFileViewModel> Files { get; private set; } = [];

    public ChangedFileViewModel? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetProperty(ref _selectedFile, value))
            {
                Reading = ReadDifferenceAsync(value);
            }
        }
    }

    public IReadOnlyList<DiffLineViewModel> DiffLines { get; private set; } = [];

    public bool HasDiff => SelectedFile?.Diff is not null;

    public bool IsReadingFile
    {
        get => _isReadingFile;
        private set => SetProperty(ref _isReadingFile, value);
    }

    public CodeRunPhase? Phase => _view?.Phase;

    /// <summary>There is a safe copy.</summary>
    public bool IsOpen => _run is { IsOpen: true };

    public bool IsIdle => !IsOpen && !_isStarting;

    public bool IsBusy => _run is { IsBusy: true };

    public bool IsWorking => Phase == CodeRunPhase.Working;

    public bool IsWaiting => IsBusy && !IsWorking;

    public bool IsReady => IsOpen && Phase == CodeRunPhase.Ready;

    public bool CanFinish => IsWorking && _run is { EndsByUser: true };

    public bool CanDecide => IsReady && !_isDeciding && IsMine;

    /// <summary>The copy or the model is not ready yet.</summary>
    public bool IsLoading => _run is { IsLoading: true };

    /// <summary>The steps matter while it works; after that the files do.</summary>
    public bool ShowsSteps => Steps.Count > 0 && (IsBusy || Files.Count == 0);

    public bool ShowsFiles => Files.Count > 0 && !IsWorking;

    public string ApplyLabel => _run is { IsDraft: true } ? "Add as Code Cards" : "Apply";

    /// <summary>What happens now, or how it went. The tests in it are those that Maswadda ran.</summary>
    public string Status => IsBusy ? _view?.Status ?? $"{WorkerName} works…" : _view?.Status ?? Summary?.Line ?? string.Empty;

    public bool HasStatus => Status.Length > 0;

    public bool HasFailed => !IsBusy && Summary is { TestsFailed: true };

    public string Warnings => IsBusy ? string.Empty : string.Join('\n', Summary?.Warnings ?? []);

    public bool HasWarnings => Warnings.Length > 0;

    public string? FailedTests => !IsBusy && _view is { TestFailures.Count: > 0 } view ? string.Join('\n', view.TestFailures) : null;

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

    public bool CanShowRun => IsIdle && ElementCore.Job.Length > 0 && IsMine && Runs is not null;

    public bool CanRun => CanShowRun;

    /// <summary>Following the run, for tests.</summary>
    public Task Following { get; private set; } = Task.CompletedTask;

    /// <summary>Making the lines of the opened file, for tests.</summary>
    public Task Reading { get; private set; } = Task.CompletedTask;

    protected override string ContentName => "its job and the last result";

    protected override string? ClearNote => IsOpen ? "The agent is stopped and its safe copy is removed. Your folder isn't touched." : "Your folder isn't touched.";

    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    /// <summary>A job names folders, files and plans of the user: no model and no other agent reads it.</summary>
    public override string? AiContextText => null;

    private CodeRunSummary? Summary => _view?.Summary ?? ElementCore.Data.LastRun;

    private bool IsMine => !IsHeld && Host is BoardViewModel { IsGuestPad: false };

    private AgenticCodeRuns? Runs => GetAppService<AgenticCodeRuns>();

    // ---------------------------------------------------------------- the card

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        base.ApplyBoardSettings(settings);
        if (_board is not null || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        _board = board;
        _settings = GetAppService<ISettingsService>();
        board.Connections.CollectionChanged += OnLinesChanged;
        board.PropertyChanged += OnBoardChanged;
        if (Runs is { } runs)
        {
            runs.Changed += OnRunsChanged;
        }

        ReadParts();
        NotifyRun();
        if (IsMine)
        {
            _ = ListModelsAsync();
        }
    }

    protected override void OnCoreReloaded()
    {
        ShowChosenWorker();
        // It only looks at a run that the user started before, for example before another pad was opened.
        if (_run is null && Runs?.Find(Id) is { } run)
        {
            Follow(run);
        }
        else if (_run is null)
        {
            ShowStored();
        }

        Notify(nameof(JobText), nameof(JobLine), nameof(FolderChoices));
        NotifyRun();
    }

    protected override void OnDisposing()
    {
        if (_board is not null)
        {
            _board.Connections.CollectionChanged -= OnLinesChanged;
            _board.PropertyChanged -= OnBoardChanged;
            if (Runs is { } runs)
            {
                runs.Changed -= OnRunsChanged;
            }
        }

        base.OnDisposing();
    }

    /// <summary>Clear ends what runs and removes the safe copy.</summary>
    protected override void StopWork()
    {
        base.StopWork();
        _run = null;
        _view = null;
        _wantsDraft = false;
        _added.Clear();
        ReadParts();
        Notice = null;
        ShowStored();
        _ = Runs?.ForgetAsync(Id);
        NotifyRun();
    }

    /// <summary>The same card in another window started or cleared its job; this view shows the same.</summary>
    private void OnRunsChanged(Guid card)
    {
        if (card == Id)
        {
            _ = DeliveryBus.RunOnUiAsync(ShowTheRun);
        }
    }

    private void ShowTheRun()
    {
        if (IsDisposed || _isStarting)
        {
            return;
        }

        if (Runs?.Find(Id) is { } run)
        {
            if (run != _run)
            {
                Follow(run);
            }
        }
        else if (_run is not null)
        {
            _run = null;
            _view = null;
            ShowStored();
            NotifyRun();
        }
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Most lines of a pad are between other cards.
        if (!JoinedCards().SequenceEqual(Parts.Select(p => p.Card)))
        {
            ReadParts();
            NotifyRun();
        }
    }

    private IEnumerable<CanvasItemViewModel> JoinedCards() => _board is null ? [] : _board.Connections.Where(c => c.Target == this && c.Source != this)
        .Select(c => c.Source).Distinct()
        .Where(c => !PrivateCards.Has(c.ItemType) && c.ItemType != CanvasItemType.File && CheckerCardSources.ToSource(c) is not null);

    private void OnBoardChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardViewModel.ProjectFolder) or nameof(BoardViewModel.AgentCommand))
        {
            OnPropertyChanged(nameof(FolderChoices));
            NotifyRun();
        }
    }

    private void ReadParts()
    {
        foreach (JobPartViewModel part in Parts)
        {
            _ = part.IsAdded ? _added.Add(part.Card.Id) : _added.Remove(part.Card.Id);
        }

        Parts = [.. JoinedCards().Select(c => new JobPartViewModel(c, _added.Contains(c.Id)))];
        Notify(nameof(Parts), nameof(HasParts), nameof(FolderChoices));
    }

    // ---------------------------------------------------------------- who does it

    /// <summary>The stored choice; showing it stores nothing.</summary>
    private void ShowChosenWorker()
    {
        if (ElementCore.Data.ModelPath is { } path)
        {
            ModelChoice.Keep(path, ElementCore.Data.ModelName);
        }
        else
        {
            ModelChoice.Selected = _agentOption;
        }
    }

    private void OnWorkerChosen(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ChatModelChoiceViewModel.SelectedPath))
        {
            return;
        }

        (string? path, string? name) = (ModelChoice.SelectedPath, ModelName);
        if (path != ElementCore.Data.ModelPath)
        {
            if (!CanChooseWorker)
            {
                ShowChosenWorker();
                return;
            }

            Notice = null;
            _ = KeepWorkerAsync(path, name);
        }

        NotifyRun();
    }

    private async Task KeepWorkerAsync(string? path, string? name)
    {
        try
        {
            await ApplyAsync(core => (core.Data.ModelPath, core.Data.ModelName) = (path, name));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnError(ex);
        }
    }

    /// <summary>The names, read in the background; how they fit this PC comes when the list is opened.</summary>
    private async Task ListModelsAsync()
    {
        try
        {
            await ModelChoice.ListAsync(withFits: false);
            NotifyRun();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnError(ex);
        }
    }

    private ICodeWorker? CreateWorker() => ModelChoice.SelectedPath is { } model
        ? GetAppService<ICodeModelWorkers>()?.Create(model, ModelName!)
        : GetAppService<TerminalAgentWorkers>()?.Create(Agent);

    // ---------------------------------------------------------------- its folder

    private async Task ChooseFolderAsync()
    {
        if (Host?.CreateActionContext().Board.CreationServices?.PickFolder("Choose the folder the agent gets a copy of") is { Length: > 0 } folder)
        {
            await SetFolderAsync(folder);
        }
    }

    public async Task SetFolderAsync(string? folder, bool draft = false)
    {
        if (IsHeld || !IsIdle)
        {
            return;
        }

        _wantsDraft = draft;
        Notice = null;
        await ApplyAsync(core => core.Data.Folder = folder);
    }

    // ---------------------------------------------------------------- run

    private async Task RunAsync()
    {
        if (!CanRun || Runs is not { } runs || CreateWorker() is not { } worker)
        {
            return;
        }

        SetStarting(true);
        try
        {
            await CommitEditsAsync();
            Notice = null;
            SnippetDraftFolder? draft = null;
            string? folder = Folder;
            if (folder is null && DraftCard is { } card && GetAppService<IIsolatedWorkspaceFactory>() is { } workspaces)
            {
                var code = new CodeSnippet(card.TextContent!, card.EffectiveCodeLanguage ?? CodeLanguageDetector.PlainText, card.Title, card.Id);
                (draft, string? problem) = await Task.Run(() => SnippetDraftFolder.CreateAsync(workspaces, [code], forTests: true));
                folder = draft?.Path;
                Notice = problem ?? draft?.Note;
            }

            if (folder is null || !await Task.Run(() => Directory.Exists(folder)))
            {
                Notice ??= folder is null ? "Choose a folder, or link a project folder to this pad." : $"The folder is not there: {folder}";
                return;
            }

            _lastPrompt = CodeJobPrompt.First(Filled(ElementCore.Job), [.. Parts.Where(p => p.IsAdded).Select(p => new CodeJobPart(p.Title, p.Card.ToFilledPlainText()))]);
            AgentWork[] work = [AgentWork.On(Id), .. Parts.Where(p => p.IsAdded).Select(p => p.Card is TaskListElementViewModel tasks ? tasks.WorkFor() : AgentWork.On(p.Card.Id))];
            AgenticCodeRun run = await runs.CreateAsync(Id, worker, folder, draft, (BoardId, work));
            Task turn = run.StartAsync(_lastPrompt);
            SetStarting(false);
            Follow(run);
            await turn;
        }
        catch (CodeRunException ex)
        {
            Notice = ex.Message;
        }
        finally
        {
            SetStarting(false);
        }
    }

    private async Task SendAsync()
    {
        string text = Message.Trim();
        if (_run is not { } run || text.Length == 0 || !IsMine)
        {
            return;
        }

        Notice = null;
        try
        {
            if (IsWorking)
            {
                run.Note(Filled(text));
                Message = string.Empty;
            }
            else if (IsReady && !_isDeciding)
            {
                Message = string.Empty;
                _lastPrompt = CodeJobPrompt.Next(Filled(text));
                Task work = run.ContinueAsync(_lastPrompt);
                Follow(run);
                await work;
            }
        }
        catch (CodeRunException ex)
        {
            Notice = ex.Message;
        }
    }

    private Task StopAsync() => _run?.StopAsync() ?? Task.CompletedTask;

    private Task CopyJobAsync()
    {
        CopyText(_lastPrompt ?? CodeJobPrompt.First(Filled(ElementCore.Job), []), "The job");
        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------- apply and discard

    private Task ApplyAsync() => DecideAsync(async run =>
    {
        if (run.IsDraft)
        {
            await AddCardsAsync(run);
            return;
        }

        IReadOnlyList<ApplyCheck> checks = await run.CheckApplyAsync();
        List<ApplyCheck> writes = [.. checks.Where(c => c.NeedsWrite)];
        List<ApplyCheck> clashes = [.. writes.Where(c => c.State == ApplyState.Conflict)];
        List<ApplyCheck> credentials = [.. writes.Where(c => c.CredentialReason is not null)];
        List<ApplyCheck> deletions = [.. writes.Where(c => c.Kind == StagedChangeKind.Deleted && c.State != ApplyState.Conflict)];
        if (deletions.Count > 0 && !await AskAsync("Delete files?", "These files are deleted from your folder:", deletions, "Apply", "Cancel"))
        {
            return;
        }

        bool withCredentials = credentials.Count > 0
            && await AskAsync("Write files that look like credentials?", "The agent made or changed these files. They look like they hold keys or passwords:", credentials, "Write Them", "Leave Them Out");
        List<ApplyCheck> marked = [.. clashes.Where(c => c.MergedText is not null && (withCredentials || c.CredentialReason is null))];
        bool withMarks = marked.Count > 0
            && await AskAsync("Files changed in both places", "You changed these files while the agent worked, and the changes clash. Maswadda can write both versions into them with conflict marks:", marked, "Write with Marks", "Leave Them Out");
        IReadOnlyList<ApplyOutcome> outcomes = await run.ApplyAsync([.. checks.Select(c => new ApplyDecision(c,
            !c.NeedsWrite || (c.CredentialReason is not null && !withCredentials) ? ApplyChoice.Skip
            : c.State != ApplyState.Conflict ? ApplyChoice.Apply
            : withMarks && c.MergedText is not null ? ApplyChoice.WriteWithConflictMarkers : ApplyChoice.Skip))]);
        if (run.IsOpen)
        {
            Dictionary<string, string> why = checks.ToDictionary(c => c.RelativePath, c => c.Message, StringComparer.OrdinalIgnoreCase);
            Notice = string.Join('\n', outcomes.Where(o => !o.Applied && run.Files.Any(f => f.RelativePath == o.RelativePath)).Take(5)
                .Select(o => $"{o.RelativePath}: {(o.Message == "Skipped." ? why[o.RelativePath] : o.Message)}"));
        }
    });

    private Task DiscardAsync() => DecideAsync(async run =>
    {
        if (Files.Count == 0 || await (Tools?.Dialogs?.ConfirmAsync("Discard the changes?", "The safe copy is removed with everything the agent did in it. Your folder isn't touched.", "Discard", "Keep", DialogTone.Warning) ?? Task.FromResult(true)))
        {
            await run.DiscardAsync();
        }
    });

    private async Task AddCardsAsync(AgenticCodeRun run)
    {
        if (_board is not { } board)
        {
            return;
        }

        List<StagedFileDiff> files = [.. run.Files.Where(f => f.StagedText is not null && f.CredentialReason is null)];
        var bridge = new BoardStagedWriterBridge(board);
        for (int i = 0; i < files.Count; i++)
        {
            await bridge.AddCodeCardAsync(Id, Path.GetFileName(files[i].RelativePath), files[i].StagedText!, CodeLanguageDetector.FromExtension(files[i].RelativePath), "Code", i);
        }

        await run.CompleteAsync();
    }

    private async Task DecideAsync(Func<AgenticCodeRun, Task> decide)
    {
        if (!CanDecide || _run is not { } run)
        {
            return;
        }

        _isDeciding = true;
        Notice = null;
        NotifyRun();
        try
        {
            await decide(run);
        }
        catch (CodeRunException ex)
        {
            Notice = ex.Message;
        }
        finally
        {
            _isDeciding = false;
            Follow(run);
        }
    }

    /// <summary>Without anybody to ask it is a no.</summary>
    private async Task<bool> AskAsync(string title, string message, IReadOnlyList<ApplyCheck> files, string yes, string no) =>
        Tools?.Dialogs is { } dialogs && await dialogs.ConfirmAsync(title,
            message + "\n\n" + string.Join('\n', files.Take(12).Select(f => "• " + f.RelativePath)) + (files.Count > 12 ? $"\nand {files.Count - 12} more" : string.Empty), yes, no, DialogTone.Warning);

    // ---------------------------------------------------------------- following

    private void Follow(AgenticCodeRun run)
    {
        _run = run;
        Following = FollowAsync(run);
    }

    private async Task FollowAsync(AgenticCodeRun run)
    {
        long seen = -1;
        while (true)
        {
            if (IsDisposed || _run != run)
            {
                return;
            }

            bool goesOn = run.IsBusy;
            if (run.Version is var version && version != seen)
            {
                seen = version;
                Show(await Task.Run(run.Look));
            }

            if (!goesOn)
            {
                break;
            }

            await Task.Delay(LookEvery);
        }

        await KeepAsync(run);
    }

    /// <summary>Stores the short account of a run that came to an end.</summary>
    private async Task KeepAsync(AgenticCodeRun run)
    {
        if (IsDisposed || IsHeld || _run != run || _view is not { } view || run.IsBusy)
        {
            return;
        }

        string before = ElementCore.Save();
        ElementCore.SetRun(view.Steps, view.Summary);
        if (ElementCore.Save() != before)
        {
            await PersistAsync();
        }
    }

    private void Show(CodeRunView view)
    {
        CodeRunView? before = _view;
        _view = view;
        long added = view.TotalSteps - (before?.TotalSteps ?? 0);
        if (before is null || added < 0 || view.TotalSteps > AgenticCodeRun.MaxSteps || Steps.Count != before.Steps.Count)
        {
            Steps.Replace(view.Steps.Select(s => new EnvironmentOutputLine(s.Text)));
        }
        else if (added > 0)
        {
            Steps.Append([.. view.Steps.Skip((int)before.TotalSteps).Select(s => new EnvironmentOutputLine(s.Text))]);
        }

        if (before is null || !ReferenceEquals(before.Files, view.Files) || view.Phase is CodeRunPhase.Applied or CodeRunPhase.Discarded)
        {
            ShowFiles(view.Files.Count > 0 || view.Phase is not (CodeRunPhase.Applied or CodeRunPhase.Discarded)
                ? view.Files.Select(f => new ChangedFileViewModel(f.RelativePath, new CodeFileSummary(f.RelativePath, f.Kind, f.Added, f.Removed).Counts, f))
                : (view.Summary?.Files ?? []).Select(f => new ChangedFileViewModel(f.Path, f.Counts, null)));
        }

        NotifyRun();
    }

    private void ShowStored()
    {
        Steps.Replace(ElementCore.Data.Steps.Select(s => new EnvironmentOutputLine(s.Text)));
        ShowFiles((ElementCore.Data.LastRun?.Files ?? []).Select(f => new ChangedFileViewModel(f.Path, f.Counts, null)));
    }

    private void ShowFiles(IEnumerable<ChangedFileViewModel> files)
    {
        string? open = SelectedFile?.Path;
        Files = [.. files];
        OnPropertyChanged(nameof(Files));
        SelectedFile = Files.FirstOrDefault(f => f.Path == open && f.Diff is not null);
    }

    /// <summary>The lines of a file are compared in the background; the newest click wins.</summary>
    private async Task ReadDifferenceAsync(ChangedFileViewModel? file)
    {
        DiffLines = [];
        IsReadingFile = file?.Diff is not null;
        Notify(nameof(DiffLines), nameof(HasDiff));
        if (file?.Diff is not { } diff)
        {
            return;
        }

        // Without its text a file that looks like credentials is only named.
        StagedFileDiff shown = diff.CredentialReason is null ? diff : diff with { BaseText = null, StagedText = null };
        IReadOnlyList<DiffLineViewModel> lines = await Task.Run(() => DiffLineBuilder.Build(shown, changesOnly: true));
        if (!IsDisposed && SelectedFile == file)
        {
            DiffLines = lines;
            IsReadingFile = false;
            OnPropertyChanged(nameof(DiffLines));
        }
    }

    private void SetStarting(bool isStarting)
    {
        _isStarting = isStarting;
        NotifyRun();
    }

    private void NotifyRun()
    {
        (_agentOption.Label, _agentOption.Detail) = (CliAgent.Label(Agent), "Your own agent, in the terminal. The default is in Settings.");
        Notify(nameof(IsLoading), nameof(CanChooseWorker), nameof(Phase), nameof(IsOpen), nameof(IsIdle), nameof(IsBusy), nameof(IsWorking), nameof(IsWaiting), nameof(IsReady), nameof(CanFinish), nameof(CanDecide),
            nameof(ShowsSteps), nameof(ShowsFiles), nameof(ApplyLabel), nameof(Status), nameof(HasStatus), nameof(HasFailed), nameof(Warnings), nameof(HasWarnings), nameof(FailedTests),
            nameof(CanRun), nameof(CanShowRun), nameof(MessageHint), nameof(WorkerName), nameof(WorkerNote), nameof(FolderName), nameof(FolderText), nameof(JobLine));
        RaiseCanExecute(RunCommand, StopCommand, FinishCommand, SendCommand, ApplyCommand, DiscardCommand, ChooseFolderCommand, CopyJobCommand);
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (!IsMine)
        {
            return;
        }

        const ActionPlacement Menu = ActionPlacement.ContextMenu;
        if (IsBusy)
        {
            actions.Add("agentic.stop", "Stop", StopCommand, ActionGroups.Element, 0, Menu, toolTip: "End the agent, the tests and all they started");
        }
        else if (CanShowRun)
        {
            actions.Add("agentic.run", "Run", RunCommand, ActionGroups.Element, 0, Menu, iconKey: "IconPlay", toolTip: FolderText);
        }

        if (IsReady)
        {
            actions.Add("agentic.apply", ApplyLabel, ApplyCommand, ActionGroups.Element, 1, Menu);
            actions.Add("agentic.discard", "Discard", DiscardCommand, ActionGroups.Element, 2, Menu);
        }

        if (IsIdle)
        {
            actions.Add("agentic.folder", "Choose Folder…", ChooseFolderCommand, ActionGroups.Element, 3, Menu, iconKey: "IconFolder", toolTip: FolderText);
        }

        actions.Add("agentic.copy", "Copy Job for the Agent", CopyJobCommand, ActionGroups.Element, 4, Menu, toolTip: "Copy the text that Maswadda types for the agent");
    }

    private AsyncRelayCommand Command(Func<Task> work, Func<bool>? canExecute = null, bool allowReentrancy = false) => new(work, canExecute, OnError, allowReentrancy);

    private void OnError(Exception ex) => Notifications.ReportCrash("Agentic Code", ex);
}
