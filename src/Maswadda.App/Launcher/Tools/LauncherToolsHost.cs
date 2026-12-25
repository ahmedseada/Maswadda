using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Launcher.Tools;
using Maswadda.Infrastructure.Launcher.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Launcher.Tools;

/// <summary>Opens the one Ports window, from the command palette or for a Launcher card.</summary>
public sealed class LauncherToolsHost
{
    private readonly MainViewModel _main;
    private readonly PortsViewModel _ports;
    private Window? _mainWindow;
    private PortsWindow? _portsWindow;

    public LauncherToolsHost(MainViewModel main, IListeningPortsPort ports)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _ports = new PortsViewModel(ports, id => AppOf?.Invoke(id));
    }

    /// <summary>Says which Launcher app a process id belongs to, or null. Called on the UI thread, so it must answer at once.</summary>
    public Func<int, string?>? AppOf { get; set; }

    public void Attach(MainWindow mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        _mainWindow = mainWindow;
        _main.CommandEntryProviders.Add(CommandEntries);
    }

    public IEnumerable<QuickOpenEntry> CommandEntries() =>
    [
        new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Ports", "See which program listens on a port, and free it", null, () => OpenPorts())
        {
            Group = QuickOpenViewModel.CommandsGroup
        }
    ];

    /// <summary>Opens the Ports window, with only <paramref name="ports"/> when some are given.</summary>
    public void OpenPorts(params IReadOnlyCollection<int> ports)
    {
        if (_portsWindow is null)
        {
            _portsWindow = new PortsWindow(_ports) { Owner = _mainWindow };
            _portsWindow.Closed += (_, _) => _portsWindow = null;
            _portsWindow.Show();
        }
        else
        {
            if (_portsWindow.WindowState == WindowState.Minimized)
            {
                _portsWindow.WindowState = WindowState.Normal;
            }

            _portsWindow.Activate();
        }

        _ = _ports.OpenAsync(ports);
    }
}

public static class LauncherToolsServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaLauncherTools(this IServiceCollection services) => services
        .AddSingleton<IListeningPortsPort, WindowsListeningPorts>()
        .AddSingleton<LauncherToolsHost>();
}
