using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.TestServers;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Projects with their published files, and where each one goes in IIS.</summary>
public sealed class DeployElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Deploy;
    public override string DisplayName => "Deploy";
    public override IReadOnlyList<string> OtherNames => ["iis", "publish", "website", "application pool", "app pool", "server", "release", "rollback", "نشر", "خادم ويب", "موقع"];
    public override string Description => "Puts published projects on IIS, shows how they are, and goes back to an older version";
    public override string BadgeColor => "#0369A1";
    public override string IconKey => "IconElementDeploy";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 20;
    public override Size DefaultSize => new(480, 260);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Deploy/DeployElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => DeployElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new DeployElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new DeployElementViewModel(this, model, services);
}

/// <summary>
/// The projects of the card. What is long or shared by cards is in <see cref="DeployRuns"/>. Only a click of the user of this computer
/// publishes, deploys or changes IIS: loading, pasting, undo, copying, agents, hooks and guests never do.
/// </summary>
public sealed class DeployElementViewModel : CoreElementViewModel<DeployElementCore>
{
    public const string IisPage = "https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/";
    public const string HostingBundlePage = "https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/hosting-bundle";

    private string? _notice;
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private bool _isLookWaiting;
    private bool _isBusy;
    private bool _isRegistered;
    private DeployIisView? _iis;
    private DeployLogView? _log;
    private DeployVersionsView? _versions;

