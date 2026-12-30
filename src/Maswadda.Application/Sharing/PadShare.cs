using System.Diagnostics;
using System.Net;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Sharing;

public enum SharePersonState
{
    Waiting,
    Here,
    Away
}

public enum ShareRight
{
    Preview,
    Control
}

/// <summary>Somebody who opened the link, as the owner sees them. <paramref name="AsksControl"/> is true while they wait for a yes or no.</summary>
public sealed record SharePerson(Guid Id, string Name, SharePersonState State, string Address, ShareRight Right = ShareRight.Preview, bool AsksControl = false);

public sealed record ShareOptions
{
    public static readonly ShareOptions Default = new();

    /// <summary>How often the database is asked whether something changed: one number, no reading of cards.</summary>
    public TimeSpan Watch { get; init; } = TimeSpan.FromMilliseconds(300);
    public TimeSpan Ping { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>A side that says nothing for this long is gone.</summary>
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(35);

    /// <summary>How long a stranger has to say who they are.</summary>
    public TimeSpan Greeting { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan WaitForOwner { get; init; } = TimeSpan.FromMinutes(10);
    public int MaxConnections { get; init; } = 20;
    public int MaxWaiting { get; init; } = 8;
    public int WrongKeysPerMinute { get; init; } = 10;
    public int MessagesPerSecond { get; init; } = 30;

    /// <summary>A card is free again when the one who types in it has typed nothing for this long.</summary>
    public TimeSpan LockSilence { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The time that <see cref="LockSilence"/> is counted in.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>How long a guest who was denied control may not ask again.</summary>
    public TimeSpan AskAgain { get; init; } = TimeSpan.FromMinutes(1);
    public int EditsPerSecond { get; init; } = 10;
    public int EditCharactersPerMinute { get; init; } = 20 * 1024 * 1024;

    /// <summary>Reminders and timers of a guest ring for the owner like any others, so there may not be many at once.</summary>
    public int AlarmsPerMinute { get; init; } = 10;
}

/// <summary>
/// One pad that is shared now. It follows the stored pad (whoever changes it), and sends guests what
/// <see cref="SharedCards"/> lets through. Every right is decided here: a guest's program is not trusted.
/// Nothing of it is kept; it ends with <see cref="DisposeAsync"/>.
/// </summary>
public sealed partial class PadShare : IAsyncDisposable
{
    private const int BatchBytes = 1024 * 1024;
    private const int ChunkBytes = 256 * 1024;
    private const int MaxPeople = 60;

    private readonly IBoardRepository _boards;
    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _lines;
    private readonly IStoreChangeWatch _watch;
    private readonly ISharedFiles _files;
    private readonly ILogger _logger;
    private readonly ShareOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();

    private readonly string _epoch = ShareLink.NewSecret()[..16];
    private readonly string _salt = ShareLink.NewSecret();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Dictionary<Guid, string> _paths = [];
    private readonly List<Person> _people = [];
    private readonly List<Guest> _guests = [];
    private readonly Dictionary<string, (int Count, long Since)> _wrongKeys = [];
    private SharedPadLook _look = new();
    private long _rev;
    private long _lookRev;
    private int _peopleRev = 1;
    private string _key = ShareLink.NewSecret();
    private bool _askFirst = true;
    private bool _allowCopy;
    private ShareRight _newPeopleGet;
    private IShareListener? _listener;
    private Task _watching = Task.CompletedTask;

    private PadShare(
        Guid boardId, string ownerName, IBoardRepository boards, ICanvasItemRepository items, IConnectionRepository lines, IStoreChangeWatch watch, ISharedFiles files,
        ILogger logger, ShareOptions options)
    {
        BoardId = boardId;
        OwnerName = SharedCards.CleanName(ownerName, "Owner");
        (_boards, _items, _lines, _watch, _files, _logger, _options) = (boards, items, lines, watch, files, logger, options);
    }

    /// <summary>People, their state or the share itself changed. Comes from any thread.</summary>
    public event Action? Changed;

    public Guid BoardId { get; }

    public string OwnerName { get; }

    /// <summary>False after Stop, and after the pad was deleted.</summary>
    public bool IsOn => !_stop.IsCancellationRequested;

    public ShareLink Link
    {
        get
        {
            lock (_gate)
            {
                return new ShareLink(_listener!.Address, _key, _listener.Fingerprint);
            }
        }
    }

    public IReadOnlyList<SharePerson> People
    {
        get
        {
            lock (_gate)
            {
                return [.. _people.Select(p => new SharePerson(p.Id, p.Name, p.State, p.Address, p.Right, p.Asks))];
            }
        }
    }

    public bool AskFirst
    {
        get => _askFirst;
        set => Set(ref _askFirst, value);
    }

    /// <summary>The right of people who are let in from now on.</summary>
    public ShareRight NewPeopleGet
    {
        get => _newPeopleGet;
        set => Set(ref _newPeopleGet, value);
    }

    /// <summary>Whether guests may copy cards, and so get files that are not pictures.</summary>
    public bool AllowCopy
    {
        get => _allowCopy;
        set => Set(ref _allowCopy, value);
    }

    public static async Task<PadShare> StartAsync(
        Guid boardId, string ownerName, IPAddress address, IShareTransport transport, IBoardRepository boards, ICanvasItemRepository items, IConnectionRepository lines,
        IStoreChangeWatch watch, ISharedFiles files, ILogger logger, ShareOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(watch);
        var share = new PadShare(boardId, ownerName, boards, items, lines, watch, files, logger, options ?? ShareOptions.Default);
        IStoreChangeReader? reader = null;
        try
        {
            reader = await watch.OpenAsync(ct).ConfigureAwait(false);
            long seen = await reader.ReadAsync(ct).ConfigureAwait(false);
            if (!await share.ReloadAsync(ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException("The pad does not exist any more.");
            }

            share._listener = transport.Listen(address, share.ServeAsync);
            share._watching = Task.Run(() => share.WatchAsync(reader, seen), CancellationToken.None);
            return share;
        }
        catch
        {
            if (reader is not null)
            {
                await reader.DisposeAsync().ConfigureAwait(false);
            }

            await share.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The old link opens nothing any more. People who are already allowed stay.</summary>
    public void NewLink()
    {
        lock (_gate)
        {
            _key = ShareLink.NewSecret();
        }

        Changed?.Invoke();
    }

    public void Allow(Guid person) => Decide(person, null);

    public void Deny(Guid person) => Decide(person, ShareBye.Denied);

    /// <summary>Takes effect with the next edit they send. It also answers their wish for control: with the right to look only, the answer is no.</summary>
    public void SetRight(Guid person, ShareRight right)
    {
        lock (_gate)
        {
            if (_people.Find(p => p.Id == person) is not { } found || (found.Right == right && !found.Asks))
            {
                return;
            }

            found.ToldNo = right == ShareRight.Preview && found.Asks ? Stopwatch.GetTimestamp() : found.ToldNo;
            (found.Right, found.Asks) = (right, false);
            if (right == ShareRight.Preview)
            {
                Take(null, found);
            }

            PeopleChanged();
        }

        Changed?.Invoke();
    }

    /// <summary>Ends the person's connection now. They have the link still, so from here on new people are asked about.</summary>
    public void Remove(Guid person)
    {
        Decide(person, ShareBye.Removed);
        AskFirst = true;
    }

    public async ValueTask DisposeAsync()
    {
        List<Guest> guests;
        lock (_gate)
        {
            guests = [.. _guests];
            foreach (Guest guest in guests)
            {
                guest.End(ShareBye.Stopped);
            }
        }

        // The goodbye tells guests that this was no lost connection; it does not wait for one that hangs.
        await Task.WhenAny(Task.WhenAll(guests.Select(g => g.Finished.Task)), Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        bool wasOn = !_stop.IsCancellationRequested;
        await _stop.CancelAsync().ConfigureAwait(false);
        if (Interlocked.Exchange(ref _listener, null) is { } listener)
        {
            await listener.DisposeAsync().ConfigureAwait(false);
        }

        await _watching.ConfigureAwait(false);

        // After this nothing is written any more.
        await _storing.WaitAsync().ConfigureAwait(false);
        _storing.Release();
        if (wasOn)
        {
            Changed?.Invoke();
        }
    }

    private void Set<T>(ref T field, T value)
    {
        lock (_gate)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            PeopleChanged();
        }

        Changed?.Invoke();
    }

    private void Decide(Guid id, string? bye)
    {
        lock (_gate)
        {
            if (_people.Find(p => p.Id == id) is not { } person)
            {
                return;
            }

            if (bye is null)
            {
                if (person.State == SharePersonState.Waiting)
                {
                    (person.State, person.Right) = (SharePersonState.Here, _newPeopleGet);
                }
            }
            else
            {
                _people.Remove(person);
                Take(null, person);
                person.Guest?.End(bye);
            }

            PeopleChanged();
        }

        Changed?.Invoke();
    }

    /// <summary>Call inside the lock.</summary>
    private void PeopleChanged()
    {
        _peopleRev++;
        SignalAll();
    }

    private void SignalAll()
    {
        foreach (Guest guest in _guests)
        {
            guest.Signal();
        }
    }

    // ---- The pad ----

    private async Task WatchAsync(IStoreChangeReader reader, long seen)
    {
        long seenStates = 0;
        try
        {
            using var timer = new PeriodicTimer(_options.Watch);
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                EndOldHolds();
                try
                {
                    // The number is read before the cards: a write in between is seen again at the next tick.
                    long now = await reader.ReadAsync(_stop.Token).ConfigureAwait(false);
                    long states = Deploy.DeployStates.Revision; // these are in no database
                    if (now == seen && states == seenStates)
                    {
                        continue;
                    }

                    if (!await ReloadAloneAsync(_stop.Token).ConfigureAwait(false))
                    {
                        _ = Task.Run(async () => await DisposeAsync().ConfigureAwait(false), CancellationToken.None);
                        return;
                    }

                    (seen, seenStates) = (now, states);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A busy database: the next tick tries again.
                    _logger.LogWarning("Could not read the shared pad: {Error}", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Sharing ended.
        }
        finally
        {
            await reader.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<bool> ReloadAloneAsync(CancellationToken ct)
    {
        await _storing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ReloadAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _storing.Release();
        }
    }

    /// <summary>False when the pad is gone.</summary>
    private async Task<bool> ReloadAsync(CancellationToken ct)
    {
        if (await _boards.GetByIdAsync(BoardId, ct).ConfigureAwait(false) is not { } board)
        {
            return false;
        }

        IReadOnlyList<CanvasItem> items = await _items.GetByBoardIdAsync(BoardId, ct).ConfigureAwait(false);
        IReadOnlyList<CanvasConnection> lines = await _lines.GetByBoardIdAsync(BoardId, ct).ConfigureAwait(false);
        var ids = items.Select(i => i.Id).ToHashSet();
        var next = new Dictionary<Guid, (SharedCard? Card, SharedLine? Line, string Text)>();
        var paths = new Dictionary<Guid, string>();
        foreach (CanvasItem item in items)
        {
            SharedFile? file = null;
            if (SharedCards.HasFile(item.ItemType) && !string.IsNullOrWhiteSpace(item.FilePath))
            {
                paths[item.Id] = item.FilePath;
                file = _files.Describe(item.FilePath, item.OriginalFileName, _salt);
            }

            SharedCard card = SharedCards.From(item, ids, file);
            string text = ShareMessage.Text(card);
            if (System.Text.Encoding.UTF8.GetByteCount(text) > SharedCards.MaxCardBytes)
            {
                card = card with { Kind = SharedCard.Hidden, Of = "Too large to share", Text = null, File = null };
                text = ShareMessage.Text(card);
            }

            next[item.Id] = (card, null, text);
        }

        foreach (CanvasConnection line in lines.Where(l => ids.Contains(l.SourceItemId) && ids.Contains(l.TargetItemId) && l.SourceItemId != l.TargetItemId))
        {
            SharedLine shared = SharedCards.From(line);
            next[line.Id] = (null, shared, ShareMessage.Text(shared));
        }

        string? background = SharedBackground.Clean(board.CanvasBackgroundStyle, out string? pictureKey);
        string? picturePath = pictureKey is null ? null : _files.BackgroundPath(pictureKey);
        SharedPadLook look = SharedCards.Clean(new SharedPadLook
        {
            Title = board.Title,
            Background = background,
            Picture = picturePath is null ? null : _files.Describe(picturePath, null, _salt)
        });
        if (picturePath is not null)
        {
            paths[Guid.Empty] = picturePath;
        }

        lock (_gate)
        {
            bool changed = false;
            foreach ((Guid id, (SharedCard? card, SharedLine? line, string text)) in next)
            {
                Entry? old = _entries.GetValueOrDefault(id);
                if (old?.Text != text)
                {
                    int version = (old?.Version ?? 0) + 1;
                    _entries[id] = new Entry(++_rev, version, text, card is null ? null : card with { V = version }, line is null ? null : line with { V = version });
                    changed = true;
                }
            }

            foreach ((Guid id, Entry old) in _entries.Where(e => e.Value.Text.Length > 0 && !next.ContainsKey(e.Key)).ToList())
            {
                _entries[id] = new Entry(++_rev, old.Version + 1, string.Empty, null, null);
                changed = true;
            }

            if (look != _look)
            {
                _look = look;
                _lookRev = ++_rev;
                changed = true;
            }

            _paths.Clear();
            foreach ((Guid id, string path) in paths)
            {
                _paths[id] = path;
            }

            if (changed)
            {
                SignalAll();
            }
        }

        return true;
    }

    // ---- One guest ----

    private async Task ServeAsync(IShareChannel channel, CancellationToken listening)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(listening, _stop.Token);
        var guest = new Guest(channel, cancel);
        Person? person = null;
        try
        {
            string? refusal = null;
            lock (_gate)
            {
                if (_guests.Count >= _options.MaxConnections || IsBlocked(channel.Remote))
                {
                    refusal = ShareBye.Full;
                }
                else
                {
                    _guests.Add(guest);
                }
            }

            ShareMessage? hello = refusal is null ? await ReceiveAsync(channel, () => ShareMessage.MaxFromStranger, _options.Greeting, cancel.Token).ConfigureAwait(false) : null;
            if (refusal is null)
            {
                if (hello is not { T: ShareMessage.Hello })
                {
                    return;
                }

                refusal = Greet(guest, hello, out person);
            }

            if (refusal is not null)
            {
                await SendAsync(channel, new ShareMessage { T = ShareMessage.Bye, V = ShareLink.Version, Why = refusal }, cancel.Token).ConfigureAwait(false);
                return;
            }

            Changed?.Invoke();
            Task listen = ListenAsync(guest, person!, cancel.Token);
            Task pump = PumpAsync(guest, person!, cancel.Token);
            await (await Task.WhenAny(listen, pump).ConfigureAwait(false)).ConfigureAwait(false);
            await cancel.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(listen, pump).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ShareProtocolException or ObjectDisposedException)
        {
            _logger.LogInformation("A guest's connection ended: {Reason}", ex.GetType().Name);
        }
        finally
        {
            await cancel.CancelAsync().ConfigureAwait(false);
            lock (_gate)
            {
                _guests.Remove(guest);
                if (person is not null && person.Guest == guest)
                {
                    person.Guest = null;
                    Take(null, person);
                    if (person.State == SharePersonState.Waiting || guest.HasLeft)
                    {
                        _people.Remove(person);
                    }
                    else
                    {
                        person.State = SharePersonState.Away;
                    }

                    PeopleChanged();
                }
            }

            guest.Finished.TrySetResult();
            Changed?.Invoke();
        }
    }

    /// <summary>Why this guest may not come in, or null and the person they are.</summary>
    private string? Greet(Guest guest, ShareMessage hello, out Person? person)
    {
        person = null;
        if (hello.V != ShareLink.Version)
        {
            return ShareBye.Version;
        }

        lock (_gate)
        {
            string remote = guest.Channel.Remote;
            person = hello.Pass is null ? null : _people.Find(p => p.State != SharePersonState.Waiting && ShareLink.Same(p.Pass, hello.Pass));
            if (person is null)
            {
                if (!ShareLink.Same(_key, hello.Key))
                {
                    if (_wrongKeys.Count > 1000)
                    {
                        _wrongKeys.Clear();
                    }

                    long now = Stopwatch.GetTimestamp();
                    (int count, long since) = _wrongKeys.GetValueOrDefault(remote);
                    bool isOld = count == 0 || Stopwatch.GetElapsedTime(since, now) > TimeSpan.FromMinutes(1);
                    _wrongKeys[remote] = isOld ? (1, now) : (count + 1, since);
                    return ShareBye.Key;
                }

                if (_people.Count(p => p.State == SharePersonState.Waiting) >= _options.MaxWaiting)
                {
                    return ShareBye.Full;
                }

                if (_people.Count >= MaxPeople && _people.Find(p => p.State == SharePersonState.Away) is { } oldest)
                {
                    _people.Remove(oldest);
                }

                person = new Person(FreeName(SharedCards.CleanName(hello.Name, "Guest")))
                {
                    State = _askFirst ? SharePersonState.Waiting : SharePersonState.Here,
                    Right = _askFirst ? ShareRight.Preview : _newPeopleGet
                };
                _people.Add(person);
            }
            else
            {
                // Their old connection may not know yet that it is dead.
                person.Guest?.Cancel.Cancel();
                person.State = SharePersonState.Here;
            }

            person.Address = remote;
            person.Guest = guest;
            guest.Rev = hello.Since is { } sinceRev && hello.Epoch == _epoch && sinceRev >= 0 && sinceRev <= _rev ? sinceRev : -1;
            PeopleChanged();
        }

        return null;
    }

    private bool IsBlocked(string remote) =>
        _wrongKeys.TryGetValue(remote, out (int Count, long Since) wrong) && wrong.Count >= _options.WrongKeysPerMinute && Stopwatch.GetElapsedTime(wrong.Since) < TimeSpan.FromMinutes(1);

    private string FreeName(string name)
    {
        string free = name;
        for (int i = 2; free == OwnerName || _people.Exists(p => p.Name == free); i++)
        {
            free = $"{name} ({i})";
        }

        return free;
    }

    private async Task ListenAsync(Guest guest, Person person, CancellationToken ct)
    {
        long second = Stopwatch.GetTimestamp();
        int count = 0;
        while (true)
        {
            ShareMessage? message = await ReceiveAsync(
                guest.Channel, () => person.State == SharePersonState.Waiting ? ShareMessage.MaxFromStranger : person.WasEditor ? ShareMessage.MaxFromEditor : ShareMessage.MaxFromGuest, _options.Silence, ct).ConfigureAwait(false);

            // Read now: the owner may have allowed the guest while this waited.
            bool isStranger = person.State == SharePersonState.Waiting;
            if (Stopwatch.GetElapsedTime(second) > TimeSpan.FromSeconds(1))
            {
                (second, count) = (Stopwatch.GetTimestamp(), 0);
            }

            if (++count > _options.MessagesPerSecond)
            {
                throw new ShareProtocolException("Too many messages.");
            }

            switch (message?.T)
            {
                case null:
                    return;
                case ShareMessage.Leave:
                    guest.HasLeft = true;
                    return;
                case ShareMessage.Ping:
                    break;
                case ShareMessage.Edit when !isStranger:
                    await OnEditAsync(guest, person, message).ConfigureAwait(false);
                    break;
                case ShareMessage.Lock when !isStranger:
                    OnLock(person, message.Id);
                    break;
                case ShareMessage.Ask when !isStranger:
                    OnAsk(person);
                    break;
                case ShareMessage.File when !isStranger && message.Id is { } id && message.Tag is { Length: <= 64 } tag:
                    if (!guest.AskFile(id, tag))
                    {
                        throw new ShareProtocolException("Too many files at once.");
                    }

                    break;
                default:
                    throw new ShareProtocolException("Not allowed.");
            }
        }
    }

    /// <summary>
    /// The only writer of a connection. It works out what to say from what the guest already has, so a slow guest gets
    /// fewer, larger steps and nothing piles up here.
    /// </summary>
    private async Task PumpAsync(Guest guest, Person person, CancellationToken ct)
    {
        long waitingSince = Stopwatch.GetTimestamp();
        while (true)
        {
            ShareMessage? message;
            lock (_gate)
            {
                if (person.State == SharePersonState.Waiting && Stopwatch.GetElapsedTime(waitingSince) > _options.WaitForOwner)
                {
                    guest.End(ShareBye.Denied);
                }

                message = Next(guest, person);
            }

            message ??= await NextFilePartAsync(guest, ct).ConfigureAwait(false);
            if (message is null)
            {
                if (await guest.WaitAsync(_options.Ping, ct).ConfigureAwait(false))
                {
                    continue;
                }

                message = new ShareMessage { T = ShareMessage.Ping };
            }

            await SendAsync(guest.Channel, message, ct).ConfigureAwait(false);
            if (message.T == ShareMessage.Bye)
            {
                return;
            }
        }
    }

    private ShareMessage? Next(Guest guest, Person person)
    {
        if (guest.Bye is { } bye)
        {
            return new ShareMessage { T = ShareMessage.Bye, V = ShareLink.Version, Why = bye };
        }

        if (person.State == SharePersonState.Waiting)
        {
            return guest.Once(ref guest.IsWaitSent) ? new ShareMessage { T = ShareMessage.Wait } : null;
        }

        if (guest.Once(ref guest.IsWelcomeSent))
        {
            return new ShareMessage { T = ShareMessage.Welcome, V = ShareLink.Version, Pass = person.Pass, Epoch = _epoch, Name = person.Name };
        }

        if (guest.PeopleRev != _peopleRev)
        {
            guest.PeopleRev = _peopleRev;
            return new ShareMessage
            {
                T = ShareMessage.People,
                Names = [OwnerName, .. _people.Where(p => p.State == SharePersonState.Here).Select(p => p.Name)],
                Right = person.Right == ShareRight.Control ? "control" : "preview",
                Asked = person.Asks ? true : null,
                Copy = _allowCopy
            };
        }

        if (guest.LocksRev != _locksRev)
        {
            guest.LocksRev = _locksRev;
            return new ShareMessage { T = ShareMessage.Locks, Held = [.. _holds.Where(h => h.Value.By != person).Select(h => new SharedLock(h.Key, h.Value.By?.Name ?? OwnerName))] };
        }

        // The answer to an edit comes after the state it led to, so the guest has the current cards when it hears no.
        // Also when nothing changed while a guest was away: it is what tells them that they see the pad as it is.
        return guest.Rev < _rev | guest.Once(ref guest.IsStateSent) ? ChangesFor(guest) : guest.TakeAnswer();
    }

    private ShareMessage ChangesFor(Guest guest)
    {
        bool all = guest.Rev < 0;
        var cards = new List<SharedCard>();
        var lines = new List<SharedLine>();
        var gone = new List<Guid>();
        SharedPadLook? look = null;
        int size = 0;
        long reached = _rev;
        long from = Math.Max(guest.Rev, 0);
        bool more = false;
        foreach ((Guid id, Entry entry) in _entries.Where(e => e.Value.Rev > from).OrderBy(e => e.Value.Rev))
        {
            if (size > BatchBytes)
            {
                more = true;
                break;
            }

            reached = entry.Rev;
            size += (entry.Text.Length * 2) + 60;
            if (entry.Card is not null)
            {
                cards.Add(entry.Card);
            }
            else if (entry.Line is not null)
            {
                lines.Add(entry.Line);
            }
            else if (!all)
            {
                gone.Add(id);
            }
        }

        reached = more ? reached : _rev;
        if (_lookRev > from && _lookRev <= reached)
        {
            look = _look;
        }

        guest.Rev = reached;
        return new ShareMessage
        {
            T = ShareMessage.Changes, Rev = reached, All = all ? true : null, More = more ? true : null, Pad = look, Cards = cards, Lines = lines, Gone = gone.Count == 0 ? null : gone
        };
    }

    private async Task<ShareMessage?> NextFilePartAsync(Guest guest, CancellationToken ct)
    {
        if (guest.Sending is null)
        {
            if (guest.TakeFile() is not { } asked)
            {
                return null;
            }

            (byte[]? bytes, string? why) = await ReadFileAsync(asked.Id, asked.Tag, ct).ConfigureAwait(false);
            if (bytes is null)
            {
                return new ShareMessage { T = ShareMessage.NoFile, Id = asked.Id, Tag = asked.Tag, Why = why };
            }

            guest.Sending = (asked.Id, asked.Tag, bytes, 0);
        }

        (Guid id, string tag, byte[] data, int at) = guest.Sending.Value;
        int length = Math.Min(ChunkBytes, data.Length - at);
        guest.Sending = at + length >= data.Length ? null : (id, tag, data, at + length);
        return new ShareMessage { T = ShareMessage.File, Id = id, Tag = tag, Size = data.Length, Data = data[at..(at + length)] };
    }

    /// <summary>Only a file of a card that is on the pad now, in the state the guest saw: a guest names a card, never a path.</summary>
    private async Task<(byte[]? Bytes, string? Why)> ReadFileAsync(Guid id, string tag, CancellationToken ct)
    {
        string? path;
        bool isPicture;
        lock (_gate)
        {
            SharedCard? card = _entries.GetValueOrDefault(id)?.Card;
            SharedFile? file = id == Guid.Empty ? _look.Picture : card?.File;
            path = file is not null && ShareLink.Same(file.Tag, tag) ? _paths.GetValueOrDefault(id) : null;
            isPicture = id == Guid.Empty || (card is not null && SharedCards.TypeOf(card) is { } type && SharedCards.ShowsPicture(type));
            if (path is not null && !isPicture && !_allowCopy)
            {
                return (null, "right");
            }
        }

        if (path is null)
        {
            return (null, "gone");
        }

        byte[]? bytes = await _files.ReadAsync(path, SharedCards.MaxFileBytes, ct).ConfigureAwait(false);
        return bytes is not { Length: > 0 } ? (null, "size")
            : isPicture && SharedCards.PictureExtension(bytes) is null ? (null, "type")
            : (bytes, null);
    }

    private async Task SendAsync(IShareChannel channel, ShareMessage message, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_options.Silence);
        await channel.SendAsync(message.Write(), limit.Token).ConfigureAwait(false);
    }

    private static async Task<ShareMessage?> ReceiveAsync(IShareChannel channel, Func<int> maxLength, TimeSpan patience, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(patience);
        return await channel.ReceiveAsync(maxLength, limit.Token).ConfigureAwait(false) is { } bytes ? ShareMessage.Read(bytes) : null;
    }

    /// <summary>The last state of a card or a line; one without text is gone.</summary>
    private sealed record Entry(long Rev, int Version, string Text, SharedCard? Card, SharedLine? Line);

    private sealed class Person(string name)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Name { get; } = name;
        public string Pass { get; } = ShareLink.NewSecret();
        public string Address { get; set; } = string.Empty;
        public volatile Guest? Guest;
        public volatile SharePersonState State;
        private ShareRight _right;
        private long _second = Stopwatch.GetTimestamp();
        private long _minute = Stopwatch.GetTimestamp();
        private int _edits;
        private int _alarms;
        private long _characters;
        private readonly LinkedList<CanvasChangeSet> _deletions = new();

        public ShareRight Right
        {
            get => _right;
            set => (_right, WasEditor) = (value, WasEditor || value == ShareRight.Control);
        }

        /// <summary>An edit may be on its way while the right is taken: it is refused, not cut off.</summary>
        public bool WasEditor { get; private set; }
        public bool Asks { get; set; }
        public long? ToldNo { get; set; }

        /// <summary>What the last edit was answered.</summary>
        public ShareMessage? Answer { get; set; }

        /// <summary>Only from the task that reads this guest's messages.</summary>
        public bool TakesMore(ShareMessage edit, ShareOptions options)
        {
            if (Stopwatch.GetElapsedTime(_second) > TimeSpan.FromSeconds(1))
            {
                (_second, _edits) = (Stopwatch.GetTimestamp(), 0);
            }

            if (Stopwatch.GetElapsedTime(_minute) > TimeSpan.FromMinutes(1))
            {
                (_minute, _alarms, _characters) = (Stopwatch.GetTimestamp(), 0, 0);
            }

            _edits++;
            _characters += (edit.Cards ?? []).Sum(c => (long)(c?.Text?.Length ?? 0) + (c?.Title?.Length ?? 0));
            return _edits <= options.EditsPerSecond && _characters <= options.EditCharactersPerMinute;
        }

        public bool TakesAlarm(ShareOptions options) => ++_alarms <= options.AlarmsPerMinute;

        /// <summary>Remembers what they deleted, for their Undo: for a while and not without end.</summary>
        public void Keep(CanvasChangeSet change)
        {
            HashSet<Guid> kept = [.. change.ItemsAfter.Select(i => i.Id)];
            CanvasChangeSet deletion = change with { ItemsBefore = [.. change.ItemsBefore.Where(i => !kept.Contains(i.Id))], ItemsAfter = [], ConnectionsAfter = [] };
            if (deletion.IsEmpty)
            {
                return;
            }

            _deletions.AddLast(deletion);
            while (_deletions.Count > 100 || (_deletions.Count > 1 && _deletions.Sum(d => d.ItemsBefore.Sum(i => (long)(i.TextContent?.Length ?? 0))) > 20_000_000))
            {
                _deletions.RemoveFirst();
            }
        }

        public CanvasItem? Deleted(Guid id) => _deletions.Reverse().SelectMany(d => d.ItemsBefore).FirstOrDefault(i => i.Id == id);

        public CanvasConnection? DeletedLine(Guid id) => _deletions.Reverse().SelectMany(d => d.ConnectionsBefore).FirstOrDefault(l => l.Id == id);
    }

    /// <summary>One connection. What it was sent is the pump's own; what others ask of it goes through the lock or the signal.</summary>
    private sealed class Guest(IShareChannel channel, CancellationTokenSource cancel)
    {
        private const int MaxFilesAsked = 4;

        private readonly SemaphoreSlim _signal = new(0, 1);
        private readonly Queue<(Guid Id, string Tag)> _asked = new();
        private readonly Queue<ShareMessage> _answers = new();

        public bool IsWaitSent;
        public bool IsWelcomeSent;
        public bool IsStateSent;

        public IShareChannel Channel { get; } = channel;
        public CancellationTokenSource Cancel { get; } = cancel;
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long Rev { get; set; } = -1;
        public int PeopleRev { get; set; }
        public int LocksRev { get; set; }
        public string? Bye { get; private set; }
        public bool HasLeft { get; set; }
        public (Guid Id, string Tag, byte[] Data, int At)? Sending { get; set; }

        public void Signal()
        {
            lock (_signal)
            {
                if (_signal.CurrentCount == 0)
                {
                    _signal.Release();
                }
            }
        }

        public Task<bool> WaitAsync(TimeSpan time, CancellationToken ct) => _signal.WaitAsync(time, ct);

        public bool Once(ref bool isDone) => !isDone && (isDone = true);

        /// <summary>The goodbye is the next thing sent; a connection that does not take it is cut.</summary>
        public void End(string why)
        {
            Bye ??= why;
            Signal();
            try
            {
                Cancel.CancelAfter(TimeSpan.FromSeconds(1));
            }
            catch (ObjectDisposedException)
            {
                // It has just ended by itself.
            }
        }

        public void Answer(ShareMessage answer)
        {
            lock (_answers)
            {
                if (_answers.Count >= 100)
                {
                    throw new ShareProtocolException("Asks and does not read.");
                }

                _answers.Enqueue(answer);
            }

            Signal();
        }

        public ShareMessage? TakeAnswer()
        {
            lock (_answers)
            {
                return _answers.TryDequeue(out ShareMessage? answer) ? answer : null;
            }
        }

        public bool AskFile(Guid id, string tag)
        {
            lock (_asked)
            {
                if (_asked.Count >= MaxFilesAsked)
                {
                    return false;
                }

                _asked.Enqueue((id, tag));
            }

            Signal();
            return true;
        }

        public (Guid Id, string Tag)? TakeFile()
        {
            lock (_asked)
            {
                return _asked.TryDequeue(out (Guid, string) next) ? next : null;
            }
        }
    }
}
