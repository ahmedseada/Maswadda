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

/// <summary>Apps with their published files, and where each one goes in IIS.</summary>
public sealed class DeployElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Deploy;
    public override string DisplayName => "Deploy";
    public override IReadOnlyList<string> OtherNames => ["iis", "publish", "website", "application pool", "app pool", "server", "release", "rollback", "نشر", "خادم ويب", "موقع"];
    public override string Description => "Publishes apps, puts them on IIS, shows how they are, and goes back to the last working version";
    public override string BadgeColor => "#0369A1";
    public override string IconKey => "IconElementDeploy";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 20;
    public override Size DefaultSize => new(480, 380);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Deploy/DeployElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => DeployElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new DeployElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new DeployElementViewModel(this, model, services);
}

/// <summary>
/// The apps of the card, each as a pipeline from its source to IIS. What is long or shared by cards is in <see cref="DeployRuns"/>. Only a click of the user of this computer
/// publishes, deploys or changes IIS: loading, pasting, undo, copying, agents, hooks and guests never do.
/// </summary>
public sealed partial class DeployElementViewModel : CoreElementViewModel<DeployElementCore>, IPasteTarget
{
    public const string IisPage = "https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/";
    public const string HostingBundlePage = "https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/hosting-bundle";

    private string? _notice;
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private bool _isLookWaiting;
    private bool _isBusy;
    private bool _isRegistered;
    private Guid _shownList;
    private DeployIisView? _iis;
    private DeployLogView? _log;

