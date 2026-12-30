using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>One version of a project: in the card's files, in IIS, or both.</summary>
public sealed class DeployVersionRow : IDeployMenu
{
    internal DeployVersionRow(DeployVersionsView view, DeployVersion version, string date, bool isLive, bool isInstalled, bool isNewer, string? whyNotDeleted, bool canUse)
    {
        (Version, Date, IsLive, IsInstalled, WhyNotDeleted) = (version, date, isLive, isInstalled, whyNotDeleted);
        UseText = !isNewer ? "Switch back" : isInstalled ? "Switch" : "Deploy";
        WhyNotUsed = isLive ? "It is live already" : !canUse ? "It is busy, or the card can't be changed now" : null;
        UseCommand = new AsyncRelayCommand(() => view.UseAsync(this), () => WhyNotUsed is null, view.Fail);
        DeleteCommand = new AsyncRelayCommand(() => view.DeleteAsync(this), () => canUse && whyNotDeleted is null, view.Fail);
    }

    public DeployVersion Version { get; }

    public bool IsLive { get; }

    public bool IsInstalled { get; }

    public string Date { get; }

    /// <summary>"production, 24 MB".</summary>
    public string Detail => string.Join(", ", new[] { Version.Environment, AiGuidance.FormatBytes(Version.Bytes) }.Where(t => t.Length > 0));

    public string UseText { get; }

    /// <summary>Why it can't be deleted; null when it can.</summary>
    public string? WhyNotDeleted { get; }

    public string DeleteHint => WhyNotDeleted ?? "Deletes this version";

    /// <summary>Why it can't be put on IIS; null when it can.</summary>
    private string? WhyNotUsed { get; }

    public string UseHint => WhyNotUsed ?? (IsInstalled ? "IIS still has it, so it only switches" : "Puts this version on IIS");

    public ICommand UseCommand { get; }

    public ICommand DeleteCommand { get; }

    public IReadOnlyList<ActionDescriptor> BuildMenu() => new ActionList()
        .Add("version.use", UseText == "Switch back" ? "Switch Back" : UseText, UseCommand, ActionGroups.Open, 0, toolTip: UseHint)
        .Add(new ActionDescriptor("version.delete", "Delete…", DeleteCommand) { Group = ActionGroups.Danger, IsDestructive = true, IconKey = "IconTrash", ToolTip = DeleteHint }).Build();
}

/// <summary>The versions of one project by date: the live one is marked, any other one can take its place or be deleted.</summary>
public sealed class DeployVersionsView : ObservableObject
{
    private readonly DeployElementViewModel _card;

    internal DeployVersionsView(DeployElementViewModel card, DeployRow row)
    {
        _card = card;
        Row = row;
        Update();
    }

    public DeployRow Row { get; }

    public ObservableCollection<DeployVersionRow> Versions { get; } = [];

    public string EmptyText => Versions.Count == 0 ? "No version yet. Publish the project first." : string.Empty;

    internal void Update()
    {
        IReadOnlyList<DeployVersion> installed = Row.Installed?.Versions ?? [];
        IReadOnlyList<DeployVersion> all = Row.Versions;
        DateTimeOffset? live = all.FirstOrDefault(v => v.Id == Row.Live)?.PublishedAt;
        DeployVersionRow[] rows =
        [
            .. all.Select((v, i) => new DeployVersionRow(this, v, Row.DateOf(v), v.Id == Row.Live, installed.Any(o => o.Id == v.Id), live is null || v.PublishedAt > live,
                v.Id == Row.Live ? "The live version stays"
                : i == 0 ? "The newest version stays"
                : !_card.IsConnected && Row.Project.Target is not null ? "Connect first, so that the live version is known"
                : null, _card.CanUse && !Row.IsBusy && !Row.IsChanging))
        ];
        if (rows.Select(Key).SequenceEqual(Versions.Select(Key)))
        {
            return; // the buttons under the mouse stay
        }

        Versions.Clear();
        foreach (DeployVersionRow row in rows)
        {
            Versions.Add(row);
        }

        OnPropertyChanged(nameof(EmptyText));

        static (string, string, bool, bool, string?, string, bool) Key(DeployVersionRow r) => (r.Version.Id, r.Date, r.IsLive, r.IsInstalled, r.WhyNotDeleted, r.UseText, r.UseCommand.CanExecute(null));
    }

    internal void Fail(Exception ex) => _card.Report("Versions", ex);

    /// <summary>A version that IIS still has is only switched to; the files of another one are copied first.</summary>
    internal async Task UseAsync(DeployVersionRow row)
    {
        if (row.IsInstalled && _card.Runs?.Iis is { } iis)
        {
            await _card.Runs.RunAsync(Row.Project.Id, DeployState.Deploying, async (run, ct) =>
            {
                ((IProgress<string>)_card.Runs.ReportTo(Row.Project.Id, run)).Report($"Switching to the version of {row.Date}…");
                _card.Runs.Keep(Row.Project.Id, await iis.SwitchAsync(Row.Project.Id, row.Version.Id, ct).ConfigureAwait(false));
            });
            await _card.LookAfterAsync(DeployReach.OfProject(Row.Project.Id, Row.Installed?.Target.Pool));
        }
        else
        {
            await _card.DeployVersionAsync(Row, row.Version);
        }
    }

    internal async Task DeleteAsync(DeployVersionRow row)
    {
        if (_card.Runs is not { } runs || !await _card.ConfirmAsync($"Delete the version of {row.Date}?", $"Its published files are deleted, on the card{(row.IsInstalled ? " and in IIS" : string.Empty)}. This can't be undone.", "Delete", DialogTone.Danger))
        {
            return;
        }

        try
        {
            await Task.Run(async () =>
            {
                if (row.IsInstalled && runs.Iis is { } iis)
                {
                    await iis.DeleteVersionAsync(Row.Project.Id, row.Version.Id).ConfigureAwait(false);
                }

                if (runs.Files is { } files)
                {
                    await files.DeleteAsync(_card.Id, Row.Project.Id, row.Version.Id).ConfigureAwait(false);
                }
            });
            await runs.ChangeAsync(_card.Id, $"Delete a version of {Row.Name}", core => core.RemoveVersion(Row.Project.Id, row.Version.Id));
        }
        catch (Exception ex) when (ex is DeployException or IOException or UnauthorizedAccessException)
        {
            _card.Notice = ex.Message;
        }

        await _card.LookAfterAsync(DeployReach.OfProject(Row.Project.Id));
        Update();
    }
}
