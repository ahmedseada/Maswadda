using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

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

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>Synchronous <see cref="ICommand"/> that traps exceptions so UI callbacks never crash.</summary>
public sealed class RelayCommand : ICommand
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
    }

    public RelayCommand(
        Action<object?> execute,
        Func<object?, bool>? canExecute = null,
        Action<Exception>? onError = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
        _onError = onError;
    }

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

/// <summary>
/// Asynchronous <see cref="ICommand"/> with reentrancy protection and defensive exception trapping
/// so <c>async void Execute</c> never throws unhandled exceptions onto the WPF dispatcher.
/// </summary>
public sealed class AsyncRelayCommand : ICommand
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
    }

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
