using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Maswadda.Ai.Idrak.Mcp;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Import;
using Maswadda.Application.Mcp.Research;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Mcp;

/// <summary>One tool row of the server panel.</summary>
public sealed record McpToolRow(string Name, string Access, string Description, string Stats);

/// <summary>One external server row of the client hub.</summary>
public sealed record McpServerRow(
    string Name,
    string Transport,
    string Target,
    string Health,
    string Details,
    string? LastError);

/// <summary>One entry of the hub's activity log.</summary>
public sealed record McpHubCallRow(Guid Id, string What, string Details, string Status, string? Error, bool IsRunning);

/// <summary>
/// The MCP panel of the AI workbench: Maswadda's own server (start/stop, status, client config), the external client
/// hub with diagnostics and tool calls, web research into a summary + Link cluster, and the importer with the
/// model download.
/// </summary>
public sealed class McpWorkbenchViewModel : ObservableObject, IDisposable
{
    private const string BuiltInSearchLabel = "web_search (built-in, DuckDuckGo)";

    private readonly IMcpServerHost _server;
    private readonly IMcpClientHub _hub;
    private readonly McpActivityMonitor _monitor;
    private readonly McpToolCatalog _catalog;
    private readonly ISettingsService _settings;
    private readonly WebResearchService _research;
    private readonly RemoteImportService _importer;
    private readonly McpBoardService _boards;
    private readonly IClipboardPort _clipboard;
    private readonly IUiDeliveryBus _bus;
    private AnswerPreview? _researchLive;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<McpWorkbenchViewModel> _logger;
    private readonly IIdrakModelCatalogPort? _modelCatalog;
    private readonly IDisposable _progressSubscription;
    private bool _refreshQueued;

    private string _newServerInput = string.Empty;
    private string _newServerName = string.Empty;
    private string _newServerToken = string.Empty;
    private string? _legacyConfigPath;
    private IReadOnlyList<WebSearchHit>? _researchPages;
    private WebResearchResult? _researchPreview;
    private McpRemoteToolInfo? _selectedTool;
    private string _toolArgumentsJson = "{}";
    private string _toolOutput = string.Empty;
    private string? _selectedSearchTool;
    private string _researchQuery = string.Empty;
    private string _researchStatus = string.Empty;
    private string _importUrl = string.Empty;
    private string _importStatus = string.Empty;
    private ImportedDocument? _importPreview;
    private double _downloadProgress;
    private bool _isDownloading;
    private string _activityText = string.Empty;

