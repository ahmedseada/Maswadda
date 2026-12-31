using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What is live, what is on the card, or what there is to go back to.</summary>
public sealed class DeployBackupRow : IDeployMenu
{
    internal DeployBackupRow(string title, string date, DeployVersion? version, bool wasThere, string? actText = null, string? actHint = null, ICommand? act = null, ICommand? delete = null)
    {
        (Title, Date, ActText, ActHint, ActCommand, DeleteCommand) = (title, date, actText, actHint, act, delete);
        Detail = version is null ? string.Empty
            : string.Join(", ", new[] { version.Environment, AiGuidance.FormatBytes(version.Bytes), wasThere ? "was there before Maswadda" : string.Empty }.Where(t => t.Length > 0));
        Key = $"{title}|{version?.Id}|{date}|{Detail}|{actHint}|{act?.CanExecute(null)}|{delete?.CanExecute(null)}";
    }

    public string Title { get; }

    public string Date { get; }

    /// <summary>"production, 24 MB, was there before Maswadda".</summary>
    public string Detail { get; }

    /// <summary>"Restore", "Deploy" or "Deploy again"; null when there is nothing to do with it.</summary>
    public string? ActText { get; }

    public string? ActHint { get; }

    public ICommand? ActCommand { get; }

    /// <summary>Null for what stays.</summary>
    public ICommand? DeleteCommand { get; }

    /// <summary>All that is seen of it.</summary>
    internal string Key { get; }

    public IReadOnlyList<ActionDescriptor> BuildMenu()
    {
        var menu = new ActionList();
        if (ActCommand is not null)
        {
            menu.Add("backup.act", ActText!, ActCommand, ActionGroups.Open, 0, toolTip: ActHint);
        }

        if (DeleteCommand is not null)
        {
            menu.Add(new ActionDescriptor("backup.delete", "Delete…", DeleteCommand) { Group = ActionGroups.Danger, IsDestructive = true, IconKey = "IconTrash", ToolTip = "Deletes the backup in IIS" });
        }

        return menu.Build();
    }
}

/// <summary>
/// The way back of one project: what is live now, a newer publish on the card, and the last working version, which IIS keeps since the
/// last deploy.
/// </summary>
public sealed class DeployBackupView : ObservableObject
{
    private readonly DeployElementViewModel _card;

    internal DeployBackupView(DeployElementViewModel card, DeployRow row)
    {
        _card = card;
        Row = row;
        Update();
    }

    public DeployRow Row { get; }

    public ObservableCollection<DeployBackupRow> Rows { get; } = [];

    /// <summary>Why there is no backup to see; empty when there is one.</summary>
    public string Hint { get; private set; } = string.Empty;

    public bool ShowsConnect => _card.CanConnect;

    public ICommand ConnectCommand => _card.ConnectCommand;

    private DeployVersion? Backup => Row.Installed is { Backup: { } id } installed ? installed.Versions.FirstOrDefault(v => v.Id == id) : null;

    private bool CanChange => _card.CanUse && !Row.IsBusy && !Row.IsChanging;

    internal void Update()
    {
        List<DeployBackupRow> rows = [];
        InstalledProject? installed = Row.Installed;
        if (installed is not null && Row.Live is { } live)
        {
            DeployVersion? version = installed.Versions.Concat(Row.Project.Versions).FirstOrDefault(v => v.Id == live);
            string date = version is null ? "A version that is not known" : Row.DateOf(version);
            rows.Add(Row.IsNewestLive ? new DeployBackupRow("Live now", date, version, wasThere: false, DeployAsk.Again, Row.WhyNotNewest ?? DeployRow.AgainHint, Row.DeployCommand)
                : new DeployBackupRow("Live now", date, version, installed.IsTheirs(live)));
        }

        if (Row.IsNewestNotLive && Row.Newest is { } newest)
        {
            rows.Add(new DeployBackupRow(installed is null ? "On this card" : "Newest publish", Row.DateOf(newest), newest, wasThere: false, "Deploy", Row.WhyNotNewest ?? "Puts it on IIS. What is live now is kept as the backup.", Row.DeployCommand));
        }

        if (Backup is { } backup)
        {
            rows.Add(new DeployBackupRow("Last working version", Row.DateOf(backup), backup, installed!.IsTheirs(backup.Id),
                "Restore", CanChange ? "Puts it back on IIS. What is live now becomes the backup, if it works." : "It is busy, or the card can't be changed now",
                new AsyncRelayCommand(RestoreAsync, () => CanChange, Fail), new AsyncRelayCommand(DeleteAsync, () => CanChange, Fail)));
        }

        string hint = _card.CanConnect ? "The backup is in IIS. Connect to see it."
            : !_card.IsConnected ? "The backup is in IIS, on the computer where the project is deployed."
            : Backup is not null ? string.Empty
            : installed is null ? "Not deployed yet. What IIS has at its place is kept as the backup when you deploy."
            : "No backup. The next deploy keeps what is live now as one.";
        if (hint != Hint)
        {
            Hint = hint;
            OnPropertyChanged(nameof(Hint));
        }

        OnPropertyChanged(nameof(ShowsConnect));
        if (rows.Select(r => r.Key).SequenceEqual(Rows.Select(r => r.Key)))
        {
            return; // the buttons under the mouse stay
        }

        Rows.Clear();
        foreach (DeployBackupRow row in rows)
        {
            Rows.Add(row);
        }
    }

    private void Fail(Exception ex) => _card.Report("Backup", ex);

    internal async Task RestoreAsync()
    {
        if (Backup is not { } backup || _card.Runs is not { Iis: { } iis } runs)
        {
            return;
        }

        string date = Row.DateOf(backup);
        string? pool = Row.Installed?.LivePool;
        await runs.RunAsync(Row.Project.Id, DeployState.Deploying, async (run, ct) =>
        {
            ((IProgress<string>)runs.ReportTo(Row.Project.Id, run)).Report($"Restoring the version of {date}…");
            runs.Keep(Row.Project.Id, await iis.SwitchAsync(Row.Project.Id, backup.Id, ct).ConfigureAwait(false));
        });
        await _card.LookAfterAsync(DeployReach.OfProject(Row.Project.Id, pool, Row.Installed?.PoolOf(backup.Id)));
    }

    internal async Task DeleteAsync()
    {
        if (Backup is not { } backup || _card.Runs?.Iis is not { } iis
            || !await _card.ConfirmAsync($"Delete the backup of {Row.Name}?", $"It is the version of {Row.DateOf(backup)}, the only one to go back to. What is live now goes on. This can't be undone.", "Delete", DialogTone.Danger))
        {
            return;
        }

        await _card.ActAsync(DeployReach.OfProject(Row.Project.Id), () => iis.DeleteVersionAsync(Row.Project.Id, backup.Id));
        Update();
    }
}
