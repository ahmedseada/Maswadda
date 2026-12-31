using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Launcher;

namespace Maswadda.App.Elements;

/// <summary>One environment variable in a row's setup. The value of a stored secret is never here: only that there is one.</summary>
public sealed class EnvironmentVariableRow : ObservableObject
{
    private readonly EnvironmentServiceRow _service;
    private string _name;
    private string _value;
    private bool _isSecret;

    public EnvironmentVariableRow(EnvironmentServiceRow service, LauncherVariable? variable = null)
    {
        _service = service;
        _name = variable?.Name ?? string.Empty;
        _isSecret = variable?.IsSecret ?? false;
        _value = _isSecret ? string.Empty : variable?.Stored ?? string.Empty;
        IsStored = variable is not null;
        SetSecretCommand = new RelayCommand<PasswordBox>(SetSecret);
        RemoveCommand = new RelayCommand(() => _service.RemoveVariable(this));
    }

    /// <summary>Takes the value from the PasswordBox and empties it.</summary>
    public ICommand SetSecretCommand { get; }

    public ICommand RemoveCommand { get; }

    /// <summary>True when the database has it; a new secret has no value yet.</summary>
    public bool IsStored { get; private set; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, (value ?? string.Empty).Trim()))
            {
                Save();
            }
        }
    }

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? string.Empty))
            {
                Save();
            }
        }
    }

    public bool IsSecret
    {
        get => _isSecret;
        set
        {
            if (!SetProperty(ref _isSecret, value))
            {
                return;
            }

            // On: the text is encrypted from here on. Off: a secret never turns back into text, so it starts empty.
            string? typed = value ? _value : string.Empty;
            _value = string.Empty;
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(SecretText));
            Save(typed);
        }
    }

    public string SecretText => IsStored ? "Stored. Type here to replace it." : "Type the secret.";

    private void SetSecret(PasswordBox? box)
    {
        if (box is { Password.Length: > 0 })
        {
            string typed = box.Password;
            box.Clear();
            Save(typed);
        }
    }

    private void Save(string? typed = null)
    {
        if (Name.Length == 0)
        {
            return;
        }

        // A new secret without a value yet is stored as empty.
        typed ??= IsSecret && !IsStored ? string.Empty : null;
        IsStored = true;
        OnPropertyChanged(nameof(SecretText));
        _service.SaveVariables(this, typed ?? (IsSecret ? null : Value));
    }

    internal LauncherVariableEdit KeptEdit() => new(Name, IsSecret ? null : Value, IsSecret);
}

public enum EnvironmentServiceKind
{
    Project,
    Program,
    Script,
    Web
}

/// <summary>A service on an Environment card: what the row shows, its setup in place, and its menu.</summary>
public sealed class EnvironmentServiceRow : ObservableObject, ICardLine
{
    private readonly EnvironmentElementViewModel _owner;
    private LauncherAppStatus _status = LauncherAppStatus.Stopped;
    private EnvironmentServiceLook? _look;
    private string? _lookedAt;
    private string _notice = string.Empty;
    private bool _isExpanded;
    private bool _isMoreOpen;
    private bool _isNew;
    private bool _isBusy;
    private bool _isPublishable;
    private Guid? _seenPublish;

    public EnvironmentServiceRow(EnvironmentElementViewModel owner, LauncherApp app)
    {
        _owner = owner;
        App = app;
        ToggleSetupCommand = new RelayCommand(() => _owner.ToggleSetup(this), onError: _owner.OnError);
        StartCommandAction = new AsyncRelayCommand(() => _owner.StartAsync(this), onError: _owner.OnError);
        StopCommand = new AsyncRelayCommand(() => _owner.StopAsync(this), onError: _owner.OnError);
        RestartCommand = new AsyncRelayCommand(() => _owner.RestartAsync(this), onError: _owner.OnError);
        OutputCommand = new RelayCommand(() => _owner.ShowOutput(this), onError: _owner.OnError);
        PublishCommand = new AsyncRelayCommand(() => _owner.PublishAsync(this), onError: _owner.OnError);
        CancelPublishCommand = new RelayCommand(() => Publish?.Cancel(), onError: _owner.OnError);
        OpenInIdeCommand = new AsyncRelayCommand(() => _owner.OpenInIdeAsync(this), onError: _owner.OnError);
        TerminalCommand = new AsyncRelayCommand(() => _owner.OpenTerminalAsync(this), onError: _owner.OnError);
        OpenFolderCommand = new AsyncRelayCommand(() => _owner.OpenFolderAsync(this), onError: _owner.OnError);
        RemoveCommand = new AsyncRelayCommand(() => _owner.RemoveAsync(this), onError: _owner.OnError);
        DeleteCommand = new AsyncRelayCommand(() => _owner.DeleteAsync(this), onError: _owner.OnError);
        MoveUpCommand = new AsyncRelayCommand(() => _owner.MoveAsync(this, -1), onError: _owner.OnError);
        MoveDownCommand = new AsyncRelayCommand(() => _owner.MoveAsync(this, 1), onError: _owner.OnError);
        MoreCommand = new RelayCommand(() => IsMoreOpen = !IsMoreOpen);
        AddVariableCommand = new RelayCommand(() => Variables.Add(new EnvironmentVariableRow(this)));
        UseForTypeCommand = new RelayCommand(() => _owner.Save(this, UseForTypeAsync));
    }

