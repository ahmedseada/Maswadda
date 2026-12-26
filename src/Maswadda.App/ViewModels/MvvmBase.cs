using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Maswadda.App.Services;

namespace Maswadda.App.ViewModels;

/// <summary>Base class for observable ViewModels implementing <see cref="INotifyPropertyChanged"/>.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected bool SetProperty<T>(ref T field, T value, Action? onChanged, [CallerMemberName] string? propertyName = null)
    {
        if (!SetProperty(ref field, value, propertyName))
        {
            return false;
        }

        onChanged?.Invoke();
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected static void NotifyCommands(params ICommand[] commands)
    {
        foreach (ICommand command in commands)
        {
            switch (command)
            {
                case RelayCommand rc:
                    rc.NotifyCanExecuteChanged();
                    break;
                case AsyncRelayCommand arc:
                    arc.NotifyCanExecuteChanged();
                    break;
                case INotifyCanExecute notify:
                    notify.NotifyCanExecuteChanged();
                    break;
            }
        }
    }
}

/// <summary>Common notification interface for generic command implementations.</summary>
public interface INotifyCanExecute : ICommand
{
    void NotifyCanExecuteChanged();
}

/// <summary>Reusable base for slide-over drawer ViewModels avoiding repeated open/close/toggle state.</summary>
public abstract class DrawerViewModelBase : ObservableObject
{
    private bool _isOpen;

    protected DrawerViewModelBase(Action<Exception>? onError = null)
    {
        OpenDrawerCommand = new RelayCommand(Open, onError: onError);
        CloseDrawerCommand = new RelayCommand(Close, onError: onError);
        ToggleDrawerCommand = new RelayCommand(Toggle, onError: onError);
    }

    public ICommand OpenDrawerCommand { get; }
    public ICommand CloseDrawerCommand { get; }
    public ICommand ToggleDrawerCommand { get; }

    public virtual bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value))
            {
                if (value)
                {
                    OnOpened();
                }
                else
                {
                    OnClosed();
                }
            }
        }
    }

    public virtual void Open() => IsOpen = true;
    public virtual void Close() => IsOpen = false;
    public void Toggle() => IsOpen = !IsOpen;

    protected virtual void OnOpened() { }
    protected virtual void OnClosed() { }
}

/// <summary>Synchronous <see cref="ICommand"/> that traps exceptions so UI callbacks never crash.</summary>
public class RelayCommand : INotifyCanExecute
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private readonly Action<Exception>? _onError;

    public RelayCommand(
        Action execute,
        Func<bool>? canExecute = null,
        Action<Exception>? onError = null)
        : this(
            _ => execute(),
            canExecute is null ? null : _ => canExecute(),
            onError)
    {
        ArgumentNullException.ThrowIfNull(execute);
        Source = execute;
    }

    public RelayCommand(
        Action<object?> execute,
        Func<object?, bool>? canExecute = null,
        Action<Exception>? onError = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
        _onError = onError;
        Source = execute;
    }

    /// <summary>The method that was given, behind the wrapping: its name says what the user did (<see cref="LastUserAction"/>).</summary>
    private protected Delegate Source { get; init; }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        try
        {
            return _canExecute?.Invoke(parameter) ?? true;
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
            return false;
        }
    }

    public void Execute(object? parameter)
    {
        try
        {
            if (CanExecute(parameter))
            {
                LastUserAction.NoteCommand(Source);
                _execute(parameter);
            }
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
        }
    }

    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Strongly-typed generic <see cref="RelayCommand"/> eliminating manual parameter casts.</summary>
public sealed class RelayCommand<T> : RelayCommand
{
    public RelayCommand(
        Action<T?> execute,
        Func<T?, bool>? canExecute = null,
        Action<Exception>? onError = null)
        : base(
            p => execute(ConvertParameter(p)),
            canExecute is null ? null : p => canExecute(ConvertParameter(p)),
            onError)
    {
        ArgumentNullException.ThrowIfNull(execute);
        Source = execute;
    }

