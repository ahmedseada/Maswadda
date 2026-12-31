using System.Diagnostics;
using System.Windows.Threading;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What was changed in the apps since their last publish: looked up in the background while the card can be seen, a few apps at a time, and never by building.</summary>
public sealed partial class DeployElementViewModel
{
    private const int LooksAtOnce = 2;

    /// <summary>A large project is looked at less often: at most this share of the time goes into it.</summary>
    private const int RestPerLook = 50;

    private static readonly TimeSpan LeastBetween = TimeSpan.FromSeconds(20);

    /// <summary>The user comes back to the card, so it is time again.</summary>
    private static readonly TimeSpan LeastWhenAsked = TimeSpan.FromSeconds(2);

    private readonly Dictionary<Guid, SourceLook> _sourceLooks = [];
    private readonly SemaphoreSlim _lookingForChanges = new(LooksAtOnce, LooksAtOnce);
    private readonly CancellationTokenSource _stopLooking = new();

    /// <summary>Answers that are not shown yet. With many apps they come fast, and drawing the list for each one would hold up the window.</summary>
    private readonly List<(DeployRow Row, string Key, SourceChanges? Changes)> _foundChanges = [];

    private sealed record SourceLook(string Key, long At, TimeSpan Took, bool IsRunning);

    /// <param name="isAsked">The card came into view or the user asked; otherwise it is the look of every few seconds.</param>
    private void LookForChanges(bool isAsked)
    {
        if (!CanUse || GetAppService<ISourceChanges>() is not { } finder)
        {
            return;
        }

        foreach (DeployRow row in Rows)
        {
            if (!row.HasSource || row.IsBusy || row.Newest is not { } newest)
            {
                continue;
            }

            string key = row.KeyOfChanges(newest);
            if (_sourceLooks.TryGetValue(row.Project.Id, out SourceLook? last) && last.Key == key
                && (last.IsRunning || Stopwatch.GetElapsedTime(last.At) < (isAsked ? LeastWhenAsked : TimeSpan.FromTicks(Math.Max(LeastBetween.Ticks, last.Took.Ticks * RestPerLook)))))
            {
                continue;
            }

            _sourceLooks[row.Project.Id] = new SourceLook(key, Stopwatch.GetTimestamp(), TimeSpan.Zero, IsRunning: true);
            _ = Guard("Changes since the Publish", () => LookForChangesAsync(finder, row, key, newest.PublishedAt));
        }
    }

    private async Task LookForChangesAsync(ISourceChanges finder, DeployRow row, string key, DateTimeOffset since)
    {
        string source = row.Project.Source;
        CancellationToken ct = _stopLooking.Token;
        await _lookingForChanges.WaitAsync(ct);
        try
        {
            long start = Stopwatch.GetTimestamp();
            SourceChanges? changes = await Task.Run(() => finder.FindAsync(source, since, ct), ct);
            if (IsDisposed)
            {
                return;
            }

            _sourceLooks[row.Project.Id] = new SourceLook(key, Stopwatch.GetTimestamp(), Stopwatch.GetElapsedTime(start), IsRunning: false);
            _foundChanges.Add((row, key, changes));
            if (_foundChanges.Count == 1)
            {
                await TakeFoundAsync();
            }
        }
        finally
        {
            _lookingForChanges.Release();
        }
    }

    private async Task TakeFoundAsync()
    {
        if (SynchronizationContext.Current is DispatcherSynchronizationContext)
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
        }

        foreach ((DeployRow row, string key, SourceChanges? changes) in _foundChanges)
        {
            row.Take(key, changes);
        }

        _foundChanges.Clear();
        if (!IsDisposed)
        {
            NotifyRows();
        }
    }
}
