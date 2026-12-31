using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>How long a change waits for IIS.</summary>
/// <param name="Old">For the processes from before. IIS itself ends them after 90 seconds, unless somebody changed that.</param>
/// <param name="Answer">For the first answer of the new one. The ASP.NET Core module gives an app 120 seconds to start.</param>
/// <param name="Again">After this IIS has long read a change; a process that still does not have it is replaced once more.</param>
/// <param name="Status">For an answer when only the state is asked.</param>
/// <param name="Look">Between two looks.</param>
internal sealed record Patience(TimeSpan Old, TimeSpan Answer, TimeSpan Again, TimeSpan Status, TimeSpan Look)
{
    public static Patience Usual { get; } = new(TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(125), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(100));
}

/// <summary>
/// The end of a change. IIS takes a change of its configuration in its own time, some tenths of a second after it was written;
/// a recycle keeps the processes from before answering until the new ones are ready; and a new process can still have
/// begun with the configuration from before. So a change is over only when no process from before lives any more and the process
/// that answers has shown that it has the new configuration.
/// </summary>
internal sealed partial class IisWork
{
    private const string OldStillAnswers = "IIS has the change, but the process from before is still ending its work and may answer for a while.";
    private const string NotTakenYet = "IIS has the change, but it could not be made sure that its process uses it already.";
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Visitors = new("S-1-5-17");

    private readonly Patience _patience = patience ?? Patience.Usual;

    /// <param name="Old">The processes that must not answer any more.</param>
    /// <param name="Since">Before the change was written.</param>
    private sealed record Handover(string Pool, IReadOnlyList<Worker> Old, DateTimeOffset Since);

    /// <param name="Answer">What the process with the new configuration said; null when it was not asked.</param>
    /// <param name="Open">What is not sure; null when the change is over.</param>
    private sealed record Outcome(ProbeAnswer? Answer, string? Open = null);

    /// <summary>Before the change is written.</summary>
    private Handover BeginHandover(string pool) => new(pool, iis.Workers(pool), clock.GetUtcNow());

    private async Task<DeployStatus> FinishAsync(InstalledEntry entry, Handover handover, Action<string> step, CancellationToken ct)
    {
        StoredIis now = iis.Read();
        Outcome outcome = await SettleAsync(handover, entry, PlaceOf(entry, now), step, ct).ConfigureAwait(false);
        var recent = new Lazy<IReadOnlyList<WindowsEvent>>(() => events.Read(Recent, 400));
        DeployStatus status = await StatusOfAsync(entry, iis.Read(), _list.Made(), recent, CancellationToken.None, outcome.Answer ?? new ProbeAnswer(0, TimedOut: true)).ConfigureAwait(false);
        return outcome.Open is { } open && status.State is DeployState.Running or DeployState.Deployed ? status with { State = DeployState.Deployed, Reason = open } : status;
    }

    /// <summary>After a pool got another account, or new processes.</summary>
    private async Task FinishPoolAsync(Handover handover, CancellationToken ct)
    {
        StoredIis now = iis.Read();
        IReadOnlyList<InstalledEntry> all = _list.All();
        (InstalledEntry? Entry, (IisBinding, Uri)? Place) asked = now.InPool(handover.Pool)
            .Select(u => (Entry: OwnerOf(all, u.Site, u.Application), Place: PlaceOf(u.Site, u.Application.Path)))
            .Where(u => u.Place is not null).OrderBy(u => u.Entry is null).FirstOrDefault();
        if ((await SettleAsync(handover, asked.Entry, asked.Place, _ => { }, ct).ConfigureAwait(false)).Open is { } open)
        {
            throw new DeployException(open);
        }
    }

    /// <summary>After an application went to another pool.</summary>
    private async Task FinishMoveAsync(InstalledEntry entry, Handover handover, CancellationToken ct)
    {
        if (PlaceOf(entry, iis.Read()) is { } place && (await SettleAsync(handover with { Old = [] }, entry, place, _ => { }, ct).ConfigureAwait(false)).Open is { } open)
        {
            throw new DeployException(open);
        }
    }

    private static (IisBinding, Uri)? PlaceOf(InstalledEntry entry, StoredIis now) => now.Site(entry.Project.Target.Site) is { } site ? PlaceOf(site, entry.Project.Target.Path) : null;

    private static (IisBinding, Uri)? PlaceOf(StoredSite site, string path) =>
        site.State is not (IisRunState.Stopped or IisRunState.Stopping) && AddressOf(site, path) is { } address ? (site.Bindings.First(b => b.Protocol == address.Scheme), address) : null;

