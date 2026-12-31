using System.IO;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Deploy;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>Where published files are cleared from.</summary>
internal enum ClearPlace
{
    /// <summary>The copies in the publish folder.</summary>
    PublishFolder,

    /// <summary>What builds left in the folders of the projects.</summary>
    Source,

    /// <summary>The versions on the card.</summary>
    Card
}

/// <summary>Clearing what was published. It looks first, names everything in one question, and leaves alone what it can't be sure of. IIS is never touched.</summary>
public sealed partial class DeployElementViewModel
{
    private const int MaxNamed = 8;

    private CancellationTokenSource? _clearing;

    /// <param name="Name">What the question calls it.</param>
    /// <param name="Work">False when it was gone already.</param>
    private sealed record ClearStep(DeployProject Project, string Name, int Count, long Bytes, Func<CancellationToken, Task<bool>> Work);

    public bool CanClearPublished => _clearing is not null || WhyNotClear(Rows) is null;

    public string ClearTip => _clearing is not null ? "It is clearing. Click to stop it." : WhyNotClear(Rows) ?? "Deletes what was published, from the publish folder, the source folders or this card. It asks first.";

    public IReadOnlyList<ActionDescriptor> ClearChoices => ChoicesToClear(Rows);

    /// <param name="rows">All of the list, or one.</param>
    internal IReadOnlyList<ActionDescriptor> ChoicesToClear(IReadOnlyCollection<DeployRow> rows)
    {
        if (_clearing is { } running)
        {
            return [new ActionDescriptor("deploy.clear.stop", "Stop Clearing", new RelayCommand(running.Cancel)) { ToolTip = "What is cleared already stays cleared" }];
        }

        return new ActionList()
            .Add(Choice("folder", "From the Publish Folder…", ClearPlace.PublishFolder, 0, "The copies that Maswadda put there. A folder that you changed stays."))
            .Add(Choice("source", "From the Source Folders…", ClearPlace.Source, 1, "What builds left there, such as bin\\…\\publish and dist. It goes to the Recycle Bin, and the source stays."))
            .Add(Choice("card", "From This Card…", ClearPlace.Card, 2, "The stored versions. The one that IIS runs stays.")).Build();

        ActionDescriptor Choice(string id, string label, ClearPlace place, int order, string tip) => new($"deploy.clear.{id}", label, Act(() => ClearAsync(place, [.. rows]), "Clear Published"))
        {
            Group = ActionGroups.Danger, Order = order, IsDestructive = true, IsEnabled = WhyNotClear(rows, place) is null, ToolTip = WhyNotClear(rows, place) ?? tip
        };
    }

    /// <summary>Null when one of the places may have something; the disk itself is looked at after the click.</summary>
    internal string? WhyNotClear(IReadOnlyCollection<DeployRow> rows)
    {
        string?[] all = [.. Enum.GetValues<ClearPlace>().Select(p => WhyNotClear(rows, p))];
        return all.Contains(null) ? null
            : !CanUse || rows.Count == 0 || rows.All(r => r.WhyNotCleared is not null) || rows.Any(r => r.Project.Versions.Count > 0) ? all[^1]
            : "Nothing is published from here";
    }

    private string? WhyNotClear(IReadOnlyCollection<DeployRow> rows, ClearPlace place) =>
        !CanUse ? "The card can't be changed now"
        : rows.Count == 0 ? "There is no project in this list"
        : rows.All(r => r.WhyNotCleared is not null) ? rows.First().WhyNotCleared
        : place switch
        {
            ClearPlace.PublishFolder => Runs?.Folder is null ? "This Maswadda has no part that fills publish folders" : rows.All(r => r.FolderPath.Length == 0) ? "There is no publish folder" : null,
            ClearPlace.Source => Outputs is null ? "This Maswadda has no part that finds build output" : rows.All(r => !r.HasSource) ? "It was added published, so there is no source" : null,
            _ => rows.All(r => r.Project.Versions.Count == 0) ? "There is no version on this card" : rows.SelectMany(r => r.Project.Versions.Select(r.WhyNotDeleted)).ToArray() is var why && why.All(w => w is not null) ? why[0] : null
        };

    private ISourceOutputs? Outputs => GetAppService<ISourceOutputs>();

