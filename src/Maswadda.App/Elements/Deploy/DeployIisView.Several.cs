using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

public enum DeployIisAct
{
    Start,
    Stop,
    Recycle,
    Delete
}

/// <summary>Something that goes on in IIS, with a way to stop it.</summary>
public sealed class DeployIisWork : ObservableObject
{
    private readonly CancellationTokenSource _stop = new();
    private string _text;

    internal DeployIisWork(string text)
    {
        _text = text;
        CancelCommand = new RelayCommand(_stop.Cancel);
    }

    public string Text
    {
        get => _text;
        internal set => SetProperty(ref _text, value);
    }

    public ICommand CancelCommand { get; }

    internal CancellationToken Token => _stop.Token;

    internal bool IsOver { get; set; }
}

/// <summary>What is done with several lines at once, and what goes on.</summary>
public sealed partial class DeployIisView
{
    /// <summary>Quick work is not shown, so the lines don't jump.</summary>
    private static readonly TimeSpan ShownAfter = TimeSpan.FromMilliseconds(500);

    private IReadOnlyList<DeployIisRow> _selected = [];
    private object? _panel;

    /// <summary>What goes on for longer.</summary>
    public ObservableCollection<DeployIisWork> Works { get; } = [];

    /// <summary>More than one website or pool is chosen, so the buttons for them are there.</summary>
    public bool HasSeveral => _selected.Count > 1;

    public string SeveralText => $"{_selected.Count} selected";

    public ICommand StartSelectedCommand { get; private set; } = null!;

    public ICommand StopSelectedCommand { get; private set; } = null!;

    public ICommand RecycleSelectedCommand { get; private set; } = null!;

    public ICommand DeleteSelectedCommand { get; private set; } = null!;

    /// <summary>Lists the pools that nothing uses.</summary>
    public ICommand UnusedCommand { get; private set; } = null!;

    /// <summary>The list of unused pools, or what the logins said; null when neither is open.</summary>
    public object? Panel
    {
        get => _panel;
        internal set => SetProperty(ref _panel, value);
    }

    private IReadOnlyList<ActionDescriptor> SeveralChoices =>
    [
        new("iis.several.start", "Start", StartSelectedCommand) { Group = ActionGroups.Open, Order = 0 },
        new("iis.several.stop", "Stop", StopSelectedCommand) { Group = ActionGroups.Open, Order = 1 },
        new("iis.several.recycle", "Recycle", RecycleSelectedCommand) { Group = ActionGroups.Open, Order = 2, ToolTip = "Only pools are recycled" },
        new("iis.several.delete", "Delete…", DeleteSelectedCommand) { Group = ActionGroups.Danger, Order = 0, IsDestructive = true, IconKey = "IconTrash" }
    ];

    /// <summary>What the list has chosen. Headings and applications have no state of their own, so they don't count.</summary>
    public void Select(IEnumerable<DeployIisRow> rows)
    {
        _selected = [.. rows.Where(r => r.CanToggle)];
        OnPropertyChanged(nameof(HasSeveral));
        OnPropertyChanged(nameof(SeveralText));
        NotifySeveral();
    }

    /// <summary>The Delete key: for the chosen lines, never for the card.</summary>
    internal void DeleteSelected()
    {
        if (HasSeveral)
        {
            DeleteSelectedCommand.Execute(null);
        }
        else if (_selected is [var row])
        {
            row.BuildMenu().FirstOrDefault(a => a.Id == "iis.delete")?.TryExecute();
        }
    }

    private void MakeSeveralCommands()
    {
        StartSelectedCommand = Several(DeployIisAct.Start);
        StopSelectedCommand = Several(DeployIisAct.Stop);
        RecycleSelectedCommand = Several(DeployIisAct.Recycle);
        DeleteSelectedCommand = Several(DeployIisAct.Delete);
        UnusedCommand = new RelayCommand(ShowUnused, () => IsReady, ex => _card.Report("Unused Pools", ex));
        MakeLoginCommands();

        AsyncRelayCommand Several(DeployIisAct act) => new(() => ActAsync(_selected, act), () => _card.CanUse && _selected.Any(r => CanBe(r, act)), ex => _card.Report($"{act}", ex));
    }

