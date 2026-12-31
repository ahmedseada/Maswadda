using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What belongs to a stop of the app and can be changed there: every value is its own button.</summary>
public sealed partial class DeployRow
{
    /// <summary>With more pools than these a menu is too long, and the window with a search comes instead.</summary>
    private const int MostPoolsInMenu = 14;

    private DeployPlaceInLine _openStop;
    private DeployIisFolderBox? _folderBox;
    private (DeployTarget, string?) _folderAt;

    public ICommand SourceStopCommand { get; private set; } = null!;

    public ICommand PublishedStopCommand { get; private set; } = null!;

    public ICommand LiveStopCommand { get; private set; } = null!;

    /// <summary>Puts the last working version back.</summary>
    public ICommand RestoreCommand { get; private set; } = null!;

    public ICommand DeleteBackupCommand { get; private set; } = null!;

    /// <summary>Opens the sheet with the backup.</summary>
    public ICommand BackupCommand { get; private set; } = null!;

    /// <summary>The stop whose sheet is open.</summary>
    public DeployPlaceInLine OpenStop
    {
        get => _openStop;
        set
        {
            if (_openStop == value)
            {
                return;
            }

            _openStop = value;
            _folderBox = null;
            if (value == DeployPlaceInLine.Source)
            {
                LookForEnvironments();
            }

            if (value != DeployPlaceInLine.None)
            {
                SetOpen(true, _opensByItself);
            }

            Draw();
        }
    }

    /// <summary>The lines of the open sheet; null when none is open.</summary>
    public IReadOnlyList<DeployFact>? Facts { get; private set; }

    internal DeployVersion? BackupVersion => _installed is { Backup: { } id } installed ? installed.Versions.FirstOrDefault(v => v.Id == id) : null;

    private string? WhyNotRestored => WhyNotInIis ?? (BackupVersion is null ? "There is no backup. The next deploy keeps what is live now as one." : null);

    private string RestoreTip => WhyNotRestored ?? "Puts it back on IIS. What is live now becomes the backup, if it works.";

    private void MakeSheetCommands()
    {
        SourceStopCommand = new RelayCommand(() => OpenSheet(DeployPlaceInLine.Source));
        PublishedStopCommand = new RelayCommand(() => OpenSheet(DeployPlaceInLine.Published));
        LiveStopCommand = new RelayCommand(() => OpenSheet(DeployPlaceInLine.Live));
        BackupCommand = new RelayCommand(() => OpenStop = DeployPlaceInLine.Live, () => _card.CanUse);
        RestoreCommand = Command(() => _card.RestoreAsync(this), () => WhyNotRestored is null, "Restore");
        DeleteBackupCommand = Command(() => _card.DeleteBackupAsync(this), () => WhyNotRestored is null, "Delete the Backup");
    }

    /// <summary>A second click on a stop closes its sheet.</summary>
    private void OpenSheet(DeployPlaceInLine stop) => OpenStop = OpenStop == stop ? DeployPlaceInLine.None : stop;

    private void DrawSheet()
    {
        IReadOnlyList<DeployFact>? now = OpenStop switch
        {
            DeployPlaceInLine.Source => SourceFacts(),
            DeployPlaceInLine.Published => PublishedFacts(),
            DeployPlaceInLine.Live => LiveFacts(),
            _ => null
        };
        if (now is null || Facts is null || !now.Select(f => f.Key).SequenceEqual(Facts.Select(f => f.Key)))
        {
            Facts = now; // otherwise the buttons under the mouse stay
        }
    }

    private List<DeployFact> SourceFacts() =>
    [
        new("Environment", EnvironmentText, EnvironmentTip, null, HasEnvironments ? () => EnvironmentChoices : null, []),
        new("Folder", Project.Source, "The project's folder. Click to choose another one, for example after it moved.", SourceCommand, null, [new("fact.source", "Open", OpenFolderCommand) { ToolTip = "Opens the project's folder" }])
    ];

