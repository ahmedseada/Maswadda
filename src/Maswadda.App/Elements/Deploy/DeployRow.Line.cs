using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>The app as a pipeline: Source, Published and Live with the ways between them, and what is wrong at one of them.</summary>
public sealed partial class DeployRow
{
    private DeployRun? _read;
    private DeployPlace? _then;
    private SourceChanges? _changes;
    private string _changesOf = string.Empty;
    private bool _isOnly;

    public DeployStop SourceStop { get; private set; } = DeployStop.Empty;

    public DeployWay PublishWay { get; private set; } = DeployWay.Empty;

    public DeployStop PublishedStop { get; private set; } = DeployStop.Empty;

    public DeployWay DeployWay { get; private set; } = DeployWay.Empty;

    public DeployStop LiveStop { get; private set; } = DeployStop.Empty;

    /// <summary>What is wrong, or has to be read once; null when all is well.</summary>
    public DeployTrouble? Trouble { get; private set; }

    /// <summary>What it does now, while it is busy.</summary>
    public string Step => !IsBusy ? string.Empty : _run!.IsWaiting ? StateHint : _run.Text;

    /// <summary>Since when it is busy; null while it only waits.</summary>
    public DateTimeOffset? BusySince { get; private set; }

    /// <summary>What a line says instead of the address and the date; null when it runs and nothing waits.</summary>
    public string? LineText { get; private set; }

    public DeployLineAct? LineAct { get; private set; }

    /// <summary>Publishing or deploying it would change something in the next stop.</summary>
    public bool Waits => PublishWaits || DeployWaits;

    /// <summary>Its source was changed since the newest publish, or it was never published.</summary>
    internal bool PublishWaits => HasSource && WhyNotPublish is null && (Newest is null || Changes is { Count: > 0 });

    /// <summary>IIS has an older version, or none.</summary>
    internal bool DeployWaits => WhyNotNow is null && Newest is not null && _isConnected && (_installed is null || HasNew);

    /// <summary>It is known that a publish and a deploy would change nothing.</summary>
    internal bool IsUpToDate => !IsBusy && _isConnected && IsNewestLive && (!HasSource || Changes is { Count: 0 });

    /// <summary>What was changed since the newest publish; null when it is not known.</summary>
    internal SourceChanges? Changes => Newest is { } newest && _changesOf == KeyOfChanges(newest) ? _changes : null;

    /// <summary>Where it goes when its publish is done; null when nothing follows.</summary>
    public DeployPlace? Then
    {
        get => _then;
        internal set
        {
            if (_then != value)
            {
                _then = value;
                Draw();
            }
        }
    }

    /// <summary>Nothing else on the card waits.</summary>
    internal bool IsOnly
    {
        get => _isOnly;
        set
        {
            if (_isOnly != value)
            {
                _isOnly = value;
                Draw();
            }
        }
    }

    internal string KeyOfChanges(DeployVersion version) => $"{version.Id}|{Project.Source}";

    internal void Take(string key, SourceChanges? changes)
    {
        if (_changesOf != key || _changes != changes)
        {
            (_changesOf, _changes) = (key, changes);
            Draw();
        }
    }

    /// <summary>The warning was read; it does not come back.</summary>
    private void Read()
    {
        _read = _run;
        _card.Redraw(this);
    }

    /// <summary>What the stops, the ways and the line say now. What is the same stays the same object, so a button under the mouse stays too.</summary>
    private void Draw()
    {
        bool isPublishing = IsBusy && _run!.State == DeployState.Publishing && !_run.IsClearing;
        BusySince = !IsBusy || _run!.IsWaiting ? null : BusySince ?? DateTimeOffset.Now;
        SourceStop = Same(SourceStop, SourceNow());
        PublishWay = Same(PublishWay, PublishNow(isPublishing));
        DeployWay = Same(DeployWay, DeployNow(isPublishing));
        PublishedStop = Same(PublishedStop, PublishedNow());
        LiveStop = Same(LiveStop, LiveNow());
        DeployTrouble? trouble = TroubleNow();
        Trouble = trouble?.Key == Trouble?.Key ? Trouble : trouble;
        (LineText, DeployLineAct? act) = LineNow();
        LineAct = act == LineAct ? LineAct : act;
        DrawSheet();
        OnPropertyChanged(string.Empty);

        static T Same<T>(T before, T now)
            where T : class => now.Equals(before) ? before : now;
    }