    public ICommand ToggleSetupCommand { get; }

    /// <summary>Named apart from <see cref="StartCommand"/>, which is the text.</summary>
    public ICommand StartCommandAction { get; }

    public ICommand StopCommand { get; }

    public ICommand RestartCommand { get; }

    public ICommand OutputCommand { get; }

    /// <summary>Publishes the project into a Deploy card; asks first when an npm project has several environments.</summary>
    public ICommand PublishCommand { get; }

    public ICommand CancelPublishCommand { get; }

    public ICommand OpenInIdeCommand { get; }

    public ICommand TerminalCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ICommand RemoveCommand { get; }

    public string? WhyNotRemoved => _owner.IsHeld ? "The card can't be changed now" : _owner.IsChoosing ? "Untick it instead" : IsPublishing ? "It is being published" : null;

    public bool CanRemove => WhyNotRemoved is null;

    /// <summary>False when the card shows all services: there it can only be deleted.</summary>
    public bool IsInList => _owner.PlaceOf(App.Id) is not null;

    public string RemoveTip => WhyNotRemoved ?? (!IsInList ? "Delete this service from every card…" : _owner.IsOwnList ? "Remove from this card" : $"Remove from {_owner.EnvironmentName}, on every card that shows it");

    public void SayWhyNotRemoved() => Notice = WhyNotRemoved ?? string.Empty;

    public ICommand DeleteCommand { get; }

    public ICommand MoveUpCommand { get; }

    public ICommand MoveDownCommand { get; }

    public ICommand MoreCommand { get; }

    public ICommand AddVariableCommand { get; }

    public ICommand UseForTypeCommand { get; }

    /// <summary>Enter in a field: takes the text as leaving the field does (parameter: the box).</summary>
    public ICommand CommitBoxCommand { get; } = new RelayCommand<TextBox>(box => box?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource());

    public LauncherApp App { get; private set; }

    public Guid? RunId => _status.Run is { Outcome: not LauncherOutcome.NotStarted } run ? run.Id : null;

    public LauncherState State => _status.State;

    public bool IsAlive => _status.IsAlive;

    public bool IsUp => State is LauncherState.Ready or LauncherState.Running;

    /// <summary>False for a document or a web address: Windows opens it, and there is nothing to stop or read.</summary>
    public bool IsWatched => _look?.IsWatched ?? !LauncherCommand.IsWebAddress(App.Path);

    internal bool HasWindows => _look?.HasWindows == true && App.StartCommand.Length == 0;

    public bool CanStart => !IsAlive && !IsBusy;

    public bool CanShowOutput => OutputId is not null;

    /// <summary>What its output view shows: the last start or the last publish, whichever is newer.</summary>
    internal Guid? OutputId => Publish is { } publish && (RunId is null || publish.StartedAt >= _status.Run!.StartedAt) ? publish.Id : RunId;

    private PublishRun? Publish => _owner.PublishOf(App.Id);

    /// <summary>It is a project that can be published, and there are Deploy cards.</summary>
    public bool CanPublish => _isPublishable;

    public bool IsPublishing => Publish is { State: PublishState.Publishing };

    /// <summary>The last publish until the next action on the row.</summary>
    private string PublishText => Publish is not { } publish || publish.Id == _seenPublish ? string.Empty : publish.State switch
    {
        PublishState.Publishing when publish.WaitsFor is { } what => what + "…",
        PublishState.Publishing => $"Publishing{Of(publish)}…",
        PublishState.Done => $"Published{Of(publish)}.",
        PublishState.Failed => $"Not published. {publish.Reason}",
        _ => "Publishing was cancelled."
    };