    private void NotifySeveral() => NotifyCommands(StartSelectedCommand, StopSelectedCommand, RecycleSelectedCommand, DeleteSelectedCommand, UnusedCommand, CheckAllCommand);

    private bool CanBe(DeployIisRow row, DeployIisAct act) => row.CanToggle && !IsChanging(row) && act switch
    {
        DeployIisAct.Start => !row.IsUp,
        DeployIisAct.Stop => row.IsUp,
        DeployIisAct.Recycle => row is { IsPool: true, IsUp: true },
        _ => !row.IsPool || !IisPlaces.Same(row.Name, IisPlaces.DefaultPool)
    };

    /// <summary>One question for all of them, then one after the other. One that fails does not stop the rest.</summary>
    internal async Task ActAsync(IReadOnlyList<DeployIisRow> rows, DeployIisAct act)
    {
        if (_card.Runs?.Iis is not { } iis)
        {
            return;
        }

        // A website begins after its pool and goes before it.
        DeployIisRow[] can = [.. rows.Where(r => CanBe(r, act)).OrderBy(r => r.IsPool == (act != DeployIisAct.Start))];
        string[] sites = [.. can.Where(r => !r.IsPool).Select(r => r.Name)];
        DeployIisRow[] stay = act == DeployIisAct.Delete ? [.. can.Where(r => r.IsPool && UsesOf(r.Name).Any(u => !sites.Contains(u.Site.Name)))] : [];
        can = [.. can.Except(stay)];
        if (can.Length == 0)
        {
            _card.Say($"{Names(stay)} {(stay.Length == 1 ? "is" : "are")} still used.");
            return;
        }

        string title = $"{act} {(can.Length == 1 ? $"“{can[0].Name}”" : $"{can.Length} {(can.All(r => r.IsPool) ? "application pools" : sites.Length == can.Length ? "websites" : "websites and pools")}")}?";
        if (!await _card.ConfirmAsync(title, Question(can, stay, act), $"{act}", act == DeployIisAct.Delete ? DialogTone.Danger : DialogTone.Warning))
        {
            return;
        }

        await RunAsync($"{Doing($"{act}")}…", new DeployReach(sites, [.. can.Where(r => r.IsPool).Select(r => r.Name)], []), async work =>
        {
            List<string> failed = [];
            int done = 0;
            foreach (DeployIisRow row in can)
            {
                work.Text = $"{Doing($"{act}")} {row.Name}, {done + failed.Count + 1} of {can.Length}…";
                try
                {
                    work.Token.ThrowIfCancellationRequested();
                    await StepOf(iis, row, act, work.Token).ConfigureAwait(false);
                    done++;
                }
                catch (DeployException ex)
                {
                    failed.Add($"{row.Name}: {ex.Message}");
                }
                catch (OperationCanceledException) when (work.Token.IsCancellationRequested)
                {
                    throw new DeployException(string.Join(' ', failed.Prepend($"Cancelled after {done} of {can.Length}.")));
                }
            }

            if (failed.Count > 0)
            {
                throw new DeployException($"{done} of {can.Length} done. {string.Join(' ', failed.Take(3))}{(failed.Count > 3 ? $" And {failed.Count - 3} more failed." : string.Empty)}");
            }
        });
    }

