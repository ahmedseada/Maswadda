using System.Globalization;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>The color of a state's dot. Its word always stands beside it.</summary>
public enum DeployTone
{
    /// <summary>A ring: nothing runs, or it is not known.</summary>
    None,
    Busy,
    Good,
    Bad
}

/// <summary>One project of the card.</summary>
public sealed class DeployRow : ObservableObject, IDeployMenu
{
    private readonly DeployElementViewModel _card;
    private DeployRun? _run;
    private DeployStatus? _status;
    private InstalledProject? _installed;
    private bool _isConnected;
    private bool _showsReason;

    internal DeployRow(DeployElementViewModel card, DeployProject project)
    {
        _card = card;
        Project = project;
        DeployCommand = Command(() => card.DeployAsync(this), () => CanDeploy, "Deploy");
        ToggleCommand = Command(() => card.ToggleAsync(this, IsUp), () => CanToggle, "Start or Stop");
        RestartCommand = Command(() => card.RestartAsync(this), () => CanToggle, "Restart");
        PublishCommand = Command(() => card.PublishAsync(Project), () => CanPublish, "Publish");
        UpdateCommand = Command(() => card.UpdateFromFolderAsync(Project), () => card.CanUse && !IsBusy, "Update from a Folder");
        PlaceCommand = Command(() => card.DeployAsync(this, askPlace: true), () => CanDeploy, "Change Place");
        EnvironmentCommand = Command(() => card.ChooseEnvironmentAsync(Project), () => CanPublish, "Environment");
        RenameCommand = Command(() => card.RenameAsync(Project), () => card.CanUse, "Rename");
        RemoveFromIisCommand = Command(() => card.RemoveFromIisAsync(this), () => CanToggle, "Remove from IIS");
        RemoveCommand = Command(() => card.RemoveAsync(this), () => card.CanUse && !IsBusy, "Remove from Card");
        CancelCommand = new RelayCommand(() => card.Runs?.Cancel(Project.Id), () => card.CanUse);
        OpenCommand = new RelayCommand(() => card.Open(Address), () => Address.Length > 0);
        CopyCommand = new RelayCommand(() => card.Copy(Address, "The address"), () => Address.Length > 0);
        LogCommand = new RelayCommand(() => card.ShowLog(this), () => card.CanUse);
        VersionsCommand = new RelayCommand(() => card.ShowVersions(this), () => card.CanUse);
        OpenReasonCommand = new RelayCommand(() => card.Open(DeployTexts.AddressIn(Reason) ?? string.Empty));
        ReasonCommand = new RelayCommand(() => ShowsReason = !ShowsReason);
    }

    public DeployProject Project { get; private set; }

    public string Name => Project.Name;

    public ICommand DeployCommand { get; }

    /// <summary>Starts it when it is stopped, and stops it when it runs.</summary>
    public ICommand ToggleCommand { get; }

    public ICommand RestartCommand { get; }

    public ICommand PublishCommand { get; }

    public ICommand UpdateCommand { get; }

    public ICommand PlaceCommand { get; }

    public ICommand EnvironmentCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand RemoveFromIisCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand OpenCommand { get; }

    public ICommand CopyCommand { get; }

    public ICommand LogCommand { get; }

    public ICommand VersionsCommand { get; }

    /// <summary>Shows or hides why it failed.</summary>
    public ICommand ReasonCommand { get; }

    /// <summary>Opens the page that the reason names.</summary>
    public ICommand OpenReasonCommand { get; }

    public InstalledProject? Installed => _installed;

    public DeployRun? Run => _run;

    /// <summary>It is being published or deployed.</summary>
    public bool IsBusy => _run is { IsOver: false };

    /// <summary>Null when IIS was not asked.</summary>
    public DeployState? State => IsBusy ? _run!.State : _status?.State;

    /// <summary>The last publish or deploy failed; what was there before goes on.</summary>
    private bool HasFailed => _run is { IsOver: true, Error: not null };