    private static string Of(PublishRun publish) => publish.Environment.Length > 0 ? $" ({publish.Environment})" : string.Empty;

    /// <summary>A start or stop is under way.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        internal set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanStart));
            }
        }
    }

    public string StateText => !IsWatched ? string.Empty : State switch
    {
        LauncherState.Starting => "starting",
        LauncherState.Ready => "ready",
        LauncherState.Running => "running",
        LauncherState.Crashed => $"crashed (exit {_status.Run?.ExitCode})",
        _ => "stopped"
    };

    /// <summary>A {{name}} has its value only at the start, so it is not shown as a port.</summary>
    public string PortText => App.Port.Length is 0 or > 5 ? string.Empty : $":{App.Port}";

    public string TimeText => IsAlive && _status.Run is { } run ? Length(_owner.Now - run.StartedAt) : string.Empty;

    public ImageSource? Icon => _look?.Icon;

    public bool HasIcon => Icon is not null;

    /// <summary>Chooses the general icon of a service without one of its own.</summary>
    public EnvironmentServiceKind Kind => LauncherCommand.IsWebAddress(App.Path) ? EnvironmentServiceKind.Web
        : App.TypeId == LauncherGuess.Script ? EnvironmentServiceKind.Script
        : App.TypeId == LauncherGuess.Program || (_look is not null && !_owner.IsFolder(App.Path) && Type is not { IsProject: true }) ? EnvironmentServiceKind.Program
        : EnvironmentServiceKind.Project;

    /// <summary>What went wrong in the last action on this row.</summary>
    public string Notice
    {
        get => _notice;
        internal set
        {
            if (SetProperty(ref _notice, value))
            {
                NotifyHint();
            }
        }
    }

    /// <summary>One soft line under the name: a problem, or something to finish in the setup.</summary>
    public string Hint => Notice.Length > 0 ? Notice
        : PublishText.Length > 0 ? PublishText
        : _status.NeedsRestart ? "Restart to apply your changes."
        : _status is { IsAlive: true, PortWasTaken: true } ? $"Another program already used {PortText} at the start."
        : NeedsCommand ? "Add a start command."
        : App.IsUnsure && !IsAlive ? "Check the start command."
        : string.Empty;

    public bool HasHint => Hint.Length > 0;

    /// <summary>The line tells how it goes, and is no problem.</summary>
    public bool IsHintQuiet => Notice.Length == 0 && PublishText.Length > 0 && Publish?.State != PublishState.Failed;

    private bool NeedsCommand => StartCommand.Length == 0 && App.Path.Length > 0 && _look is not null && _owner.IsFolder(App.Path);

    /// <summary>Just added: it stands out until the next click.</summary>
    public bool IsNew
    {
        get => _isNew;
        internal set => SetProperty(ref _isNew, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        internal set
        {
            if (SetProperty(ref _isExpanded, value) && value)
            {
                IsNew = false;
                IsMoreOpen = false;
                LoadVariables();
            }
        }
    }

    public bool IsMoreOpen
    {
        get => _isMoreOpen;
        private set
        {
            if (SetProperty(ref _isMoreOpen, value))
            {
                OnPropertyChanged(nameof(MoreText));
            }
        }
    }

    public string MoreText => IsMoreOpen ? "Less ▴" : "More ▾";

    /// <summary>Its tick while the services of an environment are chosen.</summary>
    public bool IsChosen
    {
        get => _owner.IsInEnvironment(App.Id);
        set => _owner.Choose(this, value);
    }

    public string Name
    {
        get => App.Name;
        set => Edit(a => a with { Name = value });
    }

    /// <summary>Its own command, or the one of its type.</summary>
    public string StartCommand
    {
        get => App.StartCommand.Length > 0 ? App.StartCommand : Type?.StartCommand ?? string.Empty;
        set => Edit(a => a with { StartCommand = string.Equals(value?.Trim(), Type?.StartCommand, StringComparison.Ordinal) ? string.Empty : value ?? string.Empty, IsUnsure = false });
    }

    public string Port
    {
        get => App.Port;
        set => Edit(a => a with { Port = value ?? string.Empty });
    }

    public string Path
    {
        get => App.Path;
        set => Edit(a => a with { Path = value ?? string.Empty });
    }

    public string Arguments
    {
        get => App.Arguments;
        set => Edit(a => a with { Arguments = value ?? string.Empty });
    }

    private LauncherAppType? Type => _owner.Data.Type(App.TypeId);

    public string TypeName => Type?.Name ?? "Other";

    public string IdeName => _owner.Data.IdeOf(App) is { } ide ? (App.IdeId is null ? $"{ide.Name} (default)" : ide.Name) : "None yet";

    public string TypeButtonText => $"{TypeName} ▾";

    public string IdeButtonText => $"{IdeName} ▾";

    public bool CanUseForType => App.StartCommand.Length > 0 && Type is { IsProject: true };

    public string UseForTypeText => $"Use for all {TypeName} services";

    public ObservableCollection<EnvironmentVariableRow> Variables { get; } = [];

    /// <summary>When it last ran, how long, and how it ended.</summary>
    public string LastRunText
    {
        get
        {
            if (_status.Run is not { } run)
            {
                return "It has not run yet.";
            }

            string when = run.StartedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            if (IsAlive)
            {
                return $"Running since {when}.";
            }

            string end = run.Outcome switch
            {
                LauncherOutcome.Stopped => "stopped",
                LauncherOutcome.NotStarted => "it did not start",
                LauncherOutcome.Unknown => "nobody saw how it ended",
                _ => $"exit code {run.ExitCode}"
            };
            string length = run.EndedAt is { } ended && run.Outcome is not LauncherOutcome.NotStarted ? $", {Length(ended - run.StartedAt)}" : string.Empty;
            return $"Last run: {when}{length}, {end}.";
        }
    }

    public IReadOnlyList<ActionDescriptor> TypeChoices =>
    [
        .. _owner.Data.Types.Select(t => new ActionDescriptor($"type.{t.Id}", t.Name, new RelayCommand(() => Edit(a => a with { TypeId = t.Id }))) { IsChecked = t.Id == App.TypeId }),
        new ActionDescriptor("type.none", "Other", new RelayCommand(() => Edit(a => a with { TypeId = null }))) { IsChecked = App.TypeId is null }
    ];

    public IReadOnlyList<ActionDescriptor> IdeChoices
    {
        get
        {
            LauncherIde? now = _owner.Data.IdeOf(App);
            List<ActionDescriptor> choices =
            [
                .. _owner.Data.Ides.Where(i => i.TypeId is null || i.TypeId == App.TypeId).Select(i =>
                    new ActionDescriptor($"ide.{i.Id}", i.Name, new RelayCommand(() => Edit(a => a with { IdeId = i.Id }))) { IsChecked = i.Id == now?.Id, ToolTip = i.Program }),
                new ActionDescriptor("ide.choose", "Choose a program…", new RelayCommand(() => _owner.ChooseIde(this))) { Group = ActionGroups.Edit }
            ];
            if (now is not null && Type is not null)
            {
                choices.Add(new ActionDescriptor("ide.default", $"Use {now.Name} for all {TypeName} services", new RelayCommand(() => _owner.Save(this, () => _owner.Catalog.SetDefaultIdeAsync(now.Id, App.TypeId))))
                {
                    Group = ActionGroups.Edit
                });
            }

            return choices;
        }
    }

    public static string PublishTip => "Builds it for publishing and puts the result into a Deploy card";

    /// <summary>The row's right-click menu.</summary>
    public IReadOnlyList<ActionDescriptor> BuildMenu()
    {
        bool isWeb = LauncherCommand.IsWebAddress(App.Path);
        var menu = new ActionList();
        menu.Add("service.setup", IsExpanded ? "Close Setup" : "Set Up", ToggleSetupCommand, ActionGroups.Open, 0, iconKey: "IconSettings");
        if (IsAlive)
        {
            menu.Add("service.restart", "Restart", RestartCommand, ActionGroups.Open, 1);
        }

        if (IsPublishing)
        {
            menu.Add("service.cancelPublish", "Cancel Publishing", CancelPublishCommand, ActionGroups.Open, 6);
        }
        else if (CanPublish)
        {
            menu.Add("service.publish", "Publish", PublishCommand, ActionGroups.Open, 6, toolTip: PublishTip, iconKey: "IconEnvironmentPublish");
        }

        if (!isWeb)
        {
            menu.Add("service.ide", "Open in IDE", OpenInIdeCommand, ActionGroups.Open, 2, toolTip: IdeName, iconKey: "IconCode");
            menu.Add("service.terminal", "Open Terminal Here", TerminalCommand, ActionGroups.Open, 3);
            menu.Add("service.folder", "Open Folder", OpenFolderCommand, ActionGroups.Open, 4, toolTip: App.Path, iconKey: "IconFolder");
        }

        if (int.TryParse(App.Port, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535)
        {
            menu.Add("service.port", "Free Its Port…", new RelayCommand(() => _owner.OpenPorts(port), onError: _owner.OnError), ActionGroups.Open, 5, toolTip: $"Shows which program listens on port {port}");
        }

        menu.Add("service.copyPath", isWeb ? "Copy Address" : "Copy Path", new RelayCommand(() => _owner.Copy(App.Path, isWeb ? "The address" : "The path")), ActionGroups.Edit, 0);
        menu.Add("service.duplicate", "Duplicate", new RelayCommand(() => _owner.Duplicate(this)), ActionGroups.Edit, 1);
        if (_owner.PlaceOf(App.Id) is { } place)
        {
            menu.Add(new ActionDescriptor("service.run", "Start with This Environment", new RelayCommand(() => _owner.ChangePlace(this, p => p with { Run = !p.Run }))) { Group = ActionGroups.Card, IsChecked = place.Run });
            menu.Add(new ActionDescriptor("service.openIde", "Open in IDE with This Environment", new RelayCommand(() => _owner.ChangePlace(this, p => p with { OpenInIde = !p.OpenInIde }))) { Group = ActionGroups.Card, Order = 1, IsChecked = place.OpenInIde });
            menu.Add("service.remove", _owner.IsOwnList ? "Remove from This Card" : $"Remove from {_owner.EnvironmentName}", RemoveCommand, ActionGroups.Danger, 0, toolTip: WhyNotRemoved ?? "It stays in the list of all services, and goes on when it runs");
        }

        menu.Add(new ActionDescriptor("service.delete", "Delete Service…", DeleteCommand) { Group = ActionGroups.Danger, Order = 1, IsDestructive = true, IconKey = "IconTrash", ToolTip = "From every card" });
        return menu.Build();
    }

    internal void Update(LauncherApp app, LauncherAppStatus status)
    {
        App = app;
        _status = status;
        if (_lookedAt != app.Path)
        {
            _lookedAt = app.Path;
            _ = LookAsync(app.Path);
        }

        OnPropertyChanged(string.Empty);
    }

    internal void PublishChanged() => OnPropertyChanged(string.Empty);

    /// <summary>The user went on to something else: how the last publish went is no longer said.</summary>
    internal void ForgetPublish()
    {
        if (!IsPublishing)
        {
            _seenPublish = Publish?.Id;
            NotifyHint();
        }
    }

    internal void Tick() => OnPropertyChanged(nameof(TimeText));

    internal void RemoveVariable(EnvironmentVariableRow variable)
    {
        Variables.Remove(variable);
        if (variable.IsStored)
        {
            SaveVariables(null, null);
        }
    }

    internal void SaveVariables(EnvironmentVariableRow? changed, string? value)
    {
        List<LauncherVariableEdit> edits = [.. Variables.Where(v => v.IsStored).Select(v => ReferenceEquals(v, changed) ? new LauncherVariableEdit(v.Name, value, v.IsSecret) : v.KeptEdit())];
        _owner.Save(this, () => _owner.Catalog.SaveAppAsync(App, edits));
    }

    internal static string Length(TimeSpan time) => time < TimeSpan.Zero ? "00:00"
        : time.TotalHours < 1 ? time.ToString(@"mm\:ss", CultureInfo.InvariantCulture)
        : string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}");

    private async Task UseForTypeAsync()
    {
        await _owner.Catalog.SetTypeCommandAsync(App.TypeId!.Value, App.StartCommand);
        await _owner.Catalog.SaveAppAsync(App with { StartCommand = string.Empty });
    }

    private void Edit(Func<LauncherApp, LauncherApp> change)
    {
        LauncherApp next = change(App);
        if (next != App)
        {
            _owner.Save(this, () => _owner.Catalog.SaveAppAsync(next));
        }
    }

    private void LoadVariables()
    {
        Variables.Clear();
        foreach (LauncherVariable variable in App.Variables)
        {
            Variables.Add(new EnvironmentVariableRow(this, variable));
        }
    }

    private async Task LookAsync(string path)
    {
        EnvironmentServiceLook look = await _owner.LookAsync(path);
        if (path == App.Path)
        {
            _look = look;
            OnPropertyChanged(string.Empty);
            _owner.RefreshCount();
        }

        bool isPublishable = await _owner.CanPublishAsync(App);
        if (path == App.Path && isPublishable != _isPublishable)
        {
            _isPublishable = isPublishable;
            OnPropertyChanged(nameof(CanPublish));
            _owner.RefreshCount();
        }
    }

    private void NotifyHint()
    {
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(HasHint));
        OnPropertyChanged(nameof(IsHintQuiet));
    }
}