    public DeployElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ConnectCommand = new AsyncRelayCommand(() => ConnectAsync(waitsForAll: true), () => CanUse && !_isBusy, ex => Report("Connect to IIS", ex));
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), onError: ex => Report("State of the Apps", ex));
        WatchCommand = new AsyncRelayCommand(() => RefreshAsync(isWatch: true), onError: ex => Report("State of the Apps", ex));
        OpenNoticeCommand = new RelayCommand(() => Open(NoticeAddress ?? string.Empty));
        DeployAllCommand = new AsyncRelayCommand(DeployEverythingAsync, () => CanUse && !_isBusy && Rows.Any(r => r.WhyNotNewest is null), ex => Report("Deploy All", ex));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Width) or nameof(IsCollapsed))
            {
                Notify(nameof(CountShown));
            }
        };
        MakeAppCommands();
        MakeAddCommands();
        MakeListCommands();
        MakeVariablesCommand();
        ShowAppsCommand = new RelayCommand(() => ShowPart(null, ShowsIis && _cameFromMap ? new DeployMap(this) : null));
        ShowMapCommand = new RelayCommand(ShowMap);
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
            else if (e.PropertyName == nameof(IsFrameless))
            {
                Notify(nameof(ShowsChooser));
            }
        };
        if (Runs is { } runs)
        {
            runs.Changed += OnRunsChanged;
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

    /// <summary>Takes dropped folders and project files.</summary>
    public ICommand DropCommand { get; private set; } = null!;

    public ICommand ShowAppsCommand { get; }

    public ICommand ShowIisCommand { get; }

    public ICommand OpenIisPageCommand { get; }

    public ICommand OpenBundlePageCommand { get; }

    public ICommand DismissCommand { get; }

    /// <summary>Tests put their own in place of the browser.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>The websites and pools of this computer instead of the apps.</summary>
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

    public bool ShowsIis => Iis is not null;

    public bool ShowsLog => Log is not null;

    public bool ShowsApps => !ShowsIis && !ShowsLog && !ShowsUpdate && !ShowsMap;

    /// <summary>The line with "Update". An empty card has only its example.</summary>
    public bool ShowsTop => (ShowsApps || ShowsMap) && !IsEmpty;

    /// <summary>The list is in the header; a card without a frame has none.</summary>
    public bool ShowsChooser => IsFrameless && (ShowsApps || ShowsMap);

    public bool ShowsHint => IsEmpty && ShowsApps;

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
    public bool ShowsConnect => CanConnect && Runs!.Readiness is not null && (Rows.Count > 0 || ShowsIis);

    /// <summary>Nobody connected yet, and IIS is on this PC or nobody looked so far.</summary>
    internal bool CanConnect => CanUse && Runs?.Iis is not null && (Runs.Readiness is null or { Installed: true, Connected: false });

    public bool NeedsIis => CanUse && Runs?.Readiness is { Installed: false } && (Rows.Count > 0 || ShowsIis);

    /// <summary>An ASP.NET Core project is here, and Microsoft's part for it is not.</summary>
    public bool NeedsBundle => CanUse && Runs?.Readiness is { Installed: true, HasAspNetCore: false } && ElementCore.Shown.Any(p => p.Kind == DeployKind.AspNetCore);

    public DeployRuns? Runs => GetAppService<DeployRuns>();

    /// <summary>It is the user's own card and not held by somebody else.</summary>
    public bool CanUse => IsOwn && !IsHeld && Runs is not null;

    /// <summary>Folders and accounts of this computer: no model and no agent reads them.</summary>
    public override string? AiContextText => null;

    internal override string? EndsWhenDeleted => ElementCore.Data.Projects.Count == 0 ? null
        : "IIS is not touched: what is deployed stays there and goes on. The card's published files go when Maswadda starts the next time, so undo still brings them back.";

    protected override string ContentName => Counted(ElementCore.Data.Projects.Count, "app", "apps");

    protected override string? ClearNote => "IIS is not touched: what is deployed stays there and goes on.";

    internal DeployElementData Data => ElementCore.Data;

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    /// <summary>What may be done depends on the pad, and the apps were drawn before the card was on it.</summary>
    public override IElementHost? Host
    {
        get => base.Host;
        set
        {
            base.Host = value;
            if (value is null)
            {
                return;
            }

            // From here on a publish that ends changes this card and not only what is stored, so it takes nothing back that was changed meanwhile.
            if (IsOwn && !_isRegistered && Runs is { } runs)
            {
                _isRegistered = true;
                runs.Open(this);
            }

            NotifyAll();
        }
    }

    protected override void StopWork()
    {
        foreach (DeployProject project in ElementCore.Data.Projects)
        {
            Runs?.Cancel(project.Id);
        }

        _clearing?.Cancel();
        ShowPart(null);
        base.StopWork();
    }

    protected override void OnCoreReloaded()
    {
        DeployProject[] projects = [.. ElementCore.Shown];
        if (_shownList != CurrentList.Id)
        {
            _shownList = CurrentList.Id;
            Update = null; // it was about the other list
        }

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

        if (Log is { } log && !Rows.Contains(log.Row))
        {
            ShowPart(null);
        }

        NotifyAll();
    }

    protected override void OnDisposing()
    {
        ShowPart(null);
        _stopLooking.Cancel();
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
        LookForChanges(isAsked: !isWatch);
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

        Iis?.Looked();
    }

    /// <summary>Looks at all projects in the background. One look that waits for its turn is enough.</summary>
    private void LookLater()
    {
        if (!_isLookWaiting)
        {
            _isLookWaiting = true;
            _ = Guard("State of the Apps", () => RefreshAsync());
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
                NotifyRows();
                if (!row.IsBusy)
                {
                    LookForChanges(isAsked: false); // a new version was published
                }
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

    private void ShowIis()
    {
        if (Iis is null)
        {
            ShowPart(new DeployIisView(this));
            _ = Guard("IIS", () => RefreshAsync());
        }
    }

    private void ShowPart(DeployIisView? iis, DeployMap? map = null)
    {
        _cameFromMap = iis is not null && Map is not null;
        Log?.Dispose();
        Iis?.Leave();
        (Log, Iis, Map, _update) = (null, iis, map, null);
        Notify(nameof(Update));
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

    private void NotifyParts() => Notify(nameof(ShowsIis), nameof(ShowsLog), nameof(ShowsUpdate), nameof(ShowsMap), nameof(ShowsApps), nameof(ShowsTop), nameof(ShowsHint), nameof(ShowsChooser), nameof(ShowsConnect), nameof(NeedsIis), nameof(Note));

    private void NotifyAll()
    {
        foreach (DeployRow row in Rows)
        {
            row.Update(ElementCore.Find(row.Project.Id) ?? row.Project, Runs);
        }

        Iis?.Update();
        Notify(nameof(IsEmpty), nameof(ShowsMap), nameof(ShowsApps), nameof(ShowsTop), nameof(ShowsHint), nameof(IsConnected), nameof(ShowsConnect), nameof(NeedsIis), nameof(NeedsBundle), nameof(CanUse),
            nameof(ListName), nameof(ListChoices), nameof(AddChoices));
        NotifyRows();
        RaiseCanExecute(ConnectCommand, AddFolderCommand, AddFileCommand, PasteCommand, ShowIisCommand);
    }

    /// <summary>What depends on how the apps are.</summary>
    private void NotifyRows()
    {
        Notify(nameof(CountText), nameof(CountShown), nameof(HasInstalled), nameof(HasUp), nameof(HasSources));
        NotifyApps();
        RaiseCanExecute(DeployAllCommand, PublishAllCommand, AskAllCommand, UpdateCommand, StartAllCommand, StopAllCommand, VariablesCommand);
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        RaiseCanExecute(ConnectCommand, DeployAllCommand, StartAllCommand, StopAllCommand);
    }

    // ---------------------------------------------------------------- publishing

    /// <summary>All at once: the publisher knows which have to wait for each other, and for what.</summary>
    internal Task PublishAllAsync(IReadOnlyList<DeployRow> rows) =>
        Task.WhenAll([.. rows.Where(r => r.WhyNotPublish is null).Select(r => r.Project).ToList().Select(PublishAsync)]);

    /// <summary>Makes a new version from the project's source.</summary>
    internal async Task<bool> PublishAsync(DeployProject project)
    {
        if (Runs is not { Files: { } files, Publisher: { } publisher } runs)
        {
            Notice = "This Maswadda has no part that publishes apps. Add a published folder.";
            return false;
        }

        Notice = null;
        return await runs.RunAsync(project.Id, DeployState.Publishing, async (run, ct) =>
        {
            IReadOnlyList<VariableChange> variables = await BuildVariablesAsync(project, runs, ct).ConfigureAwait(false);
            DeployVersion version = await files.AddAsync(Id, project.Id, project.Environment,
                (folder, stop) => publisher.PublishAsync(new PublishRequest(project.Source, project.Environment, folder, variables, runs.WaitsOf(project.Id, run)), runs.ReportTo(project.Id, run), stop), ct).ConfigureAwait(false);
            await runs.ChangeAsync(Id, $"Publish {project.Name}", core => core.AddVersion(core.Find(project.Id) ?? project, version), CancellationToken.None).ConfigureAwait(false);
            if (await runs.PutInFolderAsync(Id, project.Id, version.Id, runs.ReportTo(project.Id, run), ct).ConfigureAwait(false) is { } problem)
            {
                run.Warn(problem);
            }
        });
    }

    internal async Task UpdateFromFolderAsync(DeployProject project)
    {
        Notice = null;
        if (PickFolder($"Choose the new published folder of {project.Name}") is { } folder)
        {
            await TakeFolderAsync(project.Id, folder);
        }
    }

    internal void Say(string text) => Notice = text;

    /// <summary>One of several chosen apps stands for all of them.</summary>
    internal Task RemoveAsync(DeployRow row) => RemoveAsync(row.IsSelected && Apps.Chosen is { Count: > 1 } chosen ? chosen : [row]);

    private async Task RemoveAsync(IReadOnlyList<DeployRow> rows)
    {
        bool isOne = rows.Count == 1;
        if (await ConfirmAsync($"Remove {(isOne ? $"“{rows[0].Name}”" : $"{rows.Count} apps")} from this card?",
            $"{(isOne ? string.Empty : $"{string.Join(", ", rows.Select(r => r.Name))}\n\n")}{(isOne ? "Its" : "Their")} published files go with {(isOne ? "it" : "them")}. IIS and the publish folder are not touched: what is deployed stays there and goes on. Ctrl+Z brings {(isOne ? "it" : "them")} back.", "Remove"))
        {
            await ApplyAsync(core =>
            {
                foreach (DeployRow row in rows.Where(r => r.WhyNotRemoved is null))
                {
                    core.Remove(row.Project.Id);
                }
            });
        }
    }

    // ---------------------------------------------------------------- deploying

    /// <summary>
    /// Puts the newest version on IIS, with <paramref name="publishes"/> a new one. The first time on a computer, for another place, and for
    /// a version that IIS has already, it asks where.
    /// </summary>
    internal async Task DeployAsync(DeployRow row, bool publishes = false, bool askPlace = false, DeployWish? wish = null)
    {
        if (!await ConnectAsync() || !IsReady(row.Project))
        {
            return;
        }

        // It can have changed since the card looked.
        if (!publishes && !askPlace && row.WhyNotNewest is { } why)
        {
            Notice = $"{row.Name}: {why}";
            return;
        }

        if (await AskPlaceAsync(row, askPlace, isAgain: !publishes && !askPlace && row.IsNewestLive, wish: wish) is not { } place)
        {
            return;
        }

        if (askPlace && row.Installed is { } there && IsSamePlace(there.Target, place.Target))
        {
            await PutInPoolAsync(there.Target.Site, there.Target.Path, there.LivePool, place.Target.Pool, place.Account);
            return;
        }

        if (publishes)
        {
            await DeployAfterAsync(row, PublishAsync(row.Project), place, Runs?.Picture?.Sites ?? [], []);
            return;
        }

        if (!IsDisposed && ElementCore.Find(row.Project.Id) is { } project && NewestOf(project) is { } newest)
        {
            // Another place is no new version: what runs goes there.
            await PutAsync(project, askPlace && project.Versions.FirstOrDefault(v => v.Id == row.Live && !Runs!.IsGone(Id, project.Id, v.Id)) is { } live ? live : newest, place);
        }
    }

    private DeployVersion? NewestOf(DeployProject project) => project.Versions.FirstOrDefault(v => !Runs!.IsGone(Id, project.Id, v.Id));

    /// <summary>A website keeps its address, any other application its path.</summary>
    private static bool IsSamePlace(DeployTarget now, DeployTarget next) =>
        IisPlaces.Same(now.Site, next.Site) && IisPlaces.Same(now.Path, next.Path) && (now.Path != "/" || (now.Port == next.Port && IisPlaces.Same(now.HostName, next.HostName)));

    /// <summary>All that the list has published. For a single one there is no list to show, so its own question comes.</summary>
    private async Task DeployEverythingAsync()
    {
        if (await ConnectAsync() && Rows.Where(r => r.WhyNotNewest is null).ToList() is { Count: > 0 } rows)
        {
            await (rows is [var only] ? DeployAsync(only) : AskAsync(rows, DeployUpdateStart.Deploys));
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
    /// <param name="isAgain">IIS has this version already: the window shows how it is there.</param>
    private async Task<DeployPlace?> AskPlaceAsync(DeployRow row, bool always, IisPicture? known = null, bool isAgain = false, DeployWish? wish = null)
    {
        if (Runs is not { Iis: { } iis } runs)
        {
            return null;
        }

        if (!always && !isAgain && row.Installed is { } installed)
        {
            return new DeployPlace(installed.Target, null);
        }

        Task<ChangedFiles>? lost = isAgain ? ChangedFilesAsync(row.Project.Id) : null;
        IisPicture picture = known ?? await Task.Run(() => iis.ReadAsync());
        ChangedFiles? changed = lost is null ? null : await lost;
        if (IsDisposed || !CanUse || ElementCore.Find(row.Project.Id) is not { } project)
        {
            return null;
        }

        // The user chose it on the row already.
        DeployPlace? place = (!always && runs.IsChosen(project.Id) ? KnownPlace(row, project, picture) : null) ?? await runs.Windows.AskPlaceAsync(isAgain ? AgainQuestion(row, project, picture, changed) : Question(row, project, picture, wish: wish));
        if (place?.Replaces is { } other && !await ConfirmAsync($"Put {project.Name} in place of “{other}”?",
            $"No Deploy card made what is there now. It stops answering, and a copy of it is kept as the backup, so you can restore it. Its folder stays as it is, and removing {project.Name} from IIS puts it back.", "Deploy"))
        {
            return null;
        }

        if (IsDisposed || !CanUse)
        {
            return null;
        }

        if (place?.Folder is { } folder)
        {
            await TakeFolderAsync(project.Id, folder);
        }

        return place;
    }

    /// <summary>The place that the card has for a project, when nothing of it has to be asked on this computer.</summary>
    private DeployPlace? KnownPlace(DeployRow row, DeployProject project, IisPicture picture) =>
        row.Installed is null && project.Target is { } target && Question(row, project, picture) is var question && question.Accept(string.Empty)
        && question.Answer is { Replaces: null } known && known.Target.Path == target.Path && IisPlaces.Same(known.Target.Site, target.Site) ? known : null;

    private DeployPlaceViewModel Question(DeployRow row, DeployProject project, IisPicture picture, bool isChoice = false, DeployWish? wish = null)
    {
        DeployTarget? now = row.Installed?.Target ?? project.Target;
        var question = new DeployPlaceViewModel(project.Name, picture, now, now is null ? null : ElementCore.AccountOf(now.Pool), row.Installed is not null, [.. Runs!.Installed.Where(i => i.ProjectId != project.Id)], isChoice)
        {
            IsNewer = row.Installed is not null && project.Versions.All(v => v.Id != row.Live || Runs.IsGone(Id, project.Id, v.Id))
        };
        if (wish is not null)
        {
            question.Suggest(wish);
        }

        question.Account.Checks = LoginCheck;
        question.Folder = FolderBoxOf(row, saves: false, () => question.Target);
        return question;
    }

    /// <summary>The question of the first deploy, with what the project has now. The account and the variables can be changed from it.</summary>
    private DeployPlaceViewModel AgainQuestion(DeployRow row, DeployProject project, IisPicture picture, ChangedFiles? changed)
    {
        DeployPlaceViewModel question = Question(row, project, picture);
        question.ShowAgain(DeployTexts.Lost(changed ?? ChangedFiles.NotKnown), row.VariablesCommand.CanExecute(null) ? row.VariablesCommand : null, new AsyncRelayCommand(async () =>
        {
            await ChangeAccountAsync(question.Pool);
            if (Runs?.Iis is { } iis)
            {
                question.Take(await Task.Run(() => iis.ReadAsync()));
            }
        }, onError: ex => Report("Account", ex)));
        return question;
    }

    private Task<ChangedFiles> ChangedFilesAsync(Guid project) => Task.Run(async () =>
    {
        try
        {
            return Runs?.Iis is { } iis ? await iis.GetChangedFilesAsync(project).ConfigureAwait(false) : ChangedFiles.NotKnown;
        }
        catch (DeployException)
        {
            return ChangedFiles.NotKnown;
        }
    });

    private async Task<bool> PutAsync(DeployProject project, DeployVersion version, DeployPlace place)
    {
        if (Runs is not { Iis: { } iis, Files: { } files } runs)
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
        string? folder = ElementCore.IisFolderOf(project);
        bool isDone = await runs.RunAsync(project.Id, DeployState.Deploying, async (run, ct) =>
        {
            string from = runs.FilesOf(Id, project.Id, version) ?? string.Empty;
            using IDisposable? held = from.Length > 0 ? files.Hold(Id, project.Id, version.Id) : null; // another card can publish it meanwhile
            if (!Path.Exists(from))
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

            IReadOnlyList<VariableChange> variables = await DeployVariablesAsync(project, runs, ct).ConfigureAwait(false);
            runs.Keep(project.Id, await iis.DeployAsync(new DeployRequest(project.Id, project.Name, project.Kind, version, from, place.Target, variables, folder), steps, ct).ConfigureAwait(false));
        });
        await LookAfterAsync(DeployReach.OfProject(project.Id, before?.LivePool, place.Target.Pool));
        return isDone;
    }

    // ---------------------------------------------------------------- what is deployed

    /// <summary>
    /// Starts or stops a project. IIS starts and stops websites and pools, not applications: a project with a website of its own is that
    /// website, any other one is its pool, and the question names what else is in it.
    /// </summary>
    internal async Task ToggleAsync(DeployRow row, bool stops)
    {
        Notice = null;
        if (await AskToggleAsync(row, stops) is { } toggle)
        {
            await ToggleAsync([toggle], stops);
        }
    }

    /// <param name="Reach">Whose state is another one afterwards.</param>
    private sealed record DeployToggle(DeployReach Reach, IReadOnlyList<string> Pools, IReadOnlyList<string> Sites);

    /// <summary>One look at the projects is enough for all of them: the first answer after a start can take long.</summary>
    private Task ToggleAsync(IReadOnlyList<DeployToggle> all, bool stops)
    {
        string[] pools = [.. all.SelectMany(t => t.Pools).Distinct(StringComparer.OrdinalIgnoreCase)], sites = [.. all.SelectMany(t => t.Sites).Distinct(StringComparer.OrdinalIgnoreCase)];
        return ActAsync(new DeployReach([.. all.SelectMany(t => t.Reach.Sites)], [.. all.SelectMany(t => t.Reach.Pools)], [.. all.SelectMany(t => t.Reach.Projects)]), async () =>
        {
            IIisManager iis = Runs!.Iis!;
            List<string> failed = [];
            foreach (string pool in pools) // a website begins after its pool
            {
                await DoAsync(() => stops ? iis.StopPoolAsync(pool) : iis.StartPoolAsync(pool)).ConfigureAwait(false);
            }

            foreach (string site in sites)
            {
                await DoAsync(() => stops ? iis.StopSiteAsync(site) : iis.StartSiteAsync(site)).ConfigureAwait(false);
            }

            if (failed.Count > 0)
            {
                throw new DeployException(string.Join(' ', failed.Distinct()));
            }

            async Task DoAsync(Func<Task> step)
            {
                try
                {
                    await step().ConfigureAwait(false);
                }
                catch (DeployException ex)
                {
                    failed.Add(ex.Message); // the others are still started or stopped
                }
            }
        });
    }

    /// <summary>What has to be started or stopped for a project, after the user was asked about what it touches; null for nothing.</summary>
    private async Task<DeployToggle?> AskToggleAsync(DeployRow row, bool stops)
    {
        if (Runs?.Iis is not { } iis || row.Installed is not { } installed)
        {
            return null;
        }

        IisPicture picture = await Task.Run(() => iis.ReadAsync());
        IisSite? site = picture.Sites.FirstOrDefault(s => IisPlaces.Same(s.Name, installed.Target.Site));
        IisPool? pool = picture.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, installed.LivePool));
        bool hasOwnSite = installed.Target.Path == "/" && site is { Ours: true } && site.Applications.All(a => a.Path == "/") == true;
        var both = new DeployReach([installed.Target.Site], [installed.LivePool], [row.Project.Id]);
        DeployReach reach = hasOwnSite ? both : DeployReach.OfProject(row.Project.Id, installed.LivePool);
        bool isUp = site?.State is IisRunState.Started or IisRunState.Starting && pool?.State is IisRunState.Started or IisRunState.Starting;
        if (stops != isUp && row.State != DeployState.FailedToStart)
        {
            return new DeployToggle(reach, [], []); // it changed since the card looked, so what the user clicked is done already
        }

        if (stops)
        {
            return hasOwnSite ? new DeployToggle(reach, [], [installed.Target.Site])
                : await MayTouchPoolAsync(installed.LivePool, pool, "Stop") ? new DeployToggle(reach, [installed.LivePool], []) : null;
        }

        if (site is { Ours: false, State: not IisRunState.Started } && !await ConfirmAsync($"Start the website “{site.Name}”?", $"{row.Name} is in it, and it is stopped. No Deploy card made this website.", "Start"))
        {
            return null;
        }

        return pool is { Ours: false, State: not IisRunState.Started } && !await MayTouchPoolAsync(pool.Name, pool, "Start") ? null
            : new DeployToggle(both, pool?.State != IisRunState.Started ? [installed.LivePool] : [], site?.State != IisRunState.Started ? [installed.Target.Site] : []);
    }

    internal async Task RestartAsync(DeployRow row)
    {
        if (Runs?.Iis is not { } iis || row.Installed is not { } installed)
        {
            return;
        }

        Notice = null;
        IisPicture picture = await Task.Run(() => iis.ReadAsync());
        if (await MayTouchPoolAsync(installed.LivePool, picture.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, installed.LivePool)), "Restart"))
        {
            await ActAsync(DeployReach.OfProject(row.Project.Id, installed.LivePool), () => iis.RecyclePoolAsync(installed.LivePool));
        }
    }

    internal async Task RemoveFromIisAsync(DeployRow row)
    {
        if (Runs?.Iis is { } iis && await ConfirmAsync($"Remove “{row.Name}” from IIS?",
            $"{row.Address}\n\nIt stops answering, and its files on this computer's IIS are deleted, with the backup there. What was at this place before it comes back. The card keeps the app and its published files.", "Remove from IIS", DialogTone.Danger))
        {
            await ActAsync(DeployReach.OfProject(row.Project.Id, row.Installed?.LivePool, row.Installed?.Target.Pool), () => iis.RemoveAsync(row.Project.Id));
        }
    }

    /// <summary>
    /// Does something in IIS in the background. It ends when the state of what it reaches is known; what went wrong is said on the card.
    /// </summary>
    /// <returns>Whether it went well.</returns>
    internal async Task<bool> ActAsync(DeployReach reach, Func<Task> work)
    {
        if (Runs is not { } runs)
        {
            return false;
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
        return problem is null;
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

        actions.Add(new ActionDescriptor("deploy.add", "Add an App") { Group = ActionGroups.Element, Order = -1, Placement = ActionPlacement.ContextMenu, IconKey = "IconPlus", LazyChildren = () => AddChoices });
        if (Rows.Count > 0)
        {
            AddUpdateActions(actions, ActionPlacement.ContextMenu);
        }

        AddCardActions(actions, ActionPlacement.ContextMenu);
        actions.Add("deploy.map", ShowsMap ? "Show Apps" : "Show Map", ShowsMap ? ShowAppsCommand : ShowMapCommand, ActionGroups.Element, 5, ActionPlacement.ContextMenu, toolTip: "The websites with the apps in them");
        actions.Add("deploy.iis", ShowsIis ? "Show Apps" : "Show IIS", ShowsIis ? ShowAppsCommand : ShowIisCommand, ActionGroups.Element, 5, ActionPlacement.ContextMenu, toolTip: "Websites and application pools of this computer");
    }

    private void AddUpdateActions(ActionList actions, ActionPlacement placement)
    {
        if (HasSources)
        {
            actions.Add("deploy.publishAll", "Publish All", PublishAllCommand, ActionGroups.Element, 0, placement, toolTip: PublishAllText, iconKey: "IconEnvironmentPublish");
        }

        actions.Add("deploy.ask", "Publish or Deploy…", AskAllCommand, ActionGroups.Element, 1, placement, toolTip: AskAllText, iconKey: "IconDeployUp");
        actions.Add("deploy.all", "Deploy All…", DeployAllCommand, ActionGroups.Element, 2, placement, toolTip: "Every app with a version. What IIS has already is deployed again only when you tick it.");
    }

    /// <summary>What the menu of the card and the "…" on it share.</summary>
    private ActionList AddCardActions(ActionList actions, ActionPlacement placement)
    {
        if (HasInstalled)
        {
            actions.Add("deploy.startAll", "Start All", StartAllCommand, ActionGroups.Element, 3, placement, iconKey: "IconPlay");
            actions.Add("deploy.stopAll", "Stop All", StopAllCommand, ActionGroups.Element, 4, placement, toolTip: StopAllText);
        }

        if (Rows.Count > 0 || ShowsIis)
        {
            actions.Add("deploy.refresh", "Refresh", RefreshCommand, ActionGroups.Element, 6, placement, toolTip: "Asks IIS and the apps how they are now");
        }

        actions.Add(new ActionDescriptor("deploy.folder", "Publish Folder") { Group = ActionGroups.Element, Order = 7, Placement = placement, IconKey = "IconFolder", ToolTip = PublishFolderTip, LazyChildren = () => PublishFolderChoices });
        actions.Add(new ActionDescriptor("deploy.iisFolder", "Folder in IIS") { Group = ActionGroups.Element, Order = 7, Placement = placement, IconKey = "IconFolder", IsEnabled = CanUse, ToolTip = IisFolderTip, LazyChildren = () => IisFolderChoices });
        if (Rows.Count > 0)
        {
            actions.Add("deploy.variables", "Environment Variables…", VariablesCommand, ActionGroups.Element, 8, placement, toolTip: ScanTip, iconKey: "IconSettings");
            actions.Add(new ActionDescriptor("deploy.clear", "Clear Published") { Group = ActionGroups.Element, Order = 9, Placement = placement, IconKey = "IconTrash", IsEnabled = CanClearPublished, ToolTip = ClearTip, LazyChildren = () => ClearChoices });
        }

        return actions;
    }
}