    public string StateText => HasFailed ? _run!.State == DeployState.Publishing ? "Publish failed" : "Deploy failed"
        : State is { } state ? DeployStates.WordFor(state)
        : Project.Versions.Count == 0 ? "Not published"
        : "Not checked";

    /// <summary>The whole of it: what it does now, or what could not be known.</summary>
    public string StateHint => IsBusy && _run!.Text.Length > 0 ? _run.Text
        : HasFailed ? Reason!
        : State is null && !_isConnected && Project.Versions.Count > 0 ? "Connect to IIS to see its state"
        : Reason ?? StateText;

    public DeployTone Tone => IsBusy ? DeployTone.Busy
        : HasFailed || State is DeployState.FailedToStart or DeployState.Missing ? DeployTone.Bad
        : State is DeployState.Running or DeployState.Deployed ? DeployTone.Good
        : DeployTone.None;

    /// <summary>Why it does not run, or why the last try failed.</summary>
    public string? Reason => IsBusy ? null : _run?.Error ?? _status?.Reason;

    public string? ReasonLink => ShowsReason ? DeployTexts.LinkText(DeployTexts.AddressIn(Reason)) : null;

    /// <summary>What the last deploy warned of; it stays until the next one.</summary>
    public string? Warnings => IsBusy ? null : _run?.Warnings;

    /// <summary>Red is for what does not run; "has not answered yet" is no error.</summary>
    public bool IsReasonBad => Tone == DeployTone.Bad;

    public bool ShowsReason
    {
        get => _showsReason && Reason is not null;
        set
        {
            SetProperty(ref _showsReason, value);
            OnPropertyChanged(nameof(ReasonLink));
        }
    }

    public string Address => _status?.Address?.AbsoluteUri.TrimEnd('/') ?? string.Empty;

    /// <summary>The address, or what waits to be done.</summary>
    public string Detail => IsBusy ? _run!.Text : HasNew ? "New version, not deployed" : Address;

    /// <summary>IIS runs an older version than the card has.</summary>
    public bool HasNew => _installed is not null && Newest is { } newest && newest.Id != Live && _installed.Versions.All(v => v.PublishedAt < newest.PublishedAt);

    public DeployVersion? Newest => Project.Versions.FirstOrDefault(v => _card.Runs?.IsGone(_card.Id, Project.Id, v.Id) != true);

    /// <summary>The version that IIS runs.</summary>
    public string? Live => _status?.LiveVersion ?? _installed?.LiveVersion;

    public bool IsUp => State is DeployState.Running or DeployState.Deployed or DeployState.FailedToStart;

    public string ToggleText => IsUp ? "Stop" : "Start";

    public string DeployText => Newest is not { } newest ? "Publish it, then deploy"
        : newest.Id == Live && Project.Source.Length > 0 ? "Publish again, then deploy"
        : $"Deploy the version of {DateOf(newest)}";

    private bool CanDeploy => _card.CanUse && !IsBusy && !IsChanging && (Newest is not null || Project.Source.Length > 0);

    private bool CanToggle => _card.CanUse && !IsBusy && !IsChanging && _isConnected && _installed is not null;

    private bool CanPublish => _card.CanUse && !IsBusy && Project.Source.Length > 0;

    /// <summary>IIS is being changed where the project is, and its new state is not known yet.</summary>
    internal bool IsChanging => _card.Runs?.IsChanging(r => r.Projects.Contains(Project.Id) || (_installed is not null && r.Has(_installed))) == true;

    /// <summary>The versions that the card or IIS has, newest first.</summary>
    internal IReadOnlyList<DeployVersion> Versions =>
        [.. Project.Versions.Where(v => _card.Runs?.IsGone(_card.Id, Project.Id, v.Id) != true).Concat(_installed?.Versions ?? []).DistinctBy(v => v.Id).OrderByDescending(v => v.PublishedAt).ThenByDescending(v => v.Id, StringComparer.Ordinal)];

