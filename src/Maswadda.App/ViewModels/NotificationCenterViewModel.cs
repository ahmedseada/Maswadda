using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>Presentation wrapper around a <see cref="NotificationItem"/>.</summary>
public sealed class NotificationItemViewModel : ObservableObject
{
    private bool _isRead;

    public NotificationItemViewModel(NotificationItem model)
    {
        Model = model;
        _isRead = model.IsRead;
    }

    public NotificationItem Model { get; }
    public Guid Id => Model.Id;
    public string Title => Model.Title;
    public string Message => Model.Message;
    public ToastSeverity Severity => Model.Severity;
    public NotificationCategory Category => Model.Category;
    public DateTimeOffset Timestamp => Model.Timestamp;
    public string? Details => Model.Details;
    public bool HasDetails => !string.IsNullOrWhiteSpace(Model.Details);
    public bool IsCrashOrError => Severity == ToastSeverity.Error || Category == NotificationCategory.Crash;
    public string FormattedTimestamp => Model.Timestamp.ToLocalTime().ToString("HH:mm:ss");
    public string CategoryLabel => Model.Category.ToString().ToUpperInvariant();

    public bool IsRead
    {
        get => _isRead;
        set => SetProperty(ref _isRead, value);
    }
}

/// <summary>
/// Central Notification Center and non-blocking Toast stack implementing <see cref="INotificationCenter"/>.
/// Subscribes to <see cref="IUiDeliveryBus"/> messages so worker threads and global fault handlers
/// surface cleanly on the UI thread without ever crashing the application.
/// </summary>
public sealed class NotificationCenterViewModel : ObservableObject, INotificationCenter, IDisposable
{
    private const int MaxHistoryCount = 200;
    private const int MaxVisibleToasts = 4;

    private readonly IUiDeliveryBus _deliveryBus;
    private readonly IClipboardPort _clipboard;
    private readonly IDateTimeProvider _clock;
    private readonly ISettingsService _settings;
    private readonly ILogger<NotificationCenterViewModel> _logger;
    private readonly IDisposable _toastSub;
    private readonly IDisposable _faultSub;
    private readonly CancellationTokenSource _disposeCts = new();

    private bool _isDrawerOpen;
    private int _unreadCount;
    private string _selectedCategoryFilter = "All";
    private int _disposed;

    public NotificationCenterViewModel(
        IUiDeliveryBus deliveryBus,
        IClipboardPort clipboard,
        IDateTimeProvider clock,
        ISettingsService settings,
        ILogger<NotificationCenterViewModel> logger)
    {
        _deliveryBus = deliveryBus;
        _clipboard = clipboard;
        _clock = clock;
        _settings = settings;
        _logger = logger;

        ToggleDrawerCommand = new RelayCommand(ToggleDrawer, onError: HandleInternalError);
        CloseDrawerCommand = new RelayCommand(() => IsDrawerOpen = false, onError: HandleInternalError);
        MarkAllReadCommand = new RelayCommand(MarkAllRead, () => UnreadCount > 0, HandleInternalError);
        ClearAllCommand = new RelayCommand(ClearAll, () => Notifications.Count > 0, HandleInternalError);
        SetCategoryFilterCommand = new RelayCommand(p => SetCategoryFilter(p as string), onError: HandleInternalError);
        DismissToastCommand = new RelayCommand(p =>
        {
            if (p is NotificationItemViewModel vm)
            {
                DismissToast(vm);
            }
        }, onError: HandleInternalError);
        CopyDetailsCommand = new RelayCommand(p =>
        {
            if (p is NotificationItemViewModel vm)
            {
                CopyNotificationDetails(vm);
            }
        }, onError: HandleInternalError);
        MarkItemReadCommand = new RelayCommand(p =>
        {
            if (p is NotificationItemViewModel vm && !vm.IsRead)
            {
                vm.IsRead = true;
                RecalculateUnreadCount();
            }
        }, onError: HandleInternalError);

        _toastSub = _deliveryBus.Subscribe<StatusToastMessage>(OnStatusToastReceived);
        _faultSub = _deliveryBus.Subscribe<BackgroundFaultMessage>(OnBackgroundFaultReceived);
    }

