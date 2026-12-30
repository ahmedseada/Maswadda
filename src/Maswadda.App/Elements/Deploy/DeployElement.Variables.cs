using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>The environment variables of the card: their window, and what a publish and a deploy take along.</summary>
public sealed partial class DeployElementViewModel
{
    /// <summary>A short look is over before anybody reads that it goes on.</summary>
    private static readonly TimeSpan SayAfter = TimeSpan.FromMilliseconds(400);

    private bool _showsVariables;
    private bool _asksVariables;

    /// <summary>The variables of all projects of the list.</summary>
    public ICommand VariablesCommand { get; private set; } = null!;

    /// <summary>Null when the window can be opened.</summary>
    internal string? WhyNotVariables => !CanUse ? "The card can't be changed now"
        : Variables is null ? "This Maswadda has no part that keeps environment variables"
        : _showsVariables || _asksVariables ? "A window with the variables of this card is open"
        : null;

    protected override bool HasOwnContent => !ElementCore.IsCleared;

    private IDeployVariables? Variables => GetAppService<IDeployVariables>();

    protected override void ResetContent(DateTimeOffset now) => Model.UpdateText(DeployElementCore.Cleared(), now);

    private void MakeVariablesCommand() =>
        VariablesCommand = new AsyncRelayCommand(() => ShowVariablesAsync(null), () => WhyNotVariables is null && Rows.Count > 0, ex => Report("Environment Variables", ex));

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

    /// <summary>
    /// Asks for what the projects need and do not have, once for all of them and before anything is published or changed in IIS.
    /// </summary>
    /// <returns>False when the user cancelled, so that nothing is done.</returns>
    private async Task<bool> AskVariablesAsync(params IReadOnlyList<DeployProject> projects)
    {
        if (projects.Count == 0 || Variables is not { } variables || Runs is not { } runs)
        {
            return true;
        }

        if (_asksVariables)
        {
            Notice = "Another deploy waits in the window with the environment variables. Answer it first.";
            return false;
        }

        const string Waits = "The environment variables come first…";
        _asksVariables = true;
        NotifyVariables();
        try
        {
            Task<IReadOnlyDictionary<Guid, IReadOnlyList<VariableChange>>?> asked = variables.BeforeDeployAsync(CardOf(projects[0].List, runs), [.. projects.Select(p => p.Id)]);
            if (await Task.WhenAny(asked, Task.Delay(SayAfter)) != asked)
            {
                Notice = Waits;
            }

            return await asked is not null && !IsDisposed && CanUse;
        }
        finally
        {
            _asksVariables = false;
            if (Notice == Waits)
            {
                Notice = null;
            }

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

        RaiseCanExecute(VariablesCommand);
        foreach (DeployRow row in Rows)
        {
            row.UpdateVariables();
        }
    }
}