    public McpWorkbenchViewModel(
        IMcpServerHost server,
        IMcpClientHub hub,
        McpActivityMonitor monitor,
        McpToolCatalog catalog,
        ISettingsService settings,
        WebResearchService research,
        RemoteImportService importer,
        McpBoardService boards,
        McpBoardSync boardSync,
        IClipboardPort clipboard,
        IUiDeliveryBus bus,
        INotificationCenter notifications,
        ILogger<McpWorkbenchViewModel> logger,
        IIdrakModelCatalogPort? modelCatalog = null,
        Maswadda.Infrastructure.Configuration.MaswaddaStorageOptions? storage = null,
        ViewModels.SettingsViewModel? settingsPage = null)
    {
        // The MCP switches live in ONE place, Settings › AI & Models › MCP; this panel shows them and links there.
        OpenMcpSettingsCommand = new RelayCommand(
            () => settingsPage?.OpenAt(nameof(Application.Models.AppSettings.McpServerStartWithApp)),
            () => settingsPage is not null);
        _server = server;
        _hub = hub;
        _monitor = monitor;
        _catalog = catalog;
        _settings = settings;
        _research = research;
        _importer = importer;
        _boards = boards;
        _clipboard = clipboard;
        _bus = bus;
        _notifications = notifications;
        _logger = logger;
        _modelCatalog = modelCatalog;
        GC.KeepAlive(boardSync);

        ToggleServerCommand = new AsyncRelayCommand(ToggleServerAsync, onError: Fault);
        CopyClaudeCodeConfigCommand = new RelayCommand(CopyClaudeCodeConfig, () => _server.Status.IsRunning, Fault);
        CopyStdioConfigCommand = new RelayCommand(CopyStdioConfig, () => _server.Status is { IsRunning: true, PipeName: not null }, Fault);
        RegenerateTokenCommand = new AsyncRelayCommand(RegenerateTokenAsync, onError: Fault);
        AddServerCommand = new AsyncRelayCommand(AddServerAsync, () => !string.IsNullOrWhiteSpace(NewServerInput), Fault);
        ProbeServerCommand = new AsyncRelayCommand<McpServerRow>(row => ProbeAsync(row?.Name), allowReentrancy: true, onError: Fault);
        ProbeAllCommand = new AsyncRelayCommand(ProbeAllAsync, () => _settings.Current.McpExternalServers.Count > 0, Fault);
        RemoveServerCommand = new AsyncRelayCommand<McpServerRow>(RemoveServerAsync, onError: Fault);
        InvokeToolCommand = new AsyncRelayCommand(InvokeToolAsync, () => SelectedTool is not null, Fault);
        DropToolOutputCommand = new AsyncRelayCommand(() => DropTextCardAsync(SelectedTool?.QualifiedName ?? "MCP result", ToolOutput), () => ToolOutput.Length > 0, Fault);
        SearchResearchCommand = new AsyncRelayCommand(SearchResearchAsync, () => !string.IsNullOrWhiteSpace(ResearchQuery), Fault);
        ReadResearchCommand = new AsyncRelayCommand(ReadResearchAsync, () => _researchPages is { Count: > 0 }, Fault);
        ApplyResearchCommand = new AsyncRelayCommand(ApplyResearchAsync, () => _researchPreview is not null, Fault);
        DiscardResearchCommand = new RelayCommand(DiscardResearch, () => _researchPages is not null || _researchPreview is not null, Fault);
        CancelHubCallCommand = new RelayCommand<McpHubCallRow>(row => { if (row is not null) { _hub.CancelCall(row.Id); } }, onError: Fault);
        ImportLegacyServersCommand = new AsyncRelayCommand(ImportLegacyServersAsync, () => _legacyConfigPath is not null, Fault);
        DiscardImportCommand = new RelayCommand(DiscardImport, () => _importPreview is not null, Fault);
        PreviewImportCommand = new AsyncRelayCommand(PreviewImportAsync, () => !string.IsNullOrWhiteSpace(ImportUrl), Fault);
        ApplyImportCommand = new AsyncRelayCommand(ApplyImportAsync, () => _importPreview is not null, Fault);
        DownloadModelCommand = new AsyncRelayCommand(DownloadModelAsync, () => CanDownloadModel, Fault);

        _server.StatusChanged += _ => QueueRefresh();
        _hub.Changed += QueueRefresh;
        _monitor.Changed += QueueRefresh;
        _progressSubscription = _bus.Subscribe<OperationProgressMessage>(OnOperationProgress);
        Refresh();

        if (_settings.Current.McpServerStartWithApp)
        {
            _ = StartServerOnLaunchAsync();
        }

        string? legacy = storage is null ? null : Path.Combine(storage.DataDirectory, "mcp-servers.json");
        _legacyConfigPath = legacy is not null && File.Exists(legacy) ? legacy : null;
    }

    public ObservableCollection<McpToolRow> ServedTools { get; } = [];
    public ObservableCollection<McpServerRow> ExternalServers { get; } = [];
    public ObservableCollection<McpRemoteToolInfo> HubTools { get; } = [];
    public ObservableCollection<string> SearchToolOptions { get; } = [];
    public ObservableCollection<McpHubCallRow> HubCalls { get; } = [];

    public ICommand ToggleServerCommand { get; }

    /// <summary>Opens Settings › AI &amp; Models › MCP (start with the app, write tools, confirmations, port).</summary>
    public ICommand OpenMcpSettingsCommand { get; }

    /// <summary>The MCP settings as one read-only line ("Starts with Maswadda: off · Write tools: allowed, asks first").</summary>
    public string SettingsSummary =>
        $"Starts with Maswadda: {(StartWithApp ? "on" : "off")} · Write tools: "
        + (!AllowWriteTools ? "off (read-only)" : ConfirmWriteTools ? "allowed, asks before each change" : "allowed without asking");
    public ICommand CopyClaudeCodeConfigCommand { get; }
    public ICommand CopyStdioConfigCommand { get; }
    public ICommand RegenerateTokenCommand { get; }
    /// <summary>The panel shows the servers and the box for a new one.</summary>
    public event Action? ServersAsked;

    public void AskForServers() => ServersAsked?.Invoke();

    public ICommand AddServerCommand { get; }
    public ICommand ProbeServerCommand { get; }
    public ICommand ProbeAllCommand { get; }
    public ICommand RemoveServerCommand { get; }
    public ICommand InvokeToolCommand { get; }
    public ICommand DropToolOutputCommand { get; }
    public ICommand SearchResearchCommand { get; }
    public ICommand ReadResearchCommand { get; }
    public ICommand ApplyResearchCommand { get; }
    public ICommand DiscardResearchCommand { get; }
    public ICommand CancelHubCallCommand { get; }
    public ICommand ImportLegacyServersCommand { get; }
    public ICommand DiscardImportCommand { get; }
    public ICommand PreviewImportCommand { get; }
    public ICommand ApplyImportCommand { get; }
    public ICommand DownloadModelCommand { get; }

