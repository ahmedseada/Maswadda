using Maswadda.Application.Elements;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Ai.Personas;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure.Ai;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Media;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Infrastructure.Security;
using Maswadda.Infrastructure.Storage;
using Maswadda.Infrastructure.SystemServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Maswadda.Infrastructure;

/// <summary>Dependency injection and storage bootstrap extensions for Maswadda Infrastructure.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers Maswadda SQLite persistence, vault storage, Serilog logging, Win32 audio recording,
    /// OS shell integration, Application services, and Phase 2 NoOp AI placeholders.
    /// </summary>
    public static IServiceCollection AddMaswaddaInfrastructure(
        this IServiceCollection services,
        MaswaddaStorageOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        MaswaddaStorageOptions resolvedOptions = options ?? MaswaddaStorageOptions.Default;
        Directory.CreateDirectory(resolvedOptions.LogsDirectory);

        string logFilePath = Path.Combine(resolvedOptions.LogsDirectory, "maswadda-.log");

        // Settings > Logs & About > "Verbose logging" moves this switch between Information and Debug at runtime.
        var logLevelSwitch = new LoggingLevelSwitch(LogEventLevel.Information);
        Logger serilogLogger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(logLevelSwitch)
            .Enrich.FromLogContext()
            .WriteTo.File(
                path: logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddSerilog(serilogLogger, dispose: true);
        });

        services.AddSingleton(logLevelSwitch);
        services.AddSingleton(resolvedOptions);

        // SQLite persistence
        services.AddSingleton<SqliteConnectionFactory>();
        services.AddSingleton<SqliteSchemaMigrator>();
        services.AddSingleton<IPendingWrites, PendingWrites>();
        services.AddSingleton<IBoardRepository, SqliteBoardRepository>();
        services.AddSingleton<ICanvasItemRepository, SqliteCanvasItemRepository>();
        services.AddSingleton<IConnectionRepository, SqliteConnectionRepository>();
        services.AddSingleton<ISettingsService, SqliteSettingsService>();
        // Timer/Reminder alerts read the scheduled cards of every pad (single registration).
        services.TryAddSingleton<IScheduledElementQuery, SqliteScheduledElementQuery>();

        // Calendar, Agenda and Mail cards. Classic Outlook is asked only while its settings are on.
        services.AddSingleton<Outlook.IOutlookProgram, Outlook.ClassicOutlookProgram>();
        services.AddSingleton(sp => new Outlook.OutlookSession(
            sp.GetRequiredService<Outlook.IOutlookProgram>(), sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Outlook.OutlookSession>>()));
        services.AddSingleton<Application.Outlook.IOutlookCalendarPort, Outlook.ClassicOutlookCalendar>();
        services.AddSingleton<Application.Outlook.IOutlookMailPort, Outlook.ClassicOutlookMail>();
        services.AddSingleton<Application.Calendar.CalendarFeedService>();

        // Variables of a pad and of the whole app, {{name}}
        services.AddSingleton<Application.Variables.IVariableRepository, SqliteVariableRepository>();
        services.AddSingleton<Application.Variables.PadVariables>();
        services.AddSingleton<Application.Variables.IVariableResolver>(sp => sp.GetRequiredService<Application.Variables.PadVariables>());

        // Repository cards: GitHub, GitLab and Azure DevOps, asked only by a click. Account cards sign in.
        services.AddSingleton<Application.Repositories.IRepositoryTokenStore, Repositories.RepositoryTokenStore>();
        services.AddSingleton<Repositories.RepositorySignInStore>();
        services.AddSingleton(sp => new Repositories.GitHubSignIn(
            sp.GetRequiredService<Repositories.RepositorySignInStore>(), sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<IDateTimeProvider>(),
            sp.GetRequiredService<ILogger<Repositories.GitHubSignIn>>()));
        services.AddSingleton<Application.Repositories.IRepositorySignIn>(sp => sp.GetRequiredService<Repositories.GitHubSignIn>());
        services.AddSingleton<Repositories.IRepositoryTokenSource>(sp => sp.GetRequiredService<Repositories.GitHubSignIn>());
        foreach (bool ofOwnServer in (bool[])[false, true])
        {
            // gitlab.com, and the user's own server while there is one in Settings
            services.AddKeyedSingleton(ofOwnServer, (sp, _) => new Repositories.GitLabSignIn(
                ofOwnServer, sp.GetRequiredService<Repositories.RepositorySignInStore>(), sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<IDateTimeProvider>(),
                sp.GetRequiredService<ILogger<Repositories.GitLabSignIn>>()));
            services.AddSingleton<Application.Repositories.IRepositorySignIn>(sp => sp.GetRequiredKeyedService<Repositories.GitLabSignIn>(ofOwnServer));
            services.AddSingleton<Repositories.IRepositoryTokenSource>(sp => sp.GetRequiredKeyedService<Repositories.GitLabSignIn>(ofOwnServer));
        }

        services.AddSingleton(sp => new Repositories.AzureDevOpsSignIn(
            sp.GetRequiredService<Repositories.RepositorySignInStore>(), sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<IDateTimeProvider>(),
            sp.GetRequiredService<ILogger<Repositories.AzureDevOpsSignIn>>()));
        services.AddSingleton<Application.Repositories.IRepositorySignIn>(sp => sp.GetRequiredService<Repositories.AzureDevOpsSignIn>());
        services.AddSingleton<Repositories.IRepositoryTokenSource>(sp => sp.GetRequiredService<Repositories.AzureDevOpsSignIn>());

        // Teams chats: a sign-in of its own, which only the Teams Chat card shows (so it is no IRepositorySignIn here).
        services.AddSingleton(sp => new Teams.TeamsSignIn(
            sp.GetRequiredService<Repositories.RepositorySignInStore>(), sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<IDateTimeProvider>(),
            sp.GetRequiredService<ILogger<Teams.TeamsSignIn>>()));
        services.AddSingleton<Repositories.IRepositoryTokenSource>(sp => sp.GetRequiredService<Teams.TeamsSignIn>());
        services.AddSingleton<Application.Teams.ITeamsPort>(sp => new Teams.TeamsChats(
            sp.GetRequiredService<Repositories.RepositoryApi>(), sp.GetRequiredService<Teams.TeamsSignIn>(), sp.GetRequiredService<IDateTimeProvider>()));

        services.AddSingleton(sp => new Repositories.RepositoryApi(
            sp.GetRequiredService<Application.Repositories.IRepositoryTokenStore>(), sp.GetRequiredService<IDateTimeProvider>(), signIns: sp.GetServices<Repositories.IRepositoryTokenSource>(), settings: sp.GetRequiredService<ISettingsService>()));
        services.AddSingleton<Application.Repositories.IRepositoryPort, Repositories.GitHubRepository>();
        services.AddSingleton<Application.Repositories.IRepositoryPort, Repositories.GitLabRepository>();
        services.AddSingleton<Application.Repositories.IRepositoryPort, Repositories.AzureDevOpsRepository>();

        // Project cards: a sprint, a board or the issues by milestone.
        services.AddSingleton<Application.Repositories.IProjectPort, Repositories.GitHubProject>();
        services.AddSingleton<Application.Repositories.IProjectPort, Repositories.GitLabProject>();
        services.AddSingleton<Application.Repositories.IProjectPort, Repositories.AzureDevOpsProject>();

        // Changes are apart from reading, and go through one service that checks and asks.
        services.AddSingleton<Application.Repositories.IRepositoryControlPort, Repositories.GitHubControl>();
        services.AddSingleton<Application.Repositories.IRepositoryControlPort, Repositories.GitLabControl>();
        services.AddSingleton<Application.Repositories.IRepositoryControlPort, Repositories.AzureDevOpsControl>();
        services.AddSingleton<Application.Repositories.RepositoryControl>();

        // Database cards: read only, and only after a click.
        services.AddSingleton<Application.Databases.IDatabasePort, Databases.SqlServerDatabase>();
        services.AddSingleton<Application.Databases.IDatabasePort, Databases.SqliteDatabase>();
        services.AddSingleton<Application.Databases.IDatabasePasswordStore, Databases.DatabasePasswordStore>();

        // API Request cards: one HTTP setup, and their private values apart from the cards.
        services.AddSingleton<Application.ApiRequests.IApiRequestPort, Web.HttpApiRequestPort>();
        services.AddSingleton<Application.ApiRequests.IApiSecretStore, Security.ApiSecretFileStore>();
        services.AddSingleton<Application.Automation.RequestChainRunner>();

        // Environment cards: services that go on without Maswadda, started only by a click.
        services.AddSingleton<Application.Launcher.ILauncherRepository, Launcher.SqliteLauncherRepository>();
        services.AddSingleton<Application.Launcher.ILauncherProcessPort, Launcher.LauncherHostProcesses>();
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<Application.TestServers.ITestServerPort, TestServers.TestServers>();
        }

        services.AddSingleton<Application.Launcher.IEnvLauncherReader, Launcher.EnvLauncherReader>();
        services.AddSingleton<Application.Launcher.IShortcutReader, Launcher.WindowsShortcutReader>();
        services.AddSingleton<Application.Launcher.LauncherCatalog>();
        services.AddSingleton<Application.Launcher.LauncherRunner>();

        // Publishing for Deploy cards; the cards themselves (IDeployCards) are in the app.
        services.AddSingleton<Application.Deploy.IDeployPublisher>(_ => new Deploy.DeployPublisher());
        services.AddSingleton<Application.Deploy.IDeployFiles, Deploy.DeployFiles>();
        services.AddSingleton<Application.Deploy.ISourceChanges, Deploy.SourceChangeFinder>();
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<Application.Deploy.IRecycleBin, Deploy.WindowsRecycleBin>();
            services.AddSingleton<Application.Deploy.ISourceOutputs, Deploy.SourceOutputs>();
        }

        services.AddSingleton<Application.Deploy.PublishRuns>();

        // Command cards: what they run ends with Maswadda.
        services.AddSingleton<Launcher.CommandRuns>();
        services.AddSingleton<Application.Launcher.CommandApprovals>();
        services.AddSingleton<LoadTests.LoadTargets>();

        // Local vault & OS services (IClipboardPort is registered by the WPF App layer)
        services.AddSingleton<IVaultStorageService, LocalVaultStorageService>();
        services.AddSingleton<IUiStateStore, JsonFileUiStateStore>();
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<IShellLauncherPort, ShellLauncherService>();
        services.AddSingleton<ILinkPreviewService>(sp => new Web.HttpLinkPreviewService(
            sp.GetRequiredService<MaswaddaStorageOptions>(),
            sp.GetService<ILogger<Web.HttpLinkPreviewService>>()));
        services.AddSingleton<IAudioRecorderPort, WavFileAudioRecorder>();
        services.AddMaswaddaVoiceInput();

        // The ONE DPAPI protector (current Windows user): Secret elements and the GIPHY API key both use it.
        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();

        // Application layer services
        services.AddSingleton<IOperationTracker, OperationTracker>();
        services.AddSingleton<BoardWorkspaceService>();
        services.AddSingleton<TaskDashboardService>();
        services.AddSingleton<ItemCaptureService>();
        services.AddSingleton<SpatialSelectionService>();
        services.AddSingleton<QuickPreviewResolver>();

        // Per-pad AI persona (L3.26), shared prompt assembly, and Ask Maswadda board commands (S-D2)
        services.AddSingleton<IAiPersonaRepository, SqliteAiPersonaRepository>();
        services.AddSingleton<BoardAiPersonaService>();
        services.AddSingleton<IAiPersonaContext>(sp => sp.GetRequiredService<BoardAiPersonaService>());
        services.AddSingleton<IAiPromptComposer, AiPromptComposer>();
        services.AddSingleton<BoardCommandPlanner>();
        services.AddSingleton<BoardCommandExecutor>();

        // Phase 2 Idrak AI NoOp placeholders
        services.AddSingleton<NoOpAiServices>();
        services.AddSingleton<IAiCapabilities>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IAiTextAssistant>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IAudioTranscriptionPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IVisionOcrPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<ISemanticSearchPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IFillInTheMiddlePort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IBulletSuggestionPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IScratchpadToCodePipeline>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IMcpToolHubPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IIdrakModelCatalogPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<ICardLanguagePort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<ICardClassifierPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IVaultImageCompactorPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IImageEnhancementPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IAudioProcessingPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IModelLeaseManagerPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<ISpatialConversationPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<ISpatialVisionWorkflowPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IBoardRasterExportPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<ISpatialAudioWorkflowPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IBatchEnrichmentQueuePort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IAiFeatureReadinessPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IAiModelSetupPort>(sp => sp.GetRequiredService<NoOpAiServices>());
        services.AddSingleton<IHybridSearchPort, RepositoryKeywordSearch>();
        services.AddSingleton<IRelatedCardsPort, NoOpRelatedCards>();
        services.AddSingleton(new SearchIndexLocation(Path.Combine(resolvedOptions.DataDirectory, "search-index.idx")));
        services.AddSingleton<ITokenCounterPort, NoTokenCounterService>();
        services.AddSingleton<ICodeSyntaxVerifierPort, BasicCodeSyntaxVerifier>();
        services.AddSingleton<IComputeDeviceCatalogPort, CpuOnlyDeviceCatalog>();
        services.AddSingleton<IHardwareTelemetryPort, ProcessHardwareTelemetryService>();

        // Model-free Idrak extras fallbacks (replaced by AddMaswaddaIdrakExtras in Maswadda.Ai.Idrak)
        services.AddMaswaddaIdrakExtrasFallbacks();

        // Narrated tour and flashcard quiz: deck store, services and model-free fallbacks (agent M2)
        services.AddMaswaddaVoiceStudyFallbacks();

        // Local model arena (L4.10): run store and services (Maswadda.Ai.Idrak replaces the runner and metrics fallbacks)
        services.AddMaswaddaModelArena();

        return services;
    }

    /// <summary>Creates storage directories and initializes/migrates the SQLite database schema.</summary>
    public static async Task InitializeMaswaddaStorageAsync(
        this IServiceProvider services,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        MaswaddaStorageOptions options = services.GetRequiredService<MaswaddaStorageOptions>();
        Directory.CreateDirectory(options.DataDirectory);
        Directory.CreateDirectory(options.VaultDirectory);
        Directory.CreateDirectory(options.LogsDirectory);

        SqliteSchemaMigrator migrator = services.GetRequiredService<SqliteSchemaMigrator>();
        await migrator.InitializeAsync(ct);

        ISettingsService settingsService = services.GetRequiredService<ISettingsService>();
        await settingsService.LoadAsync(ct);
        await services.GetRequiredService<Application.Variables.PadVariables>().LoadAsync(ct);

        if (services.GetService<LoggingLevelSwitch>() is { } logLevelSwitch)
        {
            ApplyLogLevel(logLevelSwitch, settingsService.Current);
            settingsService.SettingsChanged += updated => ApplyLogLevel(logLevelSwitch, updated);
        }
    }

    /// <summary>Maps the "Verbose logging" setting onto the Serilog minimum level.</summary>
    public static void ApplyLogLevel(LoggingLevelSwitch logLevelSwitch, Application.Models.AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(logLevelSwitch);
        ArgumentNullException.ThrowIfNull(settings);
        logLevelSwitch.MinimumLevel = settings.VerboseLogging ? LogEventLevel.Debug : LogEventLevel.Information;
    }
}