    /// <summary>The date of a version: to the minute, and as exactly as it takes to tell it from the project's other versions.</summary>
    internal string DateOf(DeployVersion version)
    {
        DeployVersion[] others = [.. Versions.Where(v => v.Id != version.Id)];
        string date = string.Empty;
        foreach (string format in new[] { "d MMM yyyy, HH:mm", "d MMM yyyy, HH:mm:ss", "d MMM yyyy, HH:mm:ss.fff" })
        {
            date = Text(version, format);
            if (others.All(o => Text(o, format) != date))
            {
                break;
            }
        }

        return date;

        static string Text(DeployVersion version, string format) => version.PublishedAt.ToLocalTime().ToString(format, CultureInfo.CurrentCulture);
    }

    public IReadOnlyList<ActionDescriptor> BuildMenu()
    {
        var menu = new ActionList();
        if (!_card.CanUse)
        {
            return [];
        }

        if (IsBusy)
        {
            menu.Add("deploy.cancel", "Cancel", CancelCommand, ActionGroups.Open, 0);
        }

        menu.Add("deploy.deploy", "Deploy", DeployCommand, ActionGroups.Open, 1, toolTip: DeployText, iconKey: "IconDeployUp");
        if (Project.Source.Length > 0)
        {
            menu.Add("deploy.publish", "Publish Only", PublishCommand, ActionGroups.Open, 2, toolTip: Project.Source);
            menu.Add("deploy.environment", "Environment…", EnvironmentCommand, ActionGroups.Open, 3, toolTip: Project.Environment);
        }
        else
        {
            menu.Add("deploy.update", "Add a New Version from a Folder…", UpdateCommand, ActionGroups.Open, 2);
        }

        if (_installed is not null)
        {
            bool stops = IsUp; // what the open menu says, also when the state changes under it
            menu.Add("deploy.toggle", ToggleText, Command(() => _card.ToggleAsync(this, stops), () => CanToggle, "Start or Stop"), ActionGroups.Element, 0);
            menu.Add("deploy.restart", "Restart", RestartCommand, ActionGroups.Element, 1, toolTip: "Recycles its application pool");
            menu.Add("deploy.open", "Open in the Browser", OpenCommand, ActionGroups.Element, 2, toolTip: Address);
            menu.Add("deploy.copy", "Copy Address", CopyCommand, ActionGroups.Element, 3);
        }

        menu.Add("deploy.log", "Log", LogCommand, ActionGroups.Element, 4);
        menu.Add("deploy.versions", "Versions", VersionsCommand, ActionGroups.Element, 5);
        menu.Add("deploy.place", "Change Place…", PlaceCommand, ActionGroups.Element, 6, toolTip: PlaceText);
        menu.Add("deploy.rename", "Rename…", RenameCommand, ActionGroups.Edit, 0);
        if (_installed is not null)
        {
            menu.Add(new ActionDescriptor("deploy.undeploy", "Remove from IIS…", RemoveFromIisCommand) { Group = ActionGroups.Danger, Order = 0, IsDestructive = true });
        }

        menu.Add(new ActionDescriptor("deploy.remove", "Remove from Card…", RemoveCommand) { Group = ActionGroups.Danger, Order = 1, IsDestructive = true, IconKey = "IconTrash", ToolTip = "IIS is not touched" });
        return menu.Build();
    }

    internal void Update(DeployProject project, DeployRuns? runs)
    {
        (Project, _run, _status, _installed, _isConnected) = (project, runs?.Find(project.Id), runs?.StatusOf(project.Id), runs?.InstalledOf(project.Id), runs?.IsConnected == true);
        OnPropertyChanged(string.Empty);
        foreach (ICommand command in new[] { DeployCommand, ToggleCommand, OpenCommand, LogCommand, VersionsCommand, ReasonCommand })
        {
            (command as RelayCommand)?.NotifyCanExecuteChanged();
            (command as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        }
    }

    private string PlaceText => (_installed?.Target ?? Project.Target) is { } target ? $"{target.Site}{(target.Path == "/" ? string.Empty : target.Path)}, pool {target.Pool}" : "Not chosen yet";

    private AsyncRelayCommand Command(Func<Task> run, Func<bool> can, string name) => new(run, can, ex => _card.Report(name, ex));
}
