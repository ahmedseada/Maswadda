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
public sealed class DeployRow : ObservableObject, IDeployMenu, ICardLine
{
    private readonly DeployElementViewModel _card;
    private DeployRun? _run;
    private DeployStatus? _status;
    private InstalledProject? _installed;
    private bool _isConnected;
    private bool _showsReason;
    private bool _isExpanded;
    private bool _isRenaming;
    private IReadOnlyList<string> _environments = [];

    internal DeployRow(DeployElementViewModel card, DeployProject project)
    {
        _card = card;
        Project = project;
        AskCommand = Command(() => HasSource ? card.AskAsync([this]) : card.DeployAsync(this), () => WhyNotDeploy is null, "Publish or Deploy");
        PublishCommand = Command(() => IsFirst ? card.AskAsync([this], DeployAct.Publish) : card.PublishAllAsync([this]), () => WhyNotPublish is null, "Publish");
        RepublishCommand = Command(() => card.PublishAllAsync([this]), () => WhyNotPublish is null, "Publish");
        DeployCommand = Command(() => card.DeployAsync(this), () => WhyNotNewest is null, "Deploy");
        PublishAndDeployCommand = Command(() => IsFirst ? card.AskAsync([this], DeployAct.PublishAndDeploy) : card.DeployAsync(this, publishes: true), () => WhyNotPublish is null, "Publish and Deploy");
        ToggleCommand = Command(() => card.ToggleAsync(this, IsUp), () => WhyNotInIis is null, "Start or Stop");
        RestartCommand = Command(() => card.RestartAsync(this), () => WhyNotInIis is null, "Restart");
        UpdateCommand = Command(() => card.UpdateFromFolderAsync(Project), () => WhyNotNow is null, "New Version from a Folder");
        PlaceCommand = Command(() => _installed is null ? card.ChoosePlaceAsync(this) : card.DeployAsync(this, askPlace: true), () => WhyNotPlace is null, "Place");
        PoolCommand = Command(() => _installed is { } there ? card.ChangePoolAsync(Name, there.Target.Site, there.Target.Path, there.LivePool) : Task.CompletedTask, () => WhyNotInIis is null, "Application Pool");
        AccountCommand = Command(() => card.ChangeAccountAsync(_installed!.LivePool), () => WhyNotInIis is null, "Account");
        SourceCommand = Command(() => card.ChangeSourceAsync(this), () => WhyNotNow is null, "Project Folder");
        VariablesCommand = Command(() => card.ShowVariablesAsync(Project.Id), () => WhyNotVariables is null, "Environment Variables");
        CopyToFolderCommand = Command(() => card.CopyToFolderAsync(this), () => WhyNotCopied is null, "Copy to the Publish Folder");
        IisFolderCommand = Command(() => _installed is { } there ? card.OpenIisFolderAsync(there.Target.Site, there.Target.Path) : Task.CompletedTask, () => WhyNotInIis is null, "Open the Folder in IIS");
        OpenFolderCommand = Command(() => card.OpenFolderAsync(DeployNames.FolderOfSource(Project.Source)), () => HasSource, "Open Folder");
        CopyPathCommand = new RelayCommand(() => card.Copy(Project.Source, "The path"), () => HasSource);
        DuplicateCommand = Command(() => card.DuplicateAsync(this), () => card.CanUse, "Duplicate");
        TakeOverCommand = Command(() => card.TakeOverAsync(this), () => WhyNotChanged is null && Twin is not null, "Use This One");
        RenameCommand = new RelayCommand(() => card.StartRename(this), () => card.CanUse);
        CommitNameCommand = new AsyncRelayCommand<string>(typed => card.RenameAsync(Project, typed ?? string.Empty), onError: ex => card.Report("Rename", ex));
        ToggleSetupCommand = new RelayCommand(() => card.ToggleSetup(this));
        MoveUpCommand = Command(() => card.MoveAsync(this, -1), () => card.CanUse, "Move");
        MoveDownCommand = Command(() => card.MoveAsync(this, 1), () => card.CanUse, "Move");
        RemoveFromIisCommand = Command(() => card.RemoveFromIisAsync(this), () => WhyNotInIis is null, "Remove from IIS");
        RemoveCommand = Command(() => card.RemoveAsync(this), () => WhyNotRemoved is null, "Remove from This Card");
        CancelCommand = new RelayCommand(() => card.Runs?.Cancel(Project.Id), () => card.CanUse);
        OpenCommand = new RelayCommand(() => card.Open(AddressThere), () => AddressThere.Length > 0);
        CopyCommand = new RelayCommand(() => card.Copy(AddressThere, "The address"), () => AddressThere.Length > 0);
        LogCommand = new RelayCommand(() => card.ShowLog(this), () => card.CanUse);
        BackupCommand = new RelayCommand(() => card.ShowBackup(this), () => card.CanUse);
        OpenReasonCommand = new RelayCommand(() => card.Open(DeployTexts.AddressIn(Reason) ?? string.Empty));
        ReasonCommand = new RelayCommand(() => ShowsReason = !ShowsReason);
    }

