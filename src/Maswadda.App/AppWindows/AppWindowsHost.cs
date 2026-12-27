using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.AppWindows.Export;
using Maswadda.App.Elements;
using Maswadda.App.Sharing;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.AppWindows;

/// <summary>What app windows need of the full window.</summary>
public interface IFullWindow
{
    /// <summary>It is on the screen or in the taskbar.</summary>
    bool IsOpen { get; }

    /// <summary>Opens it when it is not, and brings it to the front.</summary>
    void Show();

    /// <summary>Ends Maswadda without a question: the last app window was closed and there is no full window.</summary>
    Task EndAsync();
}

/// <summary>
/// Opens cards and pads as apps: each in a window of its own with a board of its own, so that every type of card works in it
/// without any code of its own. The boards share the stored cards, the one undo history and everything that runs.
/// </summary>
public sealed class AppWindowsHost : IDisposable
{
    private readonly IServiceProvider _app;
    private readonly MainViewModel _main;
    private readonly BoardWorkspaceService _workspace;
    private readonly ICanvasItemRepository _items;
    private readonly IUiDeliveryBus _bus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger _logger;
    private readonly AppWindowFollower? _follower;
    private readonly OpenAsAppActions _actions;
    private readonly TerminalSessionService? _terminals;
    private readonly List<AppWindow> _windows = [];
    private readonly Dictionary<AppTarget, Task<bool>> _opening = [];
    private readonly AppShortcutFolders _folders;
    private readonly Dictionary<AppTarget, ExportAsAppWindow> _exports = [];
    private IFullWindow? _full;
    private int _tabs;

    public AppWindowsHost(IServiceProvider app, MainViewModel main, AppShortcutFolders? folders = null, bool? isExported = null)
    {
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _workspace = app.GetRequiredService<BoardWorkspaceService>();
        _items = app.GetRequiredService<ICanvasItemRepository>();
        _bus = app.GetRequiredService<IUiDeliveryBus>();
        _notifications = app.GetRequiredService<INotificationCenter>();
        _logger = app.GetService<ILogger<AppWindowsHost>>() ?? (ILogger)NullLogger.Instance;
        IsExported = isExported ?? ExportedApp.Current is not null;
        Settings = new AppWindowSettingsStore(app.GetRequiredService<IUiStateStore>());
        Icons = new AppIcons(app.GetRequiredService<MaswaddaStorageOptions>().DataDirectory);
        Shortcuts = new AppShortcuts(_folders = folders ?? AppShortcutFolders.OfUser());
        if (app.GetService<IStoreChangeWatch>() is { } watch)
        {
            _follower = new AppWindowFollower(watch, _workspace, _items, app.GetRequiredService<IConnectionRepository>(), _bus, FollowedBoards, PadIsGoneAsync, _logger);
        }

        _actions = new OpenAsAppActions(target => OpenAsync(target), ExportAsync, target => PinAsync(target), ex => Report("Open as App", ex));
        main.Board.CardActionProviders.Add(_actions);
        main.ExportPadAsApp = pad => _ = GuardAsync("Export as App", () => ExportAsync(AppTarget.Pad(pad)));
        main.OpenPadAsApp = pad => _ = OpenAsync(AppTarget.Pad(pad));
        main.CommandEntryProviders.Add(CommandEntries);
        main.PadDeleted += OnPadDeleted;
        _terminals = app.GetService<TerminalSessionService>();
        if (_terminals is not null)
        {
            _tabs = _terminals.Sessions.Count;
            _terminals.Changed += OnTerminalTabs;
        }

        ShowFullWhenItAsks(main.Dialog, nameof(DialogViewModel.IsOpen), () => main.Dialog.IsOpen, main.Dialog.Cancel);
        ShowFullWhenItAsks(main.Settings, nameof(SettingsViewModel.IsOpen), () => main.Settings.IsOpen, () => main.Settings.IsOpen = false);
        ShowFullWhenItAsks(main.AiWorkbench, nameof(AiWorkbenchViewModel.IsOpen), () => main.AiWorkbench.IsOpen, main.AiWorkbench.Close);
    }

    /// <summary>This program is one exported card or pad. It has no full window, shares nothing and writes only in its own folder.</summary>
    public bool IsExported { get; }

    public IReadOnlyList<AppWindow> Windows => _windows;

