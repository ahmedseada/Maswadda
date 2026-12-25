using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Services;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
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
    public override string Description => "Starts, stops and watches your services: projects, programs, scripts and web addresses";
    public override string BadgeText => "ENVIRONMENT";
    public override string BadgeColor => "#0F766E";
    public override string IconKey => "IconElementEnvironment";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 34;
    public override Size DefaultSize => new(480, 340);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Environment/EnvironmentElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => EnvironmentElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new EnvironmentElementCore().Save();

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
/// The Environment card. It shows the services of one environment, or all; they are the same on every card. Opening a pad
/// or adding a service starts nothing: only the buttons do.
/// </summary>
public sealed class EnvironmentElementViewModel : CoreElementViewModel<EnvironmentElementCore>, IPasteTarget
{
    private const int MaxAdded = 50;
    private const int ManyServices = 6;
    private const double CompactHeight = 96;

    private readonly LauncherRunner? _runner;
    private readonly ILauncherProcessPort? _processes;
    private readonly IShortcutReader? _shortcuts;
    private readonly ConcurrentDictionary<string, bool> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<LauncherFind> _picks = new();
    private IDisposable? _ticking;
    private EnvironmentPick? _pick;
    private EnvironmentOutput? _output;
    private string _notice = string.Empty;
    private bool _isChoosing;
    private bool _isLoading;
    private bool _isLoaded;

