using System.Windows;
using System.Windows.Threading;
using Maswadda.Ai.Idrak;
using Maswadda.App.AppWindows;
using Maswadda.App.Conversion;
using Maswadda.App.Elements;
using Maswadda.App.Giphy;
using Maswadda.App.CanvasIntelligence;
using Maswadda.App.Mcp;
using Maswadda.App.Services;
using Maswadda.App.Services.Voice;
using Maswadda.App.Checker;
using Maswadda.App.StagedWriting;
using Maswadda.App.TestWriting;
using Maswadda.App.ScreenTools;
using Maswadda.App.Terminal;
using Maswadda.App.Voice;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Giphy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Maswadda.App;

/// <summary>
/// Application entry point configuring DI, SQLite/Vault initialization, theme switching,
/// and global defensive unhandled-exception guards.
/// </summary>
public partial class App : System.Windows.Application
{
    private ServiceProvider? _serviceProvider;

    /// <summary>The app's services, for self-contained controls that bring their own view model (e.g. the AI models panel).</summary>
    internal static IServiceProvider? Services { get; private set; }
    private ILogger<App>? _logger;
    private FreezeWatch? _freezeWatch;
    private EventWaitHandle? _isRunning;
    private readonly CancellationTokenSource _ending = new();
    private INotificationCenter? _notifications;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        HookGlobalExceptionHandlers();

