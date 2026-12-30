using System.Collections.ObjectModel;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>
/// The environment variables of a Deploy card or of one of its projects. Before a deploy the same window asks for what is missing;
/// then nothing is written until the deploy begins.
/// </summary>
public sealed class DeployVariablesViewModel : ObservableObject
{
    private readonly IVariableCard _card;
    private readonly VariableSetter _setter;
    private readonly Guid? _project;
    private readonly IReadOnlyCollection<Guid>? _deploying;
    private readonly CancellationTokenSource _closed = new();
    private readonly HashSet<string> _added = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Name, Guid Project)> _own = [];
    private readonly List<VariableWish> _waiting = [];
    private readonly Dictionary<(string Name, Guid? Project, VariableTarget Target), VariableWrite> _taken = [];

    /// <summary>Also those that are not shown, see <see cref="ShowRows"/>.</summary>
    private readonly List<VariableRowViewModel> _all = [];
    private DeployVariables _variables = DeployVariables.Nothing;
    private VariableSheet? _sheet;
    private IReadOnlyList<SheetProject> _read = [];
    private IReadOnlyList<ComputerVariable> _changedHere = [];
    private VariableTarget _target;
    private string _newName = string.Empty;
    private string? _problem;
    private string? _said;
    private bool _isLoading = true;
    private bool _isBusy;

    /// <param name="project">Only this one; null for the card.</param>
    /// <param name="deploying">The window stands before a deploy of these; null when the user opened it.</param>
    public DeployVariablesViewModel(IVariableCard card, VariableSetter setter, Guid? project = null, IReadOnlyCollection<Guid>? deploying = null)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _setter = setter ?? throw new ArgumentNullException(nameof(setter));
        _deploying = deploying;
        _project = project ?? (deploying is { Count: 1 } ? deploying.First() : null);
        Projects = [.. card.Projects.Where(p => (_project is null || p.Id == _project) && deploying?.Contains(p.Id) != false)];
        SetAllCommand = new AsyncRelayCommand(SetAllAsync, () => !IsLoading && !IsBusy && (IsBeforeDeploy || Rows.Any(r => r.IsForAll)), Fail);
        WithoutCommand = new AsyncRelayCommand(FinishAsync, () => !IsLoading && !IsBusy, Fail);
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        AddCommand = new RelayCommand(Add, () => !IsLoading && NewName.Trim().Length > 0);
        RestartCommand = new AsyncRelayCommand(RestartAsync, () => !IsBusy, Fail);
    }

    public event EventHandler? CloseRequested;

    public IReadOnlyList<VariableProject> Projects { get; }

    public ObservableCollection<VariableRowViewModel> Rows { get; } = [];

    public bool IsBeforeDeploy => _deploying is not null;

    public string Title => _project is not null && Projects.Count == 1 ? $"Environment variables of {Projects[0].Name}" : "Environment variables";

    /// <summary>The user goes on with the deploy.</summary>
    public bool IsAccepted { get; private set; }

    public string SetAllLabel => IsBeforeDeploy ? "Set All and Deploy" : "Set All";

    public string CloseLabel => IsBeforeDeploy ? "Cancel" : "Close";

    public AsyncRelayCommand SetAllCommand { get; }

    public AsyncRelayCommand WithoutCommand { get; }

    public RelayCommand CancelCommand { get; }

    public RelayCommand AddCommand { get; }

    public AsyncRelayCommand RestartCommand { get; }

    public VariableTarget Target => _target;

    public bool IsForApps
    {
        get => _target == VariableTarget.Apps;
        set => Choose(value, VariableTarget.Apps);
    }

    public bool IsForComputer
    {
        get => _target == VariableTarget.Computer;
        set => Choose(value, VariableTarget.Computer);
    }

    public bool IsForUser
    {
        get => _target == VariableTarget.User;
        set => Choose(value, VariableTarget.User);
    }

    /// <summary>What Set does here, before anybody clicks it.</summary>
    public string TargetText
    {
        get
        {
            List<string> all = [];
            foreach (VariableTarget target in Rows.Where(r => r.IsForAll).Select(r => r.Target).Concat(_taken.Keys.Select(k => k.Target)).Append(_target).Distinct().Order())
            {
                all.Add(target switch
                {
                    VariableTarget.Computer => OfComputerText(),
                    VariableTarget.User => OfUserText(),
                    _ => OfAppsText()
                });
            }

            return string.Join('\n', all);
        }
    }

    /// <summary>What a scan can't see, and what is special about these apps.</summary>
    public string Hint => string.Join('\n', _read.Where(p => p.Found.Note is not null).GroupBy(p => p.Found.Note).Select(g => Projects.Count > 1 ? $"{string.Join(", ", g.Select(p => p.Project.Name))}: {g.Key}" : g.Key!)
        .Append(AppVariables.PutTogether));

    public string RestartText => _card.Websites is { Count: > 0 } sites ? $"IIS gives changed system variables to its apps only after a restart. Then these stop for a moment: {string.Join(", ", sites)}." : "IIS gives changed system variables to its apps only after a restart.";

    public bool NeedsRestart => _setter.NeedsRestart && _card.IsConnected && !IsBeforeDeploy;

    public bool IsEmpty => !IsLoading && Rows.Count == 0 && Problem is null;

    public string NewName
    {
        get => _newName;
        set
        {
            if (SetProperty(ref _newName, value ?? string.Empty))
            {
                Problem = null;
                AddCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    public string? Said
    {
        get => _said;
        private set => SetProperty(ref _said, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                Notify();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsEditable));
                Notify();
            }
        }
    }

    public bool IsEditable => !IsBusy;

    /// <summary>Scans and shows the rows. The window calls it when it opens.</summary>
    public async Task LoadAsync()
    {
        try
        {
            await ReadAsync(isFirst: true);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            return;
        }
        catch (DeployException ex)
        {
            Problem = ex.Message;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }

        IsLoading = false;
    }

    /// <summary>The window is closed: a scan stops. A change that runs goes on, because IIS must not stay half changed.</summary>
    public void Close() => _closed.Cancel();

    /// <summary>Fills in NAME=value lines, and adds the names that are not there yet.</summary>
    /// <returns>False when there are none in the text.</returns>
    public bool Fill(string text)
    {
        if (IsLoading || IsBusy || VariableRules.Parse(text) is not { Count: > 0 } pairs)
        {
            return false;
        }

        List<string> refused = [];
        foreach ((string name, string value) in pairs)
        {
            if (VariableRules.ProblemOfName(name) is not null || VariableRules.ProblemOfValue(value) is not null)
            {
                refused.Add(name);
                continue;
            }

            (Rows.FirstOrDefault(r => VariableRules.Same(r.Name, name) && r.Row.Project == _project) ?? Rows.FirstOrDefault(r => VariableRules.Same(r.Name, name)) ?? AddRow(name)).Value = value;
        }

        Said = $"{pairs.Count - refused.Count} filled in. Nothing is set yet.";
        Problem = refused.Count > 0 ? $"Left out: {string.Join(", ", refused)}." : null;
        return true;
    }

    internal bool IsLeftOut(string name, Guid project) => _variables.OfProject(project, name)?.State == VariableState.LeftOut;

    /// <summary>What the note says while the computer or the user is chosen; null when there is nothing special about it.</summary>
    internal string? WhoWins(VariableRowViewModel row) =>
        _sheet?.Winners(row.Name, _project) is { Count: > 0 } names ? $"{string.Join(", ", names)} {(names.Count == 1 ? "has its" : "have their")} own value, which wins" : null;

    internal string Computer => _setter.Windows.Computer;

    internal bool CanPutBack(string name) => _changedHere.Any(c => VariableRules.Same(c.Name, name));

    /// <summary>Only after a click on the eye.</summary>
    internal Task<string?> ReadSecretAsync(SheetRow row) => _setter.RevealAsync(_card, row, _closed.Token);

    /// <summary>What was taken for the deploy at the place that the row shows.</summary>
    internal VariableWrite? TakenOf(VariableRowViewModel row) => _taken.GetValueOrDefault(KeyOf(row));

    internal void OnRowChanged()
    {
        OnPropertyChanged(nameof(TargetText));
        SetAllCommand.NotifyCanExecuteChanged();
    }

    /// <summary>A row for a project's own value, below the card's.</summary>
    internal void AddOwn(VariableRowViewModel row, VariableProject project)
    {
        if (!_all.Any(r => VariableRules.Same(r.Name, row.Name) && r.Row.Project == project.Id) && _own.Add((row.Name, project.Id)))
        {
            _all.Insert(_all.IndexOf(row) + 1, NewOwn(row.Name, project, row.IsSecret));
            ShowRows();
        }
    }

    internal async Task SetAsync(IReadOnlyList<VariableRowViewModel> rows)
    {
        VariableWrite[] writes = [.. rows.Where(r => r.CanSet).Select(r => r.ToWrite())];
        if (writes.Length == 0)
        {
            return;
        }

        if (IsBeforeDeploy)
        {
            foreach (VariableWrite write in writes)
            {
                VariableRowViewModel row = write.Row;
                _taken[KeyOf(row)] = write;
                if (write.Target == VariableTarget.Apps)
                {
                    _waiting.RemoveAll(w => VariableRules.Same(w.Name, row.Name) && w.Project == row.Row.Project);
                    row.Waiting = null;
                }

                (row.Said, row.Problem) = (VariableRowViewModel.TakenText, null);
                row.Refresh();
            }

            return;
        }

        await RunAsync(async () =>
        {
            Dictionary<VariableRowViewModel, (string? Said, string? Problem)> results = [];
            foreach (IGrouping<VariableTarget, VariableWrite> of in writes.GroupBy(w => w.Target).OrderBy(g => g.Key))
            {
                try
                {
                    foreach ((VariableRowViewModel row, (string?, string?) result) in await WriteAsync(of.Key, [.. of]))
                    {
                        results[row] = result;
                    }
                }
                catch (DeployException ex)
                {
                    foreach (VariableWrite write in of)
                    {
                        results[write.Row] = (null, ex.Message);
                    }
                }
            }

            await ReadAsync(results: results);
        });
    }

    /// <summary>A choice of the right-click menu: it is written at once, or waits for the deploy.</summary>
    internal async Task ApplyAsync(VariableRowViewModel row, VariableState state) => await ApplyAsync(row, row.Wish(state));

    internal async Task LeaveOutAsync(VariableRowViewModel row, Guid project) =>
        await ApplyAsync(row, new VariableWish(row.Name, project, IsLeftOut(row.Name, project) ? VariableState.FromCard : VariableState.LeftOut, null, row.IsSecret));

    internal Task PutBackAsync(VariableRowViewModel row) => RunAsync(async () =>
    {
        await _setter.PutBackAsync(row.Name);
        await ReadAsync();
    });

    private async Task ApplyAsync(VariableRowViewModel row, VariableWish wish)
    {
        if (IsBeforeDeploy)
        {
            _waiting.RemoveAll(w => VariableRules.Same(w.Name, wish.Name) && w.Project == wish.Project);
            _waiting.Add(wish);
            if (wish.Project == row.Row.Project)
            {
                _taken.Remove((row.Name.ToUpperInvariant(), row.Row.Project, VariableTarget.Apps));
                row.Waiting = wish.State;
            }

            row.Said = wish.State == VariableState.LeftOut ? "Left out with the deploy" : "Back with the deploy";
            return;
        }

        await RunAsync(async () =>
        {
            IReadOnlyList<WishResult> results = await _setter.SetAsync(_card, [wish]);
            await ReadAsync();
            Problem = ProblemOf(results);
        });
    }

    private async Task<IReadOnlyList<(VariableRowViewModel, (string?, string?))>> WriteAsync(VariableTarget target, IReadOnlyList<VariableWrite> writes)
    {
        if (target != VariableTarget.Apps)
        {
            VariableWish[] wishes = [.. writes.Select(w => w.Wish).DistinctBy(w => w.Name, StringComparer.OrdinalIgnoreCase)];
            await (target == VariableTarget.Computer ? _setter.SetOfComputerAsync(_card, wishes) : _setter.SetOfUserAsync(_card, wishes));
            return [.. writes.Select(w => w.Row).Select(r => (r, ((string?)$"Set for {VariableRowViewModel.Choice(target)}{(WhoWins(r) is { } wins ? ", but " + wins : null)}", (string?)null)))];
        }

        List<(VariableRowViewModel, (string?, string?))> unread = [];
        List<(VariableRowViewModel Row, VariableWish Wish)> all = [];
        foreach (VariableWrite write in writes)
        {
            try
            {
                all.Add((write.Row, WishOf(await WithValueAsync(write))));
            }
            catch (DeployException ex)
            {
                unread.Add((write.Row, (null, ex.Message)));
            }
        }

        IReadOnlyList<WishResult> results = all.Count == 0 ? [] : await _setter.SetAsync(_card, [.. all.Select(a => a.Wish)]);
        return
        [
            .. unread, .. all.Select(a =>
            {
                (VariableRowViewModel r, VariableWish wish) = a;
                WishResult[] of = [.. results.Where(w => VariableRules.Same(w.Name, r.Name) && (r.Row.Project is null || w.Project == r.Row.Project))];
                string? problem = ProblemOf(of);
                string? said = problem is not null && of.All(o => o.Problem is not null) ? null
                    : of.Any(o => o.Problem is null) ? "Set"
                    : wish is { IsSecret: true, Project: null } && _sheet?.ReachesSomebody(r.Name) == false ? "Kept on the card. No app gets it: right-click for a value of one project"
                    : Projects.All(p => p.Kind == DeployKind.Static) ? "Kept for the next publish" : "Kept for the deploy";
                return (r, (said, problem));
            })
        ];
    }

    /// <summary>A secret that is on the card already and that nobody looked at goes as it is. It is read here and comes near no box.</summary>
    private async Task<VariableWish> WithValueAsync(VariableWrite write) => !write.IsUnread ? write.Wish
        : write.Wish with { Value = await _setter.RevealAsync(_card, write.Row.Row, _closed.Token) ?? throw new DeployException($"{write.Wish.Name} is not on the card any more. Type its value.") };

    /// <summary>
    /// A secret goes only to projects that read it. On a card with one project it is meant for that one, also when its code does not show
    /// the name, so it becomes that project's own.
    /// </summary>
    private VariableWish WishOf(VariableWish wish)
    {
        if (wish is not { Project: null, IsSecret: true } || _card.Projects is not [var only] || _sheet?.ReachesSomebody(wish.Name) != false)
        {
            return wish;
        }

        _added.Remove(wish.Name);
        return wish with { Project = only.Id };
    }

    private string? ProblemOf(IReadOnlyList<WishResult> results) => results.Where(r => r.Problem is not null).GroupBy(r => r.Problem).Select(g =>
    {
        string names = string.Join(", ", g.Select(r => Projects.FirstOrDefault(p => p.Id == r.Project)?.Name).Distinct());
        return $"{names} did not take it and has its old values: {g.Key}";
    }).ToArray() is { Length: > 0 } all ? string.Join('\n', all) : null;

    private async Task SetAllAsync()
    {
        if (!IsBeforeDeploy)
        {
            await SetAsync([.. Rows.Where(r => r.IsForAll)]);
            return;
        }

        await SetAsync([.. Rows.Where(r => r.IsForAll && r.Waiting is null)]);
        await FinishAsync();
    }

    /// <summary>An error that nobody thought of. Its text could hold a value, so only its kind is told.</summary>
    internal void Fail(Exception ex) => Problem = $"It did not work ({ex.GetType().Name}).";

    private async Task FinishAsync()
    {
        await RunAsync(KeepForDeployAsync);
        if (Problem is null)
        {
            IsAccepted = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>What was taken goes to the card, and with it to the deploy that comes now.</summary>
    private async Task KeepForDeployAsync()
    {
        List<VariableWish> wishes = [];
        foreach (VariableWrite write in _taken.Values.Where(w => w.Target == VariableTarget.Apps))
        {
            wishes.Add(WishOf(await WithValueAsync(write)));
        }

        foreach (IGrouping<VariableTarget, VariableWrite> of in _taken.Values.Where(w => w.Target != VariableTarget.Apps).GroupBy(w => w.Target))
        {
            await WriteAsync(of.Key, [.. of]);
        }

        await _setter.KeepAsync(_card, [.. wishes, .. _waiting]);
        await _setter.AskedAsync(_card.Id, new VariableSheet(_variables, _card.List, _read, _setter.Windows).Asks());
    }

    private async Task RestartAsync() => await RunAsync(async () =>
    {
        await _setter.RestartIisAsync();
        await ReadAsync();
        Said = "IIS has restarted.";
    });

    private async Task RunAsync(Func<Task> work)
    {
        if (IsBusy)
        {
            return;
        }

        (Problem, Said, IsBusy) = (null, null, true);
        try
        {
            await work();
        }
        catch (DeployException ex)
        {
            Problem = ex.Message;
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            // The window is closed; what was written stays.
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ReadAsync(bool isFirst = false, IReadOnlyDictionary<VariableRowViewModel, (string? Said, string? Problem)>? results = null)
    {
        CancellationToken ct = _closed.Token;
        (_variables, _read) = await _setter.ReadAsync(_card, [.. Projects.Select(p => p.Id)], isFirst ? null : _read, ct);
        _changedHere = await _setter.ChangedOfComputerAsync(_card, ct);
        VariableSheet sheet = _sheet = new VariableSheet(_variables, _card.List, _read, _setter.Windows);
        // Windows' variables are read from the registry, so not here.
        (SheetRow Row, string? OfComputer, string? OfUser)[] rows = await Task.Run(() => sheet.Rows(_project, _added).Select(r => (r, _setter.Windows.Find(r.Name, VariableTarget.Computer), _setter.Windows.Find(r.Name, VariableTarget.User))).ToArray(), ct);
        VariableRowViewModel[] old = [.. _all];
        _all.Clear();
        foreach ((SheetRow row, string? ofComputer, string? ofUser) in rows)
        {
            var next = new VariableRowViewModel(this, row, ofComputer, ofUser, isOneOfMany: row.Project is not null && rows.Count(r => VariableRules.Same(r.Row.Name, row.Name)) > 1);
            if ((old.FirstOrDefault(o => VariableRules.Same(o.Name, row.Name) && o.Row.Project == row.Project)
                ?? (Projects.Count == 1 ? old.FirstOrDefault(o => VariableRules.Same(o.Name, row.Name)) : null)) is { } before)
            {
                (string? Said, string? Problem) result = results?.GetValueOrDefault(before) ?? default;
                next.TakeOver(before, isSet: result.Said is not null);
                (next.Said, next.Problem) = result;
            }

            _all.Add(next);
        }

        foreach ((string name, Guid id) in _own.Where(o => !_all.Any(r => VariableRules.Same(r.Name, o.Name) && r.Row.Project == o.Project)).ToList())
        {
            if (_all.FirstOrDefault(r => VariableRules.Same(r.Name, name)) is { } row && Projects.FirstOrDefault(p => p.Id == id) is { } project)
            {
                VariableRowViewModel next = NewOwn(name, project, row.IsSecret);
                if (old.FirstOrDefault(o => VariableRules.Same(o.Name, name) && o.Row.Project == id) is { } before)
                {
                    next.TakeOver(before, isSet: false);
                    next.Problem = results?.GetValueOrDefault(before).Problem;
                }

                _all.Insert(_all.IndexOf(row) + 1, next);
            }
        }

        ShowRows();
        Notify();
    }

    private void Add()
    {
        string name = NewName.Trim();
        if (name.Contains('=', StringComparison.Ordinal) && Fill(name))
        {
            NewName = string.Empty;
        }
        else if (VariableRules.ProblemOfName(name) is { } problem)
        {
            Problem = problem;
        }
        else
        {
            if (!Rows.Any(r => VariableRules.Same(r.Name, name) && (r.Row.Project == _project || r.Target != VariableTarget.Apps)))
            {
                AddRow(name);
            }

            NewName = string.Empty;
        }
    }

    private VariableRowViewModel AddRow(string name)
    {
        _added.Add(name);
        var row = new VariableRowViewModel(this, new SheetRow(name, _project, null, VariableRules.LooksSecret(name, null), VariableOrigin.None, false, false, false, false, false, false, "added here", string.Empty), null, null);
        _all.Insert(0, row);
        ShowRows();
        OnPropertyChanged(nameof(IsEmpty));
        _ = LookInWindowsAsync(row);
        return row;
    }

    /// <summary>What Windows has under a name that was just added. It is read from the registry, so not here.</summary>
    private async Task LookInWindowsAsync(VariableRowViewModel row)
    {
        try
        {
            (string? ofComputer, string? ofUser) = await Task.Run(() => (_setter.Windows.Find(row.Name, VariableTarget.Computer), _setter.Windows.Find(row.Name, VariableTarget.User)), _closed.Token);
            row.TakeWindows(ofComputer, ofUser);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            // The window is closed.
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private VariableRowViewModel NewOwn(string name, VariableProject project, bool isSecret) =>
        new(this, new SheetRow(name, project.Id, null, isSecret, VariableOrigin.None, false, false, false, false, false, false, $"only {project.Name}", string.Empty), null, null, isOneOfMany: true);

    private static (string Name, Guid? Project, VariableTarget Target) KeyOf(VariableRowViewModel row) => (row.Name.ToUpperInvariant(), row.Row.Project, row.Target);

    /// <summary>
    /// Windows has one variable of a name, whichever projects have a value of their own. So while the computer or the user is chosen a name
    /// has one row, the card's if there is one. The others wait with what was typed in them.
    /// </summary>
    internal void ShowRows()
    {
        VariableRowViewModel[] shown = _target == VariableTarget.Apps ? [.. _all]
            : [.. _all.Where(r => r.Target != _target || r == _all.Where(o => o.Target == _target && VariableRules.Same(o.Name, r.Name)).OrderBy(o => o.Row.Project != _project).First())];
        foreach (VariableRowViewModel gone in Rows.Except(shown).ToList())
        {
            Rows.Remove(gone);
        }

        for (int i = 0; i < shown.Length; i++)
        {
            if (i == Rows.Count || Rows[i] != shown[i])
            {
                Rows.Insert(i, shown[i]); // the ones that stay keep their order
            }
        }
    }

    private void Choose(bool isIt, VariableTarget target)
    {
        if (!isIt || _target == target)
        {
            return;
        }

        _target = target;
        OnPropertyChanged(nameof(IsForApps));
        OnPropertyChanged(nameof(IsForComputer));
        OnPropertyChanged(nameof(IsForUser));
        foreach (VariableRowViewModel row in _all)
        {
            row.ShowTarget();
        }

        ShowRows();
        OnRowChanged();
    }

    private string OfAppsText()
    {
        string[] running = [.. Projects.Where(p => p is { Kind: DeployKind.AspNetCore, IsDeployed: true }).Select(p => p.Name)];
        string[] mates = [.. Projects.Where(p => p is { Kind: DeployKind.AspNetCore, IsDeployed: true }).SelectMany(p => p.PoolMates).Distinct(StringComparer.OrdinalIgnoreCase).Except(running, StringComparer.OrdinalIgnoreCase)];
        string also = mates.Length > 0 ? $" {string.Join(", ", mates.Take(6))}{(mates.Length > 6 ? $" and {mates.Length - 6} more" : null)} can restart too: {(mates.Length == 1 ? "it shares" : "they share")} the application pool." : string.Empty;
        return IsBeforeDeploy ? "Nothing is written before you deploy." : running.Length > 0 ? $"Set restarts {string.Join(", ", running)}.{also}" : "Nothing is deployed here yet. Values are kept for the deploy.";
    }

    private string OfComputerText()
    {
        VariableRowViewModel[] rows = [.. Rows.Where(r => r.Target == VariableTarget.Computer && (r.IsForAll || r.IsTaken))];
        string text = "Every program of this computer sees system variables, and every user can read them, secrets too.";
        string[] there = [.. rows.Where(r => r.OfComputer is not null && r.OfComputer != r.Value).Select(r => r.Name)];
        if (there.Length > 0)
        {
            text += $" There already and changed: {string.Join(", ", there)}.";
        }

        return IsBeforeDeploy ? text + " Apps get them only when IIS restarts: this window offers that after the deploy." : text;
    }

    private string OfUserText()
    {
        string user = _setter.Windows.User;
        VariableProject[] apps = [.. Projects.Where(p => p.Kind == DeployKind.AspNetCore)];
        int same = apps.Count(p => p.Pool is { Identity: IisIdentity.ServiceAccount, UserName: var name } && VariableRules.Same(name.StartsWith(@".\", StringComparison.Ordinal) ? $@"{_setter.Windows.Computer}{name[1..]}" : name, user));
        return $"These are the variables of {user}. An app in IIS sees them only when its pool runs as that account: {same} of {apps.Length} here.";
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(NeedsRestart));
        OnPropertyChanged(nameof(RestartText));
        OnPropertyChanged(nameof(IsForApps));
        OnPropertyChanged(nameof(IsForComputer));
        OnPropertyChanged(nameof(IsForUser));
        OnPropertyChanged(nameof(TargetText));
        NotifyCommands(SetAllCommand, WithoutCommand, AddCommand, RestartCommand);
        foreach (VariableRowViewModel row in Rows)
        {
            row.NotifySet();
        }
    }
}