    private DeployStop SourceNow()
    {
        SourceChanges? changes = Changes;
        bool isFirst = Newest is null;
        string count = changes is null ? string.Empty : $"{changes.Count}{(changes.IsMore ? "+" : string.Empty)} {(changes.Count == 1 && !changes.IsMore ? "change" : "changes")}";
        string text = isFirst ? "Ready" : changes is null ? "Source" : changes.Count == 0 ? "No changes" : count;
        string since = isFirst ? "Not published yet"
            : changes is null ? "What was changed since the last publish is not known"
            : changes.Count == 0 ? $"No file was saved since the publish of {DateOf(Newest!)}. Files that were only deleted are not seen."
            : $"{(changes.IsMore ? "At least " : string.Empty)}{(changes.Count == 1 ? "1 file was" : $"{changes.Count} files were")} saved since the publish of {DateOf(Newest!)}: {string.Join(", ", changes.Some)}{(changes.Count > changes.Some.Count ? "…" : string.Empty)}";
        return new DeployStop(text, Project.Environment, DeployTone.None, isFirst || changes is { Count: > 0 }, OpenStop == DeployPlaceInLine.Source, $"{since}\nClick for its environment and folder", $"Source of {Name}: {text}{(Project.Environment.Length > 0 ? $", {Project.Environment}" : string.Empty)}", SourceStopCommand);
    }

    private DeployWay PublishNow(bool isPublishing)
    {
        (string text, DeployWayState state) = isPublishing ? _run!.IsWaiting ? ("Publish next", DeployWayState.Next) : ("Publishing", DeployWayState.Running)
            : HasFailed && _run!.State == DeployState.Publishing && !_run.IsClearing ? ("Publish failed", DeployWayState.Failed)
            : ("Publish", PublishWaits ? DeployWayState.Waiting : DeployWayState.Quiet);
        return new DeployWay(text, state, isPublishing ? Step : PublishTip, state == DeployWayState.Waiting && _isOnly, $"{text} {Name}{(state == DeployWayState.Waiting ? $": {(Newest is null ? "not published yet" : SourceStop.Text)}" : string.Empty)}", PublishCommand);
    }

    private DeployWay DeployNow(bool isPublishing)
    {
        bool isDeploying = IsBusy && _run!.State == DeployState.Deploying;
        (string text, DeployWayState state) = isDeploying ? ("Deploying", DeployWayState.Running)
            : _then is not null ? ("✓ then Deploy", DeployWayState.Next)
            : HasFailed && _run!.State == DeployState.Deploying ? ("Deploy failed", DeployWayState.Failed)
            : ("Deploy", isPublishing ? DeployWayState.Quiet : Newest is null ? DeployWayState.Blocked : DeployWaits ? DeployWayState.Waiting : DeployWayState.Quiet);
        string tip = isDeploying ? Step
            : _then is not null ? "Goes to IIS as soon as it is published. Click to leave that out."
            : isPublishing ? "Click, and it goes to IIS as soon as it is published"
            : DeployTip;
        return new DeployWay(text, state, tip, state == DeployWayState.Waiting && _isOnly && !PublishWaits, $"{text} {Name}{(state == DeployWayState.Waiting ? ": a version waits" : string.Empty)}", DeployWayCommand);
    }

    private DeployStop PublishedNow()
    {
        string text = Newest is { } newest ? DeployTexts.Day(newest.PublishedAt, IsSameDay) : "Not published";
        bool isNew = DeployWay.State == DeployWayState.Waiting;
        string tip = Newest is { } version ? $"Published {DateOf(version)}{(version.Environment.Length > 0 ? $" with {version.Environment}" : string.Empty)}\nClick for its files" : HasSource ? "There is no published version on this PC yet" : "It has no published files on this PC";
        return new DeployStop(text, isNew ? "New" : string.Empty, DeployTone.None, isNew, OpenStop == DeployPlaceInLine.Published, tip, $"Published version of {Name}: {text}{(isNew ? ", new" : string.Empty)}", PublishedStopCommand);
    }