    public DeployElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ConnectCommand = new AsyncRelayCommand(() => ConnectAsync(waitsForAll: true), () => CanUse && !_isBusy, ex => Report("Connect to IIS", ex));
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), onError: ex => Report("State of the Projects", ex));
        WatchCommand = new AsyncRelayCommand(() => RefreshAsync(isWatch: true), onError: ex => Report("State of the Projects", ex));
        OpenNoticeCommand = new RelayCommand(() => Open(NoticeAddress ?? string.Empty));
        DeployAllCommand = new AsyncRelayCommand(DeployAllAsync, () => CanUse && !_isBusy && Rows.Any(r => r.Newest is not null && r.Newest.Id != r.Live), ex => Report("Deploy All", ex));
        AddProjectCommand = new AsyncRelayCommand(AddProjectAsync, () => CanUse, ex => Report("Add a Project", ex));
        AddPublishedCommand = new AsyncRelayCommand(AddPublishedAsync, () => CanUse, ex => Report("Add a Published Folder", ex));
        DropCommand = new AsyncRelayCommand<IReadOnlyList<string>>(DropAsync, _ => CanUse, ex => Report("Add to Deploy", ex));
        ShowProjectsCommand = new RelayCommand(() => ShowPart(null));
        ShowIisCommand = new RelayCommand(ShowIis, () => CanUse, ex => Report("IIS", ex));
        OpenIisPageCommand = new RelayCommand(() => Open(IisPage));
        OpenBundlePageCommand = new RelayCommand(() => Open(HostingBundlePage));
        DismissCommand = new RelayCommand(() => Notice = null);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsHeld))
            {
                NotifyAll();
            }
        };
        if (Runs is { } runs)
        {
            runs.Changed += OnRunsChanged;
            if (IsOwn)
            {
                _isRegistered = true;
                runs.Open(this);
            }
        }
    }

    public ObservableCollection<DeployRow> Rows { get; } = [];

    /// <summary>Starts the helper; Windows asks for an administrator.</summary>
    public ICommand ConnectCommand { get; }

    /// <summary>Asks IIS and the projects now.</summary>
    public ICommand RefreshCommand { get; }

    /// <summary>Asked by the card's body every few seconds while it can be seen.</summary>
    public ICommand WatchCommand { get; }

    /// <summary>Opens the page that the notice names.</summary>
    public ICommand OpenNoticeCommand { get; }

    public ICommand DeployAllCommand { get; }

    public ICommand AddProjectCommand { get; }

    public ICommand AddPublishedCommand { get; }

    /// <summary>Takes dropped folders and project files.</summary>
    public ICommand DropCommand { get; }

    public ICommand ShowProjectsCommand { get; }

    public ICommand ShowIisCommand { get; }

    public ICommand OpenIisPageCommand { get; }

    public ICommand OpenBundlePageCommand { get; }

    public ICommand DismissCommand { get; }

    /// <summary>Tests put their own in place of the browser.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    public IReadOnlyList<ActionDescriptor> AddChoices => new ActionList()
        .Add("deploy.addProject", "Project Folder…", AddProjectCommand, ActionGroups.Open, 0, toolTip: "Adds it to the card; Publish or Deploy starts the build", iconKey: "IconFolder")
        .Add("deploy.addPublished", "Published Folder…", AddPublishedCommand, ActionGroups.Open, 1, toolTip: "Takes a folder that is already published, as it is").Build();

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>The websites and pools of this computer instead of the projects.</summary>
    public DeployIisView? Iis
    {
        get => _iis;
        private set => SetProperty(ref _iis, value);
    }

    public DeployLogView? Log
    {
        get => _log;
        private set => SetProperty(ref _log, value);
    }

    public DeployVersionsView? Versions
    {
        get => _versions;
        private set => SetProperty(ref _versions, value);
    }

    public bool ShowsIis => Iis is not null;

    public bool ShowsLog => Log is not null;

    public bool ShowsVersions => Versions is not null;

    public bool ShowsProjects => !ShowsIis && !ShowsLog && !ShowsVersions;

    /// <summary>The switch between the projects and IIS is there. An empty card has only its hint.</summary>
    public bool ShowsTop => !ShowsLog && !ShowsVersions && (!IsEmpty || ShowsIis);

    public bool ShowsHint => IsEmpty && ShowsProjects;

    public string? Notice
    {
        get => _notice;
        internal set
        {
            if (SetProperty(ref _notice, value))
            {
                Notify(nameof(NoticeAddress), nameof(NoticeLink));
            }
        }
    }

    public string? NoticeAddress => DeployTexts.AddressIn(Notice);

    public string? NoticeLink => DeployTexts.LinkText(NoticeAddress);

    public bool IsConnected => Runs?.IsConnected == true;

    /// <summary>The quiet line with "Connect".</summary>
    public bool ShowsConnect => CanUse && Runs?.Iis is not null && Runs.Readiness is { Installed: true, Connected: false } && (Rows.Count > 0 || ShowsIis);

    public bool NeedsIis => CanUse && Runs?.Readiness is { Installed: false } && (Rows.Count > 0 || ShowsIis);

    /// <summary>An ASP.NET Core project is here, and Microsoft's part for it is not.</summary>
    public bool NeedsBundle => CanUse && Runs?.Readiness is { Installed: true, HasAspNetCore: false } && ElementCore.Data.Projects.Any(p => p.Kind == DeployKind.AspNetCore);

    public DeployRuns? Runs => GetAppService<DeployRuns>();

    /// <summary>It is the user's own card and not held by somebody else.</summary>
    public bool CanUse => IsOwn && !IsHeld && Runs is not null;

    /// <summary>Folders and accounts of this computer: no model and no agent reads them.</summary>
    public override string? AiContextText => null;

    internal override string? EndsWhenDeleted => Rows.Count == 0 ? null
        : "IIS is not touched: what is deployed stays there and goes on. The card's published files go when Maswadda starts the next time, so undo still brings them back.";

    protected override string ContentName => Counted(ElementCore.Data.Projects.Count, "project", "projects");

    protected override string? ClearNote => "IIS is not touched: what is deployed stays there and goes on.";

    internal DeployElementData Data => ElementCore.Data;

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    protected override void StopWork()
    {
        foreach (DeployRow row in Rows)
        {
            Runs?.Cancel(row.Project.Id);
        }

        ShowPart(null);
        base.StopWork();
    }

    protected override void OnCoreReloaded()
    {
        DeployProject[] projects = [.. ElementCore.Data.Projects];
        foreach (DeployRow gone in Rows.Where(r => projects.All(p => p.Id != r.Project.Id)).ToList())
        {
            Rows.Remove(gone);
        }

        for (int i = 0; i < projects.Length; i++)
        {
            int at = Rows.ToList().FindIndex(r => r.Project.Id == projects[i].Id);
            if (at < 0)
            {
                Rows.Insert(i, new DeployRow(this, projects[i]));
            }
            else if (at != i)
            {
                Rows.Move(at, i);
            }
        }

        if (IsOwn && Runs is { } runs)
        {
            _ = runs.CopyFilesAsync(Id, ElementCore.Data);
        }

        if ((Log is { } log && !Rows.Contains(log.Row)) || (Versions is { } versions && !Rows.Contains(versions.Row)))
        {
            ShowPart(null);
        }

        NotifyAll();
    }

    protected override void OnDisposing()
    {
        ShowPart(null);
        if (Runs is { } runs)
        {
            runs.Changed -= OnRunsChanged;
            if (_isRegistered)
            {
                runs.Close(this);
                runs.Forget(ElementCore.Data.Projects.Select(p => p.Id));
            }
        }

        base.OnDisposing();
    }

    /// <summary>A change from work in the background, as an edit of this card.</summary>
    internal async Task<bool> TakeChangeAsync(Action<DeployElementCore> change)
    {
        bool isDone = false;
        await DeliveryBus.RunOnUiAsync(async () =>
        {
            if (!IsDisposed && Host is not null)
            {
                await ApplyAsync(change);
                isDone = true;
            }
        }).ConfigureAwait(false);
        return isDone;
    }

    internal void Report(string what, Exception ex)
    {
        if (ex is DeployException or TestServerException)
        {
            if (!IsDisposed)
            {
                Notice = ex.Message;
            }
        }
        else if (ex is not OperationCanceledException)
        {
            Notifications.ReportCrash(what, ex);
        }
    }

    internal void Open(string address)
    {
        if (address.Length > 0)
        {
            OpenAddress(address);
        }
    }

    internal void Copy(string text, string what) => CopyText(text, what);

    internal async Task<bool> ConfirmAsync(string title, string text, string yes, DialogTone tone = DialogTone.Warning) =>
        Tools?.Dialogs is { } dialogs && await dialogs.ConfirmAsync(title, text, yes, "Cancel", tone) && !IsDisposed && CanUse;

    internal IDialogService? Dialogs => Tools?.Dialogs;

    internal string? PickFolder(string title) => Host?.CreateActionContext().Board.CreationServices?.PickFolder(title) is { Length: > 0 } folder ? folder : null;

    internal Task OnUiAsync(Action work) => DeliveryBus.RunOnUiAsync(work);

    // ---------------------------------------------------------------- IIS and what it says

    /// <summary>True when IIS answers. It is called only from a click, because Windows may ask for an administrator.</summary>
    /// <param name="waitsForAll">Until the state of every project is known. Otherwise only IIS itself is asked, and the projects in the background.</param>
    internal async Task<bool> ConnectAsync(bool waitsForAll = false)
    {
        if (Runs is not { } runs || !CanUse)
        {
            return false;
        }

        Notice = null;
        if (runs.Iis is null)
        {
            Notice = "This Maswadda has no part that manages IIS.";
            return false;
        }

        if (!runs.IsConnected)
        {
            SetBusy(true);
            try
            {
                await runs.RefreshAsync([]);
                if (runs.Readiness is { Installed: false })
                {
                    return false; // the card says so, with a link
                }

                if (!runs.IsConnected)
                {
                    await runs.ConnectAsync();
                }
            }
            finally
            {
                SetBusy(false);
            }
        }

        if (waitsForAll)
        {
            await RefreshAsync();
        }
        else
        {
            await runs.LookForFilesAsync(Id, ElementCore.Data);
            await runs.RefreshAsync([]);
            LookLater();
        }

        return !IsDisposed && runs.IsConnected;
    }

    /// <param name="isWatch">Only a look: it asks the projects themselves when IIS changed or a minute is over.</param>
    internal async Task RefreshAsync(bool isWatch = false)
    {
        if (!CanUse || Runs is not { } runs || (isWatch && _refreshing.CurrentCount == 0))
        {
            return;
        }

        await _refreshing.WaitAsync();
        _isLookWaiting = false;
        try
        {
            await runs.LookForFilesAsync(Id, ElementCore.Data);
            Guid[] projects = [.. ElementCore.Data.Projects.Select(p => p.Id)];
            await (isWatch ? runs.WatchAsync(projects) : runs.RefreshAsync(projects));
        }
        finally
        {
            _refreshing.Release();
        }
    }

    /// <summary>Looks at all projects in the background. One look that waits for its turn is enough.</summary>
    private void LookLater()
    {
        if (!_isLookWaiting)
        {
            _isLookWaiting = true;
            _ = Guard("State of the Projects", () => RefreshAsync());
        }
    }

    private void OnRunsChanged(Guid? project)
    {
        _ = DeliveryBus.RunOnUiAsync(() =>
        {
            if (IsDisposed)
            {
                return;
            }

            if (project is null)
            {
                NotifyAll();
            }
            else if (Rows.FirstOrDefault(r => r.Project.Id == project) is { } row)
            {
                row.Update(row.Project, Runs);
                Versions?.Update();
                RaiseCanExecute(DeployAllCommand);
            }
        });
    }

    // ---------------------------------------------------------------- the parts of the card

    internal void ShowLog(DeployRow row)
    {
        ShowPart(null);
        Log = new DeployLogView(this, row);
        NotifyParts();
    }

    internal void ShowVersions(DeployRow row)
    {
        ShowPart(null);
        Versions = new DeployVersionsView(this, row);
        NotifyParts();
    }

    private void ShowIis()
    {
        if (Iis is null)
        {
            ShowPart(new DeployIisView(this));
            _ = Guard("IIS", () => RefreshAsync());
        }
    }

    private void ShowPart(DeployIisView? iis)
    {
        Log?.Dispose();
        (Log, Versions, Iis) = (null, null, iis);
        NotifyParts();
    }

    private async Task Guard(string what, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Report(what, ex);
        }
    }

    private void NotifyParts() => Notify(nameof(ShowsIis), nameof(ShowsLog), nameof(ShowsVersions), nameof(ShowsProjects), nameof(ShowsTop), nameof(ShowsHint), nameof(ShowsConnect), nameof(NeedsIis));

    private void NotifyAll()
    {
        foreach (DeployRow row in Rows)
        {
            row.Update(ElementCore.Find(row.Project.Id) ?? row.Project, Runs);
        }

        Versions?.Update();
        Iis?.Update();
        Notify(nameof(IsEmpty), nameof(ShowsTop), nameof(ShowsHint), nameof(IsConnected), nameof(ShowsConnect), nameof(NeedsIis), nameof(NeedsBundle), nameof(CanUse));
        RaiseCanExecute(ConnectCommand, DeployAllCommand, AddProjectCommand, AddPublishedCommand, ShowIisCommand);
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        RaiseCanExecute(ConnectCommand, DeployAllCommand);
    }

    // ---------------------------------------------------------------- adding and publishing

    private async Task DropAsync(IReadOnlyList<string>? paths)
    {
        foreach (string path in paths ?? [])
        {
            if (IsDisposed || !CanUse)
            {
                return;
            }

            // A project says so itself; what the publisher does not know can still be a published folder.
            Notice = null;
            if (Runs?.Publisher is not null && await LookAsync(path) is { } choices)
            {
                await AddSourceAsync(path, choices);
            }
            else if (await Task.Run(() => Directory.Exists(path)))
            {
                await AddFolderAsync(path, null);
            }
            else
            {
                Notice = $"{Path.GetFileName(path)} is no project and no published folder.";
            }
        }
    }

    private async Task<PublishChoices?> LookAsync(string path)
    {
        try
        {
            return await Task.Run(() => Runs!.Publisher!.LookAsync(path));
        }
        catch (DeployException)
        {
            return null;
        }
    }

    private async Task AddProjectAsync()
    {
        Notice = null;
        if (Runs?.Publisher is not { } publisher)
        {
            Notice = "This Maswadda has no part that publishes projects. Add a published folder.";
            return;
        }

        if (PickFolder("Choose the project's folder") is { } folder)
        {
            await AddSourceAsync(folder, await Task.Run(() => publisher.LookAsync(folder)));
        }
    }

    /// <summary>Only puts it on the card: it is published when the user says so.</summary>
    private async Task AddSourceAsync(string source, PublishChoices choices)
    {
        if (await AskEnvironmentAsync(choices, null) is not { } environment || IsDisposed || !CanUse)
        {
            return;
        }

        DeployProject project = (ElementCore.FindSource(source) ?? new DeployProject { Name = choices.Name, Source = source }) with { Kind = choices.Kind, Environment = environment };
        await ApplyAsync(core => core.Put(project));
    }

    /// <summary>The only environment, or the one the user picks; null when the user picks none.</summary>
    private async Task<string?> AskEnvironmentAsync(PublishChoices choices, string? now)
    {
        if (choices.Environments.Count <= 1 || Tools?.Dialogs is not { } dialogs)
        {
            return choices.Environments.FirstOrDefault() ?? string.Empty;
        }

        DialogChoice? choice = await dialogs.PickAsync("Publish with which environment?", $"{choices.Name} knows these. The card remembers it.",
            [.. choices.Environments.Select(e => new DialogChoice(e, e))], selectedKey: now is not null && choices.Environments.Contains(now) ? now : choices.Environments[0]);
        return choice?.Key;
    }

    internal async Task ChooseEnvironmentAsync(DeployProject project)
    {
        if (Runs?.Publisher is not { } publisher)
        {
            return;
        }

        PublishChoices choices = await Task.Run(() => publisher.LookAsync(project.Source));
        if (choices.Environments.Count <= 1)
        {
            Notice = $"{project.Name} has only one environment.";
        }
        else if (await AskEnvironmentAsync(choices, project.Environment) is { } environment && !IsDisposed && CanUse && ElementCore.Find(project.Id) is { } now)
        {
            await ApplyAsync(core => core.Put(now with { Environment = environment }));
        }
    }

    /// <summary>Makes a new version from the project's source.</summary>
    internal async Task<bool> PublishAsync(DeployProject project)
    {
        if (Runs is not { Files: { } files, Publisher: { } publisher } runs)
        {
            Notice = "This Maswadda has no part that publishes projects. Add a published folder.";
            return false;
        }

        Notice = null;
        return await runs.RunAsync(project.Id, DeployState.Publishing, async (run, ct) =>
        {
            DeployVersion version = await files.AddAsync(Id, project.Id, project.Environment,
                (folder, stop) => publisher.PublishAsync(new PublishRequest(project.Source, project.Environment, folder), runs.ReportTo(project.Id, run), stop), ct).ConfigureAwait(false);
            await runs.ChangeAsync(Id, $"Publish {project.Name}", core => core.AddVersion(core.Find(project.Id) ?? project, version), CancellationToken.None).ConfigureAwait(false);
        });
    }

    private async Task AddPublishedAsync()
    {
        Notice = null;
        if (PickFolder("Choose the published folder") is { } folder)
        {
            await AddFolderAsync(folder, null);
        }
    }

    internal async Task UpdateFromFolderAsync(DeployProject project)
    {
        Notice = null;
        if (PickFolder($"Choose the new published folder of {project.Name}") is { } folder)
        {
            await AddFolderAsync(folder, project);
        }
    }

    /// <summary>Takes a published folder as the newest version of a project, or as a new project.</summary>
    private async Task AddFolderAsync(string folder, DeployProject? known)
    {
        if (Runs is not { Files: { } files } runs)
        {
            Notice = "This Maswadda has no place for published files.";
            return;
        }

        (PublishedSite site, string? name) = await Task.Run(() => (PublishedSite.Read(folder), PublishedSite.NameOf(folder)));
        if (IsDisposed || !CanUse)
        {
            return;
        }

        DeployKind kind = site.App is null ? DeployKind.Static : DeployKind.AspNetCore;
        DeployProject project = known is null
            ? new DeployProject { Name = site.App ?? name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), Kind = kind }
            : (ElementCore.Find(known.Id) ?? known) with { Kind = kind };
        await ApplyAsync(core => core.Put(project));
        await runs.RunAsync(project.Id, DeployState.Publishing, async (run, ct) =>
        {
            ((IProgress<string>)runs.ReportTo(project.Id, run)).Report("Copying the published files…");
            DeployVersion version = await files.AddAsync(Id, project.Id, string.Empty, (to, stop) => DeployRuns.CopyFolderAsync(site.Root.Length == 0 ? folder : Path.Combine(folder, site.Root), to, stop), ct).ConfigureAwait(false);
            await runs.ChangeAsync(Id, $"Add {project.Name}", core => core.AddVersion(core.Find(project.Id) ?? project, version), CancellationToken.None).ConfigureAwait(false);
        });
    }

    internal async Task RenameAsync(DeployProject project)
    {
        if (Host is not null && await Host.PromptAsync("Rename", "Only the name on the card changes. IIS keeps its names.", project.Name) is { } typed && typed.Trim() is { Length: > 0 } name
            && !IsDisposed && CanUse && ElementCore.Find(project.Id) is { } now)
        {
            await ApplyAsync(core => core.Put(now with { Name = name.Length > 100 ? name[..100] : name }));
        }
    }

    internal async Task RemoveAsync(DeployRow row)
    {
        if (await ConfirmAsync($"Remove “{row.Name}” from the card?", "Its published files go with it. IIS is not touched: what is deployed stays there and goes on. Ctrl+Z brings it back.", "Remove"))
        {
            await ApplyAsync(core => core.Remove(row.Project.Id));
        }
    }

    // ---------------------------------------------------------------- deploying

    /// <summary>
    /// Puts the newest version on IIS; a project with a source that is up to date there is published again first. The first time on a
    /// computer, and for another place, it asks where.
    /// </summary>
    internal async Task DeployAsync(DeployRow row, bool askPlace = false)
    {
        if (!await ConnectAsync() || !IsReady(row.Project))
        {
            return;
        }

        if (await AskPlaceAsync(row, askPlace) is not { } place)
        {
            return;
        }

        if (!askPlace && (row.Newest is null || (row.Newest.Id == row.Live && row.Project.Source.Length > 0)) && !await PublishAsync(row.Project))
        {
            return;
        }

        if (!IsDisposed && ElementCore.Find(row.Project.Id) is { } project && NewestOf(project) is { } newest)
        {
            // Another place is no new version: what runs goes there.
            await PutAsync(project, askPlace && project.Versions.FirstOrDefault(v => v.Id == row.Live && !Runs!.IsGone(Id, project.Id, v.Id)) is { } live ? live : newest, place);
        }
    }

    private DeployVersion? NewestOf(DeployProject project) => project.Versions.FirstOrDefault(v => !Runs!.IsGone(Id, project.Id, v.Id));

    /// <summary>One version of the versions view, on the place where the project is.</summary>
    internal async Task DeployVersionAsync(DeployRow row, DeployVersion version)
    {
        if (await ConnectAsync() && IsReady(row.Project) && await AskPlaceAsync(row, false) is { } place)
        {
            await PutAsync(row.Project, version, place);
        }
    }

    private async Task DeployAllAsync()
    {
        if (!await ConnectAsync())
        {
            return;
        }

        IisPicture picture = await Task.Run(() => Runs!.Iis!.ReadAsync());
        List<(DeployProject Project, DeployVersion Version, DeployPlace Place)> all = [];
        List<string> direct = [];
        foreach (DeployRow row in Rows.Where(r => !r.IsBusy && r.Newest is not null && r.Newest.Id != r.Live).ToList())
        {
            if (!IsReady(row.Project))
            {
                return;
            }

            // A place the card knows needs no window, unless a password belongs to it or something else is there on this computer.
            DeployPlace? place = row.Installed is null && row.Project.Target is { } target && Question(row, row.Project, picture) is var question && question.Accept(string.Empty)
                && question.Answer is { Replaces: null } known && known.Target.Path == target.Path && IisPlaces.Same(known.Target.Site, target.Site) ? known : await AskPlaceAsync(row, false, picture);
            if (place is null)
            {
                return;
            }

            if (place.Account is { } account)
            {
                // The next project can share the pool that this one is going to make.
                picture = picture with { Pools = [.. picture.Pools, new IisPool(place.Target.Pool, IisRunState.Stopped, account.Identity, account.UserName, [], Ours: true)] };
            }

            all.Add((row.Project, row.Newest!, place));
            direct.Add($"{row.Name}: {place.Target.Site}{(place.Target.Path == "/" ? string.Empty : place.Target.Path)}");
        }

        if (all.Count == 0 || !await ConfirmAsync(all.Count == 1 ? "Deploy 1 project?" : $"Deploy {all.Count} projects?", string.Join('\n', direct), "Deploy", DialogTone.Info))
        {
            return;
        }

        foreach ((DeployProject project, DeployVersion version, DeployPlace place) in all)
        {
            if (!await PutAsync(project, version, place) || IsDisposed)
            {
                return; // its row says why
            }
        }
    }

    /// <summary>What an ASP.NET Core project needs on this computer is there.</summary>
    private bool IsReady(DeployProject project)
    {
        if (project.Kind != DeployKind.AspNetCore || Runs?.Readiness is { HasAspNetCore: true })
        {
            return true;
        }

        Notice = $"{project.Name} needs Microsoft's .NET Hosting Bundle, which is not on this PC.";
        return false;
    }

    /// <summary>Where it is, or what the user chooses in the window.</summary>
    private async Task<DeployPlace?> AskPlaceAsync(DeployRow row, bool always, IisPicture? known = null)
    {
        if (Runs is not { Iis: { } iis } runs)
        {
            return null;
        }

        if (!always && row.Installed is { } installed)
        {
            return new DeployPlace(installed.Target, null);
        }

        IisPicture picture = known ?? await Task.Run(() => iis.ReadAsync());
        if (IsDisposed || !CanUse || ElementCore.Find(row.Project.Id) is not { } project)
        {
            return null;
        }

        DeployPlace? place = await runs.Windows.AskPlaceAsync(Question(row, project, picture));
        if (place?.Replaces is { } other && !await ConfirmAsync($"Put {project.Name} in place of “{other}”?",
            $"No Deploy card made what is there now. It stops answering, and its folder stays on the disk. Removing {project.Name} from IIS puts it back.", "Deploy"))
        {
            return null;
        }

        return IsDisposed || !CanUse ? null : place;
    }

    private DeployPlaceViewModel Question(DeployRow row, DeployProject project, IisPicture picture)
    {
        DeployTarget? now = row.Installed?.Target ?? project.Target;
        return new DeployPlaceViewModel(project.Name, picture, now, now is null ? null : ElementCore.AccountOf(now.Pool), row.Installed is not null, [.. Runs!.Installed.Where(i => i.ProjectId != project.Id)]);
    }

    private async Task<bool> PutAsync(DeployProject project, DeployVersion version, DeployPlace place)
    {
        if (Runs is not { Iis: { } iis, Files: not null } runs)
        {
            return false;
        }

        Notice = null;
        if (ElementCore.Find(project.Id) is { } now && (now.Target != place.Target || place.Account is not null))
        {
            await ApplyAsync(core =>
            {
                core.Put(now with { Target = place.Target });
                if (place.Account is { } account)
                {
                    core.SetAccount(place.Target.Pool, account.Identity, account.UserName);
                }
            });
        }

        InstalledProject? before = runs.InstalledOf(project.Id);
        bool isDone = await runs.RunAsync(project.Id, DeployState.Deploying, async (run, ct) =>
        {
            string from = runs.FolderOf(Id, project.Id, version.Id) ?? string.Empty;
            if (!Directory.Exists(from))
            {
                throw new DeployException("The files of this version are not on this PC. Publish it again, or copy the card's whole folder again.");
            }

            var steps = (IProgress<string>)runs.ReportTo(project.Id, run);
            if (place.Account is { } account)
            {
                steps.Report("Setting up the application pool…");
                IisPicture picture = await iis.ReadAsync(ct).ConfigureAwait(false);
                if (picture.Pools.Any(p => IisPlaces.Same(p.Name, place.Target.Pool)))
                {
                    throw new DeployException($"Somebody else made an application pool “{place.Target.Pool}” meanwhile. Choose the place again.");
                }

                // The deploy makes a pool with its own account itself, and then the pool goes with its last project.
                if (account.Identity != IisIdentity.ApplicationPool)
                {
                    await iis.CreatePoolAsync(place.Target.Pool, account, ct).ConfigureAwait(false);
                }
            }

            // A website that is there keeps its addresses, so a new port or host name of the project's own one is set first.
            if (runs.InstalledOf(project.Id)?.Target is { Path: "/" } old && place.Target.Path == "/" && IisPlaces.Same(old.Site, place.Target.Site) && (old.Port, old.HostName) != (place.Target.Port, place.Target.HostName)
                && (await iis.ReadAsync(ct).ConfigureAwait(false)).Sites.FirstOrDefault(s => IisPlaces.Same(s.Name, old.Site)) is { } own)
            {
                steps.Report("Changing the address…");
                await iis.SetSiteBindingsAsync(own.Name,
                    [.. own.Bindings.Where(b => b.Protocol != "http" || b.Port != old.Port || !IisPlaces.Same(b.HostName, old.HostName)), new IisBinding("http", "*", place.Target.Port, place.Target.HostName)], ct).ConfigureAwait(false);
            }

            runs.Keep(project.Id, await iis.DeployAsync(new DeployRequest(project.Id, project.Name, project.Kind, version, from, place.Target), steps, ct).ConfigureAwait(false));
        });
        await LookAfterAsync(DeployReach.OfProject(project.Id, before?.Target.Pool, place.Target.Pool));
        return isDone;
    }

    // ---------------------------------------------------------------- what is deployed

    /// <summary>
    /// Starts or stops a project. IIS starts and stops websites and pools, not applications: a project with a website of its own is that
    /// website, any other one is its pool, and the question names what else is in it.
    /// </summary>
    internal async Task ToggleAsync(DeployRow row, bool stops)
    {
        if (Runs?.Iis is not { } iis || row.Installed is not { } installed)
        {
            return;
        }

        Notice = null;
        IisPicture picture = await Task.Run(() => iis.ReadAsync());
        IisSite? site = picture.Sites.FirstOrDefault(s => IisPlaces.Same(s.Name, installed.Target.Site));
        IisPool? pool = picture.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, installed.Target.Pool));
        bool hasOwnSite = installed.Target.Path == "/" && site is { Ours: true } && site.Applications.All(a => a.Path == "/") == true;
        DeployReach reach = hasOwnSite ? new DeployReach([installed.Target.Site], [installed.Target.Pool], [row.Project.Id]) : DeployReach.OfProject(row.Project.Id, installed.Target.Pool);
        bool isUp = site?.State is IisRunState.Started or IisRunState.Starting && pool?.State is IisRunState.Started or IisRunState.Starting;
        if (stops != isUp && row.State != DeployState.FailedToStart)
        {
            await LookAfterAsync(reach); // it changed since the card looked, so what the user clicked is done already
            return;
        }

        if (stops)
        {
            if (hasOwnSite)
            {
                await ActAsync(reach, () => iis.StopSiteAsync(installed.Target.Site));
            }
            else if (await MayTouchPoolAsync(installed.Target.Pool, pool, "Stop"))
            {
                await ActAsync(reach, () => iis.StopPoolAsync(installed.Target.Pool));
            }

            return;
        }

        if (site is { Ours: false, State: not IisRunState.Started } && !await ConfirmAsync($"Start the website “{site.Name}”?", $"{row.Name} is in it, and it is stopped. No Deploy card made this website.", "Start"))
        {
            return;
        }

        if (pool is { Ours: false, State: not IisRunState.Started } && !await MayTouchPoolAsync(pool.Name, pool, "Start"))
        {
            return;
        }

        await ActAsync(new DeployReach([installed.Target.Site], [installed.Target.Pool], [row.Project.Id]), async () =>
        {
            if (pool?.State != IisRunState.Started)
            {
                await iis.StartPoolAsync(installed.Target.Pool).ConfigureAwait(false);
            }

            if (site?.State != IisRunState.Started)
            {
                await iis.StartSiteAsync(installed.Target.Site).ConfigureAwait(false);
            }
        });
    }

    internal async Task RestartAsync(DeployRow row)
    {
        if (Runs?.Iis is not { } iis || row.Installed is not { } installed)
        {
            return;
        }

        Notice = null;
        IisPicture picture = await Task.Run(() => iis.ReadAsync());
        if (await MayTouchPoolAsync(installed.Target.Pool, picture.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, installed.Target.Pool)), "Restart"))
        {
            await ActAsync(DeployReach.OfProject(row.Project.Id, installed.Target.Pool), () => iis.RecyclePoolAsync(installed.Target.Pool));
        }
    }

    internal async Task RemoveFromIisAsync(DeployRow row)
    {
        if (Runs?.Iis is { } iis && await ConfirmAsync($"Remove “{row.Name}” from IIS?",
            $"{row.Address}\n\nIt stops answering, and its files on this computer's IIS are deleted, with the versions there. What was at this place before it comes back. The card keeps the project and its published files.", "Remove from IIS", DialogTone.Danger))
        {
            await ActAsync(DeployReach.OfProject(row.Project.Id, row.Installed?.Target.Pool), () => iis.RemoveAsync(row.Project.Id));
        }
    }

    /// <summary>
    /// Does something in IIS in the background. It ends when the state of what it reaches is known; what went wrong is said on the card.
    /// </summary>
    internal async Task ActAsync(DeployReach reach, Func<Task> work)
    {
        if (Runs is not { } runs)
        {
            return;
        }

        string? problem = null;
        await runs.ChangeAsync(reach, async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (DeployException ex)
            {
                problem = ex.Message;
            }
        });
        if (problem is not null && !IsDisposed)
        {
            Notice = problem;
        }

        LookLater();
    }

    /// <summary>Looks at what was changed in IIS, and at the rest in the background.</summary>
    internal async Task LookAfterAsync(DeployReach reach)
    {
        await (Runs?.LookForFilesAsync(Id, ElementCore.Data) ?? Task.CompletedTask);
        await ActAsync(reach, () => Task.CompletedTask);
    }

    private async Task<bool> MayTouchPoolAsync(string name, IisPool? pool, string verb)
    {
        if (pool is null || (pool.Uses.Count <= 1 && pool.Ours))
        {
            return true;
        }

        string others = pool.Uses.Count > 1 ? $"Everything in it is touched:\n{string.Join('\n', pool.Uses.Take(8))}{(pool.Uses.Count > 8 ? "\n…" : string.Empty)}" : string.Empty;
        return await ConfirmAsync($"{verb} the application pool “{name}”?", $"{others}{(pool.Ours ? string.Empty : "\n\nNo Deploy card made this pool.")}".Trim(), verb);
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (!CanUse)
        {
            return;
        }

        const ActionPlacement Menu = ActionPlacement.ContextMenu;
        actions.Add("deploy.addProject", "Add a Project Folder…", AddProjectCommand, ActionGroups.Element, 0, Menu, toolTip: "Adds it to the card; Publish or Deploy starts the build");
        actions.Add("deploy.addPublished", "Add a Published Folder…", AddPublishedCommand, ActionGroups.Element, 1, Menu);
        if (Rows.Count > 0)
        {
            actions.Add("deploy.all", "Deploy All", DeployAllCommand, ActionGroups.Element, 2, Menu, toolTip: "Every project with a version that IIS does not run yet");
        }

        if (Rows.Count > 0 || ShowsIis)
        {
            actions.Add("deploy.refresh", "Refresh", RefreshCommand, ActionGroups.Element, 4, Menu, toolTip: "Asks IIS and the projects how they are now");
        }

        actions.Add("deploy.iis", ShowsIis ? "Show Projects" : "Show IIS", ShowsIis ? ShowProjectsCommand : ShowIisCommand, ActionGroups.Element, 3, Menu, toolTip: "Websites and application pools of this computer");
    }
}