    // ---------------------------------------------------------------- server

    public bool IsServerRunning => _server.Status.IsRunning;

    public string ServerButtonLabel => IsServerRunning ? "Stop server" : "Start server";

    public string ServerStatusText => _server.Status.IsRunning
        ? $"Running · {_server.Status.HttpEndpoint} · {_server.Status.ToolCount} tools · localhost only, token required"
        : _server.Status.Error is { } error ? $"Stopped — {error}" : "Stopped (off by default). Start it to let Claude Code or an IDE use your boards.";

    public string ActivityText
    {
        get => _activityText;
        private set => SetProperty(ref _activityText, value);
    }

    public bool StartWithApp
    {
        get => _settings.Current.McpServerStartWithApp;
        set => _ = SaveSettingAsync(s => s with { McpServerStartWithApp = value });
    }

    public bool AllowWriteTools
    {
        get => _settings.Current.McpAllowWriteTools;
        set => _ = SaveSettingAsync(s => s with { McpAllowWriteTools = value });
    }

    public bool ConfirmWriteTools
    {
        get => _settings.Current.McpConfirmWriteTools;
        set => _ = SaveSettingAsync(s => s with { McpConfirmWriteTools = value });
    }

    // ---------------------------------------------------------------- client hub

    public string NewServerInput
    {
        get => _newServerInput;
        set => SetProperty(ref _newServerInput, value, () => NotifyCommands(AddServerCommand));
    }

    public string NewServerName
    {
        get => _newServerName;
        set => SetProperty(ref _newServerName, value);
    }

    public string NewServerToken
    {
        get => _newServerToken;
        set => SetProperty(ref _newServerToken, value);
    }

    public bool HasExternalServers => ExternalServers.Count > 0;

    public McpRemoteToolInfo? SelectedTool
    {
        get => _selectedTool;
        set
        {
            if (SetProperty(ref _selectedTool, value))
            {
                ToolArgumentsJson = value is null ? "{}" : ArgumentSkeleton(value.InputSchemaJson);
                OnPropertyChanged(nameof(SelectedToolDescription));
                NotifyCommands(InvokeToolCommand);
            }
        }
    }

    public string SelectedToolDescription => SelectedTool?.Description ?? string.Empty;

    public string ToolArgumentsJson
    {
        get => _toolArgumentsJson;
        set => SetProperty(ref _toolArgumentsJson, value);
    }

    public string ToolOutput
    {
        get => _toolOutput;
        private set => SetProperty(ref _toolOutput, value, () => NotifyCommands(DropToolOutputCommand));
    }

    public string? SelectedSearchTool
    {
        get => _selectedSearchTool;
        set
        {
            if (SetProperty(ref _selectedSearchTool, value) && value is not null)
            {
                string? stored = value == BuiltInSearchLabel ? null : value;
                if (stored != _settings.Current.McpWebSearchTool)
                {
                    _ = SaveSettingAsync(s => s with { McpWebSearchTool = stored });
                }
            }
        }
    }

    // ---------------------------------------------------------------- research

    public string ResearchQuery
    {
        get => _researchQuery;
        set => SetProperty(ref _researchQuery, value, () => NotifyCommands(SearchResearchCommand));
    }

    public string ResearchStatus
    {
        get => _researchStatus;
        private set => SetProperty(ref _researchStatus, value);
    }

    /// <summary>The pages "Read & summarize" will fetch (shown before anything is fetched).</summary>
    public string ResearchPagesText => _researchPages is null ? string.Empty
        : "Will read:\n" + string.Join('\n', _researchPages.Select((p, i) => $"{i + 1}. {p.Title}\n    {WebUrlPolicy.Readable(p.Url)}"));

    /// <summary>The summary and the cards Apply will place.</summary>
    public string ResearchPreviewText => _researchPreview is null ? string.Empty
        : _researchPreview.Summary;

    /// <summary>The summary is Arabic, so it reads from the right.</summary>
    public bool IsResearchRightToLeft => TextDirectionRules.DetectRightToLeft(null, ResearchPreviewText);

    /// <summary>What Apply would place.</summary>
    public string ResearchCardsText => _researchPreview is null ? string.Empty
        : $"Apply adds: {WebResearchService.DescribeCards(_researchPreview)}";

    public bool HasLegacyConfig => _legacyConfigPath is not null;

