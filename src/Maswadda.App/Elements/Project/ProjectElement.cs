using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Settings;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Project: the work of one project on GitHub, GitLab or Azure DevOps. It only reads until the user allows changes.</summary>
public sealed class ProjectElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Project;
    public override string DisplayName => "Project";
    public override string? SettingsKey => SettingsCatalog.SetGitHubTokenAction;
    public override IReadOnlyList<string> OtherNames => ["sprint", "board", "kanban", "scrum", "backlog", "work items", "issues", "milestone", "azure devops", "gitlab", "github", "مشروع", "سبرنت", "لوحة المهام"];
    public override string Description => "Shows the work of a project: the current sprint of Azure DevOps, a board of GitLab, or the issues of GitHub by milestone. It changes something only where you allow it, and asks each time";
    public override string BadgeColor => "#0E7490";
    public override string IconKey => "IconElementProject";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 31;
    public override Size DefaultSize => new(420, 460);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Project/ProjectElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ProjectElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new ProjectElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new ProjectElementViewModel(this, model, services);
}

/// <summary>A column in the box; null for all.</summary>
public sealed record ProjectColumnChoice(ProjectColumn? Column, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The Project card. It asks the service only after a click on the card. The stored card, search, copies, the log and AI get
/// the project's address and nothing more.
/// </summary>
public sealed class ProjectElementViewModel : RepositoryCardViewModel<ProjectElementCore>
{
    private readonly IReadOnlyList<IProjectPort> _ports;
    private ProjectBoard? _board;
    private ProjectDetails? _details;
    private string _address = string.Empty;
    private string _search = string.Empty;
    private bool _isChoosing;

    public ProjectElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _ports = [.. GetAppService<IEnumerable<IProjectPort>>() ?? []];
        ShowAddressCommand = new AsyncRelayCommand(ShowAddressAsync, onError: OnError, allowReentrancy: true);
        ListMineCommand = new AsyncRelayCommand(ListMineAsync, onError: OnError);
        PickCommand = new AsyncRelayCommand<ProjectAddress>(project => project is null ? Task.CompletedTask : SetProjectAsync(project), onError: OnError);
        ChangeProjectCommand = new RelayCommand(() => IsChoosing = !IsChoosing, onError: OnError);
        LoadCommand = new AsyncRelayCommand(() => LoadAsync(null, readBoard: true), onError: OnError, allowReentrancy: true);
        MoreCommand = new AsyncRelayCommand(() => Next is { } next ? LoadAsync(next) : Task.CompletedTask, onError: OnError);
        SearchCommand = new AsyncRelayCommand(() => ChooseAsync(_ => { }), onError: OnError, allowReentrancy: true);
        OpenItemCommand = new AsyncRelayCommand<RepositoryRowViewModel>(OpenItemAsync, onError: OnError, allowReentrancy: true);
        NewCommand = new RelayCommand(() => Form = CanCreate ? new RepositoryForm(RepositoryActionKind.CreateIssue, $"New {Words.Issue}", "Create…") : Form, onError: OnError);
        AssignToMeCommand = ChangeCommand(() => new RepositoryAction(RepositoryActionKind.AssignToMe) { Id = OpenId });
    }

    public ICommand ShowAddressCommand { get; }

    /// <summary>Lists the projects of the accounts that an Account card has signed in to.</summary>
    public ICommand ListMineCommand { get; }

    public ICommand PickCommand { get; }

    public ICommand ChangeProjectCommand { get; }

    /// <summary>Reads the columns and the rows again.</summary>
    public ICommand LoadCommand { get; }

    public ICommand MoreCommand { get; }

    public ICommand SearchCommand { get; }

    public ICommand OpenItemCommand { get; }

    public ICommand NewCommand { get; }

    public ICommand AssignToMeCommand { get; }

    public ProjectAddress? Project => ElementCore.Project;

    public override RepositoryAddress? Repository => Project?.Repository;

    public string ProjectLabel => Project?.Label ?? string.Empty;

    /// <summary>The text in the address box. It is not stored: a pasted address can hold a token.</summary>
    public string Address
    {
        get => _address;
        set => SetProperty(ref _address, value ?? string.Empty);
    }

    /// <summary>Words in the title. They are asked for with Enter, and not stored.</summary>
    public string Search
    {
        get => _search;
        set => SetProperty(ref _search, value ?? string.Empty);
    }

    /// <summary>The address box is open: at the start, or to change the project.</summary>
    public bool IsChoosing
    {
        get => _isChoosing || !HasRepository;
        private set
        {
            _isChoosing = value;
            Mine = [];
            Notify(nameof(IsChoosing));
        }
    }

    /// <summary>The user's projects to choose from, after a click.</summary>
    public IReadOnlyList<ProjectAddress> Mine
    {
        get;
        private set
        {
            field = value;
            Notify(nameof(Mine), nameof(HasMine));
        }
    } = [];

    public bool HasMine => Mine.Count > 0;

    public string BoardTitle => _board?.Title ?? string.Empty;

    public bool HasBoard => _board is not null;

    public IReadOnlyList<ProjectColumnChoice> Columns { get; private set; } = [];

    public ProjectColumnChoice? Column
    {
        get => Columns.FirstOrDefault(c => c.Column?.Id == ElementCore.Data.Column) ?? (Columns.Count > 0 ? Columns[0] : null);
        set
        {
            // The box sets null while its list changes.
            if (value is not null && value != Column)
            {
                _ = ChooseSafelyAsync(core => core.SetColumn(value.Column?.Id));
            }
        }
    }

    public bool OnlyMine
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

    public bool CanCreate => IsControlOn && IsShown && !HasForm;

    public string NewLabel => $"+ New {Words.Issue}";

    public bool CanMove => IsControlOn && MoveChoices.Count > 0;

    public bool CanAssign => IsControlOn && _details is { Details.IsOpen: true };

    /// <summary>Where the open row can go. Azure DevOps lets its type decide; the others have every column.</summary>
    public IReadOnlyList<ActionDescriptor> MoveChoices =>
        _details is { } details ? [.. details.Moves.Select((column, i) => new ActionDescriptor($"project.move.{i}", $"{column.Name}…", ChangeCommand(() => MoveTo(details, column))))] : [];

    protected override string ContentName => "its project and filters";

    protected override string? ClearNote => "The project itself isn't touched.";

    private string OpenId => Open?.Row.Item.Id ?? string.Empty;

    private IProjectPort? Port => Repository is { } repository ? _ports.FirstOrDefault(p => p.Service == repository.Service) : null;

    protected override void StopWork()
    {
        base.StopWork();
        StopControl();
        Forget();
        Address = string.Empty;
        Search = string.Empty;
        IsChoosing = false;
        NotifyShown();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (HasRepository)
        {
            actions.Add(new ActionDescriptor("project.load", IsShown ? "Read Again" : "Load", LoadCommand)
            {
                Group = ActionGroups.Element, Order = 0, Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu, ToolTip = $"Reads the newest rows from {ServiceName}"
            });
            AddControlAction(actions, Repository!.Label);
        }
    }

    protected override void OnCoreReloaded()
    {
        CheckControl();
        Notify(nameof(Column), nameof(OnlyMine), nameof(Project), nameof(Repository), nameof(ProjectLabel), nameof(ServiceName), nameof(HasRepository), nameof(IsChoosing), nameof(IsWaiting));
    }

    protected override void OnOpenChanged()
    {
        if (Open is null)
        {
            _details = null;
        }
    }

    protected override void NotifyControl()
    {
        base.NotifyControl();
        Notify(nameof(CanCreate), nameof(NewLabel), nameof(CanMove), nameof(CanAssign), nameof(MoveChoices));
    }

    protected override void NotifyShown()
    {
        base.NotifyShown();
        Notify(nameof(IsChoosing), nameof(CanCreate));
    }

    protected override void Forget()
    {
        base.Forget();
        ShowBoard(null);
    }

    protected override async Task SubmitFormAsync()
    {
        if (Form is not { Kind: { } kind } form)
        {
            return;
        }

        RepositoryAction action = form.ToAction(kind, kind == RepositoryActionKind.Comment ? OpenId : string.Empty, onPullRequest: false);
        if (kind == RepositoryActionKind.CreateIssue)
        {
            // It starts where the card looks. A new work item has the first state of its type, and goes into the sprint.
            action = action with { Sprint = _board?.Sprint ?? string.Empty, To = Repository?.Service != RepositoryService.AzureDevOps && Column?.Column is { Id: not (ProjectColumn.OpenId or ProjectColumn.ClosedId) } column ? column : null };
        }

        if (await ChangeAsync(action) && Form == form)
        {
            Form = null;
        }
    }

    protected override async Task ReadAgainAsync(RepositoryAddress repository, RepositoryAction action)
    {
        if (action.Id.Length == 0)
        {
            await LoadAsync(null);
            return;
        }

        if (OpenId != action.Id || await ReadAsync(action.Id) is not { } details || OpenId != action.Id)
        {
            return;
        }

        Show(details);
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (Items[i].Item.Id != action.Id)
            {
                continue;
            }

            if (Column?.Column is { } shown && shown.Id != details.Column?.Id)
            {
                Items.RemoveAt(i); // it has left the column that the list shows
            }
            else
            {
                Items[i] = new RepositoryRowViewModel(details.Row, Culture) { IsSelected = true };
            }
        }
    }

    private static RepositoryAction MoveTo(ProjectDetails details, ProjectColumn column)
    {
        RepositoryActionKind kind = column.Id == ProjectColumn.ClosedId ? RepositoryActionKind.CloseIssue
            : !details.Details.IsOpen && column.Id == ProjectColumn.OpenId ? RepositoryActionKind.ReopenIssue : RepositoryActionKind.MoveItem;
        var action = new RepositoryAction(kind) { Id = details.Row.Id };
        return kind == RepositoryActionKind.MoveItem ? action with { From = details.Column, To = column } : action;
    }

    private async Task ShowAddressAsync()
    {
        string address = Filled(Address);
        if (ProjectAddress.Parse(address, OwnGitLab) is { } project)
        {
            await SetProjectAsync(project);
        }
        else
        {
            Tell(address.Contains("github.com/orgs/", StringComparison.OrdinalIgnoreCase) || address.Contains("github.com/users/", StringComparison.OrdinalIgnoreCase)
                ? "GitHub's own Projects need a permission that Maswadda does not ask for. Paste the address of a repository: the card shows its issues by milestone."
                : "This is not the address of a project on GitHub, GitLab or Azure DevOps. Example: https://dev.azure.com/organization/project. For your own GitLab server, type that server in Settings › Integrations first.");
        }
    }

    private async Task SetProjectAsync(ProjectAddress project)
    {
        Forget();
        Address = string.Empty;
        Search = string.Empty;
        IsChoosing = false;
        await ApplyAsync(core => core.SetProject(project));
        await LoadAsync(null);
    }

    private async Task ListMineAsync()
    {
        IProjectPort[] ports = [.. _ports.Where(p => p.CanListMine)];
        string? own = OwnGitLab;
        if (await CallAsync(ct => ListAsync(ports, own, ct)) is { Value: { } mine })
        {
            Mine = mine;
        }
    }

    private static async Task<RepositoryResult<IReadOnlyList<ProjectAddress>>> ListAsync(IProjectPort[] ports, string? ownServer, CancellationToken ct)
    {
        IEnumerable<(IProjectPort Port, RepositorySite Site)> sites = ports.Select(p => (p, (RepositorySite)p.Service))
            .Concat(ownServer is null ? [] : ports.Where(p => p.Service == RepositoryService.GitLab).Select(p => (p, new RepositorySite(RepositoryService.GitLab, ownServer))));
        RepositoryResult<IReadOnlyList<ProjectAddress>>[] answers = await Task.WhenAll(sites.Select(s => s.Port.GetMineAsync(s.Site, ct))).ConfigureAwait(false);
        ProjectAddress[] found = [.. answers.SelectMany(a => a.Value ?? [])];
        RepositoryResult<IReadOnlyList<ProjectAddress>>? failed = answers.FirstOrDefault(a => a.Problem is not (RepositoryProblem.None or RepositoryProblem.NeedsToken));
        return found.Length > 0 ? new(found)
            : failed is not null ? new(null, failed.Problem, failed.Message)
            : new(null, RepositoryProblem.None, "No project of yours was found. Sign in to GitHub or GitLab on an Account card first. For Azure DevOps, paste the address of the project.");
    }

    private async Task ChooseSafelyAsync(Action<ProjectElementCore> change)
    {
        try
        {
            await ChooseAsync(change);
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    /// <summary>Stores another filter, and reads again when the user has already loaded the list.</summary>
    private async Task ChooseAsync(Action<ProjectElementCore> change)
    {
        bool load = IsShown || IsLoading;
        ProjectBoard? board = _board;
        Forget();
        ShowBoard(board);
        await ApplyAsync(change);
        NotifyShown();
        if (load)
        {
            await LoadAsync(null);
        }
    }

    private async Task LoadAsync(string? start, bool readBoard = false)
    {
        if (Project is not { } project || Port is not { } port || IsDisposed)
        {
            return;
        }

        ProjectBoard? known = readBoard ? null : _board;
        ProjectElementData data = ElementCore.Data;
        string search = Search.Trim();
        if (await CallAsync(ReadAsync) is not { } result)
        {
            return;
        }

        if (start is null)
        {
            Items.Clear();
            Open = null;
            IsShown = result.Value.Page is not null;
            Next = null;
        }

        if (result.Value is { Page: { } page, Board: { } read })
        {
            ShowBoard(read);
            AddRows(page, start);
        }

        NotifyShown();

        async Task<RepositoryResult<(ProjectBoard? Board, RepositoryPage? Page)>> ReadAsync(CancellationToken ct)
        {
            if (known is null)
            {
                RepositoryResult<ProjectBoard> answer = await port.GetBoardAsync(project, ct).ConfigureAwait(false);
                if (answer.Value is null)
                {
                    return new(default, answer.Problem, answer.Message);
                }

                known = answer.Value;
            }

            var query = new ProjectQuery(known.Columns.FirstOrDefault(c => c.Id == data.Column), data.Mine, search, start);
            RepositoryResult<RepositoryPage> rows = await port.GetPageAsync(project, known, query, ct).ConfigureAwait(false);
            return new((known, rows.Value), rows.Problem, rows.Message);
        }
    }

    private async Task OpenItemAsync(RepositoryRowViewModel? row)
    {
        if (row is not null && await ReadAsync(row.Item.Id) is { } details)
        {
            Show(details);
            Select(row);
        }
    }

    private async Task<ProjectDetails?> ReadAsync(string id) =>
        Project is { } project && Port is { } port && _board is { } board && await CallAsync(ct => port.GetDetailsAsync(project, board, id, ct)) is { Value: { } details } ? details : null;

    /// <summary>The open row says its column, as the list does.</summary>
    private void Show(ProjectDetails details)
    {
        _details = details;
        Open = new RepositoryDetailsViewModel(details.Details with { Item = details.Details.Item with { State = details.Row.State, Tone = details.Row.Tone } }, Culture);
    }

    private void ShowBoard(ProjectBoard? board)
    {
        if (_board == board)
        {
            return;
        }

        _board = board;
        Columns = board is null ? [] : [new(null, $"Every {board.ColumnWord}"), .. board.Columns.Select(c => new ProjectColumnChoice(c, c.Name))];
        Notify(nameof(BoardTitle), nameof(HasBoard), nameof(Columns), nameof(Column));
    }
}
