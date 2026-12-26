using System.Windows;
using Maswadda.Ai.Idrak.Mcp;
using Maswadda.App.ViewModels;
using Maswadda.Application.Mcp;
using Maswadda.Application.McpCards;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Mcp;

/// <summary>App-side MCP wiring: confirmation prompt, live board sync and the workbench panel.</summary>
public static class McpAppServices
{
    public static IServiceCollection AddMaswaddaMcpApp(this IServiceCollection services)
    {
        services.AddMaswaddaMcp();
        services.TryAddSingleton<McpBoardSync>();
        services.Replace(ServiceDescriptor.Singleton<IActiveBoardContext>(sp => sp.GetRequiredService<McpBoardSync>()));
        services.Replace(ServiceDescriptor.Singleton<IMcpConfirmationPrompt, DialogMcpConfirmationPrompt>());
        // maswadda_repo_command runs on the ONE shared sandbox (agent L's ProcessSandboxedCommandRunner) with the repo allowlist
        // (read-only git), and builds/tests run in an isolated workspace from the shared IIsolatedWorkspaceFactory.
        services.Replace(ServiceDescriptor.Singleton<IRepoCommandRunner>(sp => new IdrakRepoCommandRunner(
            new Maswadda.App.Validation.ProcessSandboxedCommandRunner(RepoCommandAllowlist.Create(), sp.GetService<ILogger<Maswadda.App.Validation.ProcessSandboxedCommandRunner>>()),
            sp.GetRequiredService<Maswadda.Application.Workspaces.IIsolatedWorkspaceFactory>())));
        services.TryAddSingleton<McpWorkbenchViewModel>();
        services.TryAddSingleton<IMcpToolCardRunner, McpToolCardRunner>();
        return services;
    }
}

/// <summary>Asks the user in Maswadda (the custom dialog, window brought to front) before an MCP client changes a board.</summary>
public sealed class DialogMcpConfirmationPrompt(IDialogService dialogs, IUiDeliveryBus bus) : IMcpConfirmationPrompt
{
    public async Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        bool approved = false;
        await bus.RunOnUiAsync(async () =>
        {
            if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } window)
            {
                if (window.WindowState == WindowState.Minimized)
                {
                    window.WindowState = WindowState.Normal;
                }

                window.Activate();
            }

            approved = await dialogs.ConfirmAsync(title, message, "Allow", "Deny", DialogTone.Warning);
        }, ct).ConfigureAwait(false);
        return approved;
    }
}

/// <summary>
/// Knows the open board (tools default to it) and reloads it when MCP tools, web research or the importer changed it
/// through the repositories, keeping the current pan and zoom. Bursts of changes are coalesced into one reload.
/// </summary>
public sealed class McpBoardSync : IActiveBoardContext, IDisposable
{
    private readonly BoardViewModel _board;
    private readonly BoardWorkspaceService _workspace;
    private readonly IUiDeliveryBus _bus;
    private readonly ILogger<McpBoardSync> _logger;
    private readonly IDisposable _subscription;
    private readonly HashSet<Guid> _pending = [];
    private bool _scheduled;

    public McpBoardSync(BoardViewModel board, BoardWorkspaceService workspace, IUiDeliveryBus bus, ILogger<McpBoardSync> logger)
    {
        _board = board;
        _workspace = workspace;
        _bus = bus;
        _logger = logger;
        _subscription = bus.Subscribe<BoardContentChangedMessage>(OnChanged);
    }

    public Guid? ActiveBoardId => _board.ActiveBoard?.Id;

    public void Dispose() => _subscription.Dispose();

    private void OnChanged(BoardContentChangedMessage message)
    {
        if (_board.ActiveBoard?.Id != message.BoardId)
        {
            return;
        }

        _pending.Add(message.BoardId);
        if (_scheduled)
        {
            return;
        }

        _scheduled = true;
        _ = ReloadSoonAsync();
    }

    private async Task ReloadSoonAsync()
    {
        try
        {
            await Task.Delay(150);
            _scheduled = false;
            Guid? target = _board.ActiveBoard?.Id;
            bool wanted = target is { } id && _pending.Contains(id);
            _pending.Clear();
            if (!wanted)
            {
                return;
            }

            await _board.CommitAllEditsAsync();
            BoardSnapshot? snapshot = await _workspace.LoadBoardAsync(target!.Value);
            if (snapshot is null || _board.ActiveBoard?.Id != target)
            {
                return;
            }

            (double panX, double panY, double zoom) = (_board.PanX, _board.PanY, _board.Zoom);
            _board.LoadSnapshot(snapshot);
            _board.ApplyViewport(panX, panY, zoom, persist: false);
        }
        catch (Exception ex)
        {
            _scheduled = false;
            _logger.LogWarning(ex, "Reloading the board after an MCP change failed.");
            _bus.Post(new BackgroundFaultMessage("MCP board sync", "The board changed through MCP but could not be reloaded; switch boards to refresh.", ex));
        }
    }
}
