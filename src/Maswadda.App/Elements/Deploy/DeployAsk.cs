using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>A project in the question on the card.</summary>
public sealed class DeployAskItem : ObservableObject
{
    private string _name;
    private string _environment;
    private bool _isChecked = true;
    private string _problem = string.Empty;
    private string? _own;
    private string _folderText = string.Empty;

    /// <param name="environments">The usual one first.</param>
    /// <param name="published">The folder when it is published already.</param>
    /// <param name="cannotBuild">Why its source can't be published now; null when it can.</param>
    internal DeployAskItem(DeployProject project, bool isNew, IReadOnlyList<string> environments, string? published = null, string? cannotBuild = null)
    {
        (Project, IsNew, Environments, Published, CannotBuild) = (project, isNew, environments, published, cannotBuild);
        (_name, _own) = (project.Name, project.Folder);
        _environment = environments.FirstOrDefault(e => e == project.Environment) ?? environments.FirstOrDefault() ?? project.Environment;
    }

    /// <summary>As it was before the question.</summary>
    public DeployProject Project { get; }

    public bool IsNew { get; }

    internal string? Published { get; }

    internal string? CannotBuild { get; }

    /// <summary>There is a source to build; a folder that is published already has none.</summary>
    public bool CanBuild => Project.Source.Length > 0;

