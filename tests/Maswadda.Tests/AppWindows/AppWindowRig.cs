using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.AppWindows;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.Sharing;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Sharing;
using Maswadda.Tests.Elements;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.AppWindows;

/// <summary>A real database, the full view model and the host of the app windows, on a desktop that nobody sees.</summary>
internal sealed class AppWindowRig : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaApps_").FullName;

    public PadWorkspaceHarness H { get; private set; } = null!;

    public AppWindowsHost Host { get; private set; } = null!;

    /// <summary>The app's services, for a second host.</summary>
    public IServiceProvider AppServices { get; private set; } = null!;

    public Board Pad { get; private set; } = null!;

    /// <summary>Another pad, not open at first.</summary>
    public Board Second { get; private set; } = null!;

    public FakeFullWindow Full { get; } = new();

    public SlowChat Chat { get; } = new();

    /// <summary>The terminal panel's tabs, with pretend shells.</summary>
    public TerminalSessionService Terminals { get; } = new(
        new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), new ClaudeReviewLauncherTests.ScriptedPtyFactory(), _ => null);

    /// <summary>Dark, Light or Dracula, as the app changes it.</summary>
    public string Theme
    {
        set => System.Windows.Application.Current.Resources = ElementScreen.LoadResources(value);
    }

    public string NewFolder(string name) => Directory.CreateDirectory(Path.Combine(_folder, name)).FullName;

    public string Desktop => Path.Combine(_folder, "Desktop");

    public string Startup => Path.Combine(_folder, "Startup");

    public string Program => Path.Combine(_folder, "Program Files", "Maswadda.App.exe");

    public NotificationCenterViewModel Notifications => H.Main.Notifications;

    /// <summary>In a process of its own, because a window of the app needs the one Application with its styles.</summary>
    public static void Run(ITestOutputHelper output, Func<AppWindowRig, Task> test, [CallerMemberName] string name = "", Type? tests = null) => OwnProcess.Run(tests ?? typeof(AppWindowTests), name, output, async () =>
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
        await using var rig = new AppWindowRig();
        await rig.StartAsync();
        await test(rig);
        Assert.Empty(rig.Notifications.Notifications.Where(n => n.Severity == ToastSeverity.Error).Select(n => n.Title + ": " + n.Message + " " + n.Details));
    });

    private async Task StartAsync()
    {
        Services? services = null;
        H = await PadWorkspaceHarness.CreateAsync(appServices: h =>
        {
            h.Bus.Window = Dispatcher.CurrentDispatcher;
            services = new Services(h.Services);
            services.Add<IUiDeliveryBus>(h.Bus).Add<IDateTimeProvider>(h.Clock).Add<IShellLauncherPort>(h.Shell).Add(h.Workspace)
                .Add<IStoreChangeWatch>(ActivatorUtilities.CreateInstance<SqliteStoreChangeWatch>(h.Services))
                .Add<IChatCardPort>(Chat).Add(Terminals);
            return services;
        });
        H.Clock.UtcNow = DateTimeOffset.UtcNow;
        services!.Add<ICardPlainTextProvider>(DefaultCardPlainTextProvider.Instance).Add<ICanvasChangeHistory>(H.History).Add<INotificationCenter>(H.Main.Notifications)
            .Add(new ChatCardAnswers(Chat, H.Items, H.Clock, H.Bus, H.Main.Notifications))
            .Add(new Maswadda.Application.Elements.Conversion.ElementConversionService(Maswadda.Application.Elements.Conversion.ElementConversionRegistry.CreateDefault(), H.Clock));
        AppServices = services;
        Host = new AppWindowsHost(services, H.Main, new AppShortcutFolders(Desktop, Startup, Program));
        Host.Attach(Full);
        Pad = await H.CreatePadAsync("Home");
        Second = await H.CreatePadAsync("Second");
        await H.Main.InitializeAsync();
        await H.Main.ShowPadAsync(Pad.Id);
    }

    public async Task<CanvasItemViewModel> NewAsync(CanvasItemType type, string? text = null, string? title = null, double x = 100)
    {
        CanvasItemViewModel card = (await H.Board.CreateElementAtAsync(type, x, 80, textContent: text, title: title, enterEditMode: false))!;
        H.Board.ClearSelection();
        return card;
    }

    public async Task<AppWindow> OpenAsync(AppTarget target)
    {
        Assert.True(await Host.OpenAsync(target), string.Join(" | ", Notifications.Notifications.Select(n => n.Title + ": " + n.Message + n.Details)));
        AppWindow window = Host.Windows.Single(w => w.ViewModel.Target == target);
        await HiddenDesktop.SettleAsync();
        await window.IdentityApplied;
        return window;
    }

    public Task<AppWindow> OpenAsync(CanvasItemViewModel card) => OpenAsync(AppTarget.Card(card.Id));

    public static async Task CloseAsync(AppWindow window)
    {
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>Waits for what comes by itself; the follower looks a few times a second.</summary>
    public static async Task UntilAsync(Func<bool> isSo, string what, int seconds = 10)
    {
        long end = Environment.TickCount64 + (seconds * 1000);
        while (!isSo())
        {
            Assert.True(Environment.TickCount64 < end, "Did not happen: " + what);
            await Task.Delay(20);
        }
    }

    public static IEnumerable<T> In<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T inner in In<T>(child))
            {
                yield return inner;
            }
        }
    }

    public static SidebarAction Entry(IEnumerable<SidebarAction> menu, params string[] path)
    {
        SidebarAction found = menu.Single(a => a.Label == path[0]);
        return path.Length == 1 ? found : Entry(found.Children!, path[1..]);
    }

    public static Task RunAsync(SidebarAction entry) => ((AsyncRelayCommand)entry.Command!).ExecuteAsync(null);

    public async ValueTask DisposeAsync()
    {
        foreach (AppWindow window in Host.Windows.ToList())
        {
            await CloseAsync(window);
        }

        Host.Dispose();
        Terminals.Dispose();
        await Task.Delay(500); // its look at the database ends; a connection that comes back later would keep the file open
        await H.DisposeAsync();
        for (int i = 0; i < 20 && Directory.Exists(_folder); i++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (IOException)
            {
                await Task.Delay(100); // a stopped program leaves its folder a moment later
            }
        }
    }

    /// <summary>Says a part at once and the rest when the test lets it.</summary>
    internal sealed class SlowChat : IChatCardPort
    {
        public TaskCompletionSource<string> Rest { get; } = new();

        public async Task<AiResult<ChatCardReply>> ReplyAsync(ChatCardRequest request, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            preview?.Report("Half");
            string text = await Rest.Task.WaitAsync(ct);
            return AiResult<ChatCardReply>.Ok(new ChatCardReply(text, null, null, []));
        }
    }

    internal sealed class FakeFullWindow : IFullWindow
    {
        public bool IsOpen { get; set; } = true;

        public int Shown { get; private set; }

        public int Ended { get; private set; }

        public void Show()
        {
            IsOpen = true;
            Shown++;
        }

        public Task EndAsync()
        {
            Ended++;
            return Task.CompletedTask;
        }
    }

    /// <summary>The app's own services over those of the database, with loggers that say nothing.</summary>
    private sealed class Services(IServiceProvider fallback) : IServiceProvider
    {
        private readonly Dictionary<Type, object> _own = [];

        public Services Add<T>(T service)
            where T : class
        {
            _own[typeof(T)] = service;
            return this;
        }

        public object? GetService(Type type) =>
            _own.TryGetValue(type, out object? own) ? own
            : fallback.GetService(type) ?? (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ILogger<>)
                ? typeof(NullLogger<>).MakeGenericType(type.GenericTypeArguments).GetField("Instance")!.GetValue(null)
                : null);
    }
}
