using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Todos;
using Maswadda.Application.Validation;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>The TODO, FIXME and HACK lines of a folder.</summary>
public sealed class TodoFinderElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.TodoFinder;
    public override string DisplayName => "TODO Finder";
    public override IReadOnlyList<string> OtherNames => ["todo", "fixme", "hack", "open work", "code comments", "مهام الكود", "باحث المهام"];
    public override string Description => "Every TODO, FIXME and HACK of a folder with its file and line. It changes no file";
    public override string BadgeColor => "#B45309";
    public override string IconKey => "IconElementTodoFinder";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 18;
    public override Size DefaultSize => new(380, 300);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/TodoFinder/TodoFinderElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => TodoFinderElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new TodoFinderElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new TodoFinderElementViewModel(this, model, services);
}

/// <summary>
/// The folder and the words of the card, and what a search found. Only a click, a dropped or a chosen folder starts one: loading, undo and copying never
/// read a folder. What was found is only shown and is kept nowhere.
/// </summary>
public sealed class TodoFinderElementViewModel : CoreElementViewModel<TodoFinderElementCore>
{
    private static readonly TimeSpan ShowEvery = TimeSpan.FromMilliseconds(200);

    private readonly List<TodoFile> _found = [];
    private CancellationTokenSource? _search;
    private TodoProgress _progress;
    private string _typed = string.Empty;
    private string _filter = string.Empty;
    private string? _notice;
    private bool _wasRead;
    private int _count;