    public DeployProject Project { get; private set; }

    public string Name => Project.Name;

    public bool HasSource => Project.Source.Length > 0;

    /// <summary>The button of the row: asks whether to publish, deploy or both; what was added published is deployed at once.</summary>
    public ICommand AskCommand { get; }

    /// <summary>Builds a new version at once, with the environment and the folder that the row has. It asks nothing and deploys nothing.</summary>
    public ICommand RepublishCommand { get; }

    public string RepublishText => IsFirst ? "Publish" : "Republish";

    public string RepublishTip => WhyNotPublish ?? RepublishText;

    /// <summary>Puts the newest version on IIS and builds nothing. One that IIS has already is deployed again.</summary>
    public ICommand DeployCommand { get; }

    public ICommand PublishAndDeployCommand { get; }

    /// <summary>Puts it into another application pool, without copying files.</summary>
    public ICommand PoolCommand { get; }

    /// <summary>Whom its pool runs as.</summary>
    public ICommand AccountCommand { get; }

    public ICommand SourceCommand { get; }

    /// <summary>What it reads from the environment.</summary>
    public ICommand VariablesCommand { get; }

    public ICommand CopyToFolderCommand { get; }

    /// <summary>The project's folder.</summary>
    public ICommand OpenFolderCommand { get; }

    /// <summary>The folder that IIS runs it from.</summary>
    public ICommand IisFolderCommand { get; }

    public ICommand CopyPathCommand { get; }

    public ICommand DuplicateCommand { get; }

    /// <summary>Makes the row the project that another card put into IIS.</summary>
    public ICommand TakeOverCommand { get; }

    /// <summary>What another Deploy card put into IIS where this project would go, or with its name.</summary>
    internal InstalledProject? Twin { get; private set; }

    /// <summary>"IIS has “Shop” from another card at /shop"; null when it has none.</summary>
    public string? TwinText => Twin is not { } twin || IsBusy ? null : $"IIS has “{twin.Name}” from another card {(twin.Target.Path == "/" ? "as website " + twin.Target.Site : "at " + twin.Target.Path)}";

    /// <summary>Its address, or that of <see cref="Twin"/>.</summary>
    private string AddressThere => Address.Length > 0 ? Address : Twin is { } twin ? _card.AddressOf(twin.Target) : string.Empty;

    /// <summary>Opens the setup with the name marked.</summary>
    public ICommand RenameCommand { get; }

    /// <summary>Gets the typed name.</summary>
    public ICommand CommitNameCommand { get; }

    public ICommand ToggleSetupCommand { get; }

    public ICommand MoveUpCommand { get; }

    public ICommand MoveDownCommand { get; }

    /// <summary>Starts it when it is stopped, and stops it when it runs.</summary>
    public ICommand ToggleCommand { get; }

    public ICommand RestartCommand { get; }

