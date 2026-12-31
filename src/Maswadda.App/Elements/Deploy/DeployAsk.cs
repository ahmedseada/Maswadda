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
    private bool _isAgain;
    private bool _isTicked;

    /// <param name="environments">The usual one first.</param>
    /// <param name="cannotBuild">Why its source can't be published now; null when it can.</param>
    internal DeployAskItem(DeployProject project, IReadOnlyList<string> environments, string? cannotBuild = null)
    {
        (Project, Environments, CannotBuild) = (project, environments, cannotBuild);
        (_name, _own) = (project.Name, project.Folder);
        _environment = environments.FirstOrDefault(e => e == project.Environment) ?? environments.FirstOrDefault() ?? project.Environment;
    }

    /// <summary>As it was before the question.</summary>
    public DeployProject Project { get; }

    internal string? CannotBuild { get; }

    /// <summary>The card has a version of it on this PC.</summary>
    internal bool HasFiles { get; set; }

    /// <summary>IIS has the newest version of the card already.</summary>
    internal bool IsLive { get; set; }

    /// <summary>What is chosen now would deploy the version once more that IIS has.</summary>
    public bool IsAgain
    {
        get => _isAgain;
        internal set => SetProperty(ref _isAgain, value);
    }

    /// <summary>There is a source to build; a folder that is published already has none.</summary>
    public bool CanBuild => Project.Source.Length > 0;

    /// <summary>A project with versions is renamed on its row, because its folder gets the new name too.</summary>
    public bool CanName => Project.Versions.Count == 0;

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

    public string Source => Project.Source;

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
            _isTicked = true;
            if (SetProperty(ref _isChecked, value))
            {
                Changed?.Invoke();
            }
        }
    }

    /// <summary>The tick that fits, as long as the user set none.</summary>
    internal void Suggest(bool isChecked)
    {
        if (!_isTicked)
        {
            SetProperty(ref _isChecked, isChecked, nameof(IsChecked));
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
/// The question on the card before a publish or deploy: which projects, with which name and environment,
/// where a copy goes, and what is done. Nothing is built or deployed before its button, which says what it does.
/// </summary>
public sealed class DeployAsk : ObservableObject
{
    internal const string Again = "Deploy again";

    private static readonly TimeSpan CheckAfter = TimeSpan.FromMilliseconds(250);

    private readonly DeployElementViewModel _card;
    private DeployAct _act;
    private string _listFolder;
    private int _round;

    internal DeployAsk(DeployElementViewModel card, IReadOnlyList<DeployAskItem> items, DeployAct act)
    {
        (_card, Items, _listFolder) = (card, items, card.CurrentList.PublishFolder);
        IReadOnlyList<DeployAct> can = Acts;
        _act = can.Contains(act) ? act : can.Contains(DeployAct.PublishAndDeploy) && act != DeployAct.Publish ? DeployAct.PublishAndDeploy : can[0];
        AcceptCommand = new AsyncRelayCommand(() => card.AnswerAsync(this, Act), () => card.CanUse, ex => card.Report("Publish or Deploy", ex));
        CancelCommand = new RelayCommand(() => card.CloseAsk(this));
        foreach (DeployAskItem item in items)
        {
            item.Changed = Changed;
        }

        Suggest();
        Changed();
    }

    public IReadOnlyList<DeployAskItem> Items { get; }

    public bool HasTicks => Items.Count > 1;

    public string Title => Items.Count > 1 ? "Which projects?" : Items[0].Project.Name;

    private bool CanBuild => Items.Any(i => i.CanBuild);

    /// <summary>What can be done with these projects.</summary>
    internal IReadOnlyList<DeployAct> Acts =>
    [
        .. CanBuild ? [DeployAct.Publish] : Array.Empty<DeployAct>(),
        .. CanBuild && Items.All(i => i.Project.Versions.Count == 0) ? [] : new[] { DeployAct.Deploy },
        .. CanBuild ? [DeployAct.PublishAndDeploy] : Array.Empty<DeployAct>()
    ];

    public DeployAct Act
    {
        get => _act;
        private set
        {
            if (SetProperty(ref _act, value))
            {
                Suggest();
                Changed();
            }
        }
    }

    public string ActText => IsOnlyAgain ? Again : TextOf(Act);

    /// <summary>Everything that is ticked is in IIS already.</summary>
    private bool IsOnlyAgain => Items.Any(i => i.IsChecked) && Items.All(i => !i.IsChecked || i.IsAgain);

    private DeployAskItem[] AgainItems => [.. Items.Where(i => i.IsAgain)];

    /// <summary>One tick for all that IIS has already.</summary>
    public bool HasAgain => HasTicks && AgainItems.Length > 1;

    public bool? IsAgainTicked
    {
        get => AgainItems.Select(i => i.IsChecked).Distinct().ToList() is [var one] ? one : null;
        set
        {
            foreach (DeployAskItem item in AgainItems)
            {
                item.IsChecked = value == true;
            }
        }
    }

    /// <summary>What the button does; choosing one here does nothing yet.</summary>
    public IReadOnlyList<ActionDescriptor> ActChoices =>
        [.. Acts.Select((a, i) => new ActionDescriptor($"deploy.act.{a}", TextOf(a), new RelayCommand(() => Act = a)) { IsChecked = a == Act, Order = i, ToolTip = TipOf(a) })];

    public bool HasActs => Acts.Count > 1;

    public string ActTip => IsOnlyAgain ? DeployRow.AgainHint : TipOf(Act);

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

    public ICommand CancelCommand { get; }

    /// <summary>Checks the ticked projects, also with a look at the disk, and says beside each one what is wrong.</summary>
    internal async Task<bool> CheckAsync(DeployAct act)
    {
        int round = ++_round;
        (DeployAskItem Item, string? Problem, DeployFolder? Folder)[] all = [.. Items.Select(i => (i, i.IsChecked ? ProblemOf(i, act) : null, FolderOf(i)))];
        if (act != DeployAct.Deploy && _card.Runs?.Folder is { } folder)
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
        DeployAct.Publish => "Builds a new version, which replaces the one on the card. IIS is not touched.",
        DeployAct.Deploy => "Puts the newest version on IIS and keeps what is there now as the backup. Nothing is built.",
        _ => "Builds a new version, puts it on IIS and keeps what is there now as the backup"
    };

    internal static string TextOf(DeployAct act) => act switch
    {
        DeployAct.Publish => "Publish",
        DeployAct.Deploy => "Deploy",
        _ => "Publish and deploy"
    };

    private DeployFolder? FolderOf(DeployAskItem item) => item.CanBuild ? DeployElementCore.FolderFor(item.Own, _listFolder, item.Name) : null;

    private string? ProblemOf(DeployAskItem item, DeployAct act)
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

        if (act != DeployAct.Deploy && item.CannotBuild is { } why)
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

    /// <summary>
    /// Ticks what the act is for. What IIS has already is not deployed again without a tick of the user, unless there is nothing else.
    /// </summary>
    private void Suggest()
    {
        foreach (DeployAskItem item in Items)
        {
            item.IsAgain = item.IsLive && (Act == DeployAct.Deploy || (Act == DeployAct.PublishAndDeploy && !item.CanBuild));
        }

        bool isAll = Items.All(i => i.IsAgain);
        foreach (DeployAskItem item in Items)
        {
            item.Suggest(!HasTicks || isAll || (!item.IsAgain && (Act != DeployAct.Deploy || item.HasFiles)));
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
