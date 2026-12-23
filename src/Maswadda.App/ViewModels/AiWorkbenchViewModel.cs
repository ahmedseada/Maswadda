using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Voice;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>
/// ViewModel powering the Idrak AI Workbench drawer: Scratchpad-to-Code pipeline,
/// Bullet Suggestions, FIM Code Scratch, MCP Web Search / Tool Hub, and Idrak.Data Model Fetcher.
/// Programmed strictly against <see cref="Maswadda.Application.Ports"/> AI contracts.
/// </summary>
public sealed class AiWorkbenchViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IAiCapabilities _aiCapabilities;
    private readonly IOperationTracker _operations;
    private readonly IClipboardPort _clipboard;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly BoardViewModel _board;
    private readonly SettingsViewModel _settings;
    private readonly ILogger<AiWorkbenchViewModel> _logger;
    private readonly IFillInTheMiddlePort? _fimPort;
    private readonly IBulletSuggestionPort? _bulletPort;
    private readonly IScratchpadToCodePipeline? _scratchpadPipeline;
    private readonly IMcpToolHubPort? _mcpHub;
    private readonly IIdrakModelCatalogPort? _modelCatalog;
    private readonly IModelLeaseManagerPort? _leaseManager;
    private readonly ISpatialConversationPort? _spatialConversation;
    private readonly IVoiceInputService? _voiceInput;

    private bool _isOpen;
    private string _mindMapPromptInput = string.Empty;
    private int _mindMapMaxNodes = 7;
    private string _mindMapStatusText = string.Empty;
    private bool _isLiveDictating;
    private string _liveDictationStatusText = "Idle";
    private string _liveDictationPreviewText = string.Empty;
    private string _ttsInputText = string.Empty;
    private CancellationTokenSource? _liveDictationCts;
    private IVoiceSession? _liveSession;
    private CodingIdeaOutputKind _selectedOutputKind = CodingIdeaOutputKind.CopyableCode;
    private string _targetStackHint = "C# / .NET 10";
    private string _pipelineOutput = string.Empty;
    private string _pipelineSummaryText = string.Empty;

    private string _bulletTitleInput = string.Empty;
    private string _bulletOutput = string.Empty;
    private string _fimPrefix = string.Empty;
    private string _fimSuffix = string.Empty;
    private string _fimLanguageHint = "csharp";
    private string _fimOutput = string.Empty;

    private string _mcpSearchQuery = string.Empty;
    private string _mcpOutput = string.Empty;
    private string? _selectedMcpTool;
    private string _mcpToolArgumentsJson = "{}";

    private string _modelRepoInput = "Qwen/Qwen2.5-Coder-1.5B-Instruct-GGUF";
    private int _disposed;

    public AiWorkbenchViewModel(
        ISettingsService settingsService,
        IAiCapabilities aiCapabilities,
        IOperationTracker operations,
        IClipboardPort clipboard,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        BoardViewModel board,
        SettingsViewModel settings,
        ILogger<AiWorkbenchViewModel> logger,
        IFillInTheMiddlePort? fimPort = null,
        IBulletSuggestionPort? bulletPort = null,
        IScratchpadToCodePipeline? scratchpadPipeline = null,
        IMcpToolHubPort? mcpHub = null,
        IIdrakModelCatalogPort? modelCatalog = null,
        IModelLeaseManagerPort? leaseManager = null,
        ISpatialConversationPort? spatialConversation = null,
        IVoiceInputService? voiceInput = null)
    {
        _settingsService = settingsService;
        _aiCapabilities = aiCapabilities;
        _operations = operations;
        _clipboard = clipboard;
        _deliveryBus = deliveryBus;
        _notifications = notifications;
        _board = board;
        _settings = settings;
        _logger = logger;
        _fimPort = fimPort;
        _bulletPort = bulletPort;
        _scratchpadPipeline = scratchpadPipeline;
        _mcpHub = mcpHub;
        _modelCatalog = modelCatalog;
        _leaseManager = leaseManager;
        _spatialConversation = spatialConversation;
        _voiceInput = voiceInput;

        ToggleDrawerCommand = new RelayCommand(ToggleDrawer, onError: ReportFault);
        CloseDrawerCommand = new RelayCommand(Close, onError: ReportFault);
        OpenAiSettingsCommand = new RelayCommand(() =>
        {
            IsOpen = false;
            _settings.Open();
        }, onError: ReportFault);

        RunScratchpadPipelineCommand = new AsyncRelayCommand(RunScratchpadPipelineAsync, onError: ReportFault);
        CopyPipelineOutputCommand = new RelayCommand(() => CopyToClipboard(PipelineOutput, "Generated code/prompt"), () => !string.IsNullOrWhiteSpace(PipelineOutput), ReportFault);
        DropPipelineOutputAsCardCommand = new AsyncRelayCommand(() => DropCardAsync($"Idrak ({SelectedOutputKind})", PipelineOutput), () => !string.IsNullOrWhiteSpace(PipelineOutput), ReportFault);

        SuggestBulletsCommand = new AsyncRelayCommand(SuggestBulletsAsync, onError: ReportFault);
        DropBulletCardCommand = new AsyncRelayCommand(() => DropCardAsync(string.IsNullOrWhiteSpace(BulletTitleInput) ? "Suggested Bullets" : BulletTitleInput, BulletOutput), () => !string.IsNullOrWhiteSpace(BulletOutput), ReportFault);

        RunFimCompleteCommand = new AsyncRelayCommand(RunFimCompleteAsync, onError: ReportFault);
        CopyFimOutputCommand = new RelayCommand(() => CopyToClipboard(FimOutput, "FIM completion"), () => !string.IsNullOrWhiteSpace(FimOutput), ReportFault);
        DropFimAsCardCommand = new AsyncRelayCommand(() => DropCardAsync("FIM Code Snippet", FimOutput), () => !string.IsNullOrWhiteSpace(FimOutput), ReportFault);

        RunMcpSearchCommand = new AsyncRelayCommand(RunMcpSearchAsync, onError: ReportFault);
        RefreshMcpToolsCommand = new AsyncRelayCommand(RefreshMcpToolsAsync, onError: ReportFault);
        InvokeMcpToolCommand = new AsyncRelayCommand(InvokeMcpToolAsync, () => !string.IsNullOrWhiteSpace(SelectedMcpTool), ReportFault);
        DropMcpOutputAsCardCommand = new AsyncRelayCommand(() => DropCardAsync(string.IsNullOrWhiteSpace(McpSearchQuery) ? "MCP Summary" : $"Web: {McpSearchQuery}", McpOutput), () => !string.IsNullOrWhiteSpace(McpOutput), ReportFault);

        RefreshLocalModelsCommand = new AsyncRelayCommand(RefreshLocalModelsAsync, onError: ReportFault);
        FetchModelCommand = new AsyncRelayCommand(FetchModelAsync, onError: ReportFault);
        UnloadIdleModelsCommand = new AsyncRelayCommand(UnloadIdleModelsAsync, onError: ReportFault);

        GenerateMindMapCommand = new AsyncRelayCommand(GenerateMindMapAsync, onError: ReportFault);
        ToggleLiveDictationCommand = new AsyncRelayCommand(ToggleLiveDictationAsync, onError: ReportFault);
        SpeakTextAsCardCommand = new AsyncRelayCommand(SpeakTextAsCardAsync, onError: ReportFault);

        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public IReadOnlyList<CodingIdeaOutputKind> OutputKinds { get; } =
        [CodingIdeaOutputKind.CopyableCode, CodingIdeaOutputKind.AgentPrompt];

    public ObservableCollection<string> ConnectedMcpTools { get; } = [];
    public ObservableCollection<string> LocalModels { get; } = [];

    public ICommand ToggleDrawerCommand { get; }
    public ICommand CloseDrawerCommand { get; }
    public ICommand OpenAiSettingsCommand { get; }
    public ICommand RunScratchpadPipelineCommand { get; }
    public ICommand CopyPipelineOutputCommand { get; }
    public ICommand DropPipelineOutputAsCardCommand { get; }
    public ICommand SuggestBulletsCommand { get; }
    public ICommand DropBulletCardCommand { get; }
    public ICommand RunFimCompleteCommand { get; }
    public ICommand CopyFimOutputCommand { get; }
    public ICommand DropFimAsCardCommand { get; }
    public ICommand RunMcpSearchCommand { get; }
    public ICommand RefreshMcpToolsCommand { get; }
    public ICommand InvokeMcpToolCommand { get; }
    public ICommand DropMcpOutputAsCardCommand { get; }
    public ICommand RefreshLocalModelsCommand { get; }
    public ICommand FetchModelCommand { get; }
    public ICommand UnloadIdleModelsCommand { get; }
    public ICommand GenerateMindMapCommand { get; }
    public ICommand ToggleLiveDictationCommand { get; }
    public ICommand SpeakTextAsCardCommand { get; }

    public string MindMapPromptInput
    {
        get => _mindMapPromptInput;
        set => SetProperty(ref _mindMapPromptInput, value);
    }

    public int MindMapMaxNodes
    {
        get => _mindMapMaxNodes;
        set => SetProperty(ref _mindMapMaxNodes, Math.Clamp(value, 2, 16));
    }

    public string MindMapStatusText
    {
        get => _mindMapStatusText;
        private set => SetProperty(ref _mindMapStatusText, value);
    }

    public bool IsLiveDictating
    {
        get => _isLiveDictating;
        private set
        {
            if (SetProperty(ref _isLiveDictating, value))
            {
                OnPropertyChanged(nameof(LiveDictationButtonLabel));
            }
        }
    }

    public string LiveDictationButtonLabel => IsLiveDictating ? "■ Stop Dictation" : "🎙 Start Live Dictation";

    public string LiveDictationStatusText
    {
        get => _liveDictationStatusText;
        private set => SetProperty(ref _liveDictationStatusText, value);
    }

    public string LiveDictationPreviewText
    {
        get => _liveDictationPreviewText;
        private set => SetProperty(ref _liveDictationPreviewText, value);
    }

    public string TtsInputText
    {
        get => _ttsInputText;
        set => SetProperty(ref _ttsInputText, value);
    }

    public bool EnableSpeculativeDecoding
    {
        get => _settingsService.Current.EnableSpeculativeDecoding;
        set
        {
            if (_settingsService.Current.EnableSpeculativeDecoding != value)
            {
                _ = ToggleSpeculativeDecodingAsync(value);
            }
        }
    }

    public string LoadedLeaseSummary
    {
        get
        {
            if (_leaseManager is null)
            {
                return "0 active leases";
            }

            IReadOnlyList<LoadedModelLeaseInfo> leases = _leaseManager.GetLoadedModels();
            return leases.Count == 0
                ? "0 active leases"
                : $"{leases.Count} cached ({leases.Count(l => l.IsPinnedWarm)} warm)";
        }
    }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value) && value)
            {
                RefreshStatusProperties();
            }
        }
    }

    public bool IsAiEnabled => _settingsService.Current.EnableAiFeatures;
    public bool IsAiDisabled => !IsAiEnabled;
    public bool IsAiConfigured => _aiCapabilities.IsConfigured;

    public string StatusBannerText => !IsAiEnabled
        ? "Idrak AI is currently disabled in Settings."
        : IsAiConfigured
            ? $"{_aiCapabilities.ProviderName} Runtime Ready"
            : $"{_aiCapabilities.ProviderName} enabled • awaiting local models / runtime wiring";

    public CodingIdeaOutputKind SelectedOutputKind
    {
        get => _selectedOutputKind;
        set => SetProperty(ref _selectedOutputKind, value);
    }

    public string TargetStackHint
    {
        get => _targetStackHint;
        set => SetProperty(ref _targetStackHint, value);
    }

    public string PipelineOutput
    {
        get => _pipelineOutput;
        set
        {
            if (SetProperty(ref _pipelineOutput, value))
            {
                ((RelayCommand)CopyPipelineOutputCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)DropPipelineOutputAsCardCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string PipelineSummaryText
    {
        get => _pipelineSummaryText;
        set => SetProperty(ref _pipelineSummaryText, value);
    }

    public string BulletTitleInput
    {
        get => _bulletTitleInput;
        set => SetProperty(ref _bulletTitleInput, value);
    }

    public string BulletOutput
    {
        get => _bulletOutput;
        set
        {
            if (SetProperty(ref _bulletOutput, value))
            {
                ((AsyncRelayCommand)DropBulletCardCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string FimPrefix
    {
        get => _fimPrefix;
        set => SetProperty(ref _fimPrefix, value);
    }

    public string FimSuffix
    {
        get => _fimSuffix;
        set => SetProperty(ref _fimSuffix, value);
    }

    public string FimLanguageHint
    {
        get => _fimLanguageHint;
        set => SetProperty(ref _fimLanguageHint, value);
    }

    public string FimOutput
    {
        get => _fimOutput;
        set
        {
            if (SetProperty(ref _fimOutput, value))
            {
                ((RelayCommand)CopyFimOutputCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)DropFimAsCardCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string McpSearchQuery
    {
        get => _mcpSearchQuery;
        set => SetProperty(ref _mcpSearchQuery, value);
    }

    public string McpOutput
    {
        get => _mcpOutput;
        set
        {
            if (SetProperty(ref _mcpOutput, value))
            {
                ((AsyncRelayCommand)DropMcpOutputAsCardCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string? SelectedMcpTool
    {
        get => _selectedMcpTool;
        set
        {
            if (SetProperty(ref _selectedMcpTool, value))
            {
                ((AsyncRelayCommand)InvokeMcpToolCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string McpToolArgumentsJson
    {
        get => _mcpToolArgumentsJson;
        set => SetProperty(ref _mcpToolArgumentsJson, value);
    }

    public string ModelRepoInput
    {
        get => _modelRepoInput;
        set => SetProperty(ref _modelRepoInput, value);
    }

    public void ToggleDrawer() => IsOpen = !IsOpen;
    public void Close() => IsOpen = false;

    private async Task RunScratchpadPipelineAsync()
    {
        if (!EnsureAiEnabled() || _board.ActiveBoard is null)
        {
            return;
        }

        if (_scratchpadPipeline is null)
        {
            PublishNotConfigured("Scratchpad → Code Pipeline");
            return;
        }

        Guid boardId = _board.ActiveBoard.Id;
        List<Guid> targetIds = _board.GetSelectedItems().Select(i => i.Id).ToList();
        if (targetIds.Count == 0)
        {
            targetIds = _board.Items.Select(i => i.Id).ToList();
        }

        if (targetIds.Count == 0)
        {
            _notifications.Publish("Board Empty", "Add or select at least one card before converting to code/prompt.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        CodingIdeaOutputKind kind = SelectedOutputKind;
        string? hint = string.IsNullOrWhiteSpace(TargetStackHint) ? null : TargetStackHint.Trim();

        using IOperationHandle op = _operations.Begin("Scratchpad → Code (Idrak)", $"Processing {targetIds.Count} card(s)");
        AiResult<CodingIdeaPipelineResult> result = await Task.Run(() =>
            _scratchpadPipeline.ConvertBoardSelectionAsync(boardId, targetIds, kind, hint)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (result.IsSuccess)
            {
                CodingIdeaPipelineResult data = result.Value!;
                PipelineOutput = data.GeneratedOutput;
                PipelineSummaryText = $"OCR: {data.ExtractedImageTexts.Count} • Audio: {data.TranscribedAudioTexts.Count} • Bullets: {data.SummaryBullets.Count}";
                op.Complete("Generated output");
                _notifications.Publish("Idrak Pipeline Complete", $"Converted {targetIds.Count} card(s) to {kind}.", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "Pipeline unavailable");
                PublishAiResultFailure("Scratchpad → Code", result);
            }
        });
    }

    private async Task SuggestBulletsAsync()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(BulletTitleInput))
        {
            _notifications.Publish("Title Required", "Enter a topic or card title for bullet suggestions.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        if (_bulletPort is null)
        {
            PublishNotConfigured("Bullet Suggestions");
            return;
        }

        string title = BulletTitleInput.Trim();
        using IOperationHandle op = _operations.Begin("Suggesting bullets (Idrak)", title);
        AiResult<IReadOnlyList<string>> result = await Task.Run(() => _bulletPort.SuggestBulletsAsync(title)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (result.IsSuccess)
            {
                BulletOutput = string.Join(Environment.NewLine, result.Value!.Select(b => b.StartsWith('•') || b.StartsWith('-') ? b : $"• {b}"));
                op.Complete($"{result.Value!.Count} bullet(s)");
            }
            else
            {
                op.Fail(result.Message ?? "Bullet suggestion failed");
                PublishAiResultFailure("Bullet Suggestions", result);
            }
        });
    }

    private async Task RunFimCompleteAsync()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        if (_fimPort is null)
        {
            PublishNotConfigured("FIM Code Scratch");
            return;
        }

        string prefix = FimPrefix;
        string suffix = FimSuffix;
        string? lang = string.IsNullOrWhiteSpace(FimLanguageHint) ? null : FimLanguageHint.Trim();

        using IOperationHandle op = _operations.Begin("FIM completion (Idrak)", lang ?? "code");
        AiResult<string> result = await Task.Run(() => _fimPort.CompleteMiddleAsync(prefix, suffix, lang)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (result.IsSuccess)
            {
                FimOutput = $"{prefix}{result.Value}{suffix}";
                op.Complete("Completion ready");
            }
            else
            {
                op.Fail(result.Message ?? "FIM failed");
                PublishAiResultFailure("FIM Code Scratch", result);
            }
        });
    }

    private async Task RunMcpSearchAsync()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(McpSearchQuery))
        {
            _notifications.Publish("Query Required", "Enter a search query for Idrak MCP web search.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        if (_mcpHub is null)
        {
            PublishNotConfigured("MCP Web Search");
            return;
        }

        string query = McpSearchQuery.Trim();
        using IOperationHandle op = _operations.Begin("MCP Web Search (Idrak)", query);
        AiResult<string> result = await Task.Run(() => _mcpHub.SearchWebAndSummarizeAsync(query)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (result.IsSuccess)
            {
                McpOutput = result.Value!;
                op.Complete("Summary received");
            }
            else
            {
                op.Fail(result.Message ?? "MCP search failed");
                PublishAiResultFailure("MCP Web Search", result);
            }
        });
    }

    private async Task RefreshMcpToolsAsync()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        if (_mcpHub is null)
        {
            PublishNotConfigured("MCP Tool Hub");
            return;
        }

        using IOperationHandle op = _operations.Begin("Listing MCP tools", "Querying connected servers");
        AiResult<IReadOnlyList<string>> result = await Task.Run(() => _mcpHub.ListConnectedToolsAsync()).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (result.IsSuccess)
            {
                ConnectedMcpTools.Clear();
                foreach (string tool in result.Value!)
                {
                    ConnectedMcpTools.Add(tool);
                }

                SelectedMcpTool = ConnectedMcpTools.FirstOrDefault();
                op.Complete($"{ConnectedMcpTools.Count} tool(s)");
            }
            else
            {
                op.Fail(result.Message ?? "Could not list MCP tools");
                PublishAiResultFailure("MCP Tool Hub", result);
            }
        });
    }

    private async Task InvokeMcpToolAsync()
    {
        if (!EnsureAiEnabled() || string.IsNullOrWhiteSpace(SelectedMcpTool))
        {
            return;
        }

        if (_mcpHub is null)
        {
            PublishNotConfigured("MCP Tool Hub");
            return;
        }

        string tool = SelectedMcpTool;
        string args = string.IsNullOrWhiteSpace(McpToolArgumentsJson) ? "{}" : McpToolArgumentsJson;

        using IOperationHandle op = _operations.Begin("Invoking MCP tool", tool);
        AiResult<string> result = await Task.Run(() => _mcpHub.InvokeToolAsync(tool, args)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (result.IsSuccess)
            {
                McpOutput = result.Value!;
                op.Complete($"Completed {tool}");
            }
            else
            {
                op.Fail(result.Message ?? "Tool invocation failed");
                PublishAiResultFailure($"MCP Tool ({tool})", result);
            }
        });
    }

    private async Task RefreshLocalModelsAsync()
    {
        if (_modelCatalog is null)
        {
            PublishNotConfigured("Idrak.Data Model Catalog");
            return;
        }

        using IOperationHandle op = _operations.Begin("Scanning local Idrak models");
        AiResult<IReadOnlyList<string>> result = await Task.Run(() => _modelCatalog.ListLocalModelsAsync()).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (result.IsSuccess)
            {
                LocalModels.Clear();
                foreach (string model in result.Value!)
                {
                    LocalModels.Add(model);
                }

                op.Complete($"Found {LocalModels.Count} model(s)");
            }
            else
            {
                op.Fail(result.Message ?? "Model scan failed");
                PublishAiResultFailure("Idrak.Data Models", result);
            }
        });
    }

    private async Task FetchModelAsync()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ModelRepoInput))
        {
            _notifications.Publish("Model ID Required", "Enter a HuggingFace repo or Idrak model ID to fetch.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        if (_modelCatalog is null)
        {
            PublishNotConfigured("Idrak.Data Model Fetcher");
            return;
        }

        string repo = ModelRepoInput.Trim();
        using IOperationHandle op = _operations.Begin("Fetching Idrak model", repo);
        AiResult<string> result = await Task.Run(() => _modelCatalog.FetchModelAsync(repo)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                op.Complete("Model downloaded");
                _notifications.Publish("Model Ready", $"Fetched \"{repo}\".", ToastSeverity.Success, NotificationCategory.Update, result.Value);
                await RefreshLocalModelsAsync();
            }
            else
            {
                op.Fail(result.Message ?? "Model fetch failed");
                PublishAiResultFailure("Fetch Idrak Model", result);
            }
        });
    }

    private async Task DropCardAsync(string title, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        Point center = _board.GetViewportCenterWorld();
        await _board.CreateTextNoteWithContentAsync(center.X - 140, center.Y - 85, title, content);
        _notifications.Publish("Card Dropped", $"Added \"{title}\" onto the board.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private void CopyToClipboard(string content, string label)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        _clipboard.SetText(content);
        _notifications.Publish("Copied", $"{label} copied to clipboard.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private bool EnsureAiEnabled()
    {
        if (IsAiEnabled)
        {
            return true;
        }

        _notifications.Publish(
            "Idrak AI Disabled",
            "Turn on 'Enable AI Features (Idrak)' in Settings to use the AI Workbench.",
            ToastSeverity.Info,
            NotificationCategory.Feature);
        return false;
    }

    private void PublishNotConfigured(string feature) =>
        _notifications.Publish(
            feature,
            "Idrak AI provider is not wired or models are not downloaded yet.",
            ToastSeverity.Info,
            NotificationCategory.Feature);

    private void PublishAiResultFailure<T>(string feature, AiResult<T> result)
    {
        ToastSeverity severity = result.Status == AiCapabilityStatus.NotConfigured
            ? ToastSeverity.Info
            : ToastSeverity.Warning;
        _notifications.Publish(
            feature,
            result.Message ?? "Idrak AI returned no output.",
            severity,
            NotificationCategory.Feature);
    }

    private void OnSettingsChanged(Maswadda.Application.Models.AppSettings settings) =>
        _ = _deliveryBus.RunOnUiAsync(RefreshStatusProperties);

    private void RefreshStatusProperties()
    {
        OnPropertyChanged(nameof(IsAiEnabled));
        OnPropertyChanged(nameof(IsAiDisabled));
        OnPropertyChanged(nameof(IsAiConfigured));
        OnPropertyChanged(nameof(StatusBannerText));
        OnPropertyChanged(nameof(EnableSpeculativeDecoding));
        OnPropertyChanged(nameof(LoadedLeaseSummary));
    }

    private async Task ToggleSpeculativeDecodingAsync(bool enabled)
    {
        try
        {
            Maswadda.Application.Models.AppSettings updated = _settingsService.Current with
            {
                EnableSpeculativeDecoding = enabled
            };
            await _settingsService.SaveAsync(updated);
            OnPropertyChanged(nameof(EnableSpeculativeDecoding));
        }
        catch (Exception ex)
        {
            ReportFault(ex);
        }
    }

    private async Task UnloadIdleModelsAsync()
    {
        if (_leaseManager is null)
        {
            return;
        }

        int unloaded = await _leaseManager.UnloadIdleModelsAsync();
        OnPropertyChanged(nameof(LoadedLeaseSummary));
        _notifications.Publish(
            "Model Lease Cache",
            unloaded > 0 ? $"Unloaded {unloaded} idle heavy model(s)." : "No idle heavy models to unload.",
            ToastSeverity.Info,
            NotificationCategory.Feature);
    }

    private void ReportFault(Exception ex)
    {
        _logger.LogError(ex, "Unhandled fault in AiWorkbenchViewModel.");
        _notifications.ReportCrash("Idrak AI Workbench", ex);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _liveSession?.Cancel();
        _liveDictationCts?.Cancel();
        _liveDictationCts?.Dispose();
        _settingsService.SettingsChanged -= OnSettingsChanged;
    }

    private async Task GenerateMindMapAsync()
    {
        if (!EnsureAiEnabled() || _board.ActiveBoard is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(MindMapPromptInput))
        {
            _notifications.Publish("Prompt Required", "Enter a topic or goal to materialize a spatial mind map.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        if (_spatialConversation is null)
        {
            PublishNotConfigured("Mind-Map Graph Generator");
            return;
        }

        string prompt = MindMapPromptInput.Trim();
        int maxNodes = MindMapMaxNodes;
        using IOperationHandle op = _operations.Begin("Generating Spatial Mind Map", prompt);
        AiResult<MindMapGraphResult> result = await Task.Run(() =>
            _spatialConversation.GenerateMindMapGraphAsync(prompt, maxNodes))
            .ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess)
            {
                op.Fail(result.Message ?? "Mind-map generation failed");
                PublishAiResultFailure("Mind-Map Generator", result);
                return;
            }

            Point center = _board.GetViewportCenterWorld();
            IReadOnlyList<CanvasItemViewModel> created = await _board.MaterializeMindMapAsync(result.Value!, center.X, center.Y);
            MindMapStatusText = $"Created {created.Count} card(s), {result.Value!.Edges.Count} edge(s)" +
                                (result.Value.JsonWasRepaired ? " (JSON repaired)" : string.Empty);
            op.Complete(MindMapStatusText);
            _notifications.Publish("Mind Map Created", MindMapStatusText, ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    private async Task ToggleLiveDictationAsync()
    {
        if (IsLiveDictating)
        {
            // Finish gracefully: the phrase being spoken is still transcribed into its card.
            LiveDictationStatusText = "Finishing the last phrase...";
            if (_liveSession is { } running)
            {
                await running.StopAsync();
            }
            else
            {
                _liveDictationCts?.Cancel();
            }

            return;
        }

        if (!EnsureAiEnabled() || _board.ActiveBoard is null)
        {
            return;
        }

        if (_voiceInput is null)
        {
            PublishNotConfigured("Live Streaming Dictation");
            return;
        }

        // L2.14 runs on the one shared voice pipeline (microphone → cleanup → pauses → Whisper), like dictation and voice commands.
        AiResult<IVoiceSession> started = _voiceInput.Start(new VoiceSessionOptions(VoiceSessionPurpose.LiveCards, TargetName: "Cards on this pad"));
        if (!started.IsSuccess)
        {
            LiveDictationStatusText = "Can't start";
            _notifications.Publish("Live Dictation", started.Message ?? "Voice input is not available.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        _liveSession = started.Value!;
        _liveDictationCts?.Cancel();
        _liveDictationCts?.Dispose();
        _liveDictationCts = new CancellationTokenSource();
        try
        {
            await RunLiveDictationInternalAsync(
                VoiceSessionStreams.ToLiveDictationUpdates(_liveSession, _liveDictationCts.Token),
                _liveDictationCts.Token,
                _liveSession);
        }
        finally
        {
            _liveSession = null;
        }
    }

    /// <summary>
    /// Consumes a <see cref="LiveDictationUpdate"/> stream, updating a live Text card and spawning
    /// connected branch cards whenever silence completes a segment (L2.14).
    /// </summary>
    public async Task RunLiveDictationStreamAsync(IAsyncEnumerable<LiveDictationUpdate> stream, CancellationToken ct = default)
    {
        await RunLiveDictationInternalAsync(stream, ct);
    }

    private async Task RunLiveDictationInternalAsync(IAsyncEnumerable<LiveDictationUpdate> stream, CancellationToken ct, IVoiceSession? session = null)
    {
        if (_board.ActiveBoard is null)
        {
            return;
        }

        IsLiveDictating = true;
        LiveDictationStatusText = "Listening...";
        LiveDictationPreviewText = string.Empty;

        CanvasItemViewModel? currentCard = null;
        CanvasItemViewModel? previousCard = null;
        string committedSoFar = string.Empty;
        int segmentCount = 0;

        try
        {
            await foreach (LiveDictationUpdate update in stream.WithCancellation(ct).ConfigureAwait(false))
            {
                await _deliveryBus.RunOnUiAsync(async () =>
                {
                    if (currentCard is null)
                    {
                        segmentCount++;
                        Point center = _board.GetViewportCenterWorld();
                        double x = previousCard is not null ? previousCard.X + previousCard.Width + 44 : center.X - 130;
                        double y = previousCard is not null ? previousCard.Y : center.Y - 75;
                        currentCard = await _board.CreateTextNoteWithContentAsync(x, y, $"Dictation #{segmentCount}", string.Empty);
                        if (previousCard is not null && currentCard is not null)
                        {
                            await _board.ConnectCardsAsync(previousCard, currentCard, "Next", ConnectionStyle.Curved);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(update.CommittedText))
                    {
                        committedSoFar = string.IsNullOrWhiteSpace(committedSoFar)
                            ? update.CommittedText.Trim()
                            : $"{committedSoFar} {update.CommittedText.Trim()}";
                    }

                    string display = update.SegmentEnded && !string.IsNullOrWhiteSpace(update.FullSegment)
                        ? update.FullSegment.Trim()
                        : string.IsNullOrWhiteSpace(update.TentativeText)
                            ? committedSoFar
                            : string.IsNullOrWhiteSpace(committedSoFar)
                                ? update.TentativeText.Trim()
                                : $"{committedSoFar} {update.TentativeText.Trim()}";

                    LiveDictationPreviewText = display;
                    if (currentCard is not null && !string.IsNullOrWhiteSpace(display))
                    {
                        currentCard.TextContent = display;
                        await _board.SaveItemTextAsync(currentCard);
                    }

                    if (update.SegmentEnded)
                    {
                        previousCard = currentCard;
                        currentCard = null;
                        committedSoFar = string.Empty;
                        LiveDictationStatusText = $"Committed segment #{segmentCount}; ready for next thought";
                    }
                    else
                    {
                        LiveDictationStatusText = update.EndSeconds > 0 ? $"Streaming ({update.EndSeconds:0.0}s)" : "Hearing you...";
                    }
                }, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Clean stop.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Live dictation stream ended with error.");
            await _deliveryBus.RunOnUiAsync(() =>
            {
                _notifications.Publish("Live Dictation", ex.Message, ToastSeverity.Warning, NotificationCategory.Feature);
            });
        }
        finally
        {
            await _deliveryBus.RunOnUiAsync(() =>
            {
                IsLiveDictating = false;
                LiveDictationStatusText = segmentCount > 0 ? $"Completed {segmentCount} card(s)" : "No speech captured";

                VoiceSessionResult? ended = session?.Completion is { IsCompletedSuccessfully: true } done ? done.Result : null;
                if (segmentCount == 0 && !ct.IsCancellationRequested && ended?.State != VoiceSessionState.Cancelled)
                {
                    // Say why: the session reports "no speech heard", a missing model, or a microphone fault.
                    _notifications.Publish(
                        "Live Dictation",
                        ended?.Message is { Length: > 0 } reason
                            ? $"Nothing was transcribed: {reason}"
                            : "Nothing was transcribed. Live dictation needs a tiny local Whisper model (tiny or base), Voice Transcription turned on in Settings, and a working microphone.",
                        ToastSeverity.Info,
                        NotificationCategory.Feature);
                }
            });
        }
    }

    private async Task SpeakTextAsCardAsync()
    {
        string text = !string.IsNullOrWhiteSpace(TtsInputText)
            ? TtsInputText.Trim()
            : _board.PrimarySelectedItem?.TextContent ?? _board.PrimarySelectedItem?.Title ?? string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            _notifications.Publish("Text Required", "Enter text or select a card to synthesize voice audio.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        await _board.SynthesizeSpeechCardAsync(text, _board.PrimarySelectedItem);
    }
}