    private string Question(IReadOnlyList<DeployIisRow> rows, IReadOnlyList<DeployIisRow> stay, DeployIisAct act)
    {
        DeployIisRow[] sites = [.. rows.Where(r => !r.IsPool)], pools = [.. rows.Where(r => r.IsPool)], others = [.. rows.Where(r => !r.IsOurs)];
        string[] touched = act == DeployIisAct.Start ? [] : [.. pools.SelectMany(p => UsesOf(p.Name)).Where(u => sites.All(s => s.Name != u.Site.Name)).Select(u => DeployIisLines.NameOf(u.Site.Name, u.Application.Path)).Distinct()];
        string[] inside = act == DeployIisAct.Delete ? [.. sites.SelectMany(s => SiteOf(s)?.Applications.Where(a => a.Path != "/").Select(a => s.Name + a.Path) ?? [])] : [];
        return string.Join("\n\n", new[]
        {
            sites.Length > 0 ? $"Websites: {Names(sites)}" : null,
            pools.Length > 0 ? $"Application pools: {Names(pools)}" : null,
            touched.Length > 0 ? $"Touched too: {Names(touched)}" : null,
            inside.Length > 0 ? $"They go with it: {Names(inside)}" : null,
            others.Length > 0 ? $"No Deploy card made: {Names(others)}" : null,
            stay.Count > 0 ? $"They stay, because something still uses them: {Names(stay)}" : null,
            act == DeployIisAct.Delete ? $"{(sites.Length > 0 ? "Folders stay on the disk. " : string.Empty)}This can't be undone." : null
        }.OfType<string>());
    }

    private static string Names(IReadOnlyList<DeployIisRow> rows) => Names([.. rows.Select(r => r.Name)]);

    private static string Names(string[] names) => $"{string.Join(", ", names.Take(12))}{(names.Length > 12 ? $" and {names.Length - 12} more" : string.Empty)}";

    private static Task StepOf(IIisManager iis, DeployIisRow row, DeployIisAct act, CancellationToken ct) => (act, row.IsPool) switch
    {
        (DeployIisAct.Start, true) => iis.StartPoolAsync(row.Name, ct),
        (DeployIisAct.Start, _) => iis.StartSiteAsync(row.Name, ct),
        (DeployIisAct.Stop, true) => iis.StopPoolAsync(row.Name, ct),
        (DeployIisAct.Stop, _) => iis.StopSiteAsync(row.Name, ct),
        (DeployIisAct.Recycle, _) => iis.RecyclePoolAsync(row.Name, ct),
        (_, true) => iis.DeletePoolAsync(row.Name, ct),
        _ => iis.DeleteSiteAsync(row.Name, ct)
    };

    private static string Doing(string verb) => verb switch
    {
        "Start" => "Starting",
        "Stop" => "Stopping",
        "Recycle" => "Recycling",
        _ => "Deleting"
    };

    /// <summary>Does it in the background. What takes longer is shown with a Cancel; what went wrong is said on the card.</summary>
    /// <returns>Whether it went well, to its end.</returns>
    private async Task<bool> RunAsync(string text, DeployReach reach, Func<DeployIisWork, Task> change)
    {
        var work = new DeployIisWork(text);
        _ = ShowLaterAsync(work);
        try
        {
            bool isStopped = false;
            return await _card.ActAsync(reach, async () =>
            {
                try
                {
                    await change(work).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (work.Token.IsCancellationRequested)
                {
                    isStopped = true; // by the user, and the helper has taken it back
                }
            }) && !isStopped;
        }
        finally
        {
            work.IsOver = true;
            Works.Remove(work);
        }
    }

    private async Task ShowLaterAsync(DeployIisWork work)
    {
        await Task.Delay(ShownAfter);
        if (!work.IsOver)
        {
            Works.Add(work);
        }
    }

    private void ShowUnused()
    {
        DeployIisRow[] unused = [.. _picture!.Pools.Where(p => !IisPlaces.Same(p.Name, IisPlaces.DefaultPool) && UsesOf(p.Name).Length == 0).Select(p => new DeployIisRow(this, Lines().Of(p)))];
        if (unused.Length == 0)
        {
            _card.Say("Every application pool is used.");
            return;
        }

        Panel = new DeployUnusedPools(this, unused);
    }
}