    internal async Task ClearAsync(ClearPlace place, IReadOnlyList<DeployRow> rows)
    {
        if (_clearing is not null || WhyNotClear(rows, place) is not null || Runs is not { } runs)
        {
            return;
        }

        using var stop = new CancellationTokenSource();
        _clearing = stop;
        NotifyClearing();
        Notice = null;
        try
        {
            List<string> stays = [.. rows.Where(r => r.WhyNotCleared is not null).Select(r => $"{r.Name}: {r.WhyNotCleared}")];
            DeployRow[] free = [.. rows.Where(r => r.WhyNotCleared is null)];
            List<ClearStep> steps = place == ClearPlace.Card ? VersionsOf(free, stays) : await LookAsync(place, free, stays, stop.Token);
            if (IsDisposed)
            {
                return;
            }

            if (steps.Count == 0)
            {
                Notice = $"{(place == ClearPlace.PublishFolder ? "Nothing of these projects is in the publish folder." : place == ClearPlace.Source ? "There is no build output in the source folders." : "No version was deleted.")}{Stays(stays, "\n")}";
                return;
            }

            (string title, string note, string yes) = QuestionFor(place, steps);
            string named = string.Join('\n', steps.Take(MaxNamed).Select(s => $"{s.Name} ({AiGuidance.FormatBytes(s.Bytes)})")) + (steps.Count > MaxNamed ? $"\n…and {steps.Count - MaxNamed} more" : string.Empty);
            if (!await ConfirmAsync(title, $"{named}{Stays(stays, "\n\n")}\n\n{note}", yes, DialogTone.Danger) || stop.IsCancellationRequested)
            {
                return;
            }

            List<ClearStep> cleared = [];
            foreach (IGrouping<Guid, ClearStep> project in steps.GroupBy(s => s.Project.Id))
            {
                if (!stop.IsCancellationRequested)
                {
                    await ClearProjectAsync(runs, [.. project], cleared, stays, stop.Token);
                }
            }

            if (!IsDisposed)
            {
                Notice = $"{(cleared.Count == 0 ? "Nothing was cleared." : $"Cleared {Sum(place, cleared)}{(place == ClearPlace.Source ? ", into the Recycle Bin" : string.Empty)}.")}{(stop.IsCancellationRequested ? " It was stopped, and the rest is still there." : string.Empty)}{Stays(stays, "\n")}";
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Notice = "Nothing was cleared.";
        }
        finally
        {
            _clearing = null;
            NotifyClearing();
        }
    }

    /// <summary>It is work of the project like a publish, so neither starts while the other goes on, and its row can stop it.</summary>
    private async Task ClearProjectAsync(DeployRuns runs, IReadOnlyList<ClearStep> steps, List<ClearStep> cleared, List<string> stays, CancellationToken stop)
    {
        DeployProject project = steps[0].Project;
        bool isStarted = false;
        await runs.RunAsync(project.Id, DeployState.Publishing, async (run, ct) =>
        {
            isStarted = true;
            using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, stop);
            try
            {
                foreach (ClearStep step in steps)
                {
                    either.Token.ThrowIfCancellationRequested();
                    ((IProgress<string>)runs.ReportTo(project.Id, run)).Report($"Clearing {step.Name}…");
                    try
                    {
                        if (await step.Work(either.Token).ConfigureAwait(false))
                        {
                            cleared.Add(step);
                        }
                    }
                    catch (Exception ex) when (ex is DeployException or IOException or UnauthorizedAccessException)
                    {
                        stays.Add($"{project.Name}: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) when (either.IsCancellationRequested)
            {
                if (!stop.IsCancellationRequested)
                {
                    stays.Add($"{project.Name}: It was stopped");
                }
            }
        }, isClearing: true);
        if (!isStarted)
        {
            stays.Add($"{project.Name}: It is busy");
        }
    }

    /// <summary>What is on the disk, one project after another in the background.</summary>
    private Task<List<ClearStep>> LookAsync(ClearPlace place, IReadOnlyList<DeployRow> rows, List<string> stays, CancellationToken ct)
    {
        (DeployProject Project, DeployFolder? Folder)[] projects = [.. rows.Select(r => (r.Project, FolderOf(r.Project)))];
        ILookup<string, Guid> bySource = ElementCore.Data.Projects.Where(p => p.Source.Length > 0).ToLookup(p => p.Source, p => p.Id, StringComparer.OrdinalIgnoreCase);
        (IPublishFolder? copies, ISourceOutputs? outputs, DeployRuns? runs) = (Runs?.Folder, Outputs, Runs);
        return Task.Run(async () =>
        {
            List<ClearStep> steps = [];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // a project can be on the card twice
            foreach ((DeployProject project, DeployFolder? folder) in projects)
            {
                ct.ThrowIfCancellationRequested();
                if (place == ClearPlace.PublishFolder)
                {
                    if (folder is not null && copies!.Look(folder.Root, folder.Name, project.Id, project.Source, ct) is { } copy)
                    {
                        Take(project, copy, stop => copies.RemoveAsync(folder.Root, folder.Name, project.Id, project.Source, stop));
                    }
                }
                else if (project.Source.Length > 0)
                {
                    try
                    {
                        foreach (ClearableFolder output in (await outputs!.FindAsync(project.Source, ct).ConfigureAwait(false)).Where(o => seen.Add(o.Path)))
                        {
                            Take(project, output, stop => bySource[project.Source].Any(p => p != project.Id && runs?.Find(p) is { IsOver: false })
                                ? throw new DeployException($"{output.Path} is just being built.") : outputs.RecycleAsync(project.Source, output.Path, stop));
                        }
                    }
                    catch (DeployException ex)
                    {
                        stays.Add($"{project.Name}: {ex.Message}");
                    }
                }
            }

            return steps;

            void Take(DeployProject project, ClearableFolder folder, Func<CancellationToken, Task<bool>> work)
            {
                if (folder.WhyStays is { } why)
                {
                    stays.Add($"{project.Name}: {why}");
                }
                else
                {
                    steps.Add(new ClearStep(project, folder.Path, folder.Files, folder.Bytes, work));
                }
            }
        }, ct);
    }

    private List<ClearStep> VersionsOf(IReadOnlyList<DeployRow> rows, List<string> stays)
    {
        List<ClearStep> steps = [];
        foreach (DeployRow row in rows)
        {
            DeployVersion[] go = [.. row.Project.Versions.Where(v => row.WhyNotDeleted(v) is null)];
            stays.AddRange(row.Project.Versions.Select(row.WhyNotDeleted).OfType<string>().Distinct().Select(why => $"{row.Name}: {why}"));
            if (go.Length > 0)
            {
                steps.Add(new ClearStep(row.Project, $"{row.Name}: {Several(go.Length, "version", "versions")}", go.Length, go.Sum(v => v.Bytes),
                    async ct =>
                    {
                        await DeleteVersionsAsync(row.Project, [.. go.Select(v => v.Id)], isInIis: false, ct).ConfigureAwait(false);
                        return true;
                    }));
            }
        }

        return steps;
    }

    /// <summary>Deletes the files of versions and takes them off the card in one undo step; also those before one that failed.</summary>
    /// <param name="isInIis">IIS has them too, and they go there as well.</param>
    internal async Task DeleteVersionsAsync(DeployProject project, IReadOnlyList<string> versions, bool isInIis, CancellationToken ct = default)
    {
        if (Runs is not { } runs)
        {
            return;
        }

        List<string> gone = [];
        try
        {
            foreach (string version in versions)
            {
                ct.ThrowIfCancellationRequested();
                if (isInIis && runs.Iis is { } iis)
                {
                    await iis.DeleteVersionAsync(project.Id, version, CancellationToken.None).ConfigureAwait(false);
                }

                if (runs.Files is { } files)
                {
                    await files.DeleteAsync(Id, project.Id, version, CancellationToken.None).ConfigureAwait(false);
                }

                gone.Add(version);
            }
        }
        finally
        {
            if (gone.Count > 0)
            {
                await runs.ChangeAsync(Id, $"Delete {(gone.Count == 1 ? "a version" : $"{gone.Count} versions")} of {project.Name}", core => gone.ForEach(v => core.RemoveVersion(project.Id, v)), CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static (string Title, string Note, string Yes) QuestionFor(ClearPlace place, IReadOnlyList<ClearStep> steps) => place switch
    {
        ClearPlace.PublishFolder => ($"Delete {Several(steps.Count, "publish folder", "publish folders")}?", "This can't be undone. The versions on the card stay, and IIS is not touched.", "Delete"),
        ClearPlace.Source => ($"Put {Several(steps.Count, "build folder", "build folders")} into the Recycle Bin?", "Only what builds made goes. The source, the versions on the card and IIS are not touched.", "Move to Recycle Bin"),
        _ => ($"Delete {Several(steps.Sum(s => s.Count), "version", "versions")} from this card?", "This can't be undone. IIS and the publish folder are not touched. To deploy again, publish first.", "Delete")
    };

    private static string Sum(ClearPlace place, IReadOnlyList<ClearStep> cleared) =>
        $"{(place == ClearPlace.Card ? Several(cleared.Sum(c => c.Count), "version", "versions") : place == ClearPlace.Source ? Several(cleared.Count, "build folder", "build folders") : Several(cleared.Count, "publish folder", "publish folders"))}, {AiGuidance.FormatBytes(cleared.Sum(c => c.Bytes))}";

    private static string Stays(IReadOnlyList<string> stays, string gap) => stays.Count == 0 ? string.Empty
        : $"{gap}Stays:\n{string.Join('\n', stays.Take(MaxNamed))}{(stays.Count > MaxNamed ? $"\n…and {stays.Count - MaxNamed} more" : string.Empty)}";

    private static string Several(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    private void NotifyClearing() => Notify(nameof(CanClearPublished), nameof(ClearTip), nameof(ClearChoices));
}