    public ICommand PublishCommand { get; }

    public ICommand UpdateCommand { get; }

    public ICommand PlaceCommand { get; }

    public ICommand RemoveFromIisCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand OpenCommand { get; }

    public ICommand CopyCommand { get; }

    public ICommand LogCommand { get; }

    public ICommand BackupCommand { get; }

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

    public string StateText => IsBusy && _run!.IsWaiting ? "Waiting"
        : IsBusy && _run!.IsClearing ? "Clearing"
        : HasFailed ? _run!.IsClearing ? "Clearing failed" : _run.State == DeployState.Publishing ? "Publish failed" : "Deploy failed"
        : State is DeployState.NotDeployed && Project.Versions.Count == 0 ? "Not published"
        : State is { } state ? DeployStates.WordFor(state)
        : Project.Versions.Count == 0 ? "Not published"
        : "Not checked";

    /// <summary>The whole of it: what it does now, or what could not be known.</summary>
    public string StateHint => IsBusy && _run!.IsWaiting ? "Waits until the publishes before it are done"
        : IsBusy && _run!.Text.Length > 0 ? _run.Text
        : HasFailed ? Reason!
        : State is null && !_isConnected && Project.Versions.Count > 0 ? "Connect to IIS to see its state"
        : Reason ?? TwinText ?? StateText;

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
    public string Detail => IsBusy ? _run!.Text : HasNew ? "New version, not deployed" : DeployTexts.ShortAddress(Address);

    /// <summary>The whole address when the row shows a short one.</summary>
    public string DetailTip => IsBusy || HasNew || Address.Length == 0 ? Detail : Address;

    /// <summary>IIS runs an older version than the card has.</summary>
    public bool HasNew => _installed is not null && Newest is { } newest && newest.Id != Live && _installed.Versions.All(v => _installed.IsTheirs(v.Id) || v.PublishedAt < newest.PublishedAt);

    public DeployVersion? Newest => Project.Versions.FirstOrDefault(v => _card.Runs?.IsGone(_card.Id, Project.Id, v.Id) != true);

    /// <summary>The version that IIS runs.</summary>
    public string? Live => _status?.LiveVersion ?? _installed?.LiveVersion;

    /// <summary>What IIS runs goes on while a new version is made, so "Stop" stays "Stop".</summary>
    public bool IsUp => _status?.State is DeployState.Running or DeployState.Deployed or DeployState.FailedToStart;

    internal bool IsRunning => _status?.State is DeployState.Running or DeployState.Deployed;

    public string ToggleText => IsUp ? "Stop" : "Start";

    /// <summary>What a click on the row's button does, or why it does nothing.</summary>
    public string AskText => WhyNotDeploy ?? (IsNewestLive ? $"{AskName}… {IsThere}." : HasSource ? "Publish or deploy…" : $"Deploy the version of {DateOf(Newest!)}");

    public string AskName => !IsNewestLive ? "Publish or deploy" : HasSource ? "Publish or redeploy" : DeployAsk.Again;

    private const string IsThere = "IIS has this version already";

    internal const string AgainHint = IsThere + ". Asks where, and then puts its files into a clean folder.";

    /// <summary>In the menu.</summary>
    private string DeployText => IsNewestLive ? DeployAsk.Again + "…" : "Deploy";

    private string DeployTip => WhyNotNewest ?? (IsNewestLive ? AgainHint : $"The version of {DateOf(Newest!)}");

    public string ToggleTip => WhyNotInIis ?? ToggleText;

    public string RestartTip => WhyNotInIis ?? "Restart";

    public string OpenTip => AddressThere.Length > 0 ? $"Open {AddressThere}" : WhyNotInIis ?? "Its address is not known yet";

    public string IisFolderTip => WhyNotInIis ?? "Open its folder in IIS. Your Windows user gets the right to read it.";

    /// <summary>A disabled action says one of these.</summary>
    private string? WhyNotNow => !_card.CanUse ? "The card can't be changed now"
        : IsBusy ? _run!.IsClearing ? "Its published files are being cleared" : _run.State == DeployState.Publishing ? "It is being published" : "It is being deployed"
        : null;

