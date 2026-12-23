using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Import;
using Maswadda.Application.Mcp.Research;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Mcp;

/// <summary>Registers the MCP tool base, the tools, the server host, the client hub, web research and the importer.</summary>
public static class McpServiceCollectionExtensions
{
    /// <summary>Call after <c>AddMaswaddaIdrakAi</c> (it replaces the hub registration with one shared instance).</summary>
    public static IServiceCollection AddMaswaddaMcp(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<McpActivityMonitor>();
        services.TryAddSingleton<IMcpSessionGuard, McpSessionGuard>();
        services.TryAddSingleton(sp => new McpToolServices(
            sp.GetRequiredService<IMcpSessionGuard>(),
            sp.GetRequiredService<McpActivityMonitor>(),
            sp.GetService<ILoggerFactory>()));
        services.TryAddSingleton<McpBoardService>();
        services.TryAddSingleton<McpMediaTextService>();
        services.TryAddSingleton<IRepoCommandRunner, IdrakRepoCommandRunner>();
        services.TryAddSingleton<IModelTierPolicy, TinyModelTierPolicy>();

        // WAVE2-MERGE: bind IMediaProcessingPort / ITextUtilitiesPort to G's utility cores (TryAdd: a registration made
        // before this call wins). Until then media processing runs on the L1 ports and text utilities answer "unavailable".
        services.TryAddSingleton<IMediaProcessingPort, PortBackedMediaProcessing>();

        // The tools Maswadda serves (the client hub's web_fetch/web_search and the host itself are the other catalog entries).
        services.AddSingleton<IMcpTool, BoardTreeTool>();
        services.AddSingleton<IMcpTool, CardUpsertTool>();
        services.AddSingleton<IMcpTool, GraphConnectTool>();
        services.AddSingleton<IMcpTool, BoardExportTool>();
        services.AddSingleton<IMcpTool, SearchBoardsTool>();
        services.AddSingleton<IMcpTool, MediaOcrTool>();
        services.AddSingleton<IMcpTool, AudioTranscribeTool>();
        services.AddSingleton<IMcpTool, ModelTool>();
        services.AddSingleton<IMcpTool, StatusTool>();
        services.AddSingleton<IMcpTool, RepoCommandTool>();
        services.AddSingleton<IMcpTool, MediaProcessTool>();
        services.AddSingleton<IMcpTool, TextUtilsTool>();
        services.TryAddSingleton<McpToolCatalog>();
        services.TryAddSingleton<Func<McpToolCatalog>>(sp => () => sp.GetRequiredService<McpToolCatalog>());

        services.TryAddSingleton<IdrakMcpServerHost>();
        services.Replace(ServiceDescriptor.Singleton<IMcpServerHost>(sp => sp.GetRequiredService<IdrakMcpServerHost>()));

        services.TryAddSingleton<IdrakMcpToolHubService>();
        services.Replace(ServiceDescriptor.Singleton<IMcpToolHubPort>(sp => sp.GetRequiredService<IdrakMcpToolHubService>()));
        services.Replace(ServiceDescriptor.Singleton<IMcpClientHub>(sp => sp.GetRequiredService<IdrakMcpToolHubService>()));

        services.TryAddSingleton<WebResearchService>();
        services.TryAddSingleton(sp => new RemoteImportService(
            CreateImportHttpClient(),
            sp.GetRequiredService<McpBoardService>(),
            sp.GetService<IOperationTracker>()));

        // WAVE2-MERGE: E1 — register an ITextEmbeddingPort (the L3.08 embedder) so maswadda_model's embed mode works;
        // until then it answers "unavailable".
        return services;
    }

    private static HttpClient CreateImportHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Maswadda/1.0 (+local scratchpad importer)");
        return http;
    }
}