    /// <param name="entry">Whose live version the process must show; null to look only at the process.</param>
    /// <param name="place">Whom to ask, which also starts a pool that waits for its first request.</param>
    private async Task<Outcome> SettleAsync(Handover handover, InstalledEntry? entry, (IisBinding Binding, Uri Address)? place, Action<string> step, CancellationToken ct)
    {
        if (entry?.IsTheirs(entry.Project.LiveVersion) == true)
        {
            entry = null; // they show nothing of ours, and nothing is put into them to find out
        }

        List<Worker> old = [.. handover.Old];
        DateTimeOffset start = clock.GetUtcNow(), round = start;
        DateTimeOffset? answersFrom = null;
        ProbeAnswer? answer = null;
        bool isSecond = false;
        if (old.Count > 0)
        {
            step("Waiting until the process from before has ended");
        }

        try
        {
            while (true)
            {
                DateTimeOffset time = clock.GetUtcNow();
                old.RemoveAll(w => !iis.Lives(w));
                if (old.Count > 0)
                {
                    if (time - start > _patience.Old)
                    {
                        return new Outcome(answer, OldStillAnswers);
                    }

                    await Task.Delay(_patience.Look, ct).ConfigureAwait(false);
                    round = clock.GetUtcNow();
                    continue;
                }

                if (answersFrom is null)
                {
                    answersFrom = time;
                    step("Waiting for the first answer");
                }

                if (time - answersFrom > _patience.Answer)
                {
                    return new Outcome(answer, answer is { Code: > 0 } or null ? NotTakenYet : null);
                }

                if (iis.Read().Pool(handover.Pool) is not { State: not (IisRunState.Stopped or IisRunState.Stopping) } pool)
                {
                    return new Outcome(answer); // the state says why
                }

                IReadOnlyList<Worker> before = iis.Workers(pool.Name);
                bool isSettled = pool.Processes != 1 || before.Count <= 1;
                if (isSettled && place is { } at)
                {
                    answer = await AskNewAsync(entry, handover.Since, at.Binding, at.Address, step, ct).ConfigureAwait(false);
                    // Without any answer at all there is nothing to look at: another program may have the port, or a certificate is missing.
                    if (answer.TimedOut || answer.Failure == ProbeAnswer.Ended || (answer.Code == 0 && clock.GetUtcNow() - answersFrom > _patience.Again * 2))
                    {
                        return new Outcome(answer);
                    }
                }

                // Only one process, the same before and after the answer: so the answer is its own. Without any, another pool answered,
                // which happens until IIS sends the requests of a new application to its own pool.
                IReadOnlyList<Worker> after = iis.Workers(pool.Name);
                isSettled &= pool.Processes != 1 || (after.Count <= 1 && before.All(after.Contains));
                if (isSettled && (after.Count > 0 || place is null))
                {
                    SecurityIdentifier? user = UserOf(pool);
                    bool isWrong = after.Any(w => w.User is not null && user is not null && w.User != user);
                    bool isShown = after.All(w => w.User is not null || user is null) && (entry is null || place is not { } asked || await ShowsAsync(entry, pool, after, handover.Since, asked.Binding, asked.Address, ct).ConfigureAwait(false));

                    // Some apps cannot show it, for example pages whose own web.config hides files. Then the process counts that began
                    // after IIS had more than enough time to read the change.
                    if (!isWrong && (isShown || isSecond))
                    {
                        return new Outcome(answer);
                    }

                    if (clock.GetUtcNow() - round > _patience.Again)
                    {
                        if (isSecond)
                        {
                            return new Outcome(answer, NotTakenYet);
                        }

                        // Once only: every time it costs the other apps of the pool a start.
                        isSecond = true;
                        old = [.. after];
                        iis.RecyclePool(pool.Name);
                        start = clock.GetUtcNow();
                        answersFrom = null;
                        continue;
                    }
                }

                await Task.Delay(_patience.Look, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The change is made; only the waiting ends.
            return new Outcome(answer, old.Count > 0 ? OldStillAnswers : NotTakenYet);
        }
    }

    private SecurityIdentifier? UserOf(StoredPool pool)
    {
        try
        {
            return pool.Identity == IisIdentity.LocalSystem ? LocalSystem : accounts.SidOf(pool.Name, pool.Identity, pool.UserName);
        }
        catch (DeployException)
        {
            return null; // the account of a pool of somebody else, which Windows does not know
        }
    }

    /// <summary>Whether the pool's process runs the live version: by a file that only this version and only this pool can bring about.</summary>
    private async Task<bool> ShowsAsync(InstalledEntry entry, StoredPool pool, IReadOnlyList<Worker> workers, DateTimeOffset since, IisBinding binding, Uri address, CancellationToken ct)
    {
        string folder = FolderOf(entry, entry.Project.LiveVersion);
        if (entry.Project.Kind == DeployKind.AspNetCore)
        {
            // The module makes this file when it starts the app; its name holds the version and the process.
            return NewOutput(entry, since).Any(f => workers.Any(w => w.Id == f.Process));
        }

        // A folder that IIS can only look into as this pool: any other one gets error 500.19 for its web.config.
        string name = "maswadda-" + Guid.NewGuid().ToString("N");
        string proof = Path.Combine(folder, name);
        byte[] text = Encoding.ASCII.GetBytes(RandomNumberGenerator.GetHexString(32));
        try
        {
            Directory.CreateDirectory(proof);
            rights.LetRead(proof, [WindowsAccounts.PoolSid(pool.Name)]);
            await File.WriteAllTextAsync(Path.Combine(proof, "web.config"), "<configuration />", ct).ConfigureAwait(false);
            string file = Path.Combine(proof, "live.txt");
            await File.WriteAllBytesAsync(file, text, ct).ConfigureAwait(false);
            rights.LetReadFile(file, [WindowsAccounts.PoolSid(pool.Name), Visitors]);
            if (await probe.ReadAsync(binding, new Uri(address, $"{name}/live.txt"), _patience.Status, ct).ConfigureAwait(false) is not { } got || !got.AsSpan().SequenceEqual(text))
            {
                return false;
            }
        }
        finally
        {
            DeleteFolder(proof);
        }

        // Windows keeps pages in a store of its own, so the page itself is compared too. With a web.config of the project it may be another one.
        string index = Path.Combine(folder, "index.html");
        if (!WebConfig.IsOurs(folder) || !File.Exists(index))
        {
            return true;
        }

        byte[] page = await File.ReadAllBytesAsync(index, ct).ConfigureAwait(false);
        return await probe.ReadAsync(binding, address, _patience.Status, ct).ConfigureAwait(false) is { } shown && shown.Length > 0 == page.Length > 0 && page.AsSpan().StartsWith(shown);
    }

    /// <summary>Waits for the first answer as long as an app may start, but no longer than until its log says that it ended.</summary>
    private async Task<ProbeAnswer> AskNewAsync(InstalledEntry? entry, DateTimeOffset since, IisBinding binding, Uri address, Action<string> step, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<ProbeAnswer> asking = probe.AskAsync(binding, address, _patience.Answer, stop.Token);
        DateTimeOffset start = clock.GetUtcNow();
        int said = 0;
        while (await Task.WhenAny(asking, Task.Delay(_patience.Look * 3, ct)).ConfigureAwait(false) != asking)
        {
            ct.ThrowIfCancellationRequested();
            if (entry is not null && EndedAtStart(entry, since) is { } why)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                try
                {
                    await asking.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }

                return why;
            }

            int seconds = (int)(clock.GetUtcNow() - start).TotalSeconds;
            if (seconds / 10 > said)
            {
                said = seconds / 10;
                step($"The app is starting, {said * 10} seconds so far");
            }
        }

        return await asking.ConfigureAwait(false);
    }

    /// <summary>What the app's own output says about an end at the start; null when it says nothing of it.</summary>
    private ProbeAnswer? EndedAtStart(InstalledEntry entry, DateTimeOffset since)
    {
        if (entry.Project.Kind != DeployKind.AspNetCore)
        {
            return null;
        }

        OutputFile? newest = NewOutput(entry, since).MaxBy(f => f.Started);
        foreach (DeployLogLine line in newest is null ? [] : OutputFiles.Tail([newest], 500))
        {
            if (Crash().Match(line.Text) is { Success: true } crash)
            {
                return new ProbeAnswer(502, ProbeAnswer.Ended, crash.Groups["type"].Value);
            }
        }

        // Without any output of its own, for example when .NET is missing, the module says so.
        // It names the folder, so an end of the version before does not count.
        string folder = FolderOf(entry, entry.Project.LiveVersion) + "\\";
        DateTimeOffset from = newest is not null && newest.Started > since ? newest.Started : since;
        return events.Read(TimeSpan.FromMinutes(5), 100).Any(e => e.At >= from && e.IsError && e.Source.StartsWith("IIS AspNetCore Module", StringComparison.Ordinal) && e.Text.Contains(folder, StringComparison.OrdinalIgnoreCase))
            ? new ProbeAnswer(502, ProbeAnswer.Ended) : null;
    }

    /// <summary>The output of the live version since then, newest first.</summary>
    private IEnumerable<OutputFile> NewOutput(InstalledEntry entry, DateTimeOffset since)
    {
        string? name = WebConfig.OutputOf(FolderOf(entry, entry.Project.LiveVersion));
        return name is null ? [] : OutputFiles.In(LogsOf(entry)).Where(f => f.Started >= since && Path.GetFileName(f.Path).StartsWith(name, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"^Unhandled exception\W+(?<type>[\w.]+)")]
    private static partial Regex Crash();
}
