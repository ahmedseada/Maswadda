using System.Windows;
using System.Windows.Threading;
using Maswadda.Ai.Idrak;
using Maswadda.App.Services;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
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
    private INotificationCenter? _notifications;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        HookGlobalExceptionHandlers();

        try
        {
            var services = new ServiceCollection();
            ConfigureServices(services);
            _serviceProvider = services.BuildServiceProvider();
            Services = _serviceProvider;

            _logger = _serviceProvider.GetService<ILogger<App>>();
            _notifications = _serviceProvider.GetService<INotificationCenter>();

            try
            {
                await _serviceProvider.InitializeMaswaddaStorageAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to initialize Maswadda storage.");
                _notifications?.ReportCrash("Storage Initialization", ex);
            }

            MainWindow window = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();

            MainViewModel mainVm = _serviceProvider.GetRequiredService<MainViewModel>();
            await mainVm.InitializeAsync();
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

    protected override async void OnExit(ExitEventArgs e)
    {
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
        services.AddMaswaddaIdrakAi();

        services.AddSingleton<IClipboardPort, WpfClipboardPort>();
        services.AddSingleton<IUiDeliveryBus, DispatcherUiDeliveryBus>();
        services.AddMaswaddaTerminal();

        services.AddSingleton<NotificationCenterViewModel>();
        services.AddSingleton<INotificationCenter>(sp => sp.GetRequiredService<NotificationCenterViewModel>());

        services.AddSingleton<DialogViewModel>();
        services.AddSingleton<IDialogService>(sp => sp.GetRequiredService<DialogViewModel>());

        services.AddSingleton<OperationsProgressViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AiWorkbenchViewModel>();
        services.AddSingleton<AiModelsSetupViewModel>();
        services.AddSingleton<QuickPreviewViewModel>();
        services.AddSingleton<BoardViewModel>();

        // Per-pad AI persona (L3.26) and Ask Maswadda, the natural-language mode of Quick Open (S-D2)
        services.AddSingleton<IBoardCommandSurface, BoardCommandSurface>();
        services.AddSingleton<AskMaswaddaViewModel>();
        services.AddSingleton<AiPersonaViewModel>();
        services.AddSingleton<QuickOpenViewModel>();

        services.AddSingleton<MainViewModel>();
        services.AddTransient<MainWindow>();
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