    public string? WhyNotRemoved => WhyNotNow;

    internal string? WhyNotCleared => WhyNotChanged;

    /// <summary>Why the files of a version stay; null when they can go.</summary>
    internal string? WhyNotDeleted(DeployVersion version) => version.Id == Live ? "The live version stays"
        : !_card.IsConnected && Project.Target is not null ? "Connect first, so that the live version is known"
        : null;

    /// <summary>The names stand in the published files; those of pages are fixed at the build, so they are needed before it.</summary>
    private string? WhyNotVariables => _card.WhyNotVariables ?? (Project.Kind == DeployKind.AspNetCore && Newest is null ? "It has no version yet. Publish it first: its published files are scanned." : null);

    public string VariablesTip => WhyNotVariables ?? "What it reads from the environment, and the values it gets";

    public string RemoveTip => WhyNotRemoved ?? "Remove from this card";

    public void SayWhyNotRemoved() => _card.Say($"{Name}: {WhyNotRemoved}");

    private string? WhyNotChanged => WhyNotNow ?? (IsChanging ? "IIS is still changing it" : null);

    /// <summary>Nothing can be published or deployed of it; null when something can.</summary>
    internal string? WhyNotDeploy => WhyNotChanged ?? (Newest is null && !HasSource ? "It has no published files on this PC. Add a new version from a folder." : null);

    internal string? WhyNotPublish => WhyNotNow ?? (HasSource ? null : "It was added published, so there is nothing to build");

    internal string? WhyNotNewest => WhyNotDeploy ?? (Newest is null ? "It has no version yet. Publish it first." : null);

    internal string? WhyNotInIis => WhyNotChanged ?? (_installed is not null && _isConnected ? null : !_isConnected ? "Connect to IIS first" : "Not deployed from this card");

    /// <summary>Another place needs the files that go there; a first one is only remembered.</summary>
    private string? WhyNotPlace => WhyNotChanged ?? (_installed is not null && Newest is null ? "The card has no published files of it on this PC that could go there. Publish it first. Its pool can be changed." : null);

    private string? WhyNotCopied => WhyNotNow ?? (FolderPath.Length == 0 ? "It has no publish folder" : Newest is null ? "It has no version yet. Publish it first." : null);

    /// <summary>The user is still to be asked with which environment and where to.</summary>
    private bool IsFirst => Project.Versions.Count == 0;

    /// <summary>IIS runs another version than the newest one of the card, or none.</summary>
    internal bool IsNewestNotLive => Newest is not null && Newest.Id != Live;

    /// <summary>IIS has the newest version of the card, so a deploy is one more of the same.</summary>
    internal bool IsNewestLive => Newest is { } newest && newest.Id == Live;

    // ---------------------------------------------------------------- the setup in the row