    /// <summary>The pads that are open in app windows, also for a window with only one of their cards.</summary>
    public IEnumerable<Guid> OpenPads => _windows.Select(w => w.ViewModel.Board.ActiveBoard?.Id).OfType<Guid>().Distinct();

    /// <summary>A window opened, closed or followed its card to another pad.</summary>
    public event EventHandler? OpenPadsChanged;

    public AppWindowSettingsStore Settings { get; }

    public AppIcons Icons { get; }

    public AppShortcuts Shortcuts { get; }

    /// <summary>The window the user works in: an app window, or the full one. For questions and pickers that need an owner.</summary>
    public static Window? Front()
    {
        System.Windows.Application? app = System.Windows.Application.Current;
        return app?.Windows.OfType<AppWindow>().FirstOrDefault(w => w.IsActive) is { } active ? active : app?.MainWindow;
    }

    public void Attach(IFullWindow full) => _full = full ?? throw new ArgumentNullException(nameof(full));

    /// <summary>Opens the window of a card or pad, or brings it to the front. False when there is no such card or pad.</summary>
    public Task<bool> OpenAsync(AppTarget target)
    {
        if (_windows.FirstOrDefault(w => w.ViewModel.Target == target) is { } open)
        {
            BringForward(open);
            return Task.FromResult(true);
        }

        if (!_opening.TryGetValue(target, out Task<bool>? opening))
        {
            _opening[target] = opening = OpenNewAsync(target);
            _ = ForgetAsync();
        }

        return opening;

        async Task ForgetAsync()
        {
            await Task.WhenAny(opening);
            _opening.Remove(target);
        }
    }

    /// <summary>Opens the window of a card and keeps it over all windows. Its menu ends that; closing it leaves the card as it is.</summary>
    public async Task<bool> PinAsync(AppTarget target)
    {
        if (_windows.All(w => w.ViewModel.Target != target) && await Task.Run(() => Settings.OfAsync(target)) is { IsOnTop: false } settings)
        {
            await Task.Run(() => Settings.SaveAsync(target, settings with { IsOnTop = true })); // so that it is on top from the start
        }

        if (!await OpenAsync(target))
        {
            return false;
        }

        await (_windows.FirstOrDefault(w => w.ViewModel.Target == target)?.ViewModel.PinAsync() ?? Task.CompletedTask);
        return true;
    }

    /// <summary>Opens the dialog that makes a program of its own out of a card or pad.</summary>
    public async Task ExportAsync(AppTarget target)
    {
        if (_exports.TryGetValue(target, out ExportAsAppWindow? open))
        {
            BringForward(open);
            return;
        }

        Window? owner = Front();
        foreach (BoardViewModel board in AllBoards().ToList())
        {
            await board.CommitTypedInAsync(); // what is typed goes along
        }

        string? title = target.Kind == AppTargetKind.Pad
            ? (await Task.Run(() => _workspace.GetBoardAsync(target.Id)))?.Title
            : (await Task.Run(() => _items.GetByIdAsync(target.Id)))?.Title;
        AppWindowSettings settings = await Task.Run(() => Settings.OfAsync(target));
        if (_exports.ContainsKey(target))
        {
            return; // clicked twice
        }

        AppExporter exporter = ActivatorUtilities.CreateInstance<AppExporter>(_app);
        var window = new ExportAsAppWindow(new ExportAsAppViewModel(settings.Name ?? title ?? "Maswadda", target.Kind == AppTargetKind.Card, new ExportServices(
            ct => exporter.PlanAsync(target, ct),
            (plan, choice, progress, ct) => exporter.ExportAsync(plan, choice, settings, progress, ct),
            _folders.Desktop,
            () => ((IElementCreationServices)_main).PickFolder("Where to put the app"),
            path => _ = GuardAsync("Show in Folder", () => Task.Run(() => _app.GetRequiredService<IShellLauncherPort>().RevealInExplorer(path))),
            ex => Report("Export as App", ex))));
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
        }

        _exports[target] = window;
        window.Closed += (_, _) => _exports.Remove(target);