    private DeployStop LiveNow()
    {
        DeployVersion? live = Live is { } id ? Versions.FirstOrDefault(v => v.Id == id) : null;
        string day = live is not null && !IsNewestLive ? $" {DeployTexts.Day(live.PublishedAt, IsSameDay)}" : string.Empty;
        (string text, DeployTone tone) = !_isConnected ? ("Not checked", DeployTone.None)
            : Twin is not null ? ("In IIS from another card", DeployTone.None)
            : _status?.State switch
            {
                null => (_installed is null ? "Not deployed" : "Not checked", DeployTone.None),
                DeployState.Running or DeployState.Deployed => ($"{DeployStates.WordFor(_status.State)}{day}", DeployTone.Good),
                DeployState.FailedToStart or DeployState.Missing => (DeployStates.WordFor(_status.State), DeployTone.Bad),
                { } other => (DeployStates.WordFor(other), DeployTone.None)
            };
        string address = AddressThere;
        string detail = address.Length > 0 ? DeployTexts.ShortAddress(address)
            : _installed is null && Project.Target is { } target ? $"→ {DeployTexts.ShortAddress(_card.AddressOf(target), 28)}"
            : _installed is null && _isConnected ? "Choose a place"
            : string.Empty;
        string tip = string.Join('\n', new[] { !_isConnected ? "Connect to IIS to see its state" : _status?.Reason ?? TwinText ?? string.Empty, address.Length > 0 ? address : string.Empty, live is null ? string.Empty : $"The version of {DateOf(live)}{(_installed?.IsTheirs(live.Id) == true ? ", which was there before Maswadda" : string.Empty)}", "Click for its place, pool, account and backup" }.Where(t => t.Length > 0));
        return new DeployStop(text, detail, tone, false, OpenStop == DeployPlaceInLine.Live, tip, $"{Name} in IIS: {text}{(detail.Length > 0 ? $", {detail}" : string.Empty)}", LiveStopCommand);
    }

    /// <summary>The live version and the newest one are of the same day, so their time tells them apart.</summary>
    private bool IsSameDay => Newest is { } newest && Live is { } live && live != newest.Id && Versions.FirstOrDefault(v => v.Id == live) is { } there && there.PublishedAt.ToLocalTime().Date == newest.PublishedAt.ToLocalTime().Date;

    private DeployTrouble? TroubleNow()
    {
        if (IsBusy)
        {
            return null;
        }

        ActionDescriptor log = new("trouble.log", "Log", LogCommand);
        if (HasFailed)
        {
            bool isDeploy = _run!.State == DeployState.Deploying;
            string goesOn = _run.IsClearing || Live is null ? string.Empty : IsRunning ? "\nWhat was live before goes on." : string.Empty;
            return Of(isDeploy ? DeployPlaceInLine.Deploy : _run.IsClearing ? DeployPlaceInLine.Published : DeployPlaceInLine.Publish, Reason! + goesOn,
                _run.IsClearing ? null : isDeploy ? new ActionDescriptor("trouble.deploy", "Deploy again", DeployCommand) { ToolTip = DeployTip } : new ActionDescriptor("trouble.publish", "Publish again", PublishCommand) { ToolTip = PublishTip }, isBad: true, log);
        }

        ActionDescriptor[] restore = BackupVersion is { } backup ? [new("trouble.restore", $"Restore {DeployTexts.Day(backup.PublishedAt)}", RestoreCommand) { ToolTip = RestoreTip }] : [];
        if (_status is { State: DeployState.FailedToStart } failed)
        {
            // Only IIS' own words about the account name it; anything else is in the log.
            bool isAccount = failed.Reason?.StartsWith("The account of the application pool", StringComparison.Ordinal) == true;
            return Of(DeployPlaceInLine.Live, failed.Reason ?? "It does not start.", isAccount ? new ActionDescriptor("trouble.account", "Set the account…", AccountCommand) { ToolTip = AccountTip } : null, isBad: true,
                [.. restore, log, new ActionDescriptor("trouble.restart", "Try again", RestartCommand) { ToolTip = "Recycles its application pool" }]);
        }

        if (_status is { State: DeployState.Missing } missing)
        {
            return Of(DeployPlaceInLine.Live, missing.Reason ?? "It is not in IIS any more.", Newest is null ? null : new ActionDescriptor("trouble.back", "Deploy", DeployCommand) { ToolTip = "Puts it back" }, isBad: true, log);
        }

        if (Warnings is { } warnings && _run != _read)
        {
            return Of(_run!.State == DeployState.Deploying ? DeployPlaceInLine.Live : DeployPlaceInLine.Published, warnings, null, isBad: false, log, new ActionDescriptor("trouble.read", "OK", new RelayCommand(Read)) { ToolTip = "Hides it. It stays in the log." });
        }

        if (TwinText is { } twin)
        {
            return Of(DeployPlaceInLine.Live, $"{twin}.", new ActionDescriptor("trouble.takeOver", "Use this one…", TakeOverCommand) { ToolTip = "This card manages it then. Nothing changes in IIS." }, isBad: false, new ActionDescriptor("trouble.place", "Choose another place…", PlaceCommand) { ToolTip = PlaceTip });
        }

        return _status is { State: DeployState.Deployed, Reason: { } note } ? Of(DeployPlaceInLine.Live, note, null, isBad: false, log) : null;

        DeployTrouble Of(DeployPlaceInLine at, string text, ActionDescriptor? fix, bool isBad, params ActionDescriptor[] others) =>
            new(at, text, fix, DeployTexts.AddressIn(text) is { } page ? [.. others, new ActionDescriptor("trouble.page", DeployTexts.LinkText(page)!, OpenReasonCommand) { ToolTip = page }] : others, isBad);
    }