    public EnvironmentElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        Catalog = GetAppService<LauncherCatalog>()!;
        _runner = GetAppService<LauncherRunner>();
        _processes = GetAppService<ILauncherProcessPort>();
        _shortcuts = GetAppService<IShortcutReader>();
        StartAllCommand = new AsyncRelayCommand(StartAllAsync, onError: OnError);
        StopAllCommand = new AsyncRelayCommand(StopAllAsync, onError: OnError);
        RestartAllCommand = new AsyncRelayCommand(RestartAllAsync, onError: OnError);
        AddCommand = new AsyncRelayCommand<IReadOnlyList<string>>(paths => AddAsync(paths ?? []), onError: OnError, allowReentrancy: true);
        AddPickedCommand = new AsyncRelayCommand(() => FinishPickAsync(p => [.. p.Choices.Where(c => c.IsChecked).Select(c => c.App)]), onError: OnError);
        AddFileCommand = new AsyncRelayCommand(() => FinishPickAsync(p => [p.Find.File!]), onError: OnError);
        CancelPickCommand = new AsyncRelayCommand(() => FinishPickAsync(_ => []), onError: OnError);
        DoneChoosingCommand = new RelayCommand(() => IsChoosing = false, onError: OnError);
        CloseOutputCommand = new RelayCommand(() => Output = null, onError: OnError);
        ReorderCommand = new AsyncRelayCommand<DropRequest>(ReorderAsync, r => r is { Payload: EnvironmentServiceRow, Target: EnvironmentServiceRow } && !IsChoosing, OnError);
    }

    internal LauncherCatalog Catalog { get; }

    internal LauncherData Data => Catalog?.Data ?? LauncherData.Empty;

    internal DateTimeOffset Now => (GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock).UtcNow;

    /// <summary>The last change that a field or a tick started; a test waits for it.</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    public ICommand StartAllCommand { get; }

    public ICommand StopAllCommand { get; }

    /// <summary>Stops the services that run and starts them again.</summary>
    public ICommand RestartAllCommand { get; }

    /// <summary>Adds paths and web addresses (parameter: a list of text). It starts nothing.</summary>
    public ICommand AddCommand { get; }

    public ICommand AddPickedCommand { get; }

    public ICommand AddFileCommand { get; }

    public ICommand CancelPickCommand { get; }

    public ICommand DoneChoosingCommand { get; }

    public ICommand CloseOutputCommand { get; }

    public ICommand ReorderCommand { get; }

    public ObservableCollection<EnvironmentServiceRow> Rows { get; } = [];

    private LauncherEnvironment? Current => Data.Environment(ElementCore.Data.EnvironmentId);

    public string EnvironmentName => Current?.Name ?? "All services";

    public bool IsCompact => ElementCore.Data.IsCompact;

    public bool IsEmpty => _isLoaded && Rows.Count == 0 && Pick is null;

    public string EmptyText => Current is null || Data.Apps.Count == 0
        ? "Drop a folder, a program or a link here, or press + Add service."
        : "No service in this environment yet. Drop one here, press + Add service, or choose from your services in the menu above.";

    /// <summary>The list and its buttons are shown, not the output.</summary>
    public bool ShowsList => !IsCompact && Output is null;

    public bool ShowsOutput => !IsCompact && Output is not null;

    public bool HasAlive => Rows.Any(r => r.IsAlive);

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
                Notify(nameof(HasPick), nameof(IsEmpty));
            }
        }
    }

    public bool HasPick => Pick is not null;

    public EnvironmentOutput? Output
    {
        get => _output;
        private set
        {
            EnvironmentOutput? before = _output;
            if (SetProperty(ref _output, value))
            {
                before?.Dispose();
                Notify(nameof(ShowsList), nameof(ShowsOutput));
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
                new("environment.all", "All services", CoreCommand(c => c.SetEnvironment(null), "Environment")) { IsChecked = current is null, Group = ActionGroups.Open },
                .. Data.Environments.Select(e => new ActionDescriptor($"environment.{e.Id}", e.Name, CoreCommand(c => c.SetEnvironment(e.Id), "Environment")) { IsChecked = e.Id == current?.Id, Group = ActionGroups.Open }),
                new("environment.new", "New Environment…", new AsyncRelayCommand(NewEnvironmentAsync, onError: OnError)) { Group = ActionGroups.Edit, IconKey = "IconPlus" }
            ];
            if (current is not null)
            {
                choices.Add(new("environment.choose", "Choose Its Services", new RelayCommand(() => IsChoosing = true, onError: OnError)) { Group = ActionGroups.Edit });
                choices.Add(new("environment.rename", "Rename…", new AsyncRelayCommand(RenameEnvironmentAsync, onError: OnError)) { Group = ActionGroups.Edit, IconKey = "IconEdit" });
                choices.Add(new("environment.copy", "Duplicate", new AsyncRelayCommand(CopyEnvironmentAsync, onError: OnError)) { Group = ActionGroups.Edit });
                choices.Add(new("environment.delete", "Delete Environment…", new AsyncRelayCommand(DeleteEnvironmentAsync, onError: OnError)) { Group = ActionGroups.Edit, IsDestructive = true, IconKey = "IconTrash" });
            }

            choices.Add(new("environment.compact", "One Line", new AsyncRelayCommand(ToggleCompactAsync, onError: OnError)) { Group = ActionGroups.Card, IsChecked = IsCompact });
            choices.Add(new("environment.import", "Import from EnvLauncher…", new AsyncRelayCommand(ImportAsync, onError: OnError)) { Group = ActionGroups.Card, ToolTip = "Reads its database; you see what would be added first" });
            return choices;
        }
    }

    public override string? AiContextText => null;

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("environment.startAll", "Start All Services", StartAllCommand, ActionGroups.Element, 0, ActionPlacement.ContextMenu, iconKey: "IconPlay");
        actions.Add("environment.stopAll", "Stop All Services", StopAllCommand, ActionGroups.Element, 1, ActionPlacement.ContextMenu);
        actions.Add(new ActionDescriptor("environment.compact", "One Line", new AsyncRelayCommand(ToggleCompactAsync, onError: OnError))
        {
            Group = ActionGroups.Element, Order = 2, Placement = ActionPlacement.ContextMenu, IsChecked = IsCompact
        });
    }

    protected override void OnCoreReloaded()
    {
        Notify(nameof(IsCompact), nameof(ShowsList), nameof(ShowsOutput));
        if (_isLoaded)
        {
            IsChoosing = false;
            Refresh();
        }
        else if (!_isLoading && _runner is not null && Catalog is not null)
        {
            _isLoading = true;
            _ = LoadAsync();
        }
    }

    protected override void OnDisposing()
    {
        if (_runner is not null && Catalog is not null)
        {
            Catalog.Changed -= OnCatalogChanged;
            _runner.StatusChanged -= OnStatusChanged;
        }

        _ticking?.Dispose();
        _output?.Dispose();
        base.OnDisposing();
    }

    /// <summary>Ctrl+V on the card: files, paths and web addresses become services. Anything else is a paste for the pad.</summary>
    public async Task<bool> PasteAsync()
    {
        ClipboardPayload? clip = GetAppService<IClipboardPort>()?.InspectClipboard();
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

    internal async Task AddAsync(IReadOnlyList<string> paths)
    {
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
        if (ex is LauncherException)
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
        if (_processes is not null && row.RunId is not null)
        {
            Output = new EnvironmentOutput(row, _processes, DeliveryBus, text => CopyText(text, "The output"), OnError);
        }
    }

    internal async Task OpenTerminalAsync(EnvironmentServiceRow row)
    {
        string folder = await _runner!.FolderOfAsync(row.App, BoardId);
        if (System.Windows.Application.Current?.MainWindow is { } window)
        {
            TerminalCommands.OpenFolder.Execute(folder, window);
        }
    }

    internal async Task OpenFolderAsync(EnvironmentServiceRow row)
    {
        string folder = await _runner!.FolderOfAsync(row.App, BoardId);
        GetAppService<IShellLauncherPort>()?.OpenInDefaultApp(folder);
    }

    internal async Task RemoveAsync(EnvironmentServiceRow row)
    {
        if (Current is { } environment)
        {
            await Catalog.ChangePlaceAsync(environment.Id, row.App.Id, _ => null);
        }
    }

    internal async Task DeleteAsync(EnvironmentServiceRow row)
    {
        if (row.IsAlive)
        {
            row.Notice = "Stop it first.";
        }
        else if (await ConfirmAsync($"Delete {row.Name}?", "Its setup is deleted, also in every environment. Its folder and files stay.", "Delete", DialogTone.Danger))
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
                ? Catalog.SaveEnvironmentAsync(environment with { Apps = [.. environment.Apps, new LauncherEnvironmentApp(row.App.Id)] })
                : Catalog.ChangePlaceAsync(environment.Id, row.App.Id, _ => null));
        }
    }

    internal async Task<EnvironmentServiceLook> LookAsync(string path)
    {
        _folders[path] = await Task.Run(() => Directory.Exists(path));
        return await EnvironmentIcons.LookAsync(path, _shortcuts);
    }

    /// <summary>As last seen when the row was loaded: a row asks this while it is drawn, so not the disk.</summary>
    internal bool IsFolder(string path) => _folders.GetValueOrDefault(path);

    internal void RefreshCount() => Notify(nameof(CountText), nameof(HasAlive));

    private async Task LoadAsync()
    {
        try
        {
            await Task.Run(() => _runner!.LoadAsync());
            await DeliveryBus.RunOnUiAsync(() =>
            {
                _isLoaded = true;
                Catalog.Changed += OnCatalogChanged;
                _runner!.StatusChanged += OnStatusChanged;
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
        List<LauncherApp> apps = Current is { } environment && !IsChoosing ? [.. environment.Apps.Select(a => data.App(a.AppId)).OfType<LauncherApp>()] : [.. data.Apps];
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

        Notify(nameof(EnvironmentName), nameof(EnvironmentChoices), nameof(IsEmpty), nameof(EmptyText));
        AfterStatus();
    }

    private void AfterStatus()
    {
        RefreshCount();
        if (!HasAlive)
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
        IReadOnlyList<LauncherEnvironmentApp> places = Current?.Apps ?? [.. Data.Apps.Select(a => new LauncherEnvironmentApp(a.Id))];
        int toStart = Rows.Count(r => !r.IsAlive);
        if (Current is null && toStart > ManyServices
            && !await ConfirmAsync($"Start {toStart} services?", "This starts everything in the list. An environment starts only the services you choose for it.", "Start all", DialogTone.Info))
        {
            return;
        }

        Report(await _runner!.LaunchAsync(places, BoardId));
    }

    private async Task StopAllAsync()
    {
        if (await MayEndAsync([.. Rows.Where(r => r.IsAlive)]))
        {
            Notice = string.Join('\n', await _runner!.StopAllAsync([.. Rows.Select(r => r.App.Id)]));
        }
    }

    private async Task RestartAllAsync()
    {
        EnvironmentServiceRow[] alive = [.. Rows.Where(r => r.IsAlive)];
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
        IReadOnlyList<Guid> ids = await Catalog.AddAppsAsync(apps, Current?.Id);
        Refresh();
        foreach (EnvironmentServiceRow row in Rows.Where(r => ids.Contains(r.App.Id) && !before.Contains(r.App.Id)))
        {
            row.IsNew = true;
        }

        string known = string.Join(", ", Rows.Where(r => ids.Contains(r.App.Id) && before.Contains(r.App.Id)).Select(r => r.Name));
        return known.Length == 0 ? [] : [$"Already here: {known}"];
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
            await ApplyAsync(c => c.SetEnvironment(made.Id));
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
            await ApplyAsync(c => c.SetEnvironment(copy.Id));
        }
    }

    private async Task DeleteEnvironmentAsync()
    {
        if (Current is { } environment && await ConfirmAsync($"Delete {environment.Name}?", "Its services stay in the list of all services, and what runs goes on.", "Delete", DialogTone.Danger))
        {
            await Catalog.DeleteEnvironmentAsync(environment.Id);
            await ApplyAsync(c => c.SetEnvironment(null));
        }
    }

    private async Task<string?> AskNameAsync(string title, string now) =>
        Host is not null && (await Host.PromptAsync(title, "Name, for example Work", now))?.Trim() is { Length: > 0 } name ? name : null;

    private async Task ToggleCompactAsync()
    {
        bool compact = !IsCompact;
        double height = compact ? CompactHeight : ElementCore.Data.FullHeight ?? Definition.DefaultSize.Height;
        double? full = compact ? Height : null;
        Output = null;
        UpdateSizeFromResize(Width, height, DateTimeOffset.UtcNow);
        await ApplyAsync(c => c.SetCompact(compact, full));
        if (Host is not null)
        {
            await Host.SaveElementAsync(this);
        }
    }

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
