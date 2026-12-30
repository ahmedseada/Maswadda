using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Launcher.Tools;
using Maswadda.App.Services;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Environment: the services you work with, started and stopped together. They go on when Maswadda closes.</summary>
public sealed class EnvironmentElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Environment;
    public override string DisplayName => "Environment";
    public override IReadOnlyList<string> OtherNames => ["services", "server", "run", "start", "launcher", "بيئة", "خدمات"];
    public override string Description => "Starts, stops and watches your services: projects, programs, scripts and web addresses";
    public override string BadgeText => "ENV";
    public override string BadgeColor => "#0F766E";
    public override string IconKey => "IconElementEnvironment";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 34;
    public override Size DefaultSize => new(480, 340);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Environment/EnvironmentElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => EnvironmentElementCore.Load(storedText);

    protected override string? CreateInitialContent() => EnvironmentElementCore.Empty().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new EnvironmentElementViewModel(this, model, services);
}

/// <summary>One of several services that were found in a folder or a script.</summary>
public sealed class EnvironmentPickChoice(LauncherApp app) : ObservableObject
{
    private bool _isChecked = true;

    public LauncherApp App { get; } = app;

    public string Name => App.Name;

    public string Detail => App.StartCommand.Length > 0 ? $"{App.Path}  ›  {App.StartCommand}" : App.Path;

    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }
}

/// <summary>The question "which of these?" on the card.</summary>
public sealed class EnvironmentPick(LauncherFind find)
{
    public LauncherFind Find { get; } = find;

    public string Title => Find.File is null
        ? $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(Find.Path))} has {Find.Apps.Count} projects that run."
        : $"{Path.GetFileName(Find.Path)} starts {Find.Apps.Count} services.";

    public IReadOnlyList<EnvironmentPickChoice> Choices { get; } = [.. find.Apps.Select(a => new EnvironmentPickChoice(a))];

    public string AddText => Find.File is null ? "Add these" : Choices.Count == 1 ? "Add the service in this file" : $"Add the {Choices.Count} services in this file";

    public bool HasFile => Find.File is not null;
}

/// <summary>
/// The Environment card. A new one has a list of its own, which is an environment made with its first service; it can also show
/// another environment or all services. A service is the same on every card that has it. Opening a pad or adding a service
/// starts nothing: only the buttons do.
/// </summary>
public sealed partial class EnvironmentElementViewModel : CoreElementViewModel<EnvironmentElementCore>, IPasteTarget
{
    private const int MaxAdded = 50;
    private const int ManyServices = 6;

    private readonly LauncherRunner? _runner;
    private readonly ILauncherProcessPort? _processes;
    private readonly IShortcutReader? _shortcuts;
    private readonly PublishRuns? _publishes;
    private readonly ConcurrentDictionary<string, bool> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<LauncherFind> _picks = new();
    private IDisposable? _ticking;
    private EnvironmentPick? _pick;
    private EnvironmentPublish? _publish;
    private EnvironmentOutput? _output;
    private string _notice = string.Empty;
    private bool _isChoosing;
    private bool _isLoading;
    private bool _isLoaded;

    /// <summary>The environment that the first service makes, so that two adds at once make one.</summary>
    private Guid? _newList;

