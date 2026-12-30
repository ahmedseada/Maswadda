using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>One line; two lines with the same text are still two.</summary>
public class EnvironmentOutputLine(string text)
{
    public string Text { get; } = text;

    public override string ToString() => Text;
}

/// <summary>Lines that come in batches: a long one is announced once, not line by line.</summary>
public sealed class EnvironmentOutputLines : ObservableCollection<EnvironmentOutputLine>
{
    private const int MaxSingle = 50;

    public void Append(IReadOnlyList<EnvironmentOutputLine> lines)
    {
        if (lines.Count <= MaxSingle)
        {
            foreach (EnvironmentOutputLine line in lines)
            {
                Add(line);
            }

            return;
        }

        Change(() => ((List<EnvironmentOutputLine>)Items).AddRange(lines));
    }

    /// <summary>The selected lines as text, in the order of the list and not of the selecting; all when none is selected.</summary>
    public string TextOf(IList? selected)
    {
        HashSet<object>? chosen = selected is { Count: > 0 } ? [.. selected.Cast<object>()] : null; // asking the list itself takes seconds for thousands
        return string.Join(Environment.NewLine, chosen is null ? this : this.Where(chosen.Contains));
    }

    public void Replace(IEnumerable<EnvironmentOutputLine> lines) => Change(() =>
    {
        Items.Clear();
        ((List<EnvironmentOutputLine>)Items).AddRange(lines);
    });

    private void Change(Action change)
    {
        change();
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>The output of a service while its view is open. It reads off the UI thread and shows what is new a few times a second.</summary>
public sealed class EnvironmentOutput : ObservableObject, IDisposable
{
    /// <summary>The newest lines stay; the log on the disk has more.</summary>
    public const int MaxLines = 20_000;

    private const int Spare = 2_000;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    private readonly Func<Guid, ILauncherOutput> _open;
    private readonly IUiDeliveryBus _ui;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<EnvironmentOutputLine> _all = [];
    private string _filter = string.Empty;
    private bool _follow = true;
    private Guid? _run;

    /// <param name="open">Opens the output of a start or a publish of the service.</param>
    public EnvironmentOutput(EnvironmentServiceRow service, Func<Guid, ILauncherOutput> open, IUiDeliveryBus ui, Action<string> copy, Action<Exception> onError)
    {
        ArgumentNullException.ThrowIfNull(service);
        Service = service;
        _open = open;
        _ui = ui;
        CopyCommand = new RelayCommand<IList>(selected => copy(Lines.TextOf(selected)), onError: onError);
        ClearCommand = new RelayCommand(Clear, onError: onError);
        _ = ReadAsync(onError);
    }

    public EnvironmentServiceRow Service { get; }

    public EnvironmentOutputLines Lines { get; } = [];

    /// <summary>Copies the selected lines, or all that are shown.</summary>
    public ICommand CopyCommand { get; }

    /// <summary>Empties the view; the log stays.</summary>
    public ICommand ClearCommand { get; }

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? string.Empty))
            {
                Lines.Replace(_all.Where(IsShown));
            }
        }
    }

    public bool Follow
    {
        get => _follow;
        set => SetProperty(ref _follow, value);
    }

    public bool IsEmpty => _all.Count == 0;

    public void Dispose()
    {
        // Not disposed itself: the reading loop may still look at the token.
        _closing.Cancel();
    }

    private bool IsShown(EnvironmentOutputLine line) => _filter.Length == 0 || line.Text.Contains(_filter, StringComparison.CurrentCultureIgnoreCase);

    private void Clear()
    {
        _all.Clear();
        Lines.Clear();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private async Task ReadAsync(Action<Exception> onError)
    {
        ILauncherOutput? output = null;
        try
        {
            while (!_closing.IsCancellationRequested)
            {
                // After a restart it goes on with the output of the new run, or with that of a publish.
                if (Service.OutputId is { } run && run != _run)
                {
                    output?.Dispose();
                    output = _open(run);
                    _run = run;
                    await _ui.RunOnUiAsync(Clear);
                }

                IReadOnlyList<EnvironmentOutputLine> read = output is null ? []
                    : await Task.Run(() => (IReadOnlyList<EnvironmentOutputLine>)[.. output.ReadNew().Select(l => new EnvironmentOutputLine(l))]).ConfigureAwait(false);
                if (read.Count > 0)
                {
                    await _ui.RunOnUiAsync(() => Append(read)).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(Interval, _closing.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The view was closed.
        }
        catch (Exception ex)
        {
            onError(ex);
        }
        finally
        {
            output?.Dispose();
        }
    }

    private void Append(IReadOnlyList<EnvironmentOutputLine> lines)
    {
        bool wasEmpty = IsEmpty;
        _all.AddRange(lines);
        if (_all.Count > MaxLines + Spare)
        {
            _all.RemoveRange(0, _all.Count - MaxLines);
            Lines.Replace(_all.Where(IsShown));
        }
        else
        {
            Lines.Append(_filter.Length == 0 ? lines : [.. lines.Where(IsShown)]);
        }

        if (wasEmpty)
        {
            OnPropertyChanged(nameof(IsEmpty));
        }
    }
}