        // In steps, so that the other windows go on in between.
        await Dispatcher.Yield(DispatcherPriority.Background);
        new WindowInteropHelper(window).EnsureHandle();
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (_exports.ContainsKey(target))
        {
            window.Show();
        }
    }

    /// <summary>An exported app has no full window: what would be shown there is its own window.</summary>
    internal void ShowInstead()
    {
        if (_windows.LastOrDefault() is { } window)
        {
            BringForward(window);
        }
    }

    /// <summary>A second start of Maswadda asks for a card or pad, or with null for the full window.</summary>
    public async Task<bool> TakeWishAsync(AppTarget? target)
    {
        bool done = false;
        await _bus.RunOnUiAsync(async () =>
        {
            if (target is { } app)
            {
                if (!await OpenAsync(app))
                {
                    _full?.Show(); // where it says that the card or pad is gone; a second Maswadda would not help
                }

                done = true;
            }
            else if (_full is { IsOpen: false } full)
            {
                full.Show();
                done = true;
            }
        });
        return done;
    }

    /// <summary>The full window closes. True: app windows are open, so Maswadda goes on without it.</summary>
    public bool GoesOnWithoutFullWindow => _windows.Count > 0;

    /// <summary>The user goes on in a window: what is typed in the others is saved first, so no window writes over another.</summary>
    public async Task OnActivatedAsync(BoardViewModel board)
    {
        ArgumentNullException.ThrowIfNull(board);
        foreach (BoardViewModel other in AllBoards().Where(b => b != board && b.ActiveBoard is { } pad && pad.Id == board.ActiveBoard?.Id).ToList())
        {
            try
            {
                await other.CommitTypedInAsync();
            }
            catch (Exception ex)
            {
                Report("Save Card", ex);
            }
        }
    }

    public void Dispose()
    {
        _follower?.Dispose();
        _main.PadDeleted -= OnPadDeleted;
        if (_terminals is not null)
        {
            _terminals.Changed -= OnTerminalTabs;
        }

        _main.CommandEntryProviders.Remove(CommandEntries);
        _main.Board.CardActionProviders.Remove(_actions);
    }

    internal void Report(string what, Exception ex) => _notifications.ReportCrash(what, ex);

    internal string? PickFile(string title, string filter) => ((IElementCreationServices)_main).PickFile(title, filter);

    internal Geometry? FindShape(string key) =>
        System.Windows.Application.Current?.TryFindResource(key) as Geometry;

    internal async Task ShowInFullWindowAsync(AppWindowViewModel window)
    {
        await window.Board.CommitTypedInAsync();
        _full?.Show();
        if (window is { IsCard: true, Board.ActiveBoard: { } pad })
        {
            _main.OpenCardLink(pad.Id, window.Target.Id);
        }
        else
        {
            await _main.ShowPadAsync(window.Target.Id);
        }
    }

    /// <summary>The card left the pad of its window: it was converted, moved to another pad, or deleted.</summary>
    internal void LookForCard(AppWindowViewModel window) => _ = GuardAsync("Follow Card", async () =>
    {
        await Task.Yield(); // a converted card comes back at once
        if (window.TryFindCard())
        {
            return;
        }

        CanvasItem? card = await Task.Run(() => _items.GetByIdAsync(window.Target.Id));
        if (window.TryFindCard())
        {
            return;
        }

        if (card is not null && card.BoardId != window.Board.ActiveBoard?.Id && await LoadAsync(card.BoardId) is { } pad)
        {
            await window.ShowAsync(pad);
            OpenPadsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        await SayGoneAsync(window, "This card was deleted. The window closes.");
    });

    private IEnumerable<QuickOpenEntry> CommandEntries() => _main.Board.ActiveBoard is not { } pad
        ? []
        :
        [
            new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Deploy: open this pad as an app", "A window with only this pad, live with this one", null, () => _ = OpenAsync(AppTarget.Pad(pad.Id)))
            {
                Group = QuickOpenViewModel.CommandsGroup
            },
            new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Deploy: export this pad as an app…", "A program of its own, for a PC without Maswadda", null, () => _ = GuardAsync("Export as App", () => ExportAsync(AppTarget.Pad(pad.Id))))
            {
                Group = QuickOpenViewModel.CommandsGroup
            }
        ];

    private IEnumerable<BoardViewModel> AllBoards() => _windows.Select(w => w.ViewModel.Board).Append(_main.Board);

    /// <summary>The boards of app windows, and the full window's while it shows one of their pads.</summary>
    private IReadOnlyList<BoardViewModel> FollowedBoards()
    {
        List<BoardViewModel> boards = [.. _windows.Select(w => w.ViewModel.Board).Where(b => b.HasActiveBoard)];
        if (_main.Board.ActiveBoard is { } open && boards.Any(b => b.ActiveBoard!.Id == open.Id))
        {
            boards.Add(_main.Board);
        }

        return boards;
    }

    private async Task<bool> OpenNewAsync(AppTarget target)
    {
        AppWindow? window = null;
        try
        {
            (Guid? padId, AppWindowSettings settings) = await Task.Run(async () =>
            {
                Guid? pad = target.Kind == AppTargetKind.Pad
                    ? (await _workspace.GetBoardAsync(target.Id).ConfigureAwait(false))?.Id
                    : (await _items.GetByIdAsync(target.Id).ConfigureAwait(false))?.BoardId;
                return (pad, await Settings.OfAsync(target).ConfigureAwait(false));
            });
            if (padId is not { } id)
            {
                _notifications.Publish("Open as app", target.Kind == AppTargetKind.Card ? "That card is not there any more." : "That pad is not there any more.", ToastSeverity.Warning);
                return false;
            }

            // What is typed on it in the full window goes along.
            if (_main.Board.ActiveBoard?.Id == id)
            {
                await _main.Board.CommitTypedInAsync();
            }

            window = Create(target, settings);
            Place(window, settings, target.Kind == AppTargetKind.Card ? _main.Board.Items.FirstOrDefault(i => i.Id == target.Id) : null);

            // In steps, so that the windows that are open already go on in between.
            new WindowInteropHelper(window).EnsureHandle();
            await Dispatcher.Yield(DispatcherPriority.Background);
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (await LoadAsync(id) is not { } pad || !_windows.Contains(window))
            {
                return _windows.Contains(window) && await LeaveAsync(window);
            }

            await window.ViewModel.ShowAsync(pad);
            OpenPadsChanged?.Invoke(this, EventArgs.Empty);
            if (window.ViewModel.IsCard && window.ViewModel.Card is null)
            {
                return await LeaveAsync(window);
            }

            _follower?.Start();
            return true;
        }
        catch (Exception ex)
        {
            Report("Open as App", ex);
            window?.Close();
            return false;
        }

        async Task<bool> LeaveAsync(AppWindow gone)
        {
            await SayGoneAsync(gone.ViewModel, "It was deleted just now. The window closes.");
            return false;
        }
    }

    private Task<BoardSnapshot?> LoadAsync(Guid pad) => Task.Run(() => _workspace.LoadBoardAsync(pad));

    private AppWindow Create(AppTarget target, AppWindowSettings settings)
    {
        var services = new AppWindowServices(_app);
        BoardViewModel board = services.Board;
        board.PadDirectory = _main.Board.PadDirectory;
        board.BoardTitleResolver = _main.Board.BoardTitleResolver;
        board.TaskCounts = _main.Board.TaskCounts;
        board.CreationServices = new CreationServices(_main, services.Dialog, () => board.ActiveBoard?.Id);
        board.NavigateToBoardRequested += (_, pad) => _ = GuardAsync("Open Nested Pad", async () =>
        {
            _full?.Show();
            await _main.ShowPadAsync(pad);
        });
        if (target.Kind == AppTargetKind.Pad && !IsExported)
        {
            board.CardActionProviders.Add(_actions);
        }

        var viewModel = new AppWindowViewModel(target, services, this, settings);
        var window = new AppWindow(viewModel, this);
        window.CommandBindings.Add(new System.Windows.Input.CommandBinding(TerminalCommands.OpenFolder, (_, e) =>
        {
            e.Handled = true;
            _full?.Show();
            if (System.Windows.Application.Current?.MainWindow is { } full && full != window)
            {
                TerminalCommands.OpenFolder.Execute(e.Parameter, full);
            }
        }));
        (IsExported ? null : _app.GetService<FillCard.FillCardHost>())?.Attach(window, board);
        IDisposable? shared = (IsExported ? null : _app.GetService<SharingHost>())?.Follow(board, window.TypingArea);
        _windows.Add(window);
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            OpenPadsChanged?.Invoke(this, EventArgs.Empty);
            shared?.Dispose();
            viewModel.Dispose();
            if (_windows.Count == 0 && _full is { IsOpen: false } full)
            {
                _ = GuardAsync("Close Maswadda", full.EndAsync);
            }
        };
        return window;
    }

    private static void Place(AppWindow window, AppWindowSettings settings, CanvasItemViewModel? card)
    {
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!settings.ForgetsPlace && settings.Place is { } place && place.IsOn(screens))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            (window.Left, window.Top, window.Width, window.Height) = (place.Left, place.Top, place.Width, place.Height);
            window.WindowState = place.IsMaximized ? WindowState.Maximized : WindowState.Normal;
            return;
        }

        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        (window.Width, window.Height) = window.ViewModel.IsPad ? (1000, 680)
            : (Math.Clamp((card?.Width ?? 380) + 30, 300, 900), Math.Clamp((card?.Height ?? 320) + 40, 200, 760));
    }

    private static void BringForward(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            SystemCommands.RestoreWindow(window); // to maximized when it was
        }

        window.Activate();
    }

    private void OnPadDeleted(object? sender, Guid pad) => _ = PadIsGoneAsync(pad);

    private Task PadIsGoneAsync(Guid pad) => _bus.RunOnUiAsync(() =>
    {
        foreach (AppWindow window in _windows.Where(w => w.ViewModel.Board.ActiveBoard?.Id == pad && w.ViewModel.Notice is null).ToList())
        {
            _ = GuardAsync("Close Window", () => SayGoneAsync(window.ViewModel, window.ViewModel.IsPad ? "This pad was deleted. The window closes." : "The pad of this card was deleted. The window closes."));
        }
    });

    /// <summary>Long enough to read it, and to undo a deletion: then the window goes on.</summary>
    public TimeSpan ReadingTime { get; set; } = TimeSpan.FromSeconds(6);

    private async Task SayGoneAsync(AppWindowViewModel window, string notice)
    {
        window.SayGone(notice);
        await Task.Delay(ReadingTime);
        if (window.Notice is not null && _windows.FirstOrDefault(w => w.ViewModel == window) is { } open)
        {
            if ((await Settings.OfAsync(window.Target)).StartupShortcut is { } startup)
            {
                await AppShortcuts.DeleteAsync(startup); // it would open nothing at every start of Windows
            }

            await Settings.SaveAsync(window.Target, null);
            open.Close();
        }
    }

    /// <summary>Settings, questions and panels of the full window need it to be seen.</summary>
    private void ShowFullWhenItAsks(System.ComponentModel.INotifyPropertyChanged part, string property, Func<bool> isOpen, Action close) =>
        part.PropertyChanged += (_, e) =>
        {
            if (IsExported && e.PropertyName == property && isOpen())
            {
                // Nobody would see it. Not at once: who opens it may still be at it.
                _ = _bus.RunOnUiAsync(async () =>
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    close();
                    _notifications.Publish("Not in this app", "This needs Maswadda itself.", ToastSeverity.Warning);
                });
                return;
            }

            if (e.PropertyName == property && isOpen() && _full is not null && (!_full.IsOpen || _windows.Any(w => w.IsActive)))
            {
                _full.Show();
            }
        };

    /// <summary>The terminal panel is in the full window: a tab that a card in an app window opens there has to be seen.</summary>
    private void OnTerminalTabs(object? sender, EventArgs e)
    {
        bool isNew = _terminals!.Sessions.Count > _tabs;
        _tabs = _terminals.Sessions.Count;
        if (isNew && _windows.Count > 0 && _full is not null && (!_full.IsOpen || _windows.Any(w => w.IsActive)))
        {
            _full.Show();
        }
    }

    private async Task GuardAsync(string what, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Report(what, ex);
        }
    }

    /// <summary>The questions of a new card in the window where it is added; pads and pickers are the app's.</summary>
    private sealed class CreationServices(MainViewModel main, IDialogService dialog, Func<Guid?> pad) : IElementCreationServices
    {
        public Task<string?> PromptAsync(string title, string message, string initialValue, string? placeholder, string confirmLabel) =>
            dialog.PromptAsync(title, message, initialValue, placeholder ?? string.Empty, confirmLabel, "Cancel");

        public Task<ElementBoardChoice?> PickBoardAsync(string title) => main.PickPadAsync(title, dialog, pad());

        public string? PickFolder(string title) => ((IElementCreationServices)main).PickFolder(title);

        public string? PickFile(string title, string filter) => ((IElementCreationServices)main).PickFile(title, filter);
    }
}