    public EnvironmentElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        Catalog = GetAppService<LauncherCatalog>()!;
        _runner = GetAppService<LauncherRunner>();
        _processes = GetAppService<ILauncherProcessPort>();
        _shortcuts = GetAppService<IShortcutReader>();
        _publishes = GetAppService<PublishRuns>() is { IsAvailable: true } publishes ? publishes : null;
        PublishAllCommand = new AsyncRelayCommand(PublishAllAsync, onError: OnError);
        StartAllCommand = new AsyncRelayCommand(StartAllAsync, onError: OnError);
        StopAllCommand = new AsyncRelayCommand(StopAllAsync, onError: OnError);
        RestartAllCommand = new AsyncRelayCommand(RestartAllAsync, onError: OnError);
        AddCommand = new AsyncRelayCommand<IReadOnlyList<string>>(paths => AddAsync(paths ?? []), onError: OnError, allowReentrancy: true);
        AddPickedCommand = new AsyncRelayCommand(() => FinishPickAsync(p => [.. p.Choices.Where(c => c.IsChecked).Select(c => c.App)]), onError: OnError);
        AddFileCommand = new AsyncRelayCommand(() => FinishPickAsync(p => [p.Find.File!]), onError: OnError);
        CancelPickCommand = new AsyncRelayCommand(() => FinishPickAsync(_ => []), onError: OnError);
        ChooseServicesCommand = new RelayCommand(() => IsChoosing = true, onError: OnError);
        DoneChoosingCommand = new RelayCommand(() => IsChoosing = false, onError: OnError);
        CloseOutputCommand = new RelayCommand(() => Output = null, onError: OnError);
        UndoRemoveCommand = new AsyncRelayCommand(UndoRemoveAsync, onError: OnError);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsHeld))
            {
                foreach (EnvironmentServiceRow row in Rows)
                {
                    row.PublishChanged();
                }
            }
        };
        ReorderCommand = new AsyncRelayCommand<DropRequest>(ReorderAsync, r => r is { Payload: EnvironmentServiceRow, Target: EnvironmentServiceRow } && !IsChoosing, OnError);
    }

    internal LauncherCatalog Catalog { get; }

    internal LauncherData Data => Catalog?.Data ?? LauncherData.Empty;

    internal DateTimeOffset Now => (GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock).UtcNow;

    /// <summary>The last change that a field or a tick started; a test waits for it.</summary>
    public Task Saving { get; private set; } = Task.CompletedTask;

    public ICommand StartAllCommand { get; }

    public ICommand StopAllCommand { get; }

    /// <summary>Stops the services that run and starts them again.</summary>
    public ICommand RestartAllCommand { get; }

    /// <summary>Asks which projects of the card to publish, and with which environment.</summary>
    public ICommand PublishAllCommand { get; }

    /// <summary>Adds paths and web addresses (parameter: a list of text). It starts nothing.</summary>
    public ICommand AddCommand { get; }

    public ICommand AddPickedCommand { get; }

    public ICommand AddFileCommand { get; }

    public ICommand CancelPickCommand { get; }

    /// <summary>Shows all services with a tick each, to choose those of this card.</summary>
    public ICommand ChooseServicesCommand { get; }

    public ICommand DoneChoosingCommand { get; }

    public ICommand CloseOutputCommand { get; }

    public ICommand ReorderCommand { get; }

    public ObservableCollection<EnvironmentServiceRow> Rows { get; } = [];

    private LauncherEnvironment? Current => Data.Environment(ElementCore.Data.EnvironmentId);

    /// <summary>What it shows belongs to this card alone.</summary>
    internal bool IsOwnList => ElementCore.Data.Own;

    public string EnvironmentName => Current?.Name ?? (IsOwnList ? "This card" : "All services");

    public bool IsEmpty => _isLoaded && Rows.Count == 0 && Pick is null;

    /// <summary>There are services to choose from, and the card has none yet.</summary>
    public bool OffersChoice => IsEmpty && Data.Apps.Count > 0;

    public string EmptyText => Current is null || Data.Apps.Count == 0
        ? "Drop a folder, a program or a link here, or press + Add service."
        : "No service in this environment yet. Drop one here, press + Add service, or choose from your services.";

    public bool ShowsOutput => Output is not null;

    /// <summary>The services of this card; while they are chosen, the rows are all there are.</summary>
    private IEnumerable<EnvironmentServiceRow> Mine => !IsChoosing ? Rows : Rows.Where(r => Current is null ? !IsOwnList : IsInEnvironment(r.App.Id));

    public bool HasAlive => Mine.Any(r => r.IsAlive);

    public string CountText => Rows.Count(r => r.IsWatched) is var all and > 0 && !IsChoosing ? $"{Rows.Count(r => r.IsWatched && r.IsUp)} of {all} ready" : string.Empty;

    /// <summary>Ticks choose which services belong to the environment.</summary>
    public bool IsChoosing
    {
        get => _isChoosing;
        private set
        {
            if (SetProperty(ref _isChoosing, value))
            {
                Refresh();
            }
        }
    }

    public EnvironmentPick? Pick
    {
        get => _pick;
        private set
        {
            if (SetProperty(ref _pick, value))
            {
                Notify(nameof(HasPick), nameof(IsEmpty), nameof(OffersChoice));
            }
        }
    }

    public bool HasPick => Pick is not null;

    /// <summary>The question before publishing.</summary>
    public EnvironmentPublish? Publish
    {
        get => _publish;
        private set
        {
            if (SetProperty(ref _publish, value))
            {
                OnPropertyChanged(nameof(HasPublish));
            }
        }
    }

    public bool HasPublish => Publish is not null;

    /// <summary>There is a project that can be published.</summary>
    public bool CanPublishAny => Rows.Any(r => r.CanPublish);

    public EnvironmentOutput? Output
    {
        get => _output;
        private set
        {
            EnvironmentOutput? before = _output;
            if (SetProperty(ref _output, value))
            {
                before?.Dispose();
                OnPropertyChanged(nameof(ShowsOutput));
            }
        }
    }

    public string Notice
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

    public bool HasNotice => Notice.Length > 0;

    public IReadOnlyList<ActionDescriptor> AddChoices =>
    [
        new("environment.addFolder", "Folder…", new RelayCommand(PickFolder, onError: OnError)) { IconKey = "IconFolder" },
        new("environment.addFile", "Program, Script or Shortcut…", new RelayCommand(PickFile, onError: OnError)) { IconKey = "IconApp" },
        new("environment.paste", "Paste", new AsyncRelayCommand(PasteFromMenuAsync, onError: OnError)) { IconKey = "IconPaste", Shortcut = "Ctrl+V", ToolTip = "Copied files or folders, paths as text, or web addresses" }
    ];

    public IReadOnlyList<ActionDescriptor> EnvironmentChoices
    {
        get
        {
            LauncherEnvironment? current = Current;
            List<ActionDescriptor> choices =
            [
                new("environment.all", "All services", CoreCommand(c => c.SetEnvironment(null), "Environment")) { IsChecked = current is null && !IsOwnList, Group = ActionGroups.Open, ToolTip = "The same on every card that shows it" },
                .. Data.Environments.Select(e => new ActionDescriptor($"environment.{e.Id}", e.Name, new RelayCommand(() => Show(e.Id), onError: OnError)) { IsChecked = e.Id == current?.Id, Group = ActionGroups.Open, ToolTip = e.Id == current?.Id && IsOwnList ? "The list of this card" : "One list on every card that shows it: a change here shows there too" }),
                new("environment.new", "New Environment…", new AsyncRelayCommand(NewEnvironmentAsync, onError: OnError)) { Group = ActionGroups.Edit, IconKey = "IconPlus" }
            ];
            if (current is not null || (IsOwnList && Data.Apps.Count > 0))
            {
                choices.Add(new("environment.choose", "Choose Its Services", ChooseServicesCommand) { Group = ActionGroups.Edit });
            }

            if (current is not null)
            {
                choices.Add(new("environment.rename", "Rename…", new AsyncRelayCommand(RenameEnvironmentAsync, onError: OnError)) { Group = ActionGroups.Edit, IconKey = "IconEdit" });
                choices.Add(new("environment.copy", "Duplicate", new AsyncRelayCommand(CopyEnvironmentAsync, onError: OnError)) { Group = ActionGroups.Edit });
                choices.Add(new("environment.delete", "Delete Environment…", new AsyncRelayCommand(DeleteEnvironmentAsync, onError: OnError)) { Group = ActionGroups.Edit, IsDestructive = true, IconKey = "IconTrash" });
            }

            choices.Add(new("environment.import", "Import from EnvLauncher…", new AsyncRelayCommand(ImportAsync, onError: OnError)) { Group = ActionGroups.Card, ToolTip = "Reads its database; you see what would be added first" });
            return choices;
        }
    }

    public override string? AiContextText => null;

    protected override string ContentName => Current is null && !IsOwnList ? "its view of all services" : "its list of services";

    protected override string? ClearNote => "Only this card is emptied: your services stay, other cards don't change, and what runs goes on.";

    protected override void StopWork()
    {
        base.StopWork();
        _newList = null;
        (Output, Pick, Publish, Notice) = (null, null, null, string.Empty);
        _picks.Clear();
        ForgetRemoved();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("environment.startAll", "Start All Services", StartAllCommand, ActionGroups.Element, 0, ActionPlacement.ContextMenu, iconKey: "IconPlay");
        actions.Add("environment.stopAll", "Stop All Services", StopAllCommand, ActionGroups.Element, 1, ActionPlacement.ContextMenu, toolTip: StopAllText);
        if (CanPublishAny)
        {
            actions.Add("environment.publish", "Publish…", PublishAllCommand, ActionGroups.Element, 2, ActionPlacement.ContextMenu, toolTip: PublishAllText, iconKey: "IconEnvironmentPublish");
        }
    }

    /// <summary>A service is one program, however many cards show it.</summary>
    public static string StopAllText => "Stops the services of this card. One that another card shows too stops there as well: it is the same program.";

    public static string PublishAllText => "Builds the projects of this card for publishing and puts the results into a Deploy card";

    protected override void OnCoreReloaded()
    {
        if (_isLoaded)
        {
            IsChoosing = false;
            Refresh();
            _ = BringCopyAsync();
        }
        else if (!_isLoading && _runner is not null && Catalog is not null)
        {
            _isLoading = true;
            Loading = LoadAsync();
        }
    }

    protected override void OnDisposing()
    {
        if (_runner is not null && Catalog is not null)
        {
            Catalog.Changed -= OnCatalogChanged;
            _runner.StatusChanged -= OnStatusChanged;
        }

        if (_publishes is not null)
        {
            _publishes.Changed -= OnPublishChanged;
        }

        _ticking?.Dispose();
        _output?.Dispose();
        base.OnDisposing();
    }

    /// <summary>Ctrl+V on the card: files, paths and web addresses become services. Anything else is a paste for the pad.</summary>
    public async Task<bool> PasteAsync()
    {
        // Cards that were copied on a pad are for the pad, also when their text happens to be a path.
        ClipboardPayload? clip = GetAppService<IClipboardPort>() is { } clipboard && await clipboard.GetCardsAsync() is null
            ? await clipboard.InspectClipboardAsync()
            : null;
        IReadOnlyList<string> found = clip?.Kind switch
        {
            ClipboardPayloadKind.Files => clip.FilePaths ?? [],
            ClipboardPayloadKind.Text => await Task.Run(() => PathsIn(clip.Text ?? string.Empty)),
            _ => []
        };
        if (found.Count == 0 || _runner is null)
        {
            return false;
        }

        await AddAsync(found);
        return true;
    }

    /// <summary>The lines of a text when every one is an address or something that is on this computer; else none.</summary>
    internal static IReadOnlyList<string> PathsIn(string text)
    {
        string[] lines = [.. text.Split('\n').Select(l => l.Trim().Trim('"')).Where(l => l.Length > 0).Take(MaxAdded + 1)];
        return lines.Length <= MaxAdded && lines.All(l => LauncherCommand.IsWebAddress(l) || (Path.IsPathFullyQualified(l) && (File.Exists(l) || Directory.Exists(l)))) ? lines : [];
    }

    /// <summary>Adds what is certain, and asks on the card about the rest. It starts nothing.</summary>
    public async Task AddAsync(IReadOnlyList<string> paths)
    {
        ForgetRemoved();
        if (_runner is null || paths.Count == 0)
        {
            return;
        }

        Notice = "Looking…";
        List<string> problems = paths.Count > MaxAdded ? [$"Only the first {MaxAdded} were added."] : [];
        List<LauncherApp> apps = [];
        await Catalog.LoadAsync();
        IReadOnlyList<LauncherAppType> types = Data.Types;
        foreach (string path in paths.Take(MaxAdded))
        {
            LauncherFind find = await Task.Run(() => LauncherGuess.For(path, types, _shortcuts));
            if (find.Problem is not null)
            {
                problems.Add(find.Problem);
            }
            else if (find.Apps.Count > 1 || find.File is not null)
            {
                _picks.Enqueue(find);
            }
            else
            {
                apps.AddRange(find.Apps);
            }
        }

        problems.AddRange(await AddAppsAsync(apps));
        Notice = string.Join('\n', problems);
        Pick ??= _picks.TryDequeue(out LauncherFind? next) ? new EnvironmentPick(next) : null;
    }

    internal void OnError(Exception ex)
    {
        if (ex is LauncherException or DeployException)
        {
            Notice = ex.Message;
        }
        else
        {
            Notifications.ReportCrash("Environment", ex);
        }
    }

    /// <summary>Saves a change of a row's setup; a refusal shows on that row, and its fields go back.</summary>
    internal void Save(EnvironmentServiceRow row, Func<Task> work)
    {
        Saving = SaveAsync();

        async Task SaveAsync()
        {
            try
            {
                row.Notice = string.Empty;
                await work();
            }
            catch (LauncherException ex)
            {
                row.Notice = ex.Message;
                Refresh();
            }
            catch (Exception ex)
            {
                OnError(ex);
            }
        }
    }

    internal void ToggleSetup(EnvironmentServiceRow row)
    {
        ForgetRemoved();
        bool open = !row.IsExpanded;
        foreach (EnvironmentServiceRow other in Rows)
        {
            other.IsExpanded = open && ReferenceEquals(other, row);
        }
    }

    internal async Task StartAsync(EnvironmentServiceRow row) => await OnRowAsync(row, () => _runner!.StartAsync(row.App.Id, BoardId));

    internal async Task StopAsync(EnvironmentServiceRow row)
    {
        if (await MayEndAsync([row]))
        {
            await OnRowAsync(row, () => _runner!.StopAsync(row.App.Id));
        }
    }

    internal async Task RestartAsync(EnvironmentServiceRow row)
    {
        if (await MayEndAsync([row]))
        {
            await OnRowAsync(row, () => _runner!.RestartAsync(row.App.Id, BoardId));
        }
    }

    internal async Task OpenInIdeAsync(EnvironmentServiceRow row) => await OnRowAsync(row, () => _runner!.OpenInIdeAsync(row.App.Id, BoardId));

    internal void ShowOutput(EnvironmentServiceRow row)
    {
        if (_processes is not null && row.OutputId is not null)
        {
            Output = new EnvironmentOutput(row, id => PublishOf(row.App.Id) is { } publish && publish.Id == id ? publish.OpenOutput() : _processes.OpenOutput(id), DeliveryBus, text => CopyText(text, "The output"), OnError);
        }
    }

    internal PublishRun? PublishOf(Guid appId) => _publishes?.Find(appId);

    /// <summary>It is a project with something to publish; asks the disk in the background.</summary>
    internal async Task<bool> CanPublishAsync(LauncherApp app)
    {
        try
        {
            return _publishes is not null && Host?.CreateActionContext().Board.IsGuestPad != true
                && await Task.Run(async () => await PublishSourceAsync(app) is { } source && PublishPlan.CanPublish(source));
        }
        catch (LauncherException)
        {
            return false; // its folder is not there, or a {{name}} has no value
        }
    }

    internal async Task PublishAsync(EnvironmentServiceRow row)
    {
        if (row.IsPublishing || _publishes is null)
        {
            return;
        }

        (Publish, row.IsNew, row.Notice) = (null, false, string.Empty);
        row.ForgetPublish();
        EnvironmentPublishChoice choice = await LookAsync(row);
        if (choice.HasProblem)
        {
            row.Notice = choice.Problem;
        }
        else if (choice.HasEnvironments && choice.Environments[0] != "Release") // of .NET nearly always the first one is meant
        {
            Publish = new EnvironmentPublish([choice], isForAll: false, StartPublishAsync, OnError);
        }
        else
        {
            await StartPublishAsync([choice.ToItem()]);
        }
    }

    private async Task PublishAllAsync()
    {
        if (_publishes is null)
        {
            return;
        }

        Notice = "Looking…";
        EnvironmentPublishChoice[] choices = await Task.WhenAll(Rows.Where(r => r is { CanPublish: true, IsPublishing: false }).Select(LookAsync));
        Notice = choices.Length > 0 ? string.Empty : "Everything is being published already.";
        Publish = choices.Length > 0 ? new EnvironmentPublish(choices, isForAll: true, StartPublishAsync, OnError) : null;
    }

    /// <summary>The projects of this card that can be published, for a Deploy card that takes them over.</summary>
    internal async Task<IReadOnlyList<EnvironmentPublishChoice>> ProjectsAsync() =>
        [.. (await Task.WhenAll(Rows.Where(r => r.CanPublish).Select(LookAsync))).Where(c => !c.HasProblem)];

    private async Task<EnvironmentPublishChoice> LookAsync(EnvironmentServiceRow row)
    {
        try
        {
            (string source, PublishChoices found, string? remembered) = await Task.Run(async () =>
            {
                string at = await PublishSourceAsync(row.App) ?? throw new DeployException("It is no project that can be published.");
                return (at, await _publishes!.LookAsync(at), await _publishes.RememberedAsync(row.App.Id));
            });
            return new EnvironmentPublishChoice(row, source, found.Environments, remembered);
        }
        catch (Exception ex) when (ex is DeployException or LauncherException)
        {
            return new EnvironmentPublishChoice(row, string.Empty, [], null, ex.Message);
        }
    }

    private async Task StartPublishAsync(IReadOnlyList<PublishItem> items)
    {
        Publish = null;
        if (items.Count > 0 && Host?.CreateActionContext().Board.IsGuestPad != true) // published files are not for somebody else's pad
        {
            await _publishes!.StartAsync(BoardId, Id, items);
        }
    }

    /// <summary>The project's folder, or its file when the service names one of several. Null for a program, a script or an address.</summary>
    private async Task<string?> PublishSourceAsync(LauncherApp app)
    {
        string path = Path.TrimEndingDirectorySeparator(app.Path.Trim());
        string name = Path.GetFileName(path);
        if (path.Length == 0 || LauncherCommand.IsWebAddress(path))
        {
            return null;
        }

        string folder = Path.TrimEndingDirectorySeparator(await _runner!.FolderOfAsync(app, BoardId));
        if (File.Exists(Path.Combine(folder, name)))
        {
            return ProjectFile().IsMatch(name) ? Path.Combine(folder, name) : null;
        }

        // The folder of a shortcut or of a document is not the service itself.
        if (!name.Contains("}}", StringComparison.Ordinal) && !name.Equals(Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase) && !name.Equals(string.Empty, StringComparison.Ordinal))
        {
            return null;
        }

        return ProjectOption().Match(app.StartCommand) is { Success: true } option && Path.Combine(folder, option.Groups["file"].Value) is var file && File.Exists(file) ? file : folder;
    }

    private void OnPublishChanged(Guid appId) => _ = DeliveryBus.RunOnUiAsync(() => Rows.FirstOrDefault(r => r.App.Id == appId)?.PublishChanged());

    [GeneratedRegex(@"(?:\.(?:cs|fs|vb)proj|\.slnx?|^package\.json|^angular\.json)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectFile();

    [GeneratedRegex("""--project[= ]+(?:"(?<file>[^"]+)"|(?<file>\S+))""")]
    private static partial Regex ProjectOption();

    internal async Task OpenTerminalAsync(EnvironmentServiceRow row)
    {
        string folder = await _runner!.FolderOfAsync(row.App, BoardId);
        if (AppWindows.AppWindowsHost.Front() is { } window)
        {
            TerminalCommands.OpenFolder.Execute(folder, window);
        }
    }

    internal async Task OpenFolderAsync(EnvironmentServiceRow row)
    {
        string folder = await _runner!.FolderOfAsync(row.App, BoardId);
        if (GetAppService<IShellLauncherPort>() is { } shell)
        {
            await shell.OpenInDefaultAppAsync(folder);
        }
    }

    /// <summary>Takes it off this list. "All services" is no list, so there it can only be deleted, which asks.</summary>
    internal async Task RemoveAsync(EnvironmentServiceRow row)
    {
        if (row.WhyNotRemoved is not null)
        {
            row.SayWhyNotRemoved();
        }
        else if (Current is { } environment && PlaceOf(row.App.Id) is { } place)
        {
            _removed.Push(new RemovedService(environment.Id, place, environment.Apps.ToList().IndexOf(place), row.Name, row.IsAlive));
            await Catalog.ChangePlaceAsync(environment.Id, row.App.Id, _ => null);
            OnPropertyChanged(nameof(RemovedText));
        }
        else if (Current is null)
        {
            await DeleteAsync(row);
        }
    }

    private sealed record RemovedService(Guid Environment, LauncherEnvironmentApp Place, int At, string Name, bool IsAlive);

    /// <summary>The services just removed, the last one on top. The pad's own undo knows only cards, and a list belongs to several.</summary>
    private readonly Stack<RemovedService> _removed = new();

    /// <summary>"Removed “Api”."; null when there is nothing to put back here.</summary>
    public string? RemovedText => LastRemoved is { } removed ? $"Removed “{removed.Name}”. {(removed.IsAlive ? "It goes on running." : "It stays in your services.")}" : null;

    public ICommand UndoRemoveCommand { get; }

    private RemovedService? LastRemoved => _removed.TryPeek(out RemovedService? last) && last.Environment == Current?.Id && Data.App(last.Place.AppId) is not null && !IsInEnvironment(last.Place.AppId) ? last : null;

    private async Task UndoRemoveAsync()
    {
        if (LastRemoved is { } removed && Current is { } environment)
        {
            _removed.Pop();
            List<LauncherEnvironmentApp> apps = [.. environment.Apps];
            apps.Insert(Math.Min(removed.At, apps.Count), removed.Place);
            await Catalog.SaveEnvironmentAsync(environment with { Apps = apps });
        }

        OnPropertyChanged(nameof(RemovedText));
    }

    /// <summary>The user went on to something else.</summary>
    private void ForgetRemoved()
    {
        _removed.Clear();
        OnPropertyChanged(nameof(RemovedText));
    }

    internal async Task DeleteAsync(EnvironmentServiceRow row)
    {
        if (row.IsAlive)
        {
            row.Notice = "Stop it first.";
        }
        else if (await ConfirmAsync($"Delete {row.Name}?", "Its setup is deleted, and it goes from every card and environment. Its folder and files stay.", "Delete", DialogTone.Danger))
        {
            await Catalog.DeleteAppAsync(row.App.Id);
        }
    }

    internal Task MoveAsync(EnvironmentServiceRow row, int by) =>
        IsChoosing ? Task.CompletedTask : Catalog.MoveAppAsync(row.App.Id, Rows.IndexOf(row) + by, Current?.Id);

    internal void Duplicate(EnvironmentServiceRow row) => Save(row, async () =>
    {
        LauncherApp copy = await Catalog.SaveAppAsync(row.App with { Id = Guid.NewGuid(), Name = $"{row.App.Name} copy", ImportKey = null });
        if (Current is { } environment)
        {
            await Catalog.SaveEnvironmentAsync(environment with { Apps = [.. environment.Apps, new LauncherEnvironmentApp(copy.Id)] });
        }
    });

    internal void Copy(string text, string what) => CopyText(text, what);

    internal void OpenPorts(int port) => GetAppService<LauncherToolsHost>()?.OpenPorts(port);

    internal void ChooseIde(EnvironmentServiceRow row)
    {
        if ((GetAppService<IElementFilePicker>() ?? WpfElementFilePicker.Instance).PickOpenFile("Choose the IDE or editor", "Programs (*.exe;*.cmd)|*.exe;*.cmd") is { } program)
        {
            Save(row, async () =>
            {
                LauncherIde ide = await Catalog.AddIdeAsync(program, row.App.TypeId);
                await Catalog.SaveAppAsync(row.App with { IdeId = ide.Id });
            });
        }
    }

    internal LauncherEnvironmentApp? PlaceOf(Guid appId) => Current?.Apps.FirstOrDefault(a => a.AppId == appId);

    internal bool IsInEnvironment(Guid appId) => PlaceOf(appId) is not null;

    internal void ChangePlace(EnvironmentServiceRow row, Func<LauncherEnvironmentApp, LauncherEnvironmentApp> change)
    {
        if (Current is { } environment)
        {
            Save(row, () => Catalog.ChangePlaceAsync(environment.Id, row.App.Id, change));
        }
    }

    internal void Choose(EnvironmentServiceRow row, bool isIn)
    {
        if (Current is { } environment && isIn != IsInEnvironment(row.App.Id))
        {
            Save(row, () => isIn
                ? Catalog.PutInAsync([row.App.Id], environment.Id)
                : Catalog.ChangePlaceAsync(environment.Id, row.App.Id, _ => null));
        }
        else if (Current is null && IsOwnList && isIn)
        {
            Save(row, () => InListAsync((list, name) => Catalog.PutInAsync([row.App.Id], list!.Value, name)));
        }
    }

    internal async Task<EnvironmentServiceLook> LookAsync(string path)
    {
        _folders[path] = await Task.Run(() => Directory.Exists(path));
        return await EnvironmentIcons.LookAsync(path, _shortcuts);
    }

    /// <summary>As last seen when the row was loaded: a row asks this while it is drawn, so not the disk.</summary>
    internal bool IsFolder(string path) => _folders.GetValueOrDefault(path);

    internal void RefreshCount() => Notify(nameof(CountText), nameof(HasAlive), nameof(CanPublishAny));

    /// <summary>The first reading of the services (tests wait for it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    private async Task LoadAsync()
    {
        try
        {
            await Task.Run(() => _runner!.LoadAsync());
            await BringCopyAsync();
            await DeliveryBus.RunOnUiAsync(() =>
            {
                _isLoaded = true;
                Catalog.Changed += OnCatalogChanged;
                _runner!.StatusChanged += OnStatusChanged;
                if (_publishes is not null)
                {
                    _publishes.Changed += OnPublishChanged;
                }

                Refresh();
            });
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    private void OnCatalogChanged() => _ = DeliveryBus.RunOnUiAsync(Refresh);

    private void OnStatusChanged(Guid appId) => _ = DeliveryBus.RunOnUiAsync(() =>
    {
        if (Rows.FirstOrDefault(r => r.App.Id == appId) is { } row)
        {
            row.Update(row.App, _runner!.StatusOf(appId));
            AfterStatus();
        }
    });

    /// <summary>Rows keep their object, so an open setup and the keyboard focus stay where they are.</summary>
    private void Refresh()
    {
        if (!_isLoaded)
        {
            return;
        }

        LauncherData data = Data;
        List<LauncherApp> apps = IsChoosing ? [.. data.Apps]
            : Current is { } environment ? [.. environment.Apps.Select(a => data.App(a.AppId)).OfType<LauncherApp>()]
            : IsOwnList ? [] : [.. data.Apps];
        for (int i = 0; i < apps.Count; i++)
        {
            int at = -1;
            for (int j = i; j < Rows.Count && at < 0; j++)
            {
                at = Rows[j].App.Id == apps[i].Id ? j : -1;
            }

            if (at < 0)
            {
                Rows.Insert(i, new EnvironmentServiceRow(this, apps[i]));
            }
            else if (at != i)
            {
                Rows.Move(at, i);
            }

            Rows[i].Update(apps[i], _runner!.StatusOf(apps[i].Id));
        }

        while (Rows.Count > apps.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }

        Notify(nameof(EnvironmentName), nameof(EnvironmentChoices), nameof(IsEmpty), nameof(OffersChoice), nameof(EmptyText), nameof(RemovedText));
        AfterStatus();
    }

    private void AfterStatus()
    {
        RefreshCount();
        if (!Rows.Any(r => r.IsAlive))
        {
            _ticking?.Dispose();
            _ticking = null;
        }
        else
        {
            _ticking ??= GetAppService<ScheduledAlertService>()?.SubscribeLive(Tick, LiveTickRate.Second);
        }
    }

    private void Tick()
    {
        foreach (EnvironmentServiceRow row in Rows.Where(r => r.IsAlive))
        {
            row.Tick();
        }
    }

    private async Task OnRowAsync(EnvironmentServiceRow row, Func<Task<string?>> work)
    {
        row.IsNew = false;
        row.IsBusy = true;
        row.ForgetPublish();
        try
        {
            row.Notice = await work() ?? string.Empty;
        }
        finally
        {
            row.IsBusy = false;
        }
    }

    private async Task StartAllAsync()
    {
        IReadOnlyList<LauncherEnvironmentApp> places = Current?.Apps ?? (IsOwnList ? [] : [.. Data.Apps.Select(a => new LauncherEnvironmentApp(a.Id))]);
        int toStart = Rows.Count(r => !r.IsAlive);
        if (Current is null && !IsOwnList && toStart > ManyServices
            && !await ConfirmAsync($"Start {toStart} services?", "This starts everything in the list. An environment starts only the services you choose for it.", "Start all", DialogTone.Info))
        {
            return;
        }

        Report(await _runner!.LaunchAsync(places, BoardId));
    }

    private async Task StopAllAsync()
    {
        EnvironmentServiceRow[] mine = [.. Mine];
        if (await MayEndAsync([.. mine.Where(r => r.IsAlive)]))
        {
            Notice = string.Join('\n', await _runner!.StopAllAsync([.. mine.Select(r => r.App.Id)]));
        }
    }

    private async Task RestartAllAsync()
    {
        EnvironmentServiceRow[] alive = [.. Mine.Where(r => r.IsAlive)];
        if (alive.Length > 0 && await MayEndAsync(alive))
        {
            Report(await _runner!.RestartAllAsync([.. alive.Select(r => r.App.Id)], BoardId));
        }
    }

    private void Report(LauncherLaunchResult result) => Notice = string.Join('\n', result.Problems);

    /// <summary>Asks before a program with windows is ended: it gets no chance to save.</summary>
    private async Task<bool> MayEndAsync(IReadOnlyList<EnvironmentServiceRow> rows)
    {
        string names = string.Join(", ", rows.Where(r => r is { IsAlive: true, HasWindows: true }).Select(r => r.Name));
        return names.Length == 0 || await ConfirmAsync($"Stop {names}?", "It ends at once. Work in it that is not saved is lost.", "Stop", DialogTone.Warning);
    }

    private Task<bool> ConfirmAsync(string title, string message, string confirm, DialogTone tone) =>
        Tools?.Dialogs?.ConfirmAsync(title, message, confirm, "Cancel", tone) ?? Task.FromResult(false);

    private async Task ReorderAsync(DropRequest? request)
    {
        if (request is { Payload: EnvironmentServiceRow moved, Target: EnvironmentServiceRow target } && !ReferenceEquals(moved, target))
        {
            int from = Rows.IndexOf(moved);
            int to = Rows.IndexOf(target) + (request.Placement == DropPlacement.After ? 1 : 0);
            await Catalog.MoveAppAsync(moved.App.Id, from < to ? to - 1 : to, Current?.Id);
        }
    }

    private void PickFolder()
    {
        if (Host?.CreateActionContext().Board.CreationServices?.PickFolder("Choose the folder of the service") is { Length: > 0 } folder)
        {
            AddCommand.Execute(new[] { folder });
        }
    }

    private void PickFile()
    {
        if (Host?.CreateActionContext().Board.CreationServices?.PickFile("Choose the program, script or shortcut", "Programs, scripts and shortcuts|*.exe;*.bat;*.cmd;*.ps1;*.lnk;*.url;*.sln;*.slnx;*.csproj|All files (*.*)|*.*") is { Length: > 0 } file)
        {
            AddCommand.Execute(new[] { file });
        }
    }

    private async Task PasteFromMenuAsync()
    {
        if (!await PasteAsync())
        {
            Notice = "Copy a file, a folder, a path or a web address first.";
        }
    }

    /// <returns>What to tell the user.</returns>
    private async Task<IReadOnlyList<string>> AddAppsAsync(IReadOnlyList<LauncherApp> apps)
    {
        foreach (EnvironmentServiceRow row in Rows)
        {
            row.IsNew = false;
        }

        if (apps.Count == 0)
        {
            return [];
        }

        HashSet<Guid> before = [.. Rows.Select(r => r.App.Id)];
        IReadOnlyList<Guid> ids = [];
        await InListAsync(async (list, name) => ids = await Catalog.AddAppsAsync(apps, list, newName: name));
        Refresh();
        foreach (EnvironmentServiceRow row in Rows.Where(r => ids.Contains(r.App.Id) && !before.Contains(r.App.Id)))
        {
            row.IsNew = true;
        }

        string known = string.Join(", ", Rows.Where(r => ids.Contains(r.App.Id) && before.Contains(r.App.Id)).Select(r => r.Name));
        return known.Length == 0 ? [] : [$"Already here: {known}"];
    }

    /// <summary>Adds to the environment that the card shows. The first service of a card's own list makes one.</summary>
    /// <param name="add">Gets the environment, null for all services, and the name for one that has to be made.</param>
    private async Task InListAsync(Func<Guid?, string?, Task> add)
    {
        await BringCopyAsync();
        if (Current is not null || !IsOwnList)
        {
            await add(Current?.Id, null);
            return;
        }

        Guid list = _newList ??= Guid.NewGuid();
        await add(list, string.IsNullOrWhiteSpace(Title) || Title == Definition.NewTitle ? Definition.DisplayName : Title);
        if (_newList == list) // else another add has shown it, or the card was cleared meanwhile
        {
            _newList = null;
            await ApplyAsync(c => c.SetOwn(list), reload: false);
            Refresh();
        }
    }

    /// <summary>A copied card gets its own copy of the list, once.</summary>
    private async Task BringCopyAsync()
    {
        try
        {
            if (ElementCore.Data is { Own: true, CopyOf: { } from, EnvironmentId: { } own })
            {
                await Catalog.CopyEnvironmentAsync(from, own);
            }
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    private void Show(Guid environment)
    {
        if (environment != Current?.Id) // the card's own list stays its own
        {
            Saving = ApplyAsync(c => c.SetEnvironment(environment));
        }
    }

    private async Task FinishPickAsync(Func<EnvironmentPick, IReadOnlyList<LauncherApp>> chosen)
    {
        if (Pick is { } pick)
        {
            Notice = string.Join('\n', await AddAppsAsync(chosen(pick)));
            Pick = _picks.TryDequeue(out LauncherFind? next) ? new EnvironmentPick(next) : null;
        }
    }

    private async Task NewEnvironmentAsync()
    {
        if (await AskNameAsync("New Environment", string.Empty) is { } name)
        {
            LauncherEnvironment made = await Catalog.SaveEnvironmentAsync(new LauncherEnvironment { Name = name });
            await ApplyAsync(c => c.SetOwn(made.Id));
            IsChoosing = Data.Apps.Count > 0;
        }
    }

    private async Task RenameEnvironmentAsync()
    {
        if (Current is { } environment && await AskNameAsync("Rename Environment", environment.Name) is { } name)
        {
            await Catalog.SaveEnvironmentAsync(environment with { Name = name });
        }
    }

    private async Task CopyEnvironmentAsync()
    {
        if (Current is { } environment)
        {
            LauncherEnvironment copy = await Catalog.SaveEnvironmentAsync(environment with { Id = Guid.NewGuid(), Name = $"{environment.Name} copy", ImportKey = null });
            await ApplyAsync(c => c.SetOwn(copy.Id));
        }
    }

    private async Task DeleteEnvironmentAsync()
    {
        if (Current is { } environment && await ConfirmAsync($"Delete {environment.Name}?", "It goes from every card that shows it. Its services stay in the list of all services, and what runs goes on.", "Delete", DialogTone.Danger))
        {
            await Catalog.DeleteEnvironmentAsync(environment.Id);
            await ApplyAsync(c =>
            {
                if (IsOwnList)
                {
                    c.SetOwn(null);
                }
                else
                {
                    c.SetEnvironment(null);
                }
            });
        }
    }

    private async Task<string?> AskNameAsync(string title, string now) =>
        Host is not null && (await Host.PromptAsync(title, "Name, for example Work", now))?.Trim() is { Length: > 0 } name ? name : null;

    /// <summary>The database of the older tool is only read; what it would add is shown first.</summary>
    private async Task ImportAsync()
    {
        if (GetAppService<IEnvLauncherReader>() is not { } reader
            || (GetAppService<IElementFilePicker>() ?? WpfElementFilePicker.Instance).PickOpenFile("Choose the database of EnvLauncher", "EnvLauncher database (*.db)|*.db|All files (*.*)|*.*") is not { } file)
        {
            return;
        }

        LauncherData read = await Task.Run(() => reader.ReadAsync(file));
        LauncherImport plan = LauncherImport.Plan(read, Data);
        if (plan.IsEmpty)
        {
            Notice = "Everything in it is already here.";
            return;
        }

        string message = string.Join('\n', new[]
        {
            Line("services", plan.New.Apps.Select(a => a.Name)), Line("environments", plan.New.Environments.Select(e => e.Name)),
            Line("IDEs", plan.New.Ides.Select(i => i.Name)), Line("types", plan.New.Types.Select(t => t.Name)),
            plan.KnownApps + plan.KnownEnvironments > 0 ? $"Already here: {plan.KnownApps} services, {plan.KnownEnvironments} environments." : string.Empty,
            "Notes are not read. Nothing starts."
        }.Where(l => l.Length > 0));
        if (await ConfirmAsync("Import from EnvLauncher?", message, "Import", DialogTone.Info))
        {
            LauncherImport done = await Catalog.ImportAsync(read);
            Notice = $"Added {done.New.Apps.Count} services and {done.New.Environments.Count} environments.";
        }

        static string Line(string what, IEnumerable<string> names)
        {
            string[] all = [.. names];
            return all.Length == 0 ? string.Empty : $"{all.Length} {what}: {string.Join(", ", all.Take(12))}{(all.Length > 12 ? " …" : string.Empty)}";
        }
    }
}