    /// <summary>A project with versions is renamed on its row, because its folder gets the new name too.</summary>
    public bool CanName => IsNew || Project.Versions.Count == 0;

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                Changed?.Invoke();
            }
        }
    }

    public string Source => Published ?? Project.Source;

    public IReadOnlyList<string> Environments { get; }

    public bool HasEnvironments => Environments.Count > 1;

    public string Environment
    {
        get => _environment;
        set => SetProperty(ref _environment, value ?? string.Empty);
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                Changed?.Invoke();
            }
        }
    }

    /// <summary>See <see cref="DeployProject.Folder"/>.</summary>
    internal string? Own
    {
        get => _own;
        set
        {
            _own = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Where its copy goes; empty for nowhere.</summary>
    public string FolderText
    {
        get => _folderText;
        internal set => SetProperty(ref _folderText, value);
    }

    /// <summary>Why it can't be done so.</summary>
    public string Problem
    {
        get => _problem;
        internal set => SetProperty(ref _problem, value);
    }

    internal Action? Changed { get; set; }
}

/// <summary>
/// The question on the card, before something is added and before a publish or deploy: which projects, with which name and environment,
/// where a copy goes, and what is done. Nothing is built or deployed before its button, which says what it does.
/// </summary>
public sealed class DeployAsk : ObservableObject
{
    private static readonly TimeSpan CheckAfter = TimeSpan.FromMilliseconds(250);

    private readonly DeployElementViewModel _card;
    private DeployAct _act;
    private string _listFolder;
    private int _round;

    internal DeployAsk(DeployElementViewModel card, IReadOnlyList<DeployAskItem> items, bool isAdding, DeployAct act)
    {
        (_card, Items, IsAdding, _listFolder) = (card, items, isAdding, card.CurrentList.PublishFolder);
        IReadOnlyList<DeployAct> can = Acts;
        _act = can.Contains(act) ? act : can.Contains(DeployAct.PublishAndDeploy) && act != DeployAct.Publish && !isAdding ? DeployAct.PublishAndDeploy : can[0];
        AcceptCommand = new AsyncRelayCommand(() => card.AnswerAsync(this, Act), () => card.CanUse, ex => card.Report("Publish or Deploy", ex));
        OnlyAddCommand = new AsyncRelayCommand(() => card.AnswerAsync(this, null), () => card.CanUse, ex => card.Report("Add to Deploy", ex));
        CancelCommand = new RelayCommand(() => card.CloseAsk(this));
        foreach (DeployAskItem item in items)
        {
            item.Changed = Changed;
        }

        Changed();
    }

    public IReadOnlyList<DeployAskItem> Items { get; }

    /// <summary>The projects are not on the card yet.</summary>
    public bool IsAdding { get; }

    public bool HasTicks => Items.Count > 1;

    public string Title => Items.Count > 1 ? IsAdding ? $"Add {Items.Count} projects" : "Which projects?" : IsAdding ? "Add a project" : Items[0].Project.Name;

    private bool CanBuild => Items.Any(i => i.CanBuild);

    /// <summary>What can be done with these projects.</summary>
    internal IReadOnlyList<DeployAct> Acts =>
    [
        .. CanBuild || IsAdding ? [DeployAct.Publish] : Array.Empty<DeployAct>(),
        .. IsAdding || (CanBuild && Items.All(i => i.Project.Versions.Count == 0)) ? [] : new[] { DeployAct.Deploy },
        .. CanBuild || IsAdding ? [DeployAct.PublishAndDeploy] : Array.Empty<DeployAct>()
    ];

    public DeployAct Act
    {
        get => _act;
        private set
        {
            if (SetProperty(ref _act, value))
            {
                Changed();
            }
        }
    }

    public string ActText => TextOf(Act);

    /// <summary>What the button does; choosing one here does nothing yet.</summary>
    public IReadOnlyList<ActionDescriptor> ActChoices =>
        [.. Acts.Select((a, i) => new ActionDescriptor($"deploy.act.{a}", TextOf(a), new RelayCommand(() => Act = a)) { IsChecked = a == Act, Order = i, ToolTip = TipOf(a) })];

    public bool HasActs => Acts.Count > 1;

    public string ActTip => TipOf(Act);

    /// <summary>A folder that is published already is taken in any case, so there is nothing to leave out.</summary>
    public bool CanOnlyAdd => IsAdding && CanBuild;

    /// <summary>The question where the copy goes makes sense.</summary>
    public bool HasWhere => CanBuild && Act != DeployAct.Deploy;

    /// <summary>The folder of the list as it will be.</summary>
    internal string ListFolder => _listFolder;

    private string? OwnOfAll => Items.Where(i => i.CanBuild).Select(i => i.Own).Distinct().ToList() is [var one] ? one : null;

    public string WhereText => Items.Count == 1 ? Items[0].FolderText is { Length: > 0 } path ? path : InCard
        : OwnOfAll is { Length: 0 } || _listFolder.Length == 0 ? InCard : _listFolder;

    /// <summary>What a folder means.</summary>
    public string WhereNote => WhereText == InCard ? string.Empty : "A copy goes there. The card keeps its own, for going back, IIS and an export.";

    private const string InCard = "Only in this card";

    public IReadOnlyList<ActionDescriptor> WhereChoices
    {
        get
        {
            string now = WhereText;
            List<ActionDescriptor> choices = [new("deploy.where.card", InCard, new RelayCommand(() => SetOwn(_listFolder.Length == 0 ? null : string.Empty))) { IsChecked = now == InCard }];
            if (_listFolder.Length > 0)
            {
                choices.Add(new("deploy.where.list", $"The publish folder: {_listFolder}", new RelayCommand(() => SetOwn(null))) { IsChecked = now != InCard && OwnOfAll is null });
            }

            choices.Add(new("deploy.where.all", _listFolder.Length > 0 ? "Another folder for all projects…" : "A folder for all projects…", new RelayCommand(PickForAll)) { Group = ActionGroups.Edit, IconKey = "IconFolder", ToolTip = "Each project gets a folder with its name in it" });
            if (Items.Count == 1)
            {
                choices.Add(new("deploy.where.own", "A folder of its own…", new RelayCommand(PickOwn)) { Group = ActionGroups.Edit, Order = 1, IsChecked = OwnOfAll is { Length: > 0 }, ToolTip = "The files go straight into it" });
            }

            return choices;
        }
    }

    public ICommand AcceptCommand { get; }

    /// <summary>Puts the projects on the card and builds nothing.</summary>
    public ICommand OnlyAddCommand { get; }

    public ICommand CancelCommand { get; }

    /// <summary>Checks the ticked projects, also with a look at the disk, and says beside each one what is wrong.</summary>
    /// <param name="act">Null when they are only added.</param>
    internal async Task<bool> CheckAsync(DeployAct? act)
    {
        int round = ++_round;
        (DeployAskItem Item, string? Problem, DeployFolder? Folder)[] all = [.. Items.Select(i => (i, i.IsChecked ? ProblemOf(i, act) : null, FolderOf(i)))];
        if (act is not (null or DeployAct.Deploy) && _card.Runs?.Folder is { } folder)
        {
            all = await Task.Run(() => all.Select(a => a.Problem is null && a.Folder is { } to && a.Item is { IsChecked: true, CanBuild: true }
                ? a with { Problem = folder.ProblemOf(to.Root, to.Name, a.Item.Project.Id, a.Item.Project.Source) } : a).ToArray());
        }

        if (round != _round)
        {
            return false; // it was changed meanwhile, and that is checked too
        }

        foreach ((DeployAskItem item, string? problem, _) in all)
        {
            item.Problem = problem ?? string.Empty;
        }

        return all.All(a => a.Problem is null) && Items.Any(i => i.IsChecked);
    }

    internal static string TipOf(DeployAct act) => act switch
    {
        DeployAct.Publish => "Builds a new version and keeps it on the card. IIS is not touched.",
        DeployAct.Deploy => "Puts the newest version on IIS. Nothing is built.",
        _ => "Builds a new version and puts it on IIS"
    };

    internal static string TextOf(DeployAct act, bool builds) => act switch
    {
        DeployAct.Publish => builds ? "Publish" : "Add",
        DeployAct.Deploy => "Deploy",
        _ => builds ? "Publish and deploy" : "Add and deploy"
    };

    private string TextOf(DeployAct act) => TextOf(act, CanBuild);

    private DeployFolder? FolderOf(DeployAskItem item) => item.CanBuild ? DeployElementCore.FolderFor(item.Own, _listFolder, item.Name) : null;

    private string? ProblemOf(DeployAskItem item, DeployAct? act)
    {
        string name = DeployNames.Clean(item.Name);
        DeployAskItem[] others = [.. Items.Where(i => i != item && i.IsChecked)];
        if (name.Length == 0)
        {
            return "It needs a name.";
        }

        if (item.CanName && (_card.IsTaken(name, item.Project.Id) || others.Any(o => IisPlaces.Same(DeployNames.Clean(o.Name), name))))
        {
            return $"“{name}” is on this card already. Choose another name.";
        }

        if (act is not (null or DeployAct.Deploy) && item.CannotBuild is { } why)
        {
            return why;
        }

        if (act == DeployAct.Deploy && item.Project.Versions.Count == 0)
        {
            return "It has no version yet. Publish it too, or leave it out.";
        }

        return FolderOf(item) is not { } folder ? null
            : others.FirstOrDefault(o => FolderOf(o) is { } other && DeployElementCore.Overlap(other.Path, folder.Path)) is { } same ? $"“{same.Name}” would go to the same folder. Choose another name or folder."
            : _card.UserOf(folder.Path, [.. Items.Select(i => i.Project.Id)]) is { } user ? $"The files of “{user.Name}” go to this folder. Choose another name or folder."
            : null;
    }

    private void SetOwn(string? own)
    {
        foreach (DeployAskItem item in Items.Where(i => i.CanBuild))
        {
            item.Own = own;
        }
    }

    private void PickForAll()
    {
        if (_card.PickFolder("Choose the folder for the published projects") is { } folder)
        {
            _listFolder = folder;
            SetOwn(null);
        }
    }

    private void PickOwn()
    {
        if (_card.PickFolder($"Choose the folder for {Items[0].Name}") is { } folder)
        {
            Items[0].Own = folder;
        }
    }

    /// <summary>What is known at once shows at once; the disk is asked when the typing stops.</summary>
    private void Changed()
    {
        foreach (DeployAskItem item in Items)
        {
            item.FolderText = Act == DeployAct.Deploy ? string.Empty : FolderOf(item)?.Path ?? string.Empty;
        }

        OnPropertyChanged(string.Empty);
        _ = CheckLaterAsync(++_round);
    }

    private async Task CheckLaterAsync(int round)
    {
        await Task.Delay(CheckAfter);
        if (round == _round)
        {
            try
            {
                await CheckAsync(Act);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
            {
                _card.Report("Publish Folder", ex);
            }
        }
    }
}
