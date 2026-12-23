using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>
/// One user-started, possibly long-running action on a card (audio Enhance, Trim silence, Copy as image, the font
/// preview, the dark-theme invert). It is always visible: the card body shows its text and a Cancel button
/// (<c>Elements/ElementJob.xaml</c>), and it is listed in the app's progress tracker. Only one job runs per card;
/// starting another while one runs is refused, so nothing happens behind the user's back.
/// </summary>
public sealed class ElementJob : ObservableObject
{
    private readonly IOperationTracker? _operations;
    private CancellationTokenSource? _cts;
    private IOperationHandle? _operation;
    private string _text = string.Empty;
    private bool _isRunning;

    public ElementJob(IOperationTracker? operations)
    {
        _operations = operations;
        CancelCommand = new RelayCommand(Cancel, () => IsRunning);
    }

    /// <summary>What is running, e.g. "Enhancing audio (Podcast)…".</summary>
    public string Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                ((RelayCommand)CancelCommand).NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Stops the running job (its token is cancelled; the work discards partial output).</summary>
    public ICommand CancelCommand { get; }

    /// <summary>
    /// Runs <paramref name="work"/> with a cancellation token while the card shows <paramref name="text"/> and Cancel.
    /// Returns false when another job is already running (nothing is started) or the user cancelled.
    /// </summary>
    public async Task<bool> RunAsync(string text, Func<CancellationToken, Task> work, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (IsRunning)
        {
            return false;
        }

        _cts = new CancellationTokenSource();
        _operation = _operations?.Begin(text, detail);
        Text = text;
        IsRunning = true;
        try
        {
            await work(_cts.Token);
            if (_cts.IsCancellationRequested)
            {
                _operation?.Fail("Cancelled");
                return false;
            }

            _operation?.Complete();
            return true;
        }
        catch (OperationCanceledException)
        {
            _operation?.Fail("Cancelled");
            return false;
        }
        catch (Exception ex)
        {
            _operation?.Fail(ex.Message, ex);
            throw;
        }
        finally
        {
            _operation?.Dispose();
            _operation = null;
            _cts.Dispose();
            _cts = null;
            IsRunning = false;
            Text = string.Empty;
        }
    }

    /// <summary>Updates the visible text of the running job (e.g. a step name).</summary>
    public void Report(string text)
    {
        if (IsRunning)
        {
            Text = text;
            _operation?.Report(null, text);
        }
    }

    public void Cancel()
    {
        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Finished between the click and the cancel.
        }
    }
}