    /// <summary>What Preview will request for the typed link (nothing is fetched until the click).</summary>
    public string ImportPlanText => ImportSource.TryParse(ImportUrl, out ImportSource? source, out _) && source is not null
        ? "Preview will fetch:\n" + string.Join('\n', RemoteImportService.PlannedRequests(source))
        : string.Empty;

    public string ImportCardsText => _importPreview is null ? string.Empty : "Apply adds:\n" + RemoteImportService.DescribeCards(_importPreview);

    // ---------------------------------------------------------------- importer

    public string ImportUrl
    {
        get => _importUrl;
        set => SetProperty(ref _importUrl, value, () =>
        {
            NotifyCommands(PreviewImportCommand);
            OnPropertyChanged(nameof(ImportPlanText));
        });
    }

    public string ImportStatus
    {
        get => _importStatus;
        private set => SetProperty(ref _importStatus, value);
    }

    public string ImportPreviewText => _importPreview is null
        ? string.Empty
        : $"{_importPreview.Title}\n{string.Join('\n', _importPreview.Facts.Take(8))}{(_importPreview.Files.Count > 0 ? $"\n{_importPreview.Files.Count} files" : string.Empty)}";

    public bool HasModelCandidate => _importPreview?.Model is not null;

    public string ModelSizeText => _importPreview?.Model is not { } model
        ? string.Empty
        : string.Join(" • ", new[]
        {
            model.ParameterCount is { } count ? $"{ImportParsers.FormatParameters(count)} parameters" : null,
            model.DownloadBytes is { } bytes ? ImportParsers.FormatBytes(bytes) : "size unknown",
            model.ChosenFile ?? model.Format
        }.OfType<string>());

    public bool CanDownloadModel => HasModelCandidate && !_isDownloading && _modelCatalog is not null;

    public double DownloadProgress
    {
        get => _downloadProgress;
        private set => SetProperty(ref _downloadProgress, value);
    }

    public bool IsDownloading
    {
        get => _isDownloading;
        private set
        {
            if (SetProperty(ref _isDownloading, value))
            {
                OnPropertyChanged(nameof(CanDownloadModel));
                NotifyCommands(DownloadModelCommand);
            }
        }
    }

    public void Dispose()
    {
        _hub.Changed -= QueueRefresh;
        _monitor.Changed -= QueueRefresh;
        _progressSubscription.Dispose();
    }

    /// <summary>The JSON a client pastes to reach the running server (Claude Code's .mcp.json).</summary>
    public string? ClaudeCodeConfig => _server.Status is { IsRunning: true, HttpEndpoint: { } endpoint, Token: { } token }
        ? McpClientConfig.ForClaudeCode(endpoint, token)
        : null;

    /// <summary>A stdio client's entry, through Maswadda.McpBridge next to the app.</summary>
    public string? StdioConfig
    {
        get
        {
            if (_server.Status is not { IsRunning: true, PipeName: { } pipe, Token: { } token })
            {
                return null;
            }

            string exe = Path.Combine(AppContext.BaseDirectory, "Maswadda.McpBridge.exe");
            string dll = Path.Combine(AppContext.BaseDirectory, "Maswadda.McpBridge.dll");
            return File.Exists(exe)
                ? McpClientConfig.ForStdioClient(exe, [], pipe, token)
                : McpClientConfig.ForStdioClient("dotnet", [dll], pipe, token);
        }
    }

    /// <summary>A JSON object with every property of the schema, placeholders by type, required ones first.</summary>
    public static string ArgumentSkeleton(string schemaJson)
    {
        try
        {
            if (JsonNode.Parse(schemaJson) is not JsonObject schema || schema["properties"] is not JsonObject properties)
            {
                return "{}";
            }

            HashSet<string> required = [.. (schema["required"] as JsonArray ?? []).Select(n => (string?)n).Where(n => n is not null).Select(n => n!)];
            var skeleton = new JsonObject();
            foreach ((string name, JsonNode? property) in properties.OrderByDescending(p => required.Contains(p.Key)))
            {
                skeleton[name] = (string?)property?["type"] switch
                {
                    "integer" or "number" => 0,
                    "boolean" => false,
                    "array" => new JsonArray(),
                    "object" => new JsonObject(),
                    _ => property?["enum"] is JsonArray { Count: > 0 } options ? options[0]!.DeepClone() : string.Empty
                };
            }

            return skeleton.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException)
        {
            return "{}";
        }
    }

