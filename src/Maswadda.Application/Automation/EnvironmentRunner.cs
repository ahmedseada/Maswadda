using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>
/// Starts the services of an Environment card for a hook, as its Start button does; services that run already are left
/// alone. The event's text is not used. A card that shows all services of the computer does not run.
/// </summary>
public sealed class EnvironmentRunner(LauncherCatalog catalog, LauncherRunner launcher) : ICardRunner
{
    public CanvasItemType CardType => CanvasItemType.Environment;

    public async Task<string?> DescribeAsync(CanvasItem card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        await launcher.LoadAsync(ct).ConfigureAwait(false);
        if (Find(card) is not { } environment)
        {
            return null;
        }

        LauncherData data = catalog.Data;
        IEnumerable<string> lines = environment.Apps
            .Where(p => p.Run || p.OpenInIde)
            .Select(p => (Place: p, App: data.App(p.AppId)))
            .Where(p => p.App is not null)
            .Select(p => Describe(p.Place, p.App!, data));
        string text = string.Join('\n', lines);
        return text.Length == 0 ? null : text;
    }

    public async Task<CardRunResult> RunAsync(CanvasItem card, string? input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        await launcher.LoadAsync(ct).ConfigureAwait(false);
        if (Find(card) is not { } environment)
        {
            return CardRunResult.Failed("It has no services, or its environment is gone.");
        }

        LauncherLaunchResult result = await launcher.LaunchAsync(environment.Apps, card.BoardId, ct).ConfigureAwait(false);
        return result.Problems.Count > 0 ? CardRunResult.Failed(string.Join("; ", result.Problems)) : CardRunResult.Ok(result.Started == 0 ? "everything runs already" : $"{result.Started} started");
    }

    /// <summary>A copied card that was not opened yet has the services of the one it was copied from.</summary>
    private LauncherEnvironment? Find(CanvasItem card)
    {
        EnvironmentElementData shown = EnvironmentElementCore.Load(card.TextContent).Data;
        return catalog.Data.Environment(shown.EnvironmentId) ?? catalog.Data.Environment(shown.CopyOf);
    }

    /// <summary>All that decides what is started; the values of variables may be secret, so only their names.</summary>
    private static string Describe(LauncherEnvironmentApp place, LauncherApp app, LauncherData data)
    {
        string command = app.StartCommand.Length > 0 ? app.StartCommand : data.Type(app.TypeId)?.StartCommand ?? string.Empty;
        string run = place.Run ? $"Start {app.Name}: {string.Join(' ', new[] { command, app.Path, app.Arguments }.Where(p => p.Length > 0))}" : string.Empty;
        string ide = place.OpenInIde ? $"Open {app.Name} in {data.IdeOf(app)?.Name ?? "its editor"}" : string.Empty;
        string port = app.Port.Length > 0 ? $" (port {app.Port})" : string.Empty;
        string names = app.Variables.Count > 0 ? $" with {string.Join(", ", app.Variables.Select(v => v.Name))}" : string.Empty;
        return string.Join('\n', new[] { ide, run.Length == 0 ? run : run + port + names }.Where(p => p.Length > 0));
    }
}