    public TodoFinderElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        FindCommand = new RelayCommand(() => Start(), () => CanFind, ex => Notifications.ReportCrash("Find TODOs", ex));
        StopCommand = new RelayCommand(Stop, () => IsReading, ex => Notifications.ReportCrash("Stop", ex));
        ChooseFolderCommand = new AsyncRelayCommand(ChooseFolderAsync, () => IsOwn && !IsHeld, ex => Notifications.ReportCrash("Choose Folder", ex));
        UsePathCommand = new AsyncRelayCommand<string>(path => UseFolderAsync(path ?? Typed), onError: ex => Notifications.ReportCrash("Choose Folder", ex));
        WordsCommand = new AsyncRelayCommand(ChooseWordsAsync, () => IsOwn && !IsHeld, ex => Notifications.ReportCrash("Words", ex));
        OpenCommand = new AsyncRelayCommand<TodoHitRow>(row => row is null ? Task.CompletedTask : OpenAsync(row), onError: ex => Notifications.ReportCrash("Open", ex));
        CopyListCommand = new RelayCommand(CopyList, () => Rows.Count > 0, ex => Notifications.ReportCrash("Copy List", ex));
        Scanner = new TodoScanner(GetAppService<ISandboxedCommandRunner>() ?? new ProcessSandboxedCommandRunner(CommandAllowlist.Default));
        OpenFile = (path, line) => ValidationEditorLauncher.OpenLineAsync(path, line, GetAppService<IShellLauncherPort>(), Notifications);
    }

    /// <summary>Reads the folder, again when it was read before.</summary>
    public ICommand FindCommand { get; }

    public ICommand StopCommand { get; }

    public ICommand ChooseFolderCommand { get; }

    /// <summary>Takes a dropped or typed folder.</summary>
    public ICommand UsePathCommand { get; }

    public ICommand WordsCommand { get; }

    public ICommand OpenCommand { get; }

    public ICommand CopyListCommand { get; }

    /// <summary>Replaced by tests, which must not open an editor.</summary>
    public Func<string, int, Task> OpenFile { get; set; }

    public TodoScanner Scanner { get; set; }

    /// <summary>The path in the box of the empty card.</summary>
    public string Typed { get => _typed; set => SetProperty(ref _typed, value); }

    public string? Folder => ElementCore.Data.Folder;

    public bool HasFolder => Folder is not null;

    public bool NeedsFolder => !HasFolder;

    public string FolderName => Folder is { } folder ? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder : string.Empty;

    public string FolderText => $"{Folder}\nLooks for {string.Join(", ", ElementCore.Words)}";

    /// <summary>Files, each with its lines below it.</summary>
    public TodoRows Rows { get; } = [];

    /// <summary>Words that a file or a line must have to be shown. It is not stored.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                Rows.Replace(RowsOf(_found));
                NotifyState();
            }
        }
    }

    public bool CanFilter => _count > 0;

    public bool IsReading => _search is not null;

    /// <summary>Reading, and nothing to show yet.</summary>
    public bool IsFirstReading => IsReading && _count == 0;

    /// <summary>The folder is known, but was not read since the pad was opened.</summary>
    public bool IsWaiting => HasFolder && !IsReading && !_wasRead && IsOwn;

    public bool CanFind => HasFolder && !IsReading && !IsHeld && IsOwn;

    /// <summary>The small button: read again.</summary>
    public bool CanRefresh => CanFind && _wasRead;

    public string Status
    {
        get
        {
            string found = _count == 0 ? string.Empty
                : ShownHits is var shown && shown != _count ? $"{shown:N0} of {_count:N0}"
                : $"{_count:N0} in {_found.Count:N0} {(_found.Count == 1 ? "file" : "files")}";
            return IsReading ? $"Reading{(_progress.Total == 0 ? "…" : $" {_progress.Read:N0} of {_progress.Total:N0} files…")}{(found.Length == 0 ? string.Empty : " " + found)}"
                : _count > 0 ? found
                : _wasRead && _notice is null ? "Nothing found" : string.Empty;
        }
    }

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

    /// <summary>The search that runs, for tests.</summary>
    public Task Following { get; private set; } = Task.CompletedTask;

    /// <summary>What was found is only for the eyes of the user: no model and no agent reads it.</summary>
    public override string? AiContextText => null;

    protected override string ContentName => "its folder and its words";

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    private int ShownHits => _filter.Trim().Length == 0 ? _count : Rows.Count(r => r is TodoHitRow);

    protected override void OnCoreReloaded()
    {
        Forget();
        Notify(nameof(Folder), nameof(HasFolder), nameof(NeedsFolder), nameof(FolderName), nameof(FolderText));
    }

    protected override void StopWork()
    {
        base.StopWork();
        Typed = string.Empty;
        Forget();
    }

    protected override void OnDisposing()
    {
        Stop();
        base.OnDisposing();
    }

    private void Forget()
    {
        Stop();
        _wasRead = false;
        Empty();
        Notice = null;
        NotifyState();
    }

    private void Empty()
    {
        _found.Clear();
        _count = 0;
        Rows.Replace([]);
        if (_filter.Length > 0)
        {
            _filter = string.Empty;
            OnPropertyChanged(nameof(Filter));
        }
    }

    // ---------------------------------------------------------------- the folder and the words

    private async Task ChooseFolderAsync()
    {
        if (Host?.CreateActionContext().Board.CreationServices?.PickFolder("Choose the folder to look in") is { Length: > 0 } folder)
        {
            await UseFolderAsync(folder);
        }
    }

    public async Task UseFolderAsync(string typed)
    {
        if (!IsOwn || IsHeld)
        {
            return;
        }

        string path = typed.Trim().Trim('"');
        if (!TerminalElementCore.IsFolder(path))
        {
            Notice = path.Length == 0 ? null : "Give the full path of a folder on a drive of this computer.";
            return;
        }

        if (!await Task.Run(() => Directory.Exists(path)))
        {
            Notice = "This is not a folder.";
            return;
        }

        if (!IsDisposed && IsOwn && !IsHeld)
        {
            Typed = string.Empty;
            await ApplyAsync(core => core.Set(path, core.Data.Words));
            Start();
        }
    }

    private async Task ChooseWordsAsync()
    {
        if (Tools?.Dialogs is { } dialogs
            && await dialogs.PromptAsync("Words to find", "Whole words, written exactly like this, with a comma between them.", string.Join(", ", ElementCore.Words), "TODO, FIXME, HACK") is { } typed
            && !IsDisposed)
        {
            await SetWordsAsync(typed);
        }
    }

    /// <summary>Without a word it goes back to the usual three.</summary>
    public async Task SetWordsAsync(string typed)
    {
        bool wasRead = _wasRead || IsReading;
        await ApplyAsync(core => core.Set(core.Data.Folder, TodoWords.Parse(typed)));
        if (wasRead)
        {
            Start();
        }
    }

    // ---------------------------------------------------------------- the search

    private void Start()
    {
        if (CanFind && Folder is { } folder)
        {
            Following = SearchAsync(folder, ElementCore.Words);
        }
    }

    private void Stop()
    {
        if (_search is { } search)
        {
            _search = null;
            _ = search.CancelAsync(); // what it wakes up must not run on this thread
            NotifyState();
        }
    }

    private async Task SearchAsync(string folder, IReadOnlyList<string> words)
    {
        var search = new CancellationTokenSource();
        _search = search;
        _wasRead = true;
        _progress = default;
        string filter = _filter;
        Empty();
        Filter = filter; // reading again keeps it
        Notice = null;
        NotifyState();

        var found = new ConcurrentQueue<TodoFile>();
        long read = 0; // both numbers in one: files read, and of how many
        Task<TodoEnd> work = Scanner.ScanAsync(folder, words, found.Enqueue, p => Interlocked.Exchange(ref read, ((long)p.Total << 32) | (uint)p.Read), search.Token);
        try
        {
            while (!work.IsCompleted && _search == search)
            {
                await Task.WhenAny(work, Task.Delay(ShowEvery));
                if (_search == search)
                {
                    Show();
                }
            }

            // A stopped search can wait long for a disk; nobody waits for it.
            if (_search == search)
            {
                TodoEnd end = await work;
                Show();
                Notice = end.Notice;
            }
            else
            {
                _ = work.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        finally
        {
            if (_search == search)
            {
                _search = null;
            }

            NotifyState();
        }

        void Show()
        {
            long now = Interlocked.Read(ref read);
            _progress = new TodoProgress((int)(now & 0xFFFFFFFF), (int)(now >> 32));
            List<TodoFile> files = [];
            while (found.TryDequeue(out TodoFile? file))
            {
                files.Add(file);
            }

            _found.AddRange(files);
            _count += files.Sum(f => f.Hits.Count);
            Rows.Append(RowsOf(files));
            NotifyState();
        }
    }

    private List<TodoRow> RowsOf(IEnumerable<TodoFile> files)
    {
        string wanted = _filter.Trim();
        List<TodoRow> rows = [];
        foreach (TodoFile file in files)
        {
            IReadOnlyList<TodoHit> hits = wanted.Length == 0 || file.Path.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                ? file.Hits
                : [.. file.Hits.Where(h => h.Text.Contains(wanted, StringComparison.OrdinalIgnoreCase))];
            if (hits.Count > 0)
            {
                rows.Add(new TodoFileRow(file.Path, hits.Count));
                rows.AddRange(hits.Select(h => new TodoHitRow(file.Path, h)));
            }
        }

        return rows;
    }

    private void NotifyState()
    {
        Notify(nameof(IsReading), nameof(IsFirstReading), nameof(IsWaiting), nameof(CanFind), nameof(CanRefresh), nameof(CanFilter), nameof(Status));
        RaiseCanExecute(FindCommand, StopCommand, CopyListCommand, ChooseFolderCommand, WordsCommand);
    }

    // ---------------------------------------------------------------- one line

    /// <summary>What the menu of a line offers.</summary>
    public IReadOnlyList<ActionDescriptor> ActionsFor(TodoHitRow row) => !IsOwn || Folder is null ? [] :
    [
        new("todo.open", "Open", OpenCommand, row) { ToolTip = "Open the file at this line" },
        new("todo.task", "Make a Task", new AsyncRelayCommand(() => MakeTaskAsync(row), () => !IsHeld, ex => Notifications.ReportCrash("Make a Task", ex))) { ToolTip = "A card beside this one, to tick off. The file stays as it is" },
        new("todo.copy", "Copy", new RelayCommand(() => CopyText($"{row.File}:{row.Line}: {row.Text}", "The line"), onError: ex => Notifications.ReportCrash("Copy", ex))),
        new("todo.reveal", "Show in Explorer", new AsyncRelayCommand(() => RevealAsync(row), onError: ex => Notifications.ReportCrash("Show in Explorer", ex)))
    ];

    private string PathOf(TodoHitRow row) => Path.GetFullPath(Path.Combine(Folder ?? string.Empty, row.File));

    private Task OpenAsync(TodoHitRow row) => IsOwn && HasFolder ? OpenFile(PathOf(row), row.Line) : Task.CompletedTask;

    private Task RevealAsync(TodoHitRow row) => GetAppService<IShellLauncherPort>()?.RevealInExplorerAsync(PathOf(row)) ?? Task.CompletedTask;

    private async Task MakeTaskAsync(TodoHitRow row)
    {
        if (!IsOwn || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        Point at = board.FreeSpotBeside(this, CanvasItemType.Text);
        await board.RunAsOneStepAsync("Task from TODO", async () =>
        {
            CanvasItemViewModel? card = await board.CreateElementAtAsync(CanvasItemType.Text, at.X, at.Y, title: row.Text, textContent: $"{row.Text}\n\n{row.File}:{row.Line}", enterEditMode: false);
            if (card is not null)
            {
                card.Model.SetTask(true, (GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock).UtcNow);
                card.RefreshFromModel();
                await ((IElementHost)board).SaveElementAsync(card);
            }
        });
    }

    private void CopyList() => CopyText(string.Join(Environment.NewLine, Rows.OfType<TodoHitRow>().Select(r => $"{r.File}:{r.Line}: {r.Text}")), "The list");

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (!IsOwn)
        {
            return;
        }

        const ActionPlacement Menu = ActionPlacement.ContextMenu;
        if (IsReading)
        {
            actions.Add("todo.stop", "Stop", StopCommand, ActionGroups.Element, 0, Menu);
        }
        else
        {
            actions.Add("todo.find", _wasRead ? "Read Again" : "Find", FindCommand, ActionGroups.Element, 0, Menu, iconKey: "IconSearch");
        }

        actions.Add("todo.copyList", "Copy List", CopyListCommand, ActionGroups.Element, 1, Menu, toolTip: "Copy the lines that are shown, with file and line number");
        actions.Add("todo.words", "Words…", WordsCommand, ActionGroups.Element, 2, Menu, toolTip: string.Join(", ", ElementCore.Words));
        actions.Add("todo.folder", "Choose Folder…", ChooseFolderCommand, ActionGroups.Element, 3, Menu, iconKey: "IconFolder", toolTip: Folder);
    }
}
