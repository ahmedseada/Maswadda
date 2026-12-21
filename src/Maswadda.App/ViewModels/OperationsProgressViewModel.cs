using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>Live presentation wrapper for a <see cref="TrackedOperation"/>.</summary>
public sealed class TrackedOperationViewModel : ObservableObject
{
    private string _title;
    private string? _detail;
    private double? _progressPercent;
    private OperationState _state;
    private DateTimeOffset _startedAt;
    private DateTimeOffset _updatedAt;

    public TrackedOperationViewModel(TrackedOperation model)
    {
        Id = model.Id;
        _title = model.Title;
        _detail = model.Detail;
        _progressPercent = model.ProgressPercent;
        _state = model.State;
        _startedAt = model.StartedAt;
        _updatedAt = model.UpdatedAt;
    }

    public Guid Id { get; }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string? Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    public double? ProgressPercent
    {
        get => _progressPercent;
        private set
        {
            if (SetProperty(ref _progressPercent, value))
            {
                OnPropertyChanged(nameof(IsIndeterminate));
                OnPropertyChanged(nameof(ProgressValue));
                OnPropertyChanged(nameof(ProgressText));
            }
        }
    }

    public bool IsIndeterminate => ProgressPercent is null;
    public double ProgressValue => ProgressPercent ?? 0.0;
    public string ProgressText => ProgressPercent is double p ? $"{Math.Round(p)}%" : string.Empty;

    public OperationState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(IsCompleted));
                OnPropertyChanged(nameof(IsFailed));
                OnPropertyChanged(nameof(StateLabel));
            }
        }
    }

    public bool IsRunning => State == OperationState.Running;
    public bool IsCompleted => State == OperationState.Completed;
    public bool IsFailed => State is OperationState.Failed or OperationState.Cancelled;
    public string StateLabel => State.ToString().ToUpperInvariant();

    public string FormattedUpdatedAt => _updatedAt.ToLocalTime().ToString("HH:mm:ss");

    public string FormattedElapsed
    {
        get
        {
            TimeSpan elapsed = _updatedAt - _startedAt;
            if (elapsed.TotalSeconds < 1)
            {
                return $"{Math.Max(0, (int)elapsed.TotalMilliseconds)} ms";
            }

            return $"{elapsed.TotalSeconds:0.#}s";
        }
    }

    public void Update(TrackedOperation model)
    {
        Title = model.Title;
        Detail = model.Detail;
        ProgressPercent = model.ProgressPercent;
        State = model.State;
        _startedAt = model.StartedAt;
        _updatedAt = model.UpdatedAt;
        OnPropertyChanged(nameof(FormattedUpdatedAt));
        OnPropertyChanged(nameof(FormattedElapsed));
    }
}

/// <summary>
/// Tracks live running and recently finished background/UI operations via <see cref="IUiDeliveryBus"/>
/// and drives the status pill + Operations Activity popover.
/// </summary>
public sealed class OperationsProgressViewModel : ObservableObject, IDisposable
{
    private const int MaxRecentCount = 10;

    private readonly IUiDeliveryBus _deliveryBus;
    private readonly IOperationTracker _tracker;
    private readonly ILogger<OperationsProgressViewModel> _logger;
    private readonly IDisposable _progressSub;

    private TrackedOperationViewModel? _primaryOperation;
    private bool _isPopoverOpen;
    private int _disposed;

    public OperationsProgressViewModel(
        IUiDeliveryBus deliveryBus,
        IOperationTracker tracker,
        ILogger<OperationsProgressViewModel> logger)
    {
        _deliveryBus = deliveryBus;
        _tracker = tracker;
        _logger = logger;

        TogglePopoverCommand = new RelayCommand(() => IsPopoverOpen = !IsPopoverOpen, onError: HandleInternalError);
        ClosePopoverCommand = new RelayCommand(() => IsPopoverOpen = false, onError: HandleInternalError);
        ClearRecentCommand = new RelayCommand(() => RecentOperations.Clear(), () => RecentOperations.Count > 0, HandleInternalError);

        _progressSub = _deliveryBus.Subscribe<OperationProgressMessage>(OnOperationProgressReceived);

        foreach (TrackedOperation op in _tracker.ActiveOperations)
        {
            ApplyOperationOnUi(op);
        }
    }

    public ObservableCollection<TrackedOperationViewModel> ActiveOperations { get; } = [];
    public ObservableCollection<TrackedOperationViewModel> RecentOperations { get; } = [];

    public ICommand TogglePopoverCommand { get; }
    public ICommand ClosePopoverCommand { get; }
    public ICommand ClearRecentCommand { get; }

    public bool HasActiveOperations => ActiveOperations.Count > 0;
    public int ActiveOperationsCount => ActiveOperations.Count;

    public TrackedOperationViewModel? PrimaryOperation
    {
        get => _primaryOperation;
        private set => SetProperty(ref _primaryOperation, value);
    }

    public bool IsPopoverOpen
    {
        get => _isPopoverOpen;
        set => SetProperty(ref _isPopoverOpen, value);
    }

    private void OnOperationProgressReceived(OperationProgressMessage message)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        ApplyOperationOnUi(message.Operation);
    }

    private void ApplyOperationOnUi(TrackedOperation op)
    {
        TrackedOperationViewModel? activeVm = ActiveOperations.FirstOrDefault(x => x.Id == op.Id);

        if (op.State == OperationState.Running)
        {
            if (activeVm is null)
            {
                activeVm = new TrackedOperationViewModel(op);
                ActiveOperations.Insert(0, activeVm);
            }
            else
            {
                activeVm.Update(op);
            }

            PrimaryOperation = activeVm;
        }
        else
        {
            if (activeVm is not null)
            {
                ActiveOperations.Remove(activeVm);
                activeVm.Update(op);
            }
            else
            {
                activeVm = new TrackedOperationViewModel(op);
            }

            TrackedOperationViewModel? existingRecent = RecentOperations.FirstOrDefault(x => x.Id == op.Id);
            if (existingRecent is not null)
            {
                existingRecent.Update(op);
            }
            else
            {
                RecentOperations.Insert(0, activeVm);
                while (RecentOperations.Count > MaxRecentCount)
                {
                    RecentOperations.RemoveAt(RecentOperations.Count - 1);
                }
            }

            PrimaryOperation = ActiveOperations.FirstOrDefault();
            ((RelayCommand)ClearRecentCommand).NotifyCanExecuteChanged();
        }

        OnPropertyChanged(nameof(HasActiveOperations));
        OnPropertyChanged(nameof(ActiveOperationsCount));
    }

    private void HandleInternalError(Exception ex) =>
        _logger.LogDebug(ex, "Ignored error in OperationsProgressViewModel.");

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _progressSub.Dispose();
    }
}
