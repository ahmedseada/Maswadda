using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.AskPads;
using Maswadda.App.ProjectFolders;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Repository: issues, pull requests and builds on GitHub, GitLab or Azure DevOps. It only reads until the user allows changes.</summary>
public sealed class RepositoryElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Repository;
    public override string DisplayName => "Repository";
    public override string? SettingsKey => SettingsCatalog.SetGitHubTokenAction;
    public override IReadOnlyList<string> OtherNames => ["github", "gitlab", "azure devops", "git", "issues", "pull request", "merge request", "pipeline", "branch", "release", "مستودع"];
    public override string Description => "Shows the issues, pull requests and builds of a repository on GitHub, GitLab or Azure DevOps. It changes something only where you allow it, and asks each time";
    public override string BadgeColor => "#4F46E5";
    public override string IconKey => "IconElementRepository";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 30;
    public override Size DefaultSize => new(440, 480);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Repository/RepositoryElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => RepositoryElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new RepositoryElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new RepositoryElementViewModel(this, model, services);
}

/// <summary>One line of the list.</summary>
public sealed class RepositoryRowViewModel(RepositoryItem item, CultureInfo culture) : ObservableObject
{
    private bool _isSelected;

    public RepositoryItem Item { get; } = item;

    public string Title => Item.Title.Length == 0 ? "(no title)" : Item.Title;

    /// <summary>For example "#12 · Sara · 24/12/2026".</summary>
    public string Line { get; } = string.Join(" · ", new[] { item.Number, item.Author, item.Created?.ToLocalTime().ToString("d", culture) ?? string.Empty }.Where(p => p.Length > 0));

    public string Labels { get; } = string.Join(", ", item.Labels);

    public bool HasLabels => Item.Labels.Count > 0;

    /// <summary>What it becomes on the pad when it is dragged there; null for what is no work of its own.</summary>
    public DraggedAnswer? Dragged { get; } = item.Kind is "Build" or "Pipeline" or "Branch" or "Release"
        ? null
        : new DraggedAnswer(item.Title.Length == 0 ? $"{item.Kind} {item.Number}" : item.Title, $"{item.Title}\n{item.Kind} {item.Number}\n{item.WebAddress}", CanBeTask: true);

    public string Details { get; } = string.Join('\n', new[]
    {
        $"{item.Kind} {item.Number}: {item.Title}", item.State, item.Author, item.Created?.ToLocalTime().ToString("f", culture) ?? string.Empty, string.Join(", ", item.Labels)
    }.Where(p => p.Length > 0));

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>An open row as the card shows it.</summary>
public sealed class RepositoryDetailsViewModel(RepositoryDetails details, CultureInfo culture)
{
    public RepositoryRowViewModel Row { get; } = new(details.Item, culture);

    public RepositoryDetails Details { get; } = details;

    public string Heading => $"{Row.Item.Kind} {Row.Item.Number}";

    public string Facts => string.Join('\n', Details.Facts);

    public bool HasFacts => Details.Facts.Count > 0;

    public bool HasChecks => Details.Checks.Count > 0;

    public bool HasChecksNote => Details.ChecksNote.Length > 0;

    public bool HasText => Details.Text.Length > 0;

    /// <summary>Builds and branches have no text of their own to copy.</summary>
    public bool CanCopy => Row.Item.Kind is not ("Build" or "Pipeline" or "Branch");
}

/// <summary>A tab of the card.</summary>
public sealed class RepositoryTabViewModel(RepositoryTab tab, string label) : ObservableObject
{
    private bool _isSelected;

    public RepositoryTab Tab { get; } = tab;