    public bool IsExpanded
    {
        get => _isExpanded;
        internal set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                IsRenaming = false;
                if (value && HasSource && _card.Runs?.Publisher is { } publisher)
                {
                    _ = LookAsync(publisher, Project.Source);
                }
            }
        }
    }

    /// <summary>The box of the name is to have the keyboard.</summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        set => SetProperty(ref _isRenaming, value);
    }

    public bool CanChange => _card.CanUse;

    public string EnvironmentText => Project.Environment.Length > 0 ? Project.Environment : "The usual one";

    public string EnvironmentTip => _environments.Count > 1 ? "The next publish uses it" : "The project has only this one";

    public bool HasEnvironments => _card.CanUse && _environments.Count > 1;

    public IReadOnlyList<ActionDescriptor> EnvironmentChoices =>
        [.. _environments.Select((e, i) => new ActionDescriptor($"deploy.environment.{e}", e, Command(() => _card.SetEnvironmentAsync(this, e), () => _card.CanUse, "Environment")) { Order = i, IsChecked = e == Project.Environment })];

    /// <summary>Where its copy goes; empty for nowhere.</summary>
    public string FolderPath => _card.FolderOf(Project)?.Path ?? string.Empty;

    public string FolderText => FolderPath.Length > 0 ? FolderPath : "Only in this card";

    public IReadOnlyList<ActionDescriptor> FolderChoices
    {
        get
        {
            string ofList = _card.CurrentList.PublishFolder;
            var menu = new ActionList();
            menu.Add(new ActionDescriptor("deploy.own.card", "Only in this card", Set(ofList.Length == 0 ? null : string.Empty)) { Group = ActionGroups.Open, IsChecked = FolderPath.Length == 0 });
            if (ofList.Length > 0)
            {
                menu.Add(new ActionDescriptor("deploy.own.list", $"The publish folder: {ofList}", Set(null)) { Group = ActionGroups.Open, Order = 1, IsChecked = Project.Folder is null, ToolTip = "In a folder with the project's name" });
            }

            menu.Add(new ActionDescriptor("deploy.own.choose", "A folder of its own…", Command(() => _card.ChooseFolderAsync(this), () => _card.CanUse, "Publish Folder"))
            {
                Group = ActionGroups.Open, Order = 2, IconKey = "IconFolder", IsChecked = Project.Folder is { Length: > 0 }, ToolTip = "The files go straight into it"
            });
            menu.Add("deploy.own.copy", "Copy the Newest Version There Now", CopyToFolderCommand, ActionGroups.Edit, 0, toolTip: WhyNotCopied ?? "Builds nothing");
            menu.Add(new ActionDescriptor("deploy.own.open", "Open Folder", Command(() => _card.OpenFolderAsync(FolderPath), () => FolderPath.Length > 0, "Open Folder")) { Group = ActionGroups.Edit, Order = 1, ToolTip = FolderPath.Length > 0 ? FolderPath : "It has no publish folder" });
            return menu.Build();

            AsyncRelayCommand Set(string? folder) => Command(() => _card.SetFolderAsync(this, folder), () => _card.CanUse, "Publish Folder");
        }
    }

    public string PlaceTip => WhyNotPlace ?? (_installed is null ? "Chooses where it goes in IIS. Nothing is deployed yet." : "Moves it in IIS");

    public string PlaceButtonText => _installed is null ? "Choose…" : "Move…";

    /// <summary>The application pool that it runs in, or will.</summary>
    public string PoolName => _installed?.LivePool ?? Project.Target?.Pool ?? NotChosen;

    public string PoolTip => WhyNotInIis ?? "Another application pool, without copying files";

    public string SourceText => HasSource ? Project.Source : "Added published, nothing to build";

    public string SourceButtonText => HasSource ? "Change…" : "Choose…";

    /// <summary>The whole name, when the row is too narrow for it, and where it comes from.</summary>
    public string NameTip => HasSource ? $"{Name}\n{Project.Source}" : Name;

    public string AccountTip => WhyNotInIis ?? $"Whom the application pool {_installed!.LivePool} runs as";

    private async Task LookAsync(IDeployPublisher publisher, string source)
    {
        try
        {
            _environments = (await Task.Run(() => publisher.LookAsync(source))).Environments;
        }
        catch (DeployException)
        {
            _environments = []; // the publish says what is wrong with the project
        }

        OnPropertyChanged(nameof(EnvironmentChoices));
        OnPropertyChanged(nameof(HasEnvironments));
        OnPropertyChanged(nameof(EnvironmentTip));
    }

    /// <summary>IIS is being changed where the project is, and its new state is not known yet.</summary>
    internal bool IsChanging => _card.Runs?.IsChanging(r => r.Projects.Contains(Project.Id) || (_installed is not null && r.Has(_installed))) == true;

    /// <summary>The versions that the card or IIS has, newest first.</summary>
    internal IReadOnlyList<DeployVersion> Versions =>
        [.. Project.Versions.Where(v => _card.Runs?.IsGone(_card.Id, Project.Id, v.Id) != true).Concat(_installed?.Versions ?? []).DistinctBy(v => v.Id).OrderByDescending(v => v.PublishedAt).ThenByDescending(v => v.Id, StringComparer.Ordinal)];

    /// <summary>The date of a version: to the minute, and as exactly as it takes to tell it from the project's other versions.</summary>
    internal string DateOf(DeployVersion version)
    {
        DeployVersion[] others = [.. Versions.Where(v => v.PublishedAt != version.PublishedAt)];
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

        if (HasSource)
        {
            menu.Add("deploy.publish", IsFirst ? "Publish…" : "Publish", PublishCommand, ActionGroups.Open, 1, toolTip: WhyNotPublish ?? DeployAsk.TipOf(DeployAct.Publish), iconKey: "IconEnvironmentPublish");
            menu.Add("deploy.deploy", DeployText, DeployCommand, ActionGroups.Open, 2, toolTip: DeployTip, iconKey: "IconDeployUp");
            menu.Add("deploy.both", IsFirst ? "Publish and Deploy…" : "Publish and Deploy", PublishAndDeployCommand, ActionGroups.Open, 3, toolTip: WhyNotPublish ?? DeployAsk.TipOf(DeployAct.PublishAndDeploy));
        }
        else
        {
            menu.Add("deploy.deploy", DeployText, DeployCommand, ActionGroups.Open, 1, toolTip: DeployTip, iconKey: "IconDeployUp");
            menu.Add("deploy.update", "New Version from a Folder…", UpdateCommand, ActionGroups.Open, 2, toolTip: WhyNotNow ?? "A folder that is published already");
        }

        if (TwinText is { } there)
        {
            menu.Add("deploy.takeOver", "Use This One…", TakeOverCommand, ActionGroups.Open, 4, toolTip: $"{there}. This card manages it then.");
        }

        bool stops = IsUp; // what the open menu says, also when the state changes under it
        menu.Add("deploy.toggle", ToggleText, Command(() => _card.ToggleAsync(this, stops), () => WhyNotInIis is null, "Start or Stop"), ActionGroups.Element, 0, toolTip: WhyNotInIis);
        menu.Add("deploy.restart", "Restart", RestartCommand, ActionGroups.Element, 1, toolTip: WhyNotInIis ?? "Recycles its application pool");
        menu.Add("deploy.open", "Open in the Browser", OpenCommand, ActionGroups.Element, 2, toolTip: AddressThere.Length > 0 ? AddressThere : OpenTip);
        menu.Add("deploy.iisFolder", "Open Folder in IIS", IisFolderCommand, ActionGroups.Element, 2, toolTip: IisFolderTip);
        menu.Add("deploy.log", "Log", LogCommand, ActionGroups.Element, 3);
        menu.Add("deploy.backup", "Backup", BackupCommand, ActionGroups.Element, 4, toolTip: "The last working version, to restore or delete");
        menu.Add("deploy.setup", IsExpanded ? "Close Setup" : "Set Up", ToggleSetupCommand, ActionGroups.Edit, 0, iconKey: "IconSettings", toolTip: "Name, environment, publish folder, place and account");
        menu.Add("deploy.variables", "Environment Variables…", VariablesCommand, ActionGroups.Edit, 0, toolTip: VariablesTip);
        menu.Add(new ActionDescriptor("deploy.rename", "Rename", RenameCommand) { Group = ActionGroups.Edit, Order = 1, IconKey = "IconEdit", ToolTip = "Its publish folder too. IIS keeps its names." });
        menu.Add("deploy.place", _installed is null ? "Choose Place…" : "Move…", PlaceCommand, ActionGroups.Edit, 2, toolTip: WhyNotPlace ?? PlaceText);
        menu.Add("deploy.pool", "Application Pool…", PoolCommand, ActionGroups.Edit, 2, toolTip: WhyNotInIis ?? PoolName);
        if (HasSource)
        {
            menu.Add(new ActionDescriptor("deploy.folder", "Publish Folder") { Group = ActionGroups.Edit, Order = 3, ToolTip = FolderText, LazyChildren = () => FolderChoices });
            menu.Add("deploy.openFolder", "Open Folder", OpenFolderCommand, ActionGroups.Edit, 4, toolTip: Project.Source, iconKey: "IconFolder");
            menu.Add("deploy.copyPath", "Copy Path", CopyPathCommand, ActionGroups.Edit, 5);
        }

        menu.Add("deploy.copy", "Copy Address", CopyCommand, ActionGroups.Edit, 6, toolTip: AddressThere.Length > 0 ? AddressThere : OpenTip);
        if (HasSource)
        {
            menu.Add("deploy.duplicate", "Duplicate", DuplicateCommand, ActionGroups.Edit, 7, toolTip: "The same project once more, for another place");
            if (_card.OtherLists is { Count: > 0 } lists)
            {
                menu.Add(new ActionDescriptor("deploy.copyTo", "Copy to List")
                {
                    Group = ActionGroups.Edit, Order = 8, ToolTip = "Without its published files and its place",
                    Children = [.. lists.Select((l, i) => new ActionDescriptor($"deploy.copyTo.{l.Id}", l.Name, Command(() => _card.DuplicateAsync(this, l.Id), () => _card.CanUse, "Copy to List")) { Order = i })]
                });
            }
        }

        menu.Add(new ActionDescriptor("deploy.clear", "Clear Published") { Group = ActionGroups.Danger, Order = -1, IsDestructive = true, IsEnabled = _card.WhyNotClear([this]) is null, ToolTip = _card.WhyNotClear([this]) ?? "Its published files, from one of three places", LazyChildren = () => _card.ChoicesToClear([this]) });
        if (_installed is not null)
        {
            menu.Add(new ActionDescriptor("deploy.undeploy", "Remove from IIS…", RemoveFromIisCommand) { Group = ActionGroups.Danger, Order = 0, IsDestructive = true, ToolTip = WhyNotInIis ?? "The card keeps the project" });
        }

        menu.Add(new ActionDescriptor("deploy.remove", "Remove from This Card…", RemoveCommand) { Group = ActionGroups.Danger, Order = 1, IsDestructive = true, IconKey = "IconTrash", ToolTip = WhyNotRemoved ?? "IIS is not touched" });
        return menu.Build();
    }

    internal void UpdateVariables()
    {
        OnPropertyChanged(nameof(VariablesTip));
        NotifyCommands(VariablesCommand);
    }

    internal void Update(DeployProject project, DeployRuns? runs)
    {
        (Project, _run, _status, _installed, _isConnected) = (project, runs?.Find(project.Id), runs?.StatusOf(project.Id), runs?.InstalledOf(project.Id), runs?.IsConnected == true);
        Twin = _installed is null ? _card.TwinOf(project) : null;
        OnPropertyChanged(string.Empty);
        foreach (ICommand command in new[]
        {
            AskCommand, RepublishCommand, DeployCommand, ToggleCommand, RestartCommand, OpenCommand, IisFolderCommand, LogCommand, BackupCommand, ReasonCommand, PlaceCommand, PoolCommand, AccountCommand, SourceCommand, DuplicateCommand, RemoveCommand, TakeOverCommand, VariablesCommand
        })
        {
            (command as RelayCommand)?.NotifyCanExecuteChanged();
            (command as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        }
    }

    private const string NotChosen = "Not chosen yet";

    /// <summary>The website and the path.</summary>
    public string SiteText => (_installed?.Target ?? Project.Target) is { } target ? $"{target.Site}{(target.Path == "/" ? string.Empty : target.Path)}" : NotChosen;

    public string PlaceText => SiteText == NotChosen ? NotChosen : $"{SiteText}, pool {PoolName}";

    private AsyncRelayCommand Command(Func<Task> run, Func<bool> can, string name) => new(run, can, ex => _card.Report(name, ex));
}