    /// <summary>Reads "command args", a URL, or a pasted {"mcpServers": ...} JSON into server settings.</summary>
    public static IReadOnlyList<McpExternalServerSettings> ParseServerInput(string input, string? name, string? token, IEnumerable<string> taken)
    {
        string text = input.Trim();
        List<string> used = [.. taken];
        if (text.StartsWith('{') || text.StartsWith('['))
        {
            List<McpExternalServerSettings> parsed = [];
            foreach (McpExternalServerSettings server in McpClientConfig.ParseServers(text))
            {
                string unique = McpClientConfig.UniqueName(server.Name, used);
                used.Add(unique);
                parsed.Add(server with { Name = unique });
            }

            return parsed;
        }

        bool isUrl = Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https";
        List<string> words = SplitCommandLine(text);
        if (words.Count == 0)
        {
            return [];
        }

        string wanted = !string.IsNullOrWhiteSpace(name) ? name : isUrl ? uri!.Host : PackageName(words);
        string finalName = McpClientConfig.UniqueName(wanted, used);
        return
        [
            isUrl
                ? new McpExternalServerSettings { Name = finalName, Transport = McpExternalTransport.Http, Url = text, BearerToken = string.IsNullOrWhiteSpace(token) ? null : token.Trim() }
                : new McpExternalServerSettings { Name = finalName, Transport = McpExternalTransport.Stdio, Command = words[0], Arguments = [.. words.Skip(1)] }
        ];
    }

    /// <summary>A short name from a command line: the package or script it runs (@scope/server-x@1 → server-x), else the program.</summary>
    private static string PackageName(IReadOnlyList<string> words)
    {
        string target = words.Skip(1).FirstOrDefault(w => !w.StartsWith('-')) ?? words[0];
        string last = target.Replace('\\', '/').TrimEnd('/').Split('/')[^1];
        int version = last.Length > 1 ? last.IndexOf('@', 1) : -1;
        return Path.GetFileNameWithoutExtension(version > 0 ? last[..version] : last);
    }