        try
        {
            // A shortcut of a card or pad names it; the Maswadda that runs already opens it.
            string dataDirectory = MaswaddaStorageOptions.Default.DataDirectory;
            ExportedApp? exported = ExportedApp.Current;
            if (exported is not null && ProblemOf(exported) is { } problem)
            {
                MessageBox.Show(problem, "This app cannot start", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }

            if (exported is { AsAdministrator: true } && await Task.Run(() => AsAdministrator.TryRestart(e.Args)))
            {
                Shutdown();
                return;
            }

            AppTarget? app = exported is null ? AppTarget.FromArguments(e.Args) : AppTarget.Parse(exported.Target);
            _isRunning = AppWindowPipe.TryBeFirst(dataDirectory);
            if (_isRunning is null && (app is not null || e.Args.Length == 0)
                && await AppWindowPipe.HandOverAsync(app, dataDirectory, app is null ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(30)))
            {
                Shutdown();
                return;
            }

            string? joinLink = exported is not null ? null : e.Args.FirstOrDefault(Maswadda.Application.Sharing.ShareLink.LooksLikeOne);
            if (joinLink is not null && await Sharing.JoinLinkPipe.HandOverAsync(joinLink, Maswadda.Infrastructure.Configuration.MaswaddaStorageOptions.Default.DataDirectory))
            {
                Shutdown();
                return;
            }

            Behaviors.WindowFit.Register(); // every window: title bar and Close button always on the screen

            // Card chrome, shared element styles and every element's body template (registry-driven).
            ElementRegistry.Default.MergeResources(Resources);
            SelectionToCardMenu.Register(); // note/code editors: "Selected text to new card ▸"
            CardEditorSelection.Register(); // "Read aloud" speaks the text selected in a card


            var services = new ServiceCollection();
            ConfigureServices(services);
            _serviceProvider = services.BuildServiceProvider();
            Services = _serviceProvider;

            _logger = _serviceProvider.GetService<ILogger<App>>();
            _notifications = _serviceProvider.GetService<INotificationCenter>();

            try
            {
                await Task.Run(() => _serviceProvider.InitializeMaswaddaStorageAsync());
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to initialize Maswadda storage.");
                _notifications?.ReportCrash("Storage Initialization", ex);
            }

            ISettingsService settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
            ApplySettingResources(settingsService.Current);
            settingsService.SettingsChanged += updated => Dispatcher.BeginInvoke(() => ApplySettingResources(updated));

            MainWindow window = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = window;
            _serviceProvider.GetRequiredService<Proposals.ProposalHost>().Attach(window);
            _serviceProvider.GetRequiredService<Elements.CardHooksHost>().Attach(window, _serviceProvider.GetRequiredService<BoardViewModel>());
            _serviceProvider.GetRequiredService<CodeHelp.CodeHelpHost>().Attach(window);
            if (exported is null)
            {
                _serviceProvider.GetRequiredService<FillCard.FillCardHost>().Attach(window, _serviceProvider.GetRequiredService<BoardViewModel>());
            }

            _serviceProvider.GetRequiredService<Slides.SlidesHost>().Attach(window);
            _serviceProvider.GetRequiredService<Git.GitPanelHost>().Attach(window);
            _serviceProvider.GetRequiredService<Variables.VariablesHost>().Attach(window);
            _serviceProvider.GetRequiredService<Launcher.Tools.LauncherToolsHost>().Attach(window);
            _serviceProvider.GetRequiredService<Elements.EnvironmentCommands>().Attach();
            if (exported is null)
            {
                _serviceProvider.GetRequiredService<Sharing.SharingHost>().Attach(window);
            }

            AppWindowsHost appWindows = _serviceProvider.GetRequiredService<AppWindowsHost>();
            window.Attach(appWindows);
            if (app is null)
            {
                window.Show();
            }
            else
            {
                new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle(); // other windows belong to it, also while it is not shown
            }

            _freezeWatch = new FreezeWatch(Dispatcher, _serviceProvider.GetRequiredService<ILogger<FreezeWatch>>());

            MainViewModel mainVm = _serviceProvider.GetRequiredService<MainViewModel>();
            CardLinks.Open = mainVm.OpenCardLink;
            Task<bool>? opening = null;
            if (app is { } target)
            {
                ApplyTheme(settingsService.Current.Theme);
                opening = appWindows.OpenAsync(target);
                if (!await opening && exported is not null)
                {
                    MessageBox.Show("What this app shows is not in its folder any more.", "This app cannot start", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Shutdown();
                    return;
                }
            }

            await mainVm.InitializeAsync();
            if (opening is not null && !await opening)
            {
                ((IFullWindow)window).Show(); // the card is gone; the message says so there
            }

            _ = Task.Run(() => AppWindowPipe.ListenAsync(dataDirectory, appWindows.TakeWishAsync, _ending.Token));
            window.RefreshTaskbarIconWhenIdle();
            if (joinLink is not null)
            {
                _serviceProvider.GetRequiredService<Sharing.SharingHost>().OpenJoin(joinLink);
            }

            _ = _serviceProvider.GetRequiredService<Elements.DeployRuns>().CleanUpAsync();
            _ = _serviceProvider.GetRequiredService<Elements.DeployVariableFiles>().CleanUpAsync();
            if (exported is not null)
            {
                _serviceProvider.GetService<ScheduledAlertService>()?.Start(); // timers and reminders; nothing else runs by itself
                return;
            }

            _serviceProvider.StartElementAlerts();
            _ = AttachAiDiagnosticsAsync(_serviceProvider, mainVm.Settings);
        }
        catch (Exception ex)
        {
            _logger?.LogCritical(ex, "Fatal startup error recovered cleanly.");
            _notifications?.ReportCrash("Application Startup", ex);
            MessageBox.Show(
                $"Maswadda encountered a startup error:\n\n{ex.Message}",
                "Maswadda Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    /// <summary>What an exported app needs before anything is opened: its data, in a folder it may write.</summary>
    private static string? ProblemOf(ExportedApp exported)
    {
        if (AppTarget.Parse(exported.Target) is null || !System.IO.File.Exists(new MaswaddaStorageOptions { DataDirectory = exported.DataDirectory }.DatabasePath))
        {
            return "A part of this app is missing. Copy its whole folder again, with “Program” and “Data”.";
        }

        try
        {
            using (System.IO.File.Create(System.IO.Path.Combine(exported.DataDirectory, $".{Guid.NewGuid():N}"), 1, System.IO.FileOptions.DeleteOnClose))
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            return "This app keeps its data in its own folder, and that folder cannot be written. Copy the whole folder to another place, for example your desktop.";
        }
    }

    /// <summary>
    /// Resolves the AI diagnostics services (they start the AI runtime) off the UI thread once the board is shown, then
    /// hands them to the Settings page (eco mode is applied and the AI Doctor becomes available). Installed models and their
    /// fit are listed by the AI models panel (AiModelsSetupControl) in Settings › AI &amp; Models.
    /// </summary>
    private async Task AttachAiDiagnosticsAsync(IServiceProvider services, SettingsViewModel settings)
    {
        try
        {
            (IEcoModePort? eco, IAiDoctorPort? doctor) = await Task.Run(() => (
                services.GetService<IEcoModePort>(),
                services.GetService<IAiDoctorPort>()));
            await Dispatcher.InvokeAsync(() => settings.AttachAiDiagnostics(eco, doctor));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "AI diagnostics services could not be attached.");
        }
    }

    private static readonly IReadOnlyDictionary<AppTheme, string> ThemeDictionaryUris =
        new Dictionary<AppTheme, string>
        {
            [AppTheme.Light] = "Themes/LightTheme.xaml",
            [AppTheme.Dark] = "Themes/DarkTheme.xaml",
            [AppTheme.Dracula] = "Themes/DraculaTheme.xaml"
        };

    public void ApplyTheme(AppTheme theme)
    {
        try
        {
            string relativePath = ThemeDictionaryUris.GetValueOrDefault(theme, "Themes/LightTheme.xaml");
            var uri = new Uri(relativePath, UriKind.Relative);
            var dictionary = new ResourceDictionary { Source = uri };

            if (Resources.MergedDictionaries.Count > 0)
            {
                Resources.MergedDictionaries[0] = dictionary;
            }
            else
            {
                Resources.MergedDictionaries.Add(dictionary);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to switch theme to {Theme}.", theme);
            _notifications?.ReportCrash("Theme Switch", ex);
        }
    }

    /// <summary>
    /// Publishes settings that templates consume as dynamic resources. <c>CodeEditorTextWrapping</c> follows
    /// Settings > Elements "Wrap long code lines".
    /// </summary>
    // WAVE2-MERGE: the code element's editor should bind TextWrapping="{DynamicResource CodeEditorTextWrapping}"
    // (element templates belong to F/C; this branch stays out of them).
    private void ApplySettingResources(AppSettings settings)
    {
        Resources["CodeEditorTextWrapping"] = settings.WrapCodeLines ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _freezeWatch?.Dispose();
        _ending.Cancel();
        _isRunning?.Dispose();
        try
        {
            if (_serviceProvider is not null)
            {
                await _serviceProvider.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Ignored exception during shutdown disposal.");
        }
        finally
        {
            base.OnExit(e);
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddMaswaddaInfrastructure(MaswaddaStorageOptions.Default);
        Elements.CardWebView.DataFolder = System.IO.Path.Combine(MaswaddaStorageOptions.Default.DataDirectory, "WebView2");
        services.AddSingleton<Maswadda.Application.Deploy.IIisManager>(_ => new Maswadda.Infrastructure.Deploy.HelperIisManager(Maswadda.Infrastructure.Deploy.HelperFolder.Of(typeof(App).Assembly)));
        services.AddSingleton(sp => (Maswadda.Application.Deploy.IIisVariables)sp.GetRequiredService<Maswadda.Application.Deploy.IIisManager>());
        services.AddSingleton<Maswadda.Application.Deploy.IVariableStore, Maswadda.Infrastructure.Deploy.VariableStore>();
        services.AddSingleton<Maswadda.Application.Deploy.IWindowsVariables, Maswadda.Infrastructure.Deploy.WindowsVariables>();
        services.AddSingleton<Maswadda.Application.Deploy.VariableSetter>();
        services.AddSingleton<Elements.DeployVariableFiles>();
        services.AddSingleton<Maswadda.Application.Deploy.IDeployVariables>(sp => new Elements.DeployVariableWindows(sp.GetRequiredService<Maswadda.Application.Deploy.VariableSetter>()));
        services.AddSingleton<Maswadda.Application.Deploy.IPublishFolder, Maswadda.Infrastructure.Deploy.PublishFolder>();
        services.AddMaswaddaIdrakAi();
        services.AddMaswaddaMcpApp();

        services.AddSingleton<IClipboardPort, WpfClipboardPort>();
        services.AddSingleton<IUiDeliveryBus, DispatcherUiDeliveryBus>();
        services.AddMaswaddaTerminal();
        services.AddScreenTools();
        services.AddSingleton<Elements.TeamsOutboxes>();
        services.AddSingleton<Elements.TestServerRuns>();
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<Elements.DeployRuns>(sp, AppWindows.AsAdministrator.IsOne && ExportedApp.Current is not null));
        services.AddSingleton<Maswadda.Application.Deploy.IDeployCards, Elements.DeployCards>();
        services.AddElementAppServices();
        services.AddMaswaddaGiphy();
        services.AddSingleton<GiphyPickerViewModel>();
        services.AddSingleton<GiphyPickerLauncher>();
        services.AddMaswaddaCanvasIntelligence();
        services.AddMaswaddaVoiceUi();
        services.AddMaswaddaVoiceExperiences();
        services.AddMaswaddaChecker();
        services.AddMaswaddaValidation();
        services.AddMaswaddaStagedWriter();
        services.AddMaswaddaTestWriter();
        services.AddSingleton<Maswadda.Application.ClaudeCode.ProjectFileFinder>();
        services.AddSingleton<ClaudeCode.RelatedCardFinder>();
        services.AddSingleton<ClaudeCode.SendToClaudeCodeHost>();
        services.AddSingleton<Proposals.TaskStepsProposal>();
        services.AddSingleton<Proposals.ActionItemsProposal>();
        services.AddSingleton<Proposals.CardSuggestionsProposal>();
        services.AddSingleton<Proposals.MeetingPageProposal>();
        services.AddSingleton<Proposals.ProposalHost>();
        services.AddSingleton<Slides.SlidesHost>();
        services.AddSingleton<CodeHelp.WriteDocs>();
        services.AddSingleton<CodeHelp.TranslateCode>();
        services.AddSingleton<CodeHelp.DiagramFromCode>();
        services.AddSingleton<CodeHelp.ImproveCode>();
        services.AddSingleton<Maswadda.Application.CodeHelp.FolderChangesReader>();
        services.AddSingleton<CodeHelp.WhatChanged>();
        services.AddSingleton<CodeHelp.CodeHelpHost>();
        services.AddSingleton<FillCard.FillCardHost>();
        services.AddSingleton<Git.GitPanelHost>();
        services.AddSingleton<Variables.VariablesHost>();
        Launcher.Tools.LauncherToolsServiceCollectionExtensions.AddMaswaddaLauncherTools(services);
        services.AddSingleton<Elements.EnvironmentCommands>();
        Sharing.SharingServiceCollectionExtensions.AddMaswaddaSharing(services);

        services.AddSingleton<NotificationCenterViewModel>();
        services.AddSingleton<INotificationCenter>(sp => sp.GetRequiredService<NotificationCenterViewModel>());

        services.AddSingleton<DialogViewModel>();
        services.AddSingleton<IDialogService>(sp => sp.GetRequiredService<DialogViewModel>());

        services.AddSingleton<OperationsProgressViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AiWorkbenchViewModel>();
        services.AddSingleton<AiModelsSetupViewModel>();
        // Stored-card plain text from the element cores (hybrid search index, model arena); Secret gives nothing.
        services.AddSingleton<Maswadda.Application.Elements.ICardPlainTextPort>(_ => new ElementPlainTextPort(ElementRegistry.Default));
        services.AddSingleton<ElementTools>();
        services.AddSingleton<RelatedCards.RelatedCardsViewModel>();
        services.AddSingleton<Maswadda.Application.Documents.WebPageText>();
        services.AddSingleton<Maswadda.Application.Documents.FolderText>();
        services.AddSingleton<AskText.AskTextViewModel>();
        services.AddSingleton<QuickPreviewViewModel>();
        services.AddSingleton<BoardViewModel>();
        services.AddSingleton<TaskCountService>(); // the ONE task count (pill, dashboard, pad badges)
        services.AddSingleton<TasksDashboardViewModel>();
        services.AddSingleton<PadOptionsViewModel>();
        services.AddSingleton<RelatedCards.LinkSuggestionsViewModel>();
        services.AddSingleton<WritingHelp.WritingHelpViewModel>();
        services.AddSingleton<Maswadda.Application.MyWeek.WeekReportService>();
        services.AddSingleton<MyWeek.MyWeekViewModel>();
        services.AddMaswaddaConversion();

        // Per-pad AI persona (L3.26) and Ask Maswadda, the natural-language mode of Quick Open (S-D2)
        services.AddSingleton<IBoardCommandSurface, BoardCommandSurface>();
        services.AddSingleton(sp => new ChatModelDownloads(
            sp.GetRequiredService<IAiModelSetupPort>(), sp.GetRequiredService<IIdrakModelCatalogPort>(), sp.GetService<INotificationCenter>()));
        services.AddSingleton(sp => new ChatModelListing(
            sp.GetRequiredService<Maswadda.Application.Arena.IModelRunner>(), sp.GetService<IAiFeatureReadinessPort>(), downloads: sp.GetRequiredService<ChatModelDownloads>()));
        services.AddSingleton<AskMaswaddaViewModel>();
        services.AddSingleton<AiPersonaViewModel>();
        // Quick Open's card search: keyword matching plus E1's search by meaning when it can run (HybridCardSearchProvider).
        services.AddSingleton<Maswadda.Application.Search.ICardSearchProvider>(sp => new Maswadda.Application.Search.HybridCardSearchProvider(
            sp.GetRequiredService<IHybridSearchPort>(),
            new Maswadda.Application.Search.KeywordCardSearchProvider(sp.GetRequiredService<ITextSearchMatcherPort>())));
        services.AddSingleton<QuickOpenViewModel>();
        services.AddSingleton<AskPads.AskPadsViewModel>();
        services.AddSingleton<PadChat.PadChatViewModel>();
        services.AddSingleton<Elements.ChatCardAnswers>();

        services.AddSingleton<MainViewModel>();
        services.AddTransient<MainWindow>();
        services.AddSingleton<AppWindowsHost>(sp => new AppWindowsHost(sp, sp.GetRequiredService<MainViewModel>()));

        // Local model arena (L4.10): its window opens from the AI workbench, Settings and Quick Open.
        services.AddSingleton<ModelArenaLauncher>();
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<ModelArenaViewModel>(sp, (Action)(() =>
        {
            sp.GetRequiredService<SettingsViewModel>().Open();
            Current?.MainWindow?.Activate();
        })));
    }

    private void HookGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        _logger?.LogError(e.Exception, "Recovered unhandled UI dispatcher exception.");
        _notifications?.ReportCrash("UI Dispatcher", e.Exception);
    }

    private void OnCurrentDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            _logger?.LogCritical(ex, "Unhandled AppDomain exception (IsTerminating={IsTerminating}).", e.IsTerminating);
            _notifications?.ReportCrash("AppDomain", ex);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        _logger?.LogError(e.Exception, "Observed unobserved background task exception.");
        _notifications?.ReportCrash("Background Task", e.Exception);
    }
}
