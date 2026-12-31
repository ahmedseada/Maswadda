using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>The environment variables of the card: their window, which scans only when the user opens it, and what a publish and a deploy take along.</summary>
public sealed partial class DeployElementViewModel
{
    private bool _showsVariables;

    /// <summary>Scans the published projects of the list and shows their variables.</summary>
    public ICommand VariablesCommand { get; private set; } = null!;

    /// <summary>Null when the window can be opened.</summary>
    internal string? WhyNotVariables => !CanUse ? "The card can't be changed now"
        : Variables is null ? "This Maswadda has no part that keeps environment variables"
        : _showsVariables ? "A window with the variables of this card is open"
        : null;

    /// <summary>Null when there is something to scan: the names are in the published files.</summary>
    internal string? WhyNotScan => WhyNotVariables ?? (Rows.Any(r => r.Newest is not null) ? null : "Publish an app first: its published files are scanned");

    public string ScanTip => WhyNotScan ?? "Looks into the published apps of this list for the environment variables that they read, and lists them with their values";

    protected override bool HasOwnContent => !ElementCore.IsCleared;

    private IDeployVariables? Variables => GetAppService<IDeployVariables>();

    protected override void ResetContent(DateTimeOffset now) => Model.UpdateText(DeployElementCore.Cleared(), now);

    private void MakeVariablesCommand() =>
        VariablesCommand = new AsyncRelayCommand(() => ShowVariablesAsync(null), () => WhyNotScan is null, ex => Report("Environment Variables", ex));

    /// <param name="project">Null for all projects of the list.</param>
    internal async Task ShowVariablesAsync(Guid? project)
    {
        if (WhyNotVariables is not null || Variables is not { } variables || Runs is not { } runs)
        {
            return;
        }

        _showsVariables = true;
        NotifyVariables();
        try
        {
            await variables.OpenAsync(CardOf(CurrentList.Id, runs), project);
        }
        finally
        {
            _showsVariables = false;
            NotifyVariables();
        }
    }

    /// <summary>For the build of a project, on any thread.</summary>
    private Task<IReadOnlyList<VariableChange>> BuildVariablesAsync(DeployProject project, DeployRuns runs, CancellationToken ct) =>
        Variables is { } variables ? variables.ForBuildAsync(CardOf(project.List, runs), project.Id, ct) : Task.FromResult<IReadOnlyList<VariableChange>>([]);

    /// <summary>For IIS, read when the new version is there. On any thread.</summary>
    private Task<IReadOnlyList<VariableChange>> DeployVariablesAsync(DeployProject project, DeployRuns runs, CancellationToken ct) =>
        Variables is { } variables ? variables.ForDeployAsync(CardOf(project.List, runs), project.Id, ct) : Task.FromResult<IReadOnlyList<VariableChange>>([]);

    /// <summary>Copies of projects have the variables of those they were made from.</summary>
    private Task CopyVariablesAsync(IReadOnlyDictionary<Guid, Guid> oldProjectOf, Guid? fromList = null, Guid? toList = null) =>
        Variables?.CopyProjectsAsync(Id, oldProjectOf, fromList is { } from ? DeployVariables.KeyOf(from) : null, toList is { } to ? DeployVariables.KeyOf(to) : null) ?? Task.CompletedTask;

    private DeployVariableCard CardOf(Guid list, DeployRuns runs) => new(Id, list, () => ElementCore, runs);

    private void NotifyVariables()
    {
        if (IsDisposed)
        {
            return;
        }

        Notify(nameof(ScanTip));
        RaiseCanExecute(VariablesCommand);
        foreach (DeployRow row in Rows)
        {
            row.UpdateVariables();
        }
    }
}
