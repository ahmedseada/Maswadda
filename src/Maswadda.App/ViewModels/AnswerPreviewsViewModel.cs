using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.ViewModels;

/// <summary>
/// The answers being written now, shown over the canvas until each is final. A preview is only shown: the caller reviews
/// and saves the final result as before.
/// </summary>
public sealed class AnswerPreviewsViewModel(IUiDeliveryBus bus)
{
    public ObservableCollection<AnswerPreview> Items { get; } = [];

    /// <summary>
    /// Runs <paramref name="generate"/> on a worker thread with a preview named <paramref name="feature"/>. Cancel closes the
    /// preview at once, stops the generation, and the result is a "cancelled" failure even when a reply was ready.
    /// </summary>
    public async Task<AiResult<T>> RunAsync<T>(string feature, Func<IProgress<string>, CancellationToken, Task<AiResult<T>>> generate)
    {
        ArgumentNullException.ThrowIfNull(generate);
        using var cancel = new CancellationTokenSource();
        var preview = new AnswerPreview(feature, bus, p =>
        {
            if (Items.Remove(p))
            {
                cancel.Cancel();
            }
        });
        await bus.RunOnUiAsync(() => Items.Add(preview)).ConfigureAwait(false);
        AiResult<T> result;
        try
        {
            result = await Task.Run(() => generate(preview, cancel.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return AiResult<T>.Fail(AiGuidance.Cancelled(feature));
        }
        finally
        {
            preview.Close();
            await bus.RunOnUiAsync(() => Items.Remove(preview)).ConfigureAwait(false);
        }

        return cancel.IsCancellationRequested ? AiResult<T>.Fail(AiGuidance.Cancelled(feature)) : result;
    }

    /// <summary>Cancels every running answer (the window is closing).</summary>
    public void CancelAll()
    {
        foreach (AnswerPreview preview in Items.ToList())
        {
            preview.CancelCommand.Execute(null);
        }
    }
}

/// <summary>One answer being written: the text so far (an empty report clears it), at most one view update per <see cref="Pace"/>.</summary>
public sealed class AnswerPreview : ObservableObject, IProgress<string>
{
    /// <summary>The time between two view updates.</summary>
    public static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(80);

    private readonly IUiDeliveryBus _bus;
    private readonly Lock _gate = new();
    private string _latest = string.Empty;
    private string _text = string.Empty;
    private bool _updating;
    private bool _closed;

    public AnswerPreview(string title, IUiDeliveryBus bus, Action<AnswerPreview> cancel)
    {
        Title = title;
        _bus = bus;
        CancelCommand = new RelayCommand(() =>
        {
            Close();
            cancel(this);
        });
    }

    public string Title { get; }

    public ICommand CancelCommand { get; }

    public string Text
    {
        get => _text;
        private set
        {
            if (SetProperty(ref _text, value))
            {
                OnPropertyChanged(nameof(HasText));
                OnPropertyChanged(nameof(Direction));
            }
        }
    }

    public bool HasText => Text.Length > 0;

    public FlowDirection Direction => ScriptDriftGuard.IsPrimarilyArabic(Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>The whole text so far, from any thread.</summary>
    public void Report(string value)
    {
        lock (_gate)
        {
            _latest = value;
            if (_updating || _closed)
            {
                return;
            }

            _updating = true;
        }

        _ = UpdateAsync();
    }

    /// <summary>Drops every later update.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
        }
    }

    private async Task UpdateAsync()
    {
        string? shown = null;
        while (true)
        {
            string next;
            lock (_gate)
            {
                if (_closed || _latest == shown)
                {
                    _updating = false;
                    return;
                }

                next = _latest;
            }

            await _bus.RunOnUiAsync(() => Text = next).ConfigureAwait(false);
            shown = next;
            await Task.Delay(Pace).ConfigureAwait(false);
        }
    }
}