    private (string? Text, DeployLineAct? Act) LineNow()
    {
        if (IsBusy)
        {
            return (StateText, new DeployLineAct("Cancel", $"Cancel {Name}", Step, CancelCommand));
        }

        if (HasFailed)
        {
            return (StateText, null);
        }

        if (_status?.State is DeployState.FailedToStart or DeployState.Missing)
        {
            return (LiveStop.Text, null);
        }

        if (PublishWay.State == DeployWayState.Waiting)
        {
            return (Newest is null ? "Not published" : SourceStop.Text, new DeployLineAct("Publish", $"Publish {Name}", PublishTip, PublishCommand));
        }

        if (DeployWay.State == DeployWayState.Waiting)
        {
            return ($"{PublishedStop.Text}, new", new DeployLineAct("Deploy", $"Deploy {Name}", DeployTip, DeployWayCommand));
        }

        return _status?.State is DeployState.Stopped ? (LiveStop.Text, new DeployLineAct("Start", $"Start {Name}", ToggleTip, ToggleCommand)) : (IsRunning ? null : LiveStop.Text, null);
    }

    private DeployRank RankNow =>
        Trouble is { IsBad: true } ? DeployRank.Failed
        : IsBusy || Waits || Newest is null || (Trouble is not null && _status is not { State: DeployState.Deployed, Reason: not null }) ? DeployRank.Needing
        : _status?.State is DeployState.Stopped ? DeployRank.Stopped
        : DeployRank.Calm;

    // ---------------------------------------------------------------- its place in the list

    /// <summary>Where the list has it now. It changes only when nobody points at the list or has the keyboard in the app.</summary>
    public DeployRank Rank { get; private set; }

    private bool _isSettled;
    private bool _opensByItself;
    private bool _wasPlaced;
    private bool? _isWanted;
    private bool _isSelected;

    /// <summary>The keyboard is in it, so it stays where it is.</summary>
    public bool HasKeyboard { get; set; }

    /// <summary>The whole pipeline shows, not only a line.</summary>
    public bool IsOpen => _isWanted ?? _opensByItself;

    /// <summary>It is one of several that the user chose.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// <summary>Takes the place that belongs to how it is now, unless somebody works on it.</summary>
    internal void Settle(bool isHeld)
    {
        if (_isSettled && (isHeld || HasKeyboard || IsRenaming))
        {
            return;
        }

        if (!_isSettled || Rank != RankNow)
        {
            (_isSettled, Rank) = (true, RankNow);
            if (OpenStop == DeployPlaceInLine.None)
            {
                SetOpen(wanted: null, _opensByItself); // the user's choice was about how it was
            }
        }
    }

    /// <summary>The user moves it, so it counts where it belongs now.</summary>
    internal void SettleNow() => (_isSettled, Rank) = (true, RankNow);

    internal void OpenByItself(bool opens, bool isHeld)
    {
        if (!_wasPlaced || (!isHeld && !HasKeyboard))
        {
            _wasPlaced = true;
            SetOpen(_isWanted, opens);
        }
    }

    internal void ToggleOpen()
    {
        bool opens = !IsOpen;
        if (!opens)
        {
            OpenStop = DeployPlaceInLine.None;
        }

        SetOpen(opens, _opensByItself);
    }

    private void SetOpen(bool? wanted, bool byItself)
    {
        bool before = IsOpen;
        (_isWanted, _opensByItself) = (wanted, byItself);
        if (IsOpen != before)
        {
            OnPropertyChanged(nameof(IsOpen));
        }
    }

    /// <summary>All that a search can find it by: a name, a place, a pool or a state.</summary>
    internal bool Fits(IReadOnlyList<string> words)
    {
        string all = string.Join(' ', Name, StateText, LiveStop.Text, LiveStop.Detail, Address, SiteText, PoolName, Project.Environment, HasSource ? SourceStop.Text : string.Empty, PublishedStop.Text, PublishedStop.Detail, Waits ? "waits update" : string.Empty,
            Rank == DeployRank.Failed ? "failed wrong error" : string.Empty, IsUpToDate ? "up to date" : string.Empty);
        return words.All(w => all.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    internal static string SizeOf(DeployVersion version) => $"{AiGuidance.FormatBytes(version.Bytes)}, {(version.Files == 1 ? "1 file" : $"{version.Files:N0} files")}";
}