    public ObservableCollection<NotificationItemViewModel> Notifications { get; } = [];
    public ObservableCollection<NotificationItemViewModel> FilteredNotifications { get; } = [];
    public ObservableCollection<NotificationItemViewModel> ActiveToasts { get; } = [];

    public ICommand ToggleDrawerCommand { get; }
    public ICommand CloseDrawerCommand { get; }
    public ICommand MarkAllReadCommand { get; }
    public ICommand ClearAllCommand { get; }
    public ICommand SetCategoryFilterCommand { get; }
    public ICommand DismissToastCommand { get; }
    public ICommand CopyDetailsCommand { get; }
    public ICommand MarkItemReadCommand { get; }

    public bool IsDrawerOpen
    {
        get => _isDrawerOpen;
        set
        {
            if (SetProperty(ref _isDrawerOpen, value) && value)
            {
                RefreshFilteredNotifications();
            }
        }
    }

    public int UnreadCount
    {
        get => _unreadCount;
        private set
        {
            if (SetProperty(ref _unreadCount, value))
            {
                OnPropertyChanged(nameof(HasUnread));
                ((RelayCommand)MarkAllReadCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasUnread => UnreadCount > 0;

    public string SelectedCategoryFilter
    {
        get => _selectedCategoryFilter;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "All" : value;
            if (SetProperty(ref _selectedCategoryFilter, normalized))
            {
                RefreshFilteredNotifications();
            }
        }
    }

    /// <inheritdoc />
    public void Publish(
        string title,
        string message,
        ToastSeverity severity = ToastSeverity.Info,
        NotificationCategory category = NotificationCategory.System,
        string? details = null)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        string safeTitle = string.IsNullOrWhiteSpace(title) ? severity.ToString() : title.Trim();
        string safeMessage = string.IsNullOrWhiteSpace(message) ? safeTitle : message.Trim();
        _deliveryBus.Post(new StatusToastMessage(safeMessage, severity, details, safeTitle, category));
    }

    /// <inheritdoc />
    public void ReportCrash(string context, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string safeContext = string.IsNullOrWhiteSpace(context) ? "Application" : context.Trim();
        _logger.LogError(exception, "Recovered fault in {Context}.", safeContext);

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        string message = string.IsNullOrWhiteSpace(exception.Message)
            ? "An unexpected error occurred and was safely recovered."
            : exception.Message;

        _deliveryBus.Post(new StatusToastMessage(
            Message: message,
            Severity: ToastSeverity.Error,
            Details: exception.ToString(),
            Title: $"Recovered Fault • {safeContext}",
            Category: NotificationCategory.Crash));
    }

    private void OnBackgroundFaultReceived(BackgroundFaultMessage fault)
    {
        if (fault.Exception is not null)
        {
            _logger.LogError(fault.Exception, "Background fault during {Operation}: {Message}",
                fault.OperationName, fault.UserMessage);
        }
        else
        {
            _logger.LogWarning("Background fault during {Operation}: {Message}",
                fault.OperationName, fault.UserMessage);
        }

        var item = new NotificationItem(
            Guid.NewGuid(),
            $"Fault • {fault.OperationName}",
            fault.UserMessage,
            ToastSeverity.Error,
            NotificationCategory.Crash,
            _clock.UtcNow,
            fault.Exception?.ToString(),
            IsRead: false);

        AddNotificationOnUi(item);
    }

    private void OnStatusToastReceived(StatusToastMessage toast)
    {
        string title = !string.IsNullOrWhiteSpace(toast.Title)
            ? toast.Title!
            : toast.Severity switch
            {
                ToastSeverity.Success => "Completed",
                ToastSeverity.Warning => "Warning",
                ToastSeverity.Error => "Error",
                _ => "Notification"
            };

        var item = new NotificationItem(
            Guid.NewGuid(),
            title,
            toast.Message,
            toast.Severity,
            toast.Category,
            _clock.UtcNow,
            toast.Details,
            IsRead: false);

        AddNotificationOnUi(item);
    }

    private void AddNotificationOnUi(NotificationItem item)
    {
        var vm = new NotificationItemViewModel(item);

        Notifications.Insert(0, vm);
        while (Notifications.Count > MaxHistoryCount)
        {
            Notifications.RemoveAt(Notifications.Count - 1);
        }

        RefreshFilteredNotifications();
        RecalculateUnreadCount();
        ((RelayCommand)ClearAllCommand).NotifyCanExecuteChanged();

        if (!vm.IsCrashOrError && !_settings.Current.ShowToastNotifications)
        {
            return;
        }

        ActiveToasts.Insert(0, vm);
        while (ActiveToasts.Count > MaxVisibleToasts)
        {
            ActiveToasts.RemoveAt(ActiveToasts.Count - 1);
        }

        if (!vm.IsCrashOrError)
        {
            int configuredSeconds = Math.Clamp(_settings.Current.ToastDurationSeconds, 2, 30);
            TimeSpan ttl = vm.Severity == ToastSeverity.Warning
                ? TimeSpan.FromSeconds(Math.Max(configuredSeconds, 7))
                : TimeSpan.FromSeconds(configuredSeconds);
            ScheduleToastAutoDismiss(vm, ttl);
        }
    }

    private void ScheduleToastAutoDismiss(NotificationItemViewModel vm, TimeSpan delay)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, _disposeCts.Token).ConfigureAwait(false);
                await _deliveryBus.RunOnUiAsync(() => DismissToast(vm), _disposeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignored on shutdown.
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ignored auto-dismiss failure.");
            }
        });
    }

    private void DismissToast(NotificationItemViewModel vm) => ActiveToasts.Remove(vm);

    private void ToggleDrawer() => IsDrawerOpen = !IsDrawerOpen;

    private void MarkAllRead()
    {
        foreach (NotificationItemViewModel item in Notifications)
        {
            item.IsRead = true;
        }

        RecalculateUnreadCount();
    }

    private void ClearAll()
    {
        Notifications.Clear();
        FilteredNotifications.Clear();
        ActiveToasts.Clear();
        RecalculateUnreadCount();
        ((RelayCommand)ClearAllCommand).NotifyCanExecuteChanged();
    }

    private void SetCategoryFilter(string? category) =>
        SelectedCategoryFilter = string.IsNullOrWhiteSpace(category) ? "All" : category;

    private void RefreshFilteredNotifications()
    {
        FilteredNotifications.Clear();
        foreach (NotificationItemViewModel item in Notifications)
        {
            if (MatchesFilter(item))
            {
                FilteredNotifications.Add(item);
            }
        }
    }

    private bool MatchesFilter(NotificationItemViewModel item) =>
        SelectedCategoryFilter.Equals("All", StringComparison.OrdinalIgnoreCase) ||
        item.Category.ToString().Equals(SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase);

    private void RecalculateUnreadCount()
    {
        int count = 0;
        foreach (NotificationItemViewModel item in Notifications)
        {
            if (!item.IsRead)
            {
                count++;
            }
        }

        UnreadCount = count;
    }

    private void CopyNotificationDetails(NotificationItemViewModel vm)
    {
        string text = vm.HasDetails
            ? $"[{vm.Timestamp:u}] {vm.Title}\n{vm.Message}\n\n{vm.Details}"
            : $"[{vm.Timestamp:u}] {vm.Title}\n{vm.Message}";

        _clipboard.SetText(text);
        Publish("Copied", "Notification details copied to clipboard.", ToastSeverity.Success, NotificationCategory.System);
    }

    private void HandleInternalError(Exception ex) =>
        _logger.LogError(ex, "Internal error inside NotificationCenterViewModel.");

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _toastSub.Dispose();
        _faultSub.Dispose();
        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }
}
