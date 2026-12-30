using System.Windows;
using Maswadda.App.AppWindows;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>The environment variables of Deploy cards: their window, and what a deploy and a build get.</summary>
/// <param name="show">Shows a window and ends when it is closed; tests answer in its place.</param>
public sealed class DeployVariableWindows(VariableSetter setter, Func<DeployVariablesViewModel, Task>? show = null) : IDeployVariables
{
    private readonly Func<DeployVariablesViewModel, Task> _show = show ?? ShowAsync;

    public Task OpenAsync(IVariableCard card, Guid? project = null) => _show(new DeployVariablesViewModel(card, setter, project));

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<VariableChange>>?> BeforeDeployAsync(IVariableCard card, IReadOnlyCollection<Guid> projects, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(projects);
        Guid[] apps = [.. card.Projects.Where(p => p.Kind == DeployKind.AspNetCore && projects.Contains(p.Id)).Select(p => p.Id)];
        if (apps.Length == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<VariableChange>>();
        }

        (DeployVariables variables, IReadOnlyList<SheetProject> read) = await setter.ReadAsync(card, apps, ct: ct);
        if ((await Task.Run(() => new VariableSheet(variables, card.List, read, setter.Windows).Asks(), ct)).Count > 0)
        {
            var asked = new DeployVariablesViewModel(card, setter, deploying: apps);
            await _show(asked);
            if (!asked.IsAccepted)
            {
                return null;
            }

            (variables, read) = await setter.ReadAsync(card, apps, read, ct);
        }

        return await Task.Run(() => apps.ToDictionary(id => id, id => setter.ChangesOf(variables, card.List, id, read.First(p => p.Project.Id == id).Found)), ct);
    }

    public Task<IReadOnlyList<VariableChange>> ForDeployAsync(IVariableCard card, Guid project, CancellationToken ct = default) => setter.ForDeployAsync(card, project, ct);

    public Task<IReadOnlyList<WishResult>> BringAsync(IVariableCard card, Guid project, CancellationToken ct = default) => setter.BringAsync(card, project, ct);

    public Task<IReadOnlyList<VariableChange>> ForBuildAsync(IVariableCard card, Guid project, CancellationToken ct = default) => setter.ForBuildAsync(card, project, ct);

    public Task CopyAsync(Guid from, Guid to, IReadOnlyDictionary<Guid, Guid> oldProjectOf, CancellationToken ct = default) => setter.CopyAsync(from, to, oldProjectOf, ct);

    public Task CopyProjectsAsync(Guid card, IReadOnlyDictionary<Guid, Guid> oldProjectOf, string? fromList = null, string? toList = null, CancellationToken ct = default) =>
        setter.CopyProjectsAsync(card, oldProjectOf, fromList, toList, ct);

    public Task KeepForAsync(Guid card, Guid project, Guid now, CancellationToken ct = default) => setter.KeepForAsync(card, project, now, ct);

    private static Task ShowAsync(DeployVariablesViewModel question)
    {
        var closed = new TaskCompletionSource();
        var window = new DeployVariablesWindow(question);
        if (AppWindowsHost.Front() is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }

        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        window.Activate();
        return closed.Task;
    }
}
