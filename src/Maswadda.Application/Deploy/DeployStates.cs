using System.Collections.Concurrent;

namespace Maswadda.Application.Deploy;

/// <summary>
/// How the projects of the open Deploy cards are, as IIS last said. It is for the people a pad is shared with, who see names and states
/// and nothing else; it is only in memory, and a project nobody looks at has no state here.
/// </summary>
public static class DeployStates
{
    private static readonly ConcurrentDictionary<Guid, DeployState> Known = new();
    private static long _revision;

    /// <summary>Goes up with every change, so that a shared pad knows when to look again.</summary>
    public static long Revision => Interlocked.Read(ref _revision);

    public static DeployState? Of(Guid project) => Known.TryGetValue(project, out DeployState state) ? state : null;

    /// <param name="state">Null when it is not known any more.</param>
    public static void Set(Guid project, DeployState? state)
    {
        if (Of(project) == state)
        {
            return;
        }

        if (state is { } known)
        {
            Known[project] = known;
        }
        else
        {
            Known.TryRemove(project, out _);
        }

        Interlocked.Increment(ref _revision);
    }

    public static string WordFor(DeployState state) => state switch
    {
        DeployState.NotDeployed => "Not deployed",
        DeployState.Publishing => "Publishing",
        DeployState.Deploying => "Deploying",
        DeployState.Deployed => "Deployed",
        DeployState.Running => "Running",
        DeployState.Stopped => "Stopped",
        DeployState.FailedToStart => "Failed to start",
        _ => "Gone from IIS"
    };
}