    private static List<string> SplitCommandLine(string text)
    {
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    /// <summary>One-time import of the hand-written mcp-servers.json of earlier versions (servers stay off until probed).</summary>
    private async Task ImportLegacyServersAsync()
    {
        if (_legacyConfigPath is not { } path)
        {
            return;
        }

        try
        {

            IReadOnlyList<McpExternalServerSettings> servers = ParseServerInput(await File.ReadAllTextAsync(path), null, null, []);
            if (servers.Count == 0)
            {
                return;
            }

            await _settings.SaveAsync(_settings.Current with { McpExternalServers = [.. servers] });
            File.Move(path, path + ".imported", overwrite: true);
            _legacyConfigPath = null;
            OnPropertyChanged(nameof(HasLegacyConfig));
            NotifyCommands(ImportLegacyServersCommand);
            _notifications.Publish("MCP servers imported", $"{servers.Count} server(s) from mcp-servers.json are in the AI workbench hub. Nothing starts until you probe a server or call one of its tools.", ToastSeverity.Info, NotificationCategory.Feature);
            QueueRefresh();
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not import {Path}.", path);
        }
    }

    private async Task StartServerOnLaunchAsync()
    {
        McpServerStatus status = await _server.StartAsync();
        if (!status.IsRunning)
        {
            _notifications.Publish("MCP server", $"Maswadda's MCP server did not start: {status.Error}", ToastSeverity.Warning, NotificationCategory.Feature);
        }
    }

    private async Task ToggleServerAsync()
    {
        if (_server.Status.IsRunning)
        {
            await _server.StopAsync();
            _notifications.Publish("MCP server stopped", "MCP clients can no longer reach Maswadda.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        McpServerStatus status = await _server.StartAsync();
        if (status.IsRunning)
        {
            _notifications.Publish("MCP server running", $"{status.HttpEndpoint} — use Copy client config to connect Claude Code.", ToastSeverity.Success, NotificationCategory.Feature);
        }
        else
        {
            _notifications.Publish("MCP server", status.Error ?? "The server did not start.", ToastSeverity.Warning, NotificationCategory.Feature);
        }
    }

    private void CopyClaudeCodeConfig() => CopyConfig(ClaudeCodeConfig, "Claude Code .mcp.json entry copied. Paste it into your project's .mcp.json.");

    private void CopyStdioConfig() => CopyConfig(StdioConfig, "Stdio client config copied (it starts Maswadda.McpBridge, which relays to this app).");

    private void CopyConfig(string? config, string message)
    {
        if (config is null)
        {
            _notifications.Publish("MCP server", "Start the server first.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        _clipboard.SetText(config);
        _notifications.Publish("Client config copied", message, ToastSeverity.Success, NotificationCategory.Feature);
    }

    private async Task RegenerateTokenAsync()
    {
        bool wasRunning = _server.Status.IsRunning;
        if (wasRunning)
        {
            await _server.StopAsync();
        }

        await _settings.SaveAsync(_settings.Current with { McpServerToken = IdrakMcpServerHost.NewToken() });
        if (wasRunning)
        {
            await _server.StartAsync();
        }

        _notifications.Publish("New MCP token", "Old client configs stop working. Copy the client config again.", ToastSeverity.Info, NotificationCategory.Feature);
        Refresh();
    }

    private async Task AddServerAsync()
    {
        IReadOnlyList<McpExternalServerSettings> added = ParseServerInput(NewServerInput, NewServerName, NewServerToken,
            _settings.Current.McpExternalServers.Select(s => s.Name));
        if (added.Count == 0)
        {
            _notifications.Publish("Add MCP server", "Type a command (for example: npx -y @modelcontextprotocol/server-filesystem C:\\notes), an http(s) URL, or paste an mcpServers JSON.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        await _settings.SaveAsync(_settings.Current with { McpExternalServers = [.. _settings.Current.McpExternalServers, .. added] });
        NewServerInput = string.Empty;
        NewServerName = string.Empty;
        NewServerToken = string.Empty;
        Refresh();
        foreach (McpExternalServerSettings server in added)
        {
            await ProbeAsync(server.Name);
        }
    }

    private async Task ProbeAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        McpExternalServerState state = await _hub.ProbeAsync(name);
        Refresh();
        if (state.Health == McpServerHealth.Down)
        {
            _notifications.Publish($"MCP server '{name}'", state.LastError ?? "Unreachable.", ToastSeverity.Warning, NotificationCategory.Feature);
        }
    }

    private async Task ProbeAllAsync()
    {
        foreach (McpExternalServerSettings server in _settings.Current.McpExternalServers.ToList())
        {
            await ProbeAsync(server.Name);
        }
    }

    private async Task RemoveServerAsync(McpServerRow? row)
    {
        if (row is null)
        {
            return;
        }

        await _hub.DisconnectAsync(row.Name);
        await _settings.SaveAsync(_settings.Current with
        {
            McpExternalServers = [.. _settings.Current.McpExternalServers.Where(s => !s.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase))],
            McpWebSearchTool = _settings.Current.McpWebSearchTool?.StartsWith(row.Name + ":", StringComparison.OrdinalIgnoreCase) == true ? null : _settings.Current.McpWebSearchTool
        });
        Refresh();
    }

    private async Task InvokeToolAsync()
    {
        if (SelectedTool is not { } tool)
        {
            return;
        }

        JsonObject arguments;
        try
        {
            arguments = JsonNode.Parse(string.IsNullOrWhiteSpace(ToolArgumentsJson) ? "{}" : ToolArgumentsJson) as JsonObject ?? [];
        }
        catch (JsonException ex)
        {
            ToolOutput = $"Arguments are not valid JSON: {ex.Message}";
            return;
        }

        ToolOutput = "Running…";
        AiResult<string> result = await _hub.CallToolAsync(tool.QualifiedName, arguments);
        ToolOutput = result.IsSuccess ? Pretty(result.Value!) : $"Error: {result.Message}";
    }

    private async Task SearchResearchAsync()
    {
        DiscardResearch();
        ResearchStatus = "Searching…";
        try
        {
            _researchPages = await _research.SearchAsync(ResearchQuery);
            ResearchStatus = "Check the pages below, then Read & summarize (nothing else is fetched until you do).";
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            ResearchStatus = ex.Message;
        }

        NotifyResearch();
    }

    /// <summary>What the model writes now; null when it writes nothing.</summary>
    public AnswerPreview? ResearchLive
    {
        get => _researchLive;
        private set => SetProperty(ref _researchLive, value);
    }

    private async Task ReadResearchAsync()
    {
        if (_researchPages is not { Count: > 0 } pages)
        {
            return;
        }

        ResearchStatus = $"Reading {pages.Count} pages…";
        var live = new AnswerPreview(ResearchQuery, _bus, _ => { });
        ResearchLive = live;
        try
        {
            _researchPreview = await _research.ReadAndSummarizeAsync(ResearchQuery, pages, preview: live);
        }
        finally
        {
            live.Close();
            ResearchLive = null;
        }

        ResearchStatus = _researchPreview.SummarizedByModel ? "Preview ready. Apply places the cards; Discard drops them." : "Preview ready (digest: no local text model set up). Apply or Discard.";
        NotifyResearch();
    }

    private async Task ApplyResearchAsync()
    {
        if (_researchPreview is not { } preview)
        {
            return;
        }

        WebResearchCluster cluster = await _research.PlaceOnBoardAsync(preview, _boards.ActiveBoardId);
        DiscardResearch();
        ResearchStatus = $"Added a summary and {cluster.LinkCardIds.Count} Link cards.";
    }

    private void DiscardResearch()
    {
        _researchPages = null;
        _researchPreview = null;
        ResearchStatus = string.Empty;
        NotifyResearch();
    }

    private void NotifyResearch()
    {
        OnPropertyChanged(nameof(ResearchPagesText));
        OnPropertyChanged(nameof(ResearchPreviewText));
        OnPropertyChanged(nameof(IsResearchRightToLeft));
        OnPropertyChanged(nameof(ResearchCardsText));
        NotifyCommands(ReadResearchCommand, ApplyResearchCommand, DiscardResearchCommand);
    }

    private async Task PreviewImportAsync()
    {
        _importPreview = null;
        NotifyImport();
        if (!ImportSource.TryParse(ImportUrl, out ImportSource? source, out string? error))
        {
            ImportStatus = error ?? "Not a supported link.";
            return;
        }

        ImportStatus = $"Reading {source!.PageUrl}…";
        try
        {
            _importPreview = await _importer.FetchAsync(source);
            ImportStatus = "Preview ready. Apply places the cards on the open board; Discard drops them.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or HttpRequestException or TaskCanceledException)
        {
            ImportStatus = ex.Message;
        }

        NotifyImport();
    }

    private async Task ApplyImportAsync()
    {
        if (_importPreview is null)
        {
            return;
        }

        ImportPlacement placement = await _importer.PlaceOnBoardAsync(_importPreview, _boards.ActiveBoardId);
        ImportStatus = $"Imported '{_importPreview.Title}' as {placement.CardIds.Count} cards.";
    }

    private void DiscardImport()
    {
        _importPreview = null;
        ImportStatus = string.Empty;
        NotifyImport();
    }

    private async Task DownloadModelAsync()
    {
        if (_importPreview?.Model is not { } model || _modelCatalog is null)
        {
            return;
        }

        IsDownloading = true;
        DownloadProgress = 0;
        ImportStatus = $"Downloading {model.RepoId}…";
        try
        {
            AiResult<string> result = await _modelCatalog.FetchModelAsync(model.ChosenFile is { } file ? $"{model.RepoId}/{file}" : model.RepoId);
            ImportStatus = result.IsSuccess ? $"Downloaded to {result.Value}" : $"Download failed: {result.Message}";
            DownloadProgress = result.IsSuccess ? 100 : DownloadProgress;
        }
        finally
        {
            IsDownloading = false;
        }
    }

    private void OnOperationProgress(OperationProgressMessage message)
    {
        if (_isDownloading && message.Operation.Title == "Idrak Model Download" && message.Operation.ProgressPercent is { } percent)
        {
            DownloadProgress = percent;
            if (!string.IsNullOrWhiteSpace(message.Operation.Detail))
            {
                ImportStatus = message.Operation.Detail!;
            }
        }
    }

    private async Task DropTextCardAsync(string title, string text)
    {
        Guid boardId = (await _boards.ResolveBoardAsync(_boards.ActiveBoardId)).Id;
        (Domain.Entities.CanvasItem card, _) = await _boards.UpsertCardAsync(boardId, new CardUpsertRequest
        {
            Type = CanvasItemType.Code,
            CodeLanguage = LooksLikeJson(text) ? "json" : "markdown",
            Title = title,
            Text = text
        });
        _boards.NotifyChanged(boardId, "MCP tool output", [card.Id]);
    }

    private async Task SaveSettingAsync(Func<AppSettings, AppSettings> change)
    {
        try
        {
            await _settings.SaveAsync(change(_settings.Current));
            QueueRefresh();
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    private void QueueRefresh()
    {
        if (_refreshQueued)
        {
            return;
        }

        _refreshQueued = true;
        _ = _bus.RunOnUiAsync(() =>
        {
            _refreshQueued = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        McpActivitySnapshot activity = _monitor.Snapshot();
        Dictionary<string, McpToolStats> stats = activity.Tools.ToDictionary(t => t.Tool, StringComparer.Ordinal);
        Replace(ServedTools, _catalog.Tools.Select(t => new McpToolRow(
            t.Name,
            t.Access == McpToolAccess.Write ? "write" : "read",
            t.Description,
            stats.TryGetValue(t.Name, out McpToolStats? s)
                ? $"{s.Calls} calls · {s.Failures} failed · {s.Denied} denied · p50 {s.P50Ms:0.#} ms · p99 {s.P99Ms:0.#} ms"
                : "not called yet")));
        ActivityText = _server.Status.IsRunning
            ? $"Sessions {activity.ActiveSessions} open / {activity.TotalSessions} total · requests {activity.Requests} (p50 {activity.RequestP50Ms:0.#} ms, p99 {activity.RequestP99Ms:0.#} ms) · refused {activity.Refusals.Sum(r => r.Count)}"
              + (activity.RecentClients.Count > 0 ? $" · last client {activity.RecentClients[0]}" : string.Empty)
            : string.Empty;

        Replace(ExternalServers, _hub.Servers.Select(s => new McpServerRow(
            s.Settings.Name,
            s.Settings.Transport == McpExternalTransport.Http ? "http" : "stdio",
            s.Settings.Describe(),
            s.Health switch
            {
                McpServerHealth.Healthy => "● healthy",
                McpServerHealth.Degraded => "● slow",
                McpServerHealth.Down => "● down",
                _ => "○ not connected"
            },
            s.Health == McpServerHealth.NotConnected
                ? "not started: click Probe to connect"
                : $"{s.ToolCount} tools · ping {s.LastLatencyMs:0.#} ms · calls {s.Calls} (p50 {s.CallP50Ms:0.#} / p99 {s.CallP99Ms:0.#} ms) · errors {s.Errors}",
            s.LastError)));

        Replace(HubCalls, _hub.RecentCalls.Take(12).Select(c => new McpHubCallRow(
            c.Id,
            c.What,
            c.Details,
            c.State switch
            {
                McpHubCallState.Running => $"running since {c.StartedAt.ToLocalTime():HH:mm:ss}",
                McpHubCallState.Succeeded => $"done in {c.Duration?.TotalMilliseconds:0} ms",
                McpHubCallState.Cancelled => "cancelled",
                _ => $"failed after {c.Duration?.TotalMilliseconds:0} ms"
            },
            c.Error,
            c.State == McpHubCallState.Running)));

        string? selected = SelectedTool?.QualifiedName;
        Replace(HubTools, _hub.Tools);
        if (selected is not null && HubTools.FirstOrDefault(t => t.QualifiedName == selected) is { } same && !ReferenceEquals(same, _selectedTool))
        {
            _selectedTool = same;
            OnPropertyChanged(nameof(SelectedTool));
        }

        Replace(SearchToolOptions, [BuiltInSearchLabel, .. _hub.Tools.Where(t => t.Server != "built-in").Select(t => t.QualifiedName)]);
        string wantedSearch = _settings.Current.McpWebSearchTool ?? BuiltInSearchLabel;
        if (!SearchToolOptions.Contains(wantedSearch))
        {
            SearchToolOptions.Add(wantedSearch);
        }

        _selectedSearchTool = wantedSearch;
        OnPropertyChanged(nameof(SelectedSearchTool));
        OnPropertyChanged(nameof(IsServerRunning));
        OnPropertyChanged(nameof(ServerButtonLabel));
        OnPropertyChanged(nameof(ServerStatusText));
        OnPropertyChanged(nameof(StartWithApp));
        OnPropertyChanged(nameof(AllowWriteTools));
        OnPropertyChanged(nameof(ConfirmWriteTools));
        OnPropertyChanged(nameof(SettingsSummary));
        OnPropertyChanged(nameof(HasExternalServers));
        NotifyCommands(CopyClaudeCodeConfigCommand, CopyStdioConfigCommand, ProbeAllCommand);
    }

    private void NotifyImport()
    {
        OnPropertyChanged(nameof(ImportPreviewText));
        OnPropertyChanged(nameof(ImportCardsText));
        OnPropertyChanged(nameof(HasModelCandidate));
        OnPropertyChanged(nameof(ModelSizeText));
        OnPropertyChanged(nameof(CanDownloadModel));
        NotifyCommands(ApplyImportCommand, DiscardImportCommand, DownloadModelCommand);
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        List<T> list = [.. items];
        if (target.SequenceEqual(list))
        {
            return;
        }

        target.Clear();
        foreach (T item in list)
        {
            target.Add(item);
        }
    }

    private static bool LooksLikeJson(string text) => text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('[');

    private static string Pretty(string text)
    {
        if (!LooksLikeJson(text))
        {
            return text;
        }

        try
        {
            return JsonNode.Parse(text)?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? text;
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private void Fault(Exception ex)
    {
        _logger.LogError(ex, "MCP workbench action failed.");
        _notifications.Publish("MCP", ex.Message, ToastSeverity.Error, NotificationCategory.Feature);
    }
}