    private static T? ConvertParameter(object? parameter) =>
        parameter is T typed ? typed : default;
}

/// <summary>
/// Asynchronous <see cref="ICommand"/> with reentrancy protection and defensive exception trapping
/// so <c>async void Execute</c> never throws unhandled exceptions onto the WPF dispatcher.
/// </summary>
public class AsyncRelayCommand : INotifyCanExecute
{
    private readonly Func<object?, CancellationToken, Task> _executeAsync;
    private readonly Func<object?, bool>? _canExecute;
    private readonly Action<Exception>? _onError;
    private readonly bool _allowReentrancy;
    private int _executingCount;

    public AsyncRelayCommand(
        Func<Task> executeAsync,
        Func<bool>? canExecute = null,
        Action<Exception>? onError = null,
        bool allowReentrancy = false)
        : this(
            (_, _) => executeAsync(),
            canExecute is null ? null : _ => canExecute(),
            onError,
            allowReentrancy)
    {
        ArgumentNullException.ThrowIfNull(executeAsync);
        Source = executeAsync;
    }

    public AsyncRelayCommand(
        Func<object?, Task> executeAsync,
        Func<object?, bool>? canExecute = null,
        Action<Exception>? onError = null,
        bool allowReentrancy = false)
        : this(
            (param, _) => executeAsync(param),
            canExecute,
            onError,
            allowReentrancy)
    {
        ArgumentNullException.ThrowIfNull(executeAsync);
        Source = executeAsync;
    }

    public AsyncRelayCommand(
        Func<object?, CancellationToken, Task> executeAsync,
        Func<object?, bool>? canExecute = null,
        Action<Exception>? onError = null,
        bool allowReentrancy = false)
    {
        _executeAsync = executeAsync ?? throw new ArgumentNullException(nameof(executeAsync));
        _canExecute = canExecute;
        _onError = onError;
        _allowReentrancy = allowReentrancy;
        Source = executeAsync;
    }

    /// <summary>The method that was given, behind the wrapping: its name says what the user did (<see cref="LastUserAction"/>).</summary>
    private protected Delegate Source { get; init; }

    public event EventHandler? CanExecuteChanged;

    public bool IsExecuting => Volatile.Read(ref _executingCount) > 0;

    public bool CanExecute(object? parameter)
    {
        if (!_allowReentrancy && IsExecuting)
        {
            return false;
        }

        try
        {
            return _canExecute?.Invoke(parameter) ?? true;
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
            return false;
        }
    }

    public async void Execute(object? parameter) =>
        await ExecuteAsync(parameter, CancellationToken.None).ConfigureAwait(false);

    public async Task ExecuteAsync(object? parameter = null, CancellationToken ct = default)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        Interlocked.Increment(ref _executingCount);
        NotifyCanExecuteChanged();

        try
        {
            LastUserAction.NoteCommand(Source);
            await _executeAsync(parameter, ct);
        }
        catch (OperationCanceledException)
        {
            // Cleanly ignore intentional cancellations.
        }
        catch (Exception ex)
        {
            _onError?.Invoke(ex);
        }
        finally
        {
            Interlocked.Decrement(ref _executingCount);
            NotifyCanExecuteChanged();
        }
    }

    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Strongly-typed generic <see cref="AsyncRelayCommand"/> eliminating manual parameter casts.</summary>
public sealed class AsyncRelayCommand<T> : AsyncRelayCommand
{
    public AsyncRelayCommand(
        Func<T?, Task> executeAsync,
        Func<T?, bool>? canExecute = null,
        Action<Exception>? onError = null,
        bool allowReentrancy = false)
        : base(
            (p, _) => executeAsync(ConvertParameter(p)),
            canExecute is null ? null : p => canExecute(ConvertParameter(p)),
            onError,
            allowReentrancy)
    {
        ArgumentNullException.ThrowIfNull(executeAsync);
        Source = executeAsync;
    }

    private static T? ConvertParameter(object? parameter) =>
        parameter is T typed ? typed : default;
}
