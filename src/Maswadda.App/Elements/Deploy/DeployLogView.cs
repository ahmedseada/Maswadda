using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>A line of the log as it is shown.</summary>
public sealed class DeployLogText(DeployLogLine line) : EnvironmentOutputLine(
    $"{line.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {(line.Source == DeployLogSource.Windows ? "Windows  " : string.Empty)}{line.Text}")
{
    public DeployLogLine Line { get; } = line;

    public bool IsError => Line.IsError;
}

/// <summary>
/// The log of one project: what its publish and deploy said, what the project itself wrote, and what Windows wrote about it. It is read
/// in the background, and only while it is open. A publish can be followed line by line, also while IIS takes long to answer.
/// </summary>
public sealed class DeployLogView : ObservableObject, IDisposable
{
    private const int Limit = 500;

    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    /// <summary>For the lines of a publish or deploy that goes on: they are in memory.</summary>
    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(400);

    private readonly DeployElementViewModel _card;
    private readonly CancellationTokenSource _closing = new();
    private IReadOnlyList<DeployLogText> _all = [];
    private bool _showsProject = true;
    private bool _showsWindows = true;
    private bool _onlyErrors;
    private bool _follow = true;
    private bool _isLoading = true;
    private string? _problem;

    internal DeployLogView(DeployElementViewModel card, DeployRow row)
    {
        _card = card;
        Row = row;
        CopyCommand = new RelayCommand<IList>(selected => card.Copy(Lines.TextOf(selected), "The log"), onError: ex => card.Report("Copy the Log", ex));
        _ = ReadAsync();
    }

    public DeployRow Row { get; }

    public EnvironmentOutputLines Lines { get; } = [];

    /// <summary>Copies the selected lines, or all that are shown.</summary>
    public ICommand CopyCommand { get; }

    /// <summary>What the publish, the deploy and the project itself say.</summary>
    public bool ShowsProject
    {
        get => _showsProject;
        set => Filter(ref _showsProject, value);
    }

    /// <summary>What IIS, its ASP.NET Core module and .NET wrote to Windows' event log.</summary>
    public bool ShowsWindows
    {
        get => _showsWindows;
        set => Filter(ref _showsWindows, value);
    }

    public bool OnlyErrors
    {
        get => _onlyErrors;
        set => Filter(ref _onlyErrors, value);
    }

    /// <summary>Stays at the newest line.</summary>
    public bool Follow
    {
        get => _follow;
        set => SetProperty(ref _follow, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>What stands in place of lines.</summary>
    public string EmptyText => IsLoading || Lines.Count > 0 ? string.Empty
        : _problem ?? (_all.Count > 0 ? "No line fits these filters."
        : _card.IsConnected ? "Nothing in the log yet." : "Connect to IIS to see its log.");

    public void Dispose() => _closing.Cancel();

    private void Filter(ref bool field, bool value)
    {
        if (SetProperty(ref field, value))
        {
            Lines.Replace(_all.Where(Fits));
            OnPropertyChanged(nameof(EmptyText));
        }
    }

    private bool Fits(DeployLogText line) => (line.Line.Source == DeployLogSource.Windows ? ShowsWindows : ShowsProject) && (!OnlyErrors || line.IsError);

    private async Task ReadAsync()
    {
        try
        {
            Task<IReadOnlyList<DeployLogLine>>? asked = null;
            IReadOnlyList<DeployLogLine> written = []; // what IIS last answered
            string? problem = null;
            long? askedAt = null;
            while (!_closing.IsCancellationRequested)
            {
                DeployRuns? runs = _card.Runs;
                if (runs is not { IsConnected: true, Iis: { } iis })
                {
                    (asked, askedAt, written, problem) = (null, null, [], null);
                }
                else if (asked is null && (askedAt is not { } at || Stopwatch.GetElapsedTime(at) >= Every))
                {
                    askedAt = Stopwatch.GetTimestamp();
                    asked = Task.Run(() => iis.ReadLogAsync(Row.Project.Id, Limit, _closing.Token), _closing.Token);
                }

                if (asked is not null)
                {
                    await Task.WhenAny(asked, Task.Delay(Soon, _closing.Token));
                    if (asked.IsCompleted)
                    {
                        try
                        {
                            (written, problem) = (await asked, null);
                        }
                        catch (DeployException ex)
                        {
                            (written, problem) = ([], ex.Message);
                        }

                        asked = null;
                    }
                }

                IReadOnlyList<DeployLogText> before = _all;
                IReadOnlyList<DeployLogLine> there = written;
                (IReadOnlyList<DeployLogText> lines, int kept) = await Task.Run(() => Merge(before, [.. (runs?.Find(Row.Project.Id)?.Lines() ?? []).Concat(there).OrderBy(l => l.At)]), _closing.Token);
                await _card.OnUiAsync(() => Show(before, lines, kept, problem, isWaiting: asked is not null));
                await Task.Delay(Row.IsBusy || asked is not null ? Soon : Every, _closing.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // It is closed.
        }
        catch (Exception ex)
        {
            await _card.OnUiAsync(() => _card.Report("Log", ex));
        }
    }

    /// <summary>The lines that are shown stay the same objects, so what is selected stays selected.</summary>
    /// <returns>The lines, and how many of the shown ones are still at their start; -1 when it has to be shown anew.</returns>
    private static (IReadOnlyList<DeployLogText> Lines, int Kept) Merge(IReadOnlyList<DeployLogText> before, IReadOnlyList<DeployLogLine> now)
    {
        if (now.Count >= before.Count && before.Select(b => b.Line).SequenceEqual(now.Take(before.Count)))
        {
            return ([.. before, .. now.Skip(before.Count).Select(l => new DeployLogText(l))], before.Count);
        }

        // The oldest went, or one came in between: the others are still the same.
        Dictionary<DeployLogLine, Queue<DeployLogText>> known = before.GroupBy(b => b.Line).ToDictionary(g => g.Key, g => new Queue<DeployLogText>(g));
        return ([.. now.Select(l => known.TryGetValue(l, out Queue<DeployLogText>? same) && same.TryDequeue(out DeployLogText? text) ? text : new DeployLogText(l))], -1);
    }

    private void Show(IReadOnlyList<DeployLogText> before, IReadOnlyList<DeployLogText> lines, int kept, string? problem, bool isWaiting)
    {
        if (_closing.IsCancellationRequested || !ReferenceEquals(before, _all))
        {
            return;
        }

        (_all, _problem) = (lines, problem);
        if (kept < 0)
        {
            Lines.Replace(lines.Where(Fits));
        }
        else if (lines.Count > kept)
        {
            Lines.Append([.. lines.Skip(kept).Where(Fits)]);
        }

        IsLoading = isWaiting && lines.Count == 0;
        OnPropertyChanged(nameof(EmptyText));
    }
}