    private List<DeployFact> PublishedFacts()
    {
        List<DeployFact> facts =
        [
            Newest is { } newest
                ? new("Version", string.Join(", ", new[] { newest.Environment, SizeOf(newest) }.Where(t => t.Length > 0)), $"Published {DateOf(newest)}", null, null, [ClearAction])
                : new("Version", "Nothing published yet", string.Empty, null, null, [])
        ];
        if (HasSource)
        {
            facts.Add(new("Copied to", FolderText, FolderPath.Length > 0 ? "A copy of every publish goes there" : "Click to have a copy of every publish in a folder too", null, _card.CanUse ? () => FolderChoices : null,
                FolderPath.Length > 0 ? [new("fact.folder", "Open", new AsyncRelayCommand(() => _card.OpenFolderAsync(FolderPath), onError: ex => _card.Report("Open Folder", ex))) { ToolTip = FolderPath }] : []));
        }
        else
        {
            facts.Add(new("Comes from", "A published folder", "It was added published, so there is nothing to build", null, null,
            [
                new("fact.update", "New version…", UpdateCommand) { ToolTip = WhyNotNow ?? "From a folder that is published already" },
                new("fact.project", "Choose its project…", SourceCommand) { ToolTip = "Then this card can build it" }
            ]));
        }

        return facts;
    }

    private ActionDescriptor ClearAction => new("deploy.clear", "Clear Published") { Group = ActionGroups.Danger, Order = -1, IsDestructive = true, IsEnabled = _card.WhyNotClear([this]) is null, ToolTip = _card.WhyNotClear([this]) ?? "Its published files, from one of three places", LazyChildren = () => _card.ChoicesToClear([this]) };

    private List<DeployFact> LiveFacts()
    {
        bool isThere = _installed is not null;
        List<DeployFact> facts = [new("Place", SiteText, PlaceTip, PlaceCommand, null, [])];
        if (isThere || Project.Target is not null)
        {
            bool isMenu = isThere && WhyNotInIis is null && _card.Runs?.Picture is { Pools.Count: <= MostPoolsInMenu };
            facts.Add(new("Pool", PoolName, PoolTip, isMenu ? null : isThere ? PoolCommand : PlaceCommand, isMenu ? () => _card.PoolChoices(this) : null, isThere ? [new("fact.restart", "Restart", RestartCommand) { ToolTip = WhyNotInIis ?? "Recycles the application pool" }] : []));
        }

        if (isThere)
        {
            facts.Add(new("Runs as", _card.AccountOf(PoolName), AccountTip, AccountCommand, null, []));
        }

        facts.Add(new("Variables", "What it reads from the environment", VariablesTip, VariablesCommand, null, []));
        if (isThere)
        {
            facts.Add(BackupVersion is { } backup
                ? new("Backup", $"{DeployTexts.Day(backup.PublishedAt)}{(_installed!.IsTheirs(backup.Id) ? ", from before Maswadda" : string.Empty)}", $"The last working version, of {DateOf(backup)}. It is in IIS.", null, null,
                    [new("fact.restore", "Restore", RestoreCommand) { ToolTip = RestoreTip }, new("fact.deleteBackup", "Delete…", DeleteBackupCommand) { ToolTip = "Deletes the backup in IIS" }])
                : new("Backup", "None yet", "The next deploy keeps what is live now as the backup", null, null, []));
            facts.Add(FolderFact());
            facts.Add(new("In IIS", IsUp ? "It is started" : "It is stopped", string.Empty, null, null, [new("fact.toggle", ToggleText, ToggleCommand) { ToolTip = ToggleTip }, new("fact.remove", "Remove from IIS…", RemoveFromIisCommand) { ToolTip = WhyNotInIis ?? "The card keeps the app and its published files" }]));
        }

        else if (Project.Target is not null)
        {
            facts.Add(FolderFact());
        }

        return facts;
    }

    /// <summary>The box stays while the user types, and is a new one when the folder was changed somewhere else.</summary>
    private DeployFact FolderFact()
    {
        (DeployTarget, string?) at = (_installed?.Target ?? Project.Target!, _installed?.Folder);
        if (_folderBox is null || (!_folderBox.IsTyping && (_folderAt != at || !_folderBox.IsOf(Project.IisFolder, _card.IisFolderInCard(Project)))))
        {
            (_folderBox, _folderAt) = (_card.FolderBoxOf(this, saves: true), at);
            _ = _folderBox.LookAsync();
        }

        return new("Folder", "Its files in IIS", "The folder that IIS runs it from", null, null, _installed is null ? [] : [new("fact.iisFolder", "Open", IisFolderCommand) { ToolTip = IisFolderTip }]) { Box = _folderBox };
    }
}
