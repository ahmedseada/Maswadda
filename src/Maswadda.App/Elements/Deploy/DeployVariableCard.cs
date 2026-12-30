using System.Runtime.ExceptionServices;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>
/// One list of a Deploy card, for its environment variables. It keeps to its list: the card can show another one while a window or a
/// deploy still works for this one.
/// </summary>
internal sealed class DeployVariableCard(Guid id, Guid list, Func<DeployElementCore> core, DeployRuns runs) : IVariableCard
{
    public Guid Id => id;

    public string List => DeployVariables.KeyOf(list);

    public IReadOnlyList<VariableProject> Projects => [.. core().ProjectsOf(list).Select(Of)];

    public bool IsConnected => runs.IsConnected;

    public IReadOnlyList<string> Websites => [.. (runs.Picture?.Sites ?? []).Where(s => s.State is IisRunState.Started or IisRunState.Starting).Select(s => s.Name)];

    public async Task ConnectAsync(CancellationToken ct)
    {
        await runs.ConnectAsync(ct).ConfigureAwait(false);
        await runs.RefreshAsync([], ct).ConfigureAwait(false); // what is installed
        if (!runs.IsConnected)
        {
            throw new DeployException("IIS is not connected.");
        }
    }

    public async Task<VariableResult> ChangeAsync(Guid project, Func<CancellationToken, Task<VariableResult>> change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (runs.Find(project) is { IsOver: false, State: DeployState.Deploying })
        {
            throw new DeployException("It is being deployed. Try again after that.");
        }

        VariableResult? result = null;
        ExceptionDispatchInfo? problem = null;
        try
        {
            await runs.ChangeAsync(DeployReach.OfProject(project, runs.InstalledOf(project)?.Target.Pool), async () =>
            {
                try
                {
                    result = await change(ct).ConfigureAwait(false);
                    runs.Keep(project, result.Status);
                }
                catch (DeployException ex)
                {
                    problem = ExceptionDispatchInfo.Capture(ex);
                }
            }, ct).ConfigureAwait(false);
        }
        catch (DeployException) when (result is not null)
        {
            // It is changed, and only the look after it failed. The card looks again by itself.
        }

        problem?.Throw();
        return result!;
    }

    private VariableProject Of(DeployProject project)
    {
        InstalledProject? installed = runs.InstalledOf(project.Id);
        string? version = project.Versions.FirstOrDefault(v => !runs.IsGone(id, project.Id, v.Id))?.Id;
        string? pool = (installed?.Target ?? project.Target)?.Pool;
        return new VariableProject(project.Id, project.Name, project.Kind, project.Source, version is null ? null : runs.FolderOf(id, project.Id, version), project.Environment,
            runs.IsConnected ? installed is not null : project.Target is not null, runs.Picture?.Pools.FirstOrDefault(p => pool is not null && IisPlaces.Same(p.Name, pool)));
    }
}
