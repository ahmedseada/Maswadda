using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Idrak.Abstraction.Generation;
using Idrak.Mcp;
using Idrak.Text.Generation;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak.Mcp implementation of <see cref="IMcpToolHubPort"/>: connects to configured external MCP servers
/// (stdio or HTTP) via <see cref="McpTools"/>, registers Idrak's built-in <see cref="WebTools.Fetch"/> tool,
/// and provides web search + filtering + LLM summarization.
/// </summary>
public sealed partial class IdrakMcpToolHubService : IMcpToolHubPort, IAsyncDisposable, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IAiTextAssistant _textAssistant;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakMcpToolHubService> _logger;

    private readonly HttpClient _http;
    private readonly IToolRegistry _localTools;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly List<McpToolSource> _connectedSources = [];
    private readonly Dictionary<string, (McpToolSource Source, string RemoteName)> _remoteToolIndex = new(StringComparer.OrdinalIgnoreCase);

    private string? _loadedConfigSignature;
    private bool _disposed;

    public IdrakMcpToolHubService(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IAiTextAssistant textAssistant,
        IOperationTracker operations,
        ILogger<IdrakMcpToolHubService> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _textAssistant = textAssistant ?? throw new ArgumentNullException(nameof(textAssistant));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Maswadda-Idrak/1.0");

        _localTools = ToolRegistry.Create()
            .Add(WebTools.Fetch(_http, static uri => uri.Scheme is "http" or "https", maxCharacters: 12000))
            .Build();
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> SearchWebAndSummarizeAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return AiResult<string>.Fail("Search query cannot be empty.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        string trimmedQuery = query.Trim();
        using IOperationHandle op = _operations.Begin("Idrak MCP Web Search", trimmedQuery, 10);
        try
        {
            await EnsureConnectedServersAsync(ct).ConfigureAwait(false);

            // Prefer a connected MCP server search tool when available.
            string? searchContent = await TrySearchViaConnectedMcpAsync(trimmedQuery, ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(searchContent))
            {
                op.Report(35, "Searching web");
                searchContent = await FetchDuckDuckGoDigestAsync(trimmedQuery, ct).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(searchContent))
            {
                op.Fail("No search results returned");
                return AiResult<string>.Fail($"No web search results found for '{trimmedQuery}'.");
            }

            op.Report(70, "Filtering & summarizing results");
            if (_modelLocator.FindChatModel() is not null)
            {
                AiResult<string> summary = await _textAssistant.SummarizeAsync(
                    [$"Search Query: {trimmedQuery}\n\nFiltered Web Findings:\n{searchContent}"],
                    ct).ConfigureAwait(false);

                if (summary.IsSuccess && !string.IsNullOrWhiteSpace(summary.Value))
                {
                    op.Complete("Web search summarized");
                    return AiResult<string>.Ok($"{summary.Value}\n\n---\nSources:\n{searchContent}");
                }
            }

            op.Complete("Web search digest ready");
            return AiResult<string>.Ok(searchContent);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Web search cancelled");
            return AiResult<string>.Fail("MCP web search was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak MCP SearchWebAndSummarizeAsync failed for '{Query}'.", trimmedQuery);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"MCP web search failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<string>>> ListConnectedToolsAsync(CancellationToken ct = default)
    {
        if (!_settingsService.Current.EnableAiFeatures)
        {
            return AiResult<IReadOnlyList<string>>.NotConfigured("Idrak");
        }

        using IOperationHandle op = _operations.Begin("Idrak MCP Tools", "Listing tools", 20);
        try
        {
            await EnsureConnectedServersAsync(ct).ConfigureAwait(false);

            var tools = new List<string>();
            foreach (ToolDefinition def in _localTools.Definitions)
            {
                tools.Add(def.Name);
            }

            await _connectGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                foreach (string name in _remoteToolIndex.Keys.Order(StringComparer.OrdinalIgnoreCase))
                {
                    tools.Add(name);
                }
            }
            finally
            {
                _connectGate.Release();
            }

            op.Complete($"{tools.Count} tool(s) available");
            return AiResult<IReadOnlyList<string>>.Ok(tools);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Tool listing cancelled");
            return AiResult<IReadOnlyList<string>>.Fail("Listing MCP tools was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak ListConnectedToolsAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<IReadOnlyList<string>>.Fail($"Failed to list MCP tools: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> InvokeToolAsync(
        string toolName,
        string argumentsJson,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return AiResult<string>.Fail("Tool name cannot be empty.");
        }

        if (!_settingsService.Current.EnableAiFeatures)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        using IOperationHandle op = _operations.Begin("Idrak MCP Invoke", toolName, 20);
        try
        {
            JsonObject args = ParseArguments(argumentsJson);

            if (_localTools.Definitions.Any(d => d.Name.Equals(toolName, StringComparison.OrdinalIgnoreCase)))
            {
                string canonical = _localTools.Definitions.First(d => d.Name.Equals(toolName, StringComparison.OrdinalIgnoreCase)).Name;
                ToolResult localResult = await _localTools.InvokeAsync(new ToolCall(canonical, args), ct).ConfigureAwait(false);
                if (localResult.Succeeded)
                {
                    op.Complete("Completed");
                    return AiResult<string>.Ok(localResult.Content);
                }

                op.Fail(localResult.Error ?? "Local tool failed");
                return AiResult<string>.Fail(localResult.Error ?? localResult.Content);
            }

            await EnsureConnectedServersAsync(ct).ConfigureAwait(false);

            (McpToolSource Source, string RemoteName) target;
            await _connectGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_remoteToolIndex.TryGetValue(toolName, out target))
                {
                    op.Fail($"Unknown tool '{toolName}'");
                    return AiResult<string>.Fail($"MCP tool '{toolName}' is not connected.");
                }
            }
            finally
            {
                _connectGate.Release();
            }

            op.Report(60, $"Calling {target.RemoteName}");
            string response = await target.Source.CallAsync(target.RemoteName, args, ct).ConfigureAwait(false);
            op.Complete("Completed");
            return AiResult<string>.Ok(response);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Tool call cancelled");
            return AiResult<string>.Fail($"MCP tool '{toolName}' call was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak InvokeToolAsync failed for {ToolName}.", toolName);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"MCP tool '{toolName}' failed: {ex.Message}");
        }
    }

    private async Task<string?> TrySearchViaConnectedMcpAsync(string query, CancellationToken ct)
    {
        (McpToolSource Source, string RemoteName)? searchTool = null;
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var kvp in _remoteToolIndex)
            {
                if (kvp.Key.Contains("search", StringComparison.OrdinalIgnoreCase))
                {
                    searchTool = kvp.Value;
                    break;
                }
            }
        }
        finally
        {
            _connectGate.Release();
        }

        if (searchTool is null)
        {
            return null;
        }

        try
        {
            var args = new JsonObject { ["query"] = query, ["q"] = query };
            return await searchTool.Value.Source.CallAsync(searchTool.Value.RemoteName, args, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Remote MCP search tool '{Tool}' failed; falling back to built-in web search.", searchTool.Value.RemoteName);
            return null;
        }
    }

    private async Task<string> FetchDuckDuckGoDigestAsync(string query, CancellationToken ct)
    {
        string url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}";
        string html = await _http.GetStringAsync(url, ct).ConfigureAwait(false);

        var results = new List<(string Title, string Url, string Snippet)>();
        MatchCollection links = DdgResultLinkRegex().Matches(html);
        MatchCollection snippets = DdgSnippetRegex().Matches(html);

        for (int i = 0; i < links.Count && results.Count < 5; i++)
        {
            string title = CleanHtml(links[i].Groups["title"].Value);
            string href = WebUtility.HtmlDecode(links[i].Groups["href"].Value);
            string snippet = i < snippets.Count ? CleanHtml(snippets[i].Groups["snippet"].Value) : string.Empty;

            if (!string.IsNullOrWhiteSpace(title))
            {
                results.Add((title, href, snippet));
            }
        }

        if (results.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        for (int i = 0; i < results.Count; i++)
        {
            var (title, href, snippet) = results[i];
            sb.Append($"{i + 1}. {title}");
            if (!string.IsNullOrWhiteSpace(href))
            {
                sb.Append($" ({href})");
            }

            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(snippet))
            {
                sb.Append("   ").AppendLine(snippet);
            }
        }

        return sb.ToString().Trim();
    }

    private async Task EnsureConnectedServersAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string? configPath = FindMcpConfigPath();
        string signature = configPath is not null && File.Exists(configPath)
            ? $"{configPath}|{File.GetLastWriteTimeUtc(configPath).Ticks}"
            : "none";

        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (string.Equals(_loadedConfigSignature, signature, StringComparison.Ordinal))
            {
                return;
            }

            await DisconnectAllLockedAsync().ConfigureAwait(false);
            _loadedConfigSignature = signature;

            if (configPath is null || !File.Exists(configPath))
            {
                return;
            }

            List<McpServerConfig> configs = ParseMcpConfigs(await File.ReadAllTextAsync(configPath, ct).ConfigureAwait(false));
            foreach (McpServerConfig server in configs)
            {
                try
                {
                    McpToolSource source = server.Endpoint is not null
                        ? await McpTools.ConnectHttpAsync(server.Endpoint, server.Token, ct).ConfigureAwait(false)
                        : await McpTools.ConnectStdioAsync(server.Command!, server.Arguments, ct).ConfigureAwait(false);

                    _connectedSources.Add(source);
                    IReadOnlyList<global::Idrak.Abstraction.Generation.Tool> serverTools = await source.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
                    string prefix = string.IsNullOrWhiteSpace(server.Name) ? source.ServerName ?? "mcp" : server.Name;

                    foreach (global::Idrak.Abstraction.Generation.Tool tool in serverTools)
                    {
                        string displayKey = $"{prefix}:{tool.Definition.Name}";
                        _remoteToolIndex[displayKey] = (source, tool.Definition.Name);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to connect MCP server '{ServerName}'.", server.Name);
                }
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private string? FindMcpConfigPath()
    {
        string inModels = Path.Combine(_modelLocator.GetModelsRootDirectory(), "mcp-servers.json");
        if (File.Exists(inModels))
        {
            return inModels;
        }

        string inAppData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Maswadda",
            "mcp-servers.json");

        return File.Exists(inAppData) ? inAppData : null;
    }

    private static List<McpServerConfig> ParseMcpConfigs(string json)
    {
        var list = new List<McpServerConfig>();
        JsonNode? root = JsonNode.Parse(json);
        if (root is JsonObject obj && obj["mcpServers"] is JsonObject servers)
        {
            foreach (var (name, node) in servers)
            {
                if (node is JsonObject entry && TryParseServerEntry(name, entry, out McpServerConfig? cfg))
                {
                    list.Add(cfg!);
                }
            }
        }
        else if (root is JsonArray arr)
        {
            foreach (JsonNode? node in arr)
            {
                if (node is JsonObject entry)
                {
                    string name = (string?)entry["name"] ?? $"server{list.Count + 1}";
                    if (TryParseServerEntry(name, entry, out McpServerConfig? cfg))
                    {
                        list.Add(cfg!);
                    }
                }
            }
        }

        return list;
    }

    private static bool TryParseServerEntry(string name, JsonObject entry, out McpServerConfig? config)
    {
        config = null;
        string? url = (string?)entry["url"] ?? (string?)entry["endpoint"];
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? endpoint))
        {
            config = new McpServerConfig(name, null, [], endpoint, (string?)entry["token"] ?? (string?)entry["bearerToken"]);
            return true;
        }

        string? command = (string?)entry["command"];
        if (!string.IsNullOrWhiteSpace(command))
        {
            List<string> args = entry["args"] is JsonArray arr
                ? arr.Select(a => (string?)a).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a!).ToList()
                : [];
            config = new McpServerConfig(name, command, args, null, null);
            return true;
        }

        return false;
    }

    private static JsonObject ParseArguments(string argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            return new JsonObject();
        }

        JsonNode? parsed = JsonNode.Parse(argumentsJson);
        return parsed as JsonObject
            ?? throw new JsonException("Tool arguments must be a valid JSON object.");
    }

    private static string CleanHtml(string raw)
    {
        string noTags = HtmlTagRegex().Replace(raw, " ");
        string decoded = WebUtility.HtmlDecode(noTags);
        string collapsed = CollapseWhitespaceRegex().Replace(decoded, " ").Trim();
        return collapsed.Length <= 600 ? collapsed : $"{collapsed[..597]}...";
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+")]
    private static partial System.Text.RegularExpressions.Regex CollapseWhitespaceRegex();

    private async Task DisconnectAllLockedAsync()
    {
        _remoteToolIndex.Clear();
        foreach (McpToolSource source in _connectedSources)
        {
            try
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error disposing MCP tool source.");
            }
        }

        _connectedSources.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _connectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisconnectAllLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _connectGate.Release();
            _connectGate.Dispose();
            _http.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private sealed record McpServerConfig(
        string Name,
        string? Command,
        IReadOnlyList<string> Arguments,
        Uri? Endpoint,
        string? Token);

    [GeneratedRegex(@"<a[^>]*class=""[^""]*result__a[^""]*""[^>]*href=""(?<href>[^""]*)""[^>]*>(?<title>.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex DdgResultLinkRegex();

    [GeneratedRegex(@"class=""[^""]*result__snippet[^""]*""[^>]*>(?<snippet>.*?)</(?:a|div|span)>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex DdgSnippetRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();
}