    public string Label { get; } = label;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed record RepositoryFilterChoice(RepositoryFilter Filter, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The Repository card. It asks the service only after a click on the card. Answers live in this object until the card or the
/// pad closes: the stored card, search, copies, the log and AI get the repository's address and nothing more. What changes the
/// repository is in RepositoryElement.Control.cs.
/// </summary>
public sealed partial class RepositoryElementViewModel : CoreElementViewModel<RepositoryElementCore>
{
    /// <summary>A task or note takes the start of the text; the rest stays behind its address.</summary>
    public const int MaxCopiedText = 2_000;

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly IReadOnlyList<IRepositoryPort> _ports;
    private readonly IDateTimeProvider _clock;
    private CancellationTokenSource? _call;
    private RepositoryDetailsViewModel? _open;
    private string _address = string.Empty;
    private string _notice = string.Empty;
    private RepositoryProblem _problem;
    private string? _next;
    private bool _isLoading;
    private bool _isShown;
    private bool _isChoosing;

    public RepositoryElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _ports = [.. GetAppService<IEnumerable<IRepositoryPort>>() ?? []];
        _clock = GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock;
        ShowAddressCommand = new AsyncRelayCommand(ShowAddressAsync, onError: OnError, allowReentrancy: true);
        UsePadFolderCommand = new AsyncRelayCommand(UsePadFolderAsync, onError: OnError);
        ChangeRepositoryCommand = new RelayCommand(() => IsChoosing = !IsChoosing, onError: OnError);
        LoadCommand = new AsyncRelayCommand(() => LoadAsync(null), onError: OnError, allowReentrancy: true);
        MoreCommand = new AsyncRelayCommand(() => _next is { } next ? LoadAsync(next) : Task.CompletedTask, onError: OnError);
        SelectTabCommand = new AsyncRelayCommand<RepositoryTabViewModel>(tab => tab is null ? Task.CompletedTask : ChooseAsync(core => core.SetTab(tab.Tab), alwaysLoad: true), onError: OnError, allowReentrancy: true);
        OpenItemCommand = new AsyncRelayCommand<RepositoryRowViewModel>(OpenItemAsync, onError: OnError, allowReentrancy: true);
        BackCommand = new RelayCommand(CloseItem, onError: OnError);
        CancelCommand = new RelayCommand(Cancel, onError: OnError);
        OpenInBrowserCommand = new RelayCommand(() => { if (Open is { } open) { OpenAddress(open.Row.Item.WebAddress); } }, onError: OnError);
        OpenSettingsCommand = new RelayCommand(
            () => GetAppService<SettingsViewModel>()?.OpenAt(
                Repository is { Site.IsOwnServer: true } own && own.Server != OwnGitLab ? nameof(AppSettings.GitLabServer) : SettingsCatalog.SetTokenActionOf(Repository?.Site ?? RepositoryService.GitHub)), onError: OnError);
        MakeNoteCommand = new AsyncRelayCommand(() => MakeAsync(asTask: false), onError: OnError);
        MakeTaskCommand = new AsyncRelayCommand(() => MakeAsync(asTask: true), onError: OnError);
        SetUpControl();
    }

    public ICommand ShowAddressCommand { get; }

    public ICommand UsePadFolderCommand { get; }

    public ICommand ChangeRepositoryCommand { get; }

    /// <summary>Reads the tab again, from its newest row.</summary>
    public ICommand LoadCommand { get; }

    public ICommand MoreCommand { get; }

    public ICommand SelectTabCommand { get; }

    public ICommand OpenItemCommand { get; }

    public ICommand BackCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand OpenInBrowserCommand { get; }

    public ICommand OpenSettingsCommand { get; }

    public ICommand MakeNoteCommand { get; }

    public ICommand MakeTaskCommand { get; }

    /// <summary>Opens an address in the browser; tests replace it. The addresses are made by <see cref="RepositoryAddress"/>.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    /// <summary>Asks git where a folder came from; tests replace it. Its own runner, with the Git window's short list of commands.</summary>
    public Func<string, Task<GitResult<string>>> ReadOrigin { get; set; } =
        folder => new GitRepository(new ProcessSandboxedCommandRunner(GitPanelAllowlist.Create())).ReadOriginAsync(folder);

    public ObservableCollection<RepositoryRowViewModel> Items { get; } = [];

    public IReadOnlyList<RepositoryTabViewModel> Tabs { get; private set; } = [];

    public IReadOnlyList<RepositoryFilterChoice> Filters { get; private set; } = [];

    public RepositoryAddress? Repository => ElementCore.Repository;

    public string RepositoryLabel => Repository?.Label ?? string.Empty;

    public string ServiceName => Repository?.ServiceName ?? string.Empty;

    /// <summary>The text in the address box. It is not stored: a pasted address can hold a token.</summary>
    public string Address
    {
        get => _address;
        set => SetProperty(ref _address, value ?? string.Empty);
    }

    public bool HasRepository => Repository is not null;

    /// <summary>The address box is open: at the start, or to change the repository.</summary>
    public bool IsChoosing
    {
        get => _isChoosing || !HasRepository;
        private set
        {
            _isChoosing = value;
            Notify(nameof(IsChoosing));
        }
    }

    public bool IsShown => _isShown;

    /// <summary>Nothing was asked yet: the card shows its "Load" button.</summary>
    public bool IsWaiting => HasRepository && !_isShown && !_isLoading;

    public bool IsLoading => _isLoading;

    public bool IsFirstLoading => _isLoading && !_isShown;

    public bool IsEmpty => _isShown && !_isLoading && Items.Count == 0;

    public string EmptyText => HasMore ? "Nothing in this part. Click More to look further." : "Nothing here with these filters.";

    public bool HasMore => _isShown && _next is not null;

    public string Notice => _notice;

    public bool HasNotice => _notice.Length > 0;

    /// <summary>A token may solve the problem.</summary>
    public bool CanOpenSettings => _problem is RepositoryProblem.NeedsToken or RepositoryProblem.TokenRefused or RepositoryProblem.NoAccess or RepositoryProblem.NotFound;

    public RepositoryFilterChoice? Filter
    {
        get => Filters.FirstOrDefault(f => f.Filter == ElementCore.Filter);
        set
        {
            // The box sets null while its list changes.
            if (value is not null && value.Filter != ElementCore.Filter)
            {
                _ = ChooseSafelyAsync(core => core.SetFilter(value.Filter));
            }
        }
    }

    public bool CanShowMine => Port?.CanShowMine(ElementCore.Data.Tab) == true;

    public string MineLabel => ElementCore.Data.Tab switch
    {
        RepositoryTab.PullRequests => "Created by me",
        RepositoryTab.Builds => "Started by me",
        _ => "Assigned to me"
    };

    public bool Mine
    {
        get => ElementCore.Data.Mine;
        set
        {
            if (value != ElementCore.Data.Mine)
            {
                _ = ChooseSafelyAsync(core => core.SetMine(value));
            }
        }
    }

    public RepositoryDetailsViewModel? Open
    {
        get => _open;
        private set
        {
            if (SetProperty(ref _open, value))
            {
                Reading = null;
                Notify(nameof(HasOpen), nameof(HasNoOpen));
                NotifyControl();
            }
        }
    }

    public bool HasOpen => Open is not null;

    public bool HasNoOpen => Open is null;

    /// <summary>The GitLab server that the user has typed in Settings, or null. No card can set one.</summary>
    private string? OwnGitLab => GetAppService<ISettingsService>() is { } settings ? GitLabServers.OwnServerOf(settings.Current) : null;

    private IRepositoryPort? Port => Repository is { } repository ? _ports.FirstOrDefault(p => p.Service == repository.Service) : null;

    protected override string ContentName => "its repository and filters";

    protected override string? ClearNote => "The repository itself isn't touched.";

    protected override void StopWork()
    {
        base.StopWork();
        StopControl();
        Forget();
        Address = string.Empty;
        IsChoosing = false;
        NotifyShown();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (HasRepository)
        {
            actions.Add(new ActionDescriptor("repository.load", IsShown ? "Read Again" : "Load", LoadCommand)
            {
                Group = ActionGroups.Element, Order = 0, Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu, ToolTip = $"Reads the newest rows from {ServiceName}"
            });
            AddControlActions(actions);
        }
    }

    protected override void OnCoreReloaded()
    {
        RepositoryTab tab = ElementCore.Data.Tab;
        Tabs =
        [
            new(RepositoryTab.Issues, $"{RepositoryWords.Start(Words.Issue)}s") { IsSelected = tab == RepositoryTab.Issues },
            new(RepositoryTab.PullRequests, $"{RepositoryWords.Start(Words.Request)}s") { IsSelected = tab == RepositoryTab.PullRequests },
            new(RepositoryTab.Builds, $"{RepositoryWords.Start(Words.Build)}s") { IsSelected = tab == RepositoryTab.Builds },
            .. Port?.HasTab(RepositoryTab.Branches) == true
                ? (RepositoryTabViewModel[])[new(RepositoryTab.Branches, "Branches") { IsSelected = tab == RepositoryTab.Branches }, new(RepositoryTab.Releases, "Releases") { IsSelected = tab == RepositoryTab.Releases }]
                : []
        ];
        CheckControl();
        Filters = tab == RepositoryTab.Builds
            ? [new(RepositoryFilter.All, "All"), new(RepositoryFilter.Open, "Running"), new(RepositoryFilter.Closed, "Finished")]
            : [new(RepositoryFilter.Open, "Open"), new(RepositoryFilter.Closed, "Closed"), new(RepositoryFilter.All, "All")];
        Notify(nameof(Tabs), nameof(Filters), nameof(Filter), nameof(CanShowMine), nameof(MineLabel), nameof(Mine), nameof(Repository), nameof(RepositoryLabel), nameof(ServiceName), nameof(HasRepository), nameof(IsChoosing), nameof(IsWaiting), nameof(HasFilters));
    }

    protected override void OnDisposing()
    {
        StopControl();
        Forget();
        base.OnDisposing();
    }

    private async Task ShowAddressAsync()
    {
        if (await SetRepositoryAsync(Filled(Address), "This is not the address of a repository on GitHub, GitLab or Azure DevOps. Example: https://github.com/owner/name. For your own GitLab server, type that server in Settings › Integrations first."))
        {
            await LoadAsync(null);
        }
    }

    /// <summary>Takes the repository of the selected Folder card, a connected one, or the pad. Nothing is sent: the user sees the name first.</summary>
    private async Task UsePadFolderAsync()
    {
        if (Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        string? selected = board.PrimarySelectedItem is { IsFolderShortcutCard: true } card ? ProjectFolderOrder.PathOf(card) : null;
        string? folder = ProjectFolderOrder.Existing([selected, .. ProjectFolderOrder.For(board, [this])]).FirstOrDefault();
        if (folder is null)
        {
            Tell("This pad has no project folder. Link one to the pad, or connect a Folder card to this card.");
            return;
        }

        GitResult<string> origin = await ReadOrigin(folder);
        if (IsDisposed)
        {
            return;
        }

        if (origin.Value is not { } address)
        {
            Tell(origin.Error ?? "Git did not say where this folder came from.");
            return;
        }

        await SetRepositoryAsync(address, "This folder's repository is not on GitHub, GitLab or Azure DevOps. For your own GitLab server, type that server in Settings › Integrations first.");
    }

    private async Task<bool> SetRepositoryAsync(string address, string problem)
    {
        if (RepositoryAddress.Parse(address, OwnGitLab) is not { } repository)
        {
            Tell(problem);
            return false;
        }

        Forget();
        Address = string.Empty;
        _isChoosing = false;
        await ApplyAsync(core => core.SetRepository(repository));
        NotifyShown();
        return true;
    }

    private async Task ChooseSafelyAsync(Action<RepositoryElementCore> change)
    {
        try
        {
            await ChooseAsync(change, alwaysLoad: false);
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    /// <summary>Stores another tab or filter. A filter reads again only when the user has already loaded the list.</summary>
    private async Task ChooseAsync(Action<RepositoryElementCore> change, bool alwaysLoad)
    {
        bool load = alwaysLoad || _isShown || _isLoading;
        Forget();
        await ApplyAsync(change);
        NotifyShown();
        if (load)
        {
            await LoadAsync(null);
        }
    }

    private async Task LoadAsync(string? start)
    {
        if (Repository is not { } repository || Port is not { } port || IsDisposed)
        {
            return;
        }

        RepositoryElementData data = ElementCore.Data;
        var query = new RepositoryQuery(data.Tab, ElementCore.Filter, data.Mine && port.CanShowMine(data.Tab), start);
        if (await CallAsync(ct => port.GetPageAsync(repository, query, ct)) is not { } result)
        {
            return;
        }

        if (start is null)
        {
            Items.Clear();
            Open = null;
            _isShown = result.Value is not null;
            _next = null;
        }

        if (result.Value is { } page)
        {
            // New rows move the older ones down, so a next part can start with rows that are already here.
            HashSet<string> known = [.. Items.Select(i => i.Item.Id)];
            foreach (RepositoryItem item in page.Items.Where(i => known.Add(i.Id)))
            {
                Items.Add(new RepositoryRowViewModel(item, _culture));
            }

            _next = page.Next == start ? null : page.Next;
        }

        NotifyShown();
        if (start is null && result.Value is not null)
        {
            _ = LoadOverviewAsync(repository, port);
        }
    }

    private async Task OpenItemAsync(RepositoryRowViewModel? row)
    {
        if (row is null || Repository is not { } repository || Port is not { } port)
        {
            return;
        }

        RepositoryTab tab = ElementCore.Data.Tab;
        if (await CallAsync(ct => port.GetDetailsAsync(repository, tab, row.Item.Id, ct)) is { Value: { } details })
        {
            Open = new RepositoryDetailsViewModel(details, _culture);
            foreach (RepositoryRowViewModel other in Items)
            {
                other.IsSelected = other == row;
            }
        }
    }

    /// <summary>Runs one call, off the UI thread, in place of the one before. Null when it was cancelled or is no longer wanted.</summary>
    private async Task<RepositoryResult<T>?> CallAsync<T>(Func<CancellationToken, Task<RepositoryResult<T>>> ask)
    {
        _call?.Cancel();
        using var call = new CancellationTokenSource();
        _call = call;
        _isLoading = true;
        Say(string.Empty, RepositoryProblem.None);
        try
        {
            RepositoryResult<T> result = await Task.Run(() => ask(call.Token), call.Token);
            if (_call != call || IsDisposed)
            {
                return null;
            }

            Say(result.Message, result.Problem);
            return result;
        }
        catch (OperationCanceledException) when (call.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (_call == call)
            {
                _call = null;
                _isLoading = false;
                NotifyShown();
            }
        }
    }

    private void Cancel()
    {
        _call?.Cancel();
        _call = null;
        _isLoading = false;
        NotifyShown();
    }

    private void CloseItem()
    {
        Open = null;
        foreach (RepositoryRowViewModel row in Items)
        {
            row.IsSelected = false;
        }
    }

    /// <summary>Makes a card beside this one from the open row: the one way an answer gets into the pad, always by a click.</summary>
    private async Task MakeAsync(bool asTask)
    {
        if (Open is not { CanCopy: true } open || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        RepositoryItem item = open.Row.Item;
        string start = open.Details.Text;
        if (start.Length > MaxCopiedText)
        {
            start = $"{start[..(char.IsHighSurrogate(start[MaxCopiedText - 1]) ? MaxCopiedText - 1 : MaxCopiedText)]}…";
        }

        string text = $"{open.Row.Title}\n{open.Heading}\n{item.WebAddress}\n\n{start}".Trim();
        Point at = board.FreeSpotBeside(this, CanvasItemType.Text);
        await board.RunAsOneStepAsync("Card from repository", async () =>
        {
            CanvasItemViewModel? card = await board.CreateElementAtAsync(CanvasItemType.Text, at.X, at.Y, title: open.Row.Title, textContent: text, enterEditMode: false);
            if (card is not null && asTask)
            {
                card.Model.SetTask(true, _clock.UtcNow);
                card.RefreshFromModel();
                await ((IElementHost)board).SaveElementAsync(card);
            }
        });
        Notifications.Publish("Card made", $"The title, address and start of the text were copied to a normal card. Nothing changed on {ServiceName}.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    /// <summary>Drops everything that was read.</summary>
    private void Forget()
    {
        _call?.Cancel();
        _call = null;
        _isLoading = false;
        _isShown = false;
        _next = null;
        _notice = string.Empty;
        _problem = RepositoryProblem.None;
        Items.Clear();
        Open = null;
        Form = null;
    }

    private void Tell(string notice) => Say(notice, RepositoryProblem.None);

    private void Say(string notice, RepositoryProblem problem)
    {
        _notice = notice;
        _problem = problem;
        NotifyShown();
    }

    private void NotifyShown() =>
        Notify(nameof(IsShown), nameof(IsWaiting), nameof(IsLoading), nameof(IsEmpty), nameof(EmptyText), nameof(HasMore), nameof(Notice), nameof(HasNotice), nameof(CanOpenSettings), nameof(IsChoosing), nameof(IsFirstLoading), nameof(CanCreate));

    private void OnError(Exception ex) => Notifications.ReportCrash("Repository", ex);
}
