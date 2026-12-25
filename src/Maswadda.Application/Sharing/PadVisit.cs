using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Sharing;

public enum VisitState
{
    Connecting,

    /// <summary>The owner has not answered yet.</summary>
    Waiting,
    Live,

    /// <summary>The connection broke; it is tried again by itself.</summary>
    Lost,

    /// <summary>It is over; <see cref="PadVisit.Problem"/> says why.</summary>
    Ended
}

/// <summary>A step from one complete state of the pad to the next. With <paramref name="IsWhole"/>, forget what was there.</summary>
public sealed record PadVisitStep(bool IsWhole, SharedPadLook? Look, IReadOnlyList<SharedCard> Cards, IReadOnlyList<SharedLine> Lines, IReadOnlyList<Guid> Gone)
{
    /// <summary>Cards that somebody else changed or deleted: an older step of the guest does not fit them any more.</summary>
    public IReadOnlyList<Guid> Foreign { get; init; } = [];
}

/// <summary>
/// A guest's side of a shared pad: connects, keeps the connection, and hands on what the owner's side sends after
/// cleaning it again, because the owner's side is as untrusted here as a guest is there. Events come from any thread.
/// </summary>
public sealed class PadVisit : IAsyncDisposable
{
    private const int MaxEntries = 50_000;
    private const long MaxTextLength = 200L * 1024 * 1024;

    private static readonly int[] RetrySeconds = [1, 2, 4, 8, 15];

    private readonly IShareTransport _transport;
    private readonly ShareLink _link;
    private readonly ILogger _logger;
    private readonly ShareOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly SemaphoreSlim _fetching = new(1, 1);
    private readonly Dictionary<Guid, int> _sizes = [];
    private readonly GuestEdits _edits = new();
    private string? _pass;
    private string? _epoch;
    private long _rev = -1;
    private long _textLength;
    private volatile IShareChannel? _channel;
    private volatile Fetch? _fetch;
    private long _sentEdit;
    private Task _running = Task.CompletedTask;

    public PadVisit(IShareTransport transport, ShareLink link, string name, ILogger logger, ShareOptions? options = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _link = link ?? throw new ArgumentNullException(nameof(link));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? ShareOptions.Default;
        Name = SharedCards.CleanName(name, "Guest");
    }

    /// <summary><see cref="State"/>, <see cref="People"/>, a right, the locks or what is not saved is another one.</summary>
    public event Action? Changed;

    public event Action<PadVisitStep>? Stepped;

    /// <summary>The owner's side did not take a change; the step before it already shows the current cards.</summary>
    public event Action<RefusedEdit>? EditRefused;

    public string Name { get; private set; }

    public VisitState State { get; private set; } = VisitState.Connecting;

    /// <summary>What went wrong, in words for the guest.</summary>
    public string? Problem { get; private set; }

    public IReadOnlyList<string> People { get; private set; } = [];

    public bool MayCopy { get; private set; }

    /// <summary>The right the owner gave. The owner's side checks it again for every edit.</summary>
    public ShareRight Right { get; private set; }

    /// <summary>The guest asked for control and has no answer yet.</summary>
    public bool HasAsked { get; private set; }

    /// <summary>Only with a connection: without one the pad can only be looked at.</summary>
    public bool MayEdit => State == VisitState.Live && Right == ShareRight.Control;

    /// <summary>The cards that others type in, with their names.</summary>
    public IReadOnlyDictionary<Guid, string> Locks { get; private set; } = new Dictionary<Guid, string>();

    /// <summary>The cards and lines with changes that the owner's side has not confirmed.</summary>
    public IReadOnlyList<Guid> Unsaved => _edits.Unsaved;

    public int UnsavedCount => _edits.Count;

    /// <summary>The pad as the guest sees it, with their own changes.</summary>
    public IReadOnlyList<SharedCard> Cards => _edits.Cards;

    public IReadOnlyList<SharedLine> Lines => _edits.Lines;

    public SharedCard? Card(Guid id) => _edits.Card(id);

    public Task AskForControlAsync() => TrySendAsync(new ShareMessage { T = ShareMessage.Ask });

    /// <summary>The guest types in a card, or in none. Say it again while the typing goes on.</summary>
    public Task TypeInAsync(Guid? card)
    {
        _edits.Typing(card);
        return TrySendAsync(new ShareMessage { T = ShareMessage.Lock, Id = card });
    }

    /// <summary>
    /// Sends a change, whole or not at all, after the ones before it. False when the guest may not edit. What is on its way
    /// stays in <see cref="Unsaved"/> until the owner's side has stored it. Without a connection it waits there, so that
    /// what the guest was typing when the connection broke is not lost.
    /// </summary>
    public bool Edit(IReadOnlyList<SharedCard> cards, IReadOnlyList<SharedLine> lines, IReadOnlyList<Guid> drops)
    {
        if (Right != ShareRight.Control || State is not (VisitState.Live or VisitState.Lost))
        {
            return false;
        }

        if (_edits.Add(cards, lines, drops))
        {
            Changed?.Invoke();
            _ = SendNextEditAsync();
        }

        return true;
    }

    public void Start() => _running = Task.Run(RunAsync);

    /// <summary>The bytes of a card's file (or of the background, with an empty id); null when the owner does not give them.</summary>
    public async Task<byte[]?> FetchAsync(Guid id, SharedFile file, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Size > SharedCards.MaxFileBytes)
        {
            return null;
        }

        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        await _fetching.WaitAsync(both.Token).ConfigureAwait(false);
        var fetch = new Fetch(id, file.Tag);
        try
        {
            if (_channel is not { } channel || State != VisitState.Live)
            {
                return null;
            }

            _fetch = fetch;
            // Not with the caller's token: half a message would end the connection.
            await SendAsync(channel, new ShareMessage { T = ShareMessage.File, Id = id, Tag = file.Tag }, _stop.Token).ConfigureAwait(false);
            return await fetch.Done.Task.WaitAsync(both.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            _fetch = null;
            _fetching.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        if (_channel is { } channel)
        {
            try
            {
                using var moment = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await SendAsync(channel, new ShareMessage { T = ShareMessage.Leave }, moment.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // The owner sees it when the connection ends.
            }
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _running.ConfigureAwait(false);
        Move(VisitState.Ended, null);
        _edits.RefuseAll(ShareRefusal.Gone);
    }

    private async Task RunAsync()
    {
        int failures = 0;
        while (!_stop.IsCancellationRequested)
        {
            string? problem;
            bool isFinal;
            bool wasLive = false;
            try
            {
                (problem, isFinal) = await VisitAsync().ConfigureAwait(false);
            }
            catch (ShareConnectException ex)
            {
                // Before the first time, the reason is worth more than another try.
                (problem, isFinal) = (TextFor(ex.Problem), _pass is null || ex.Problem == ShareConnectProblem.OtherComputer);
            }
            catch (ShareProtocolException)
            {
                (problem, isFinal) = ("The other side sent something that is not a shared pad. The connection was closed.", true);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                (problem, isFinal) = ("The connection to the owner broke.", false);
            }

            wasLive = State == VisitState.Live;
            _channel = null;
            _fetch?.Done.TrySetResult(null);
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            if (isFinal)
            {
                _logger.LogInformation("A visit to a shared pad ended: {Reason}", problem);
                IReadOnlyList<RefusedEdit> lost = _edits.RefuseAll(ShareRefusal.Gone);
                Move(VisitState.Ended, problem);
                lost.ToList().ForEach(e => EditRefused?.Invoke(e));
                return;
            }

            failures = wasLive ? 0 : failures + 1;
            Move(VisitState.Lost, _pass is null ? problem : "No connection to the owner. Their Maswadda may be closed, or the network is down. Trying again…");
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(RetrySeconds[Math.Min(failures, RetrySeconds.Length - 1)]), _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<(string? Problem, bool IsFinal)> VisitAsync()
    {
        CancellationToken ct = _stop.Token;
        IShareChannel channel;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(_options.Greeting);
            try
            {
                channel = await _transport.ConnectAsync(_link, limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ShareConnectException(ShareConnectProblem.NoAnswer);
            }
        }

        await using (channel.ConfigureAwait(false))
        {
            await SendAsync(
                channel,
                new ShareMessage
                {
                    T = ShareMessage.Hello, V = ShareLink.Version, Key = _pass is null ? _link.Key : null, Pass = _pass, Name = Name, Epoch = _epoch, Since = _rev < 0 ? null : _rev
                },
                ct).ConfigureAwait(false);
            Interlocked.Exchange(ref _sentEdit, 0);
            Locks = new Dictionary<Guid, string>();
            _channel = channel;
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task pinging = PingAsync(channel, ended.Token);
            try
            {
                return await ReadAsync(channel, ct).ConfigureAwait(false);
            }
            finally
            {
                await ended.CancelAsync().ConfigureAwait(false);
                await pinging.ConfigureAwait(false);
            }
        }
    }

    private async Task<(string? Problem, bool IsFinal)> ReadAsync(IShareChannel channel, CancellationToken ct)
    {
        // Parts of one state; nothing is shown before the last one is there.
        var cards = new Dictionary<Guid, SharedCard>();
        var lines = new Dictionary<Guid, SharedLine>();
        var gone = new HashSet<Guid>();
        SharedPadLook? look = null;
        bool isWhole = false;
        while (true)
        {
            ShareMessage message = await ReceiveAsync(channel, ct).ConfigureAwait(false) ?? throw new IOException("Closed.");
            switch (message.T)
            {
                case ShareMessage.Bye:
                    return (TextFor(message.Why), true);
                case ShareMessage.Wait:
                    Move(VisitState.Waiting, null);
                    break;
                case ShareMessage.Welcome when message is { V: ShareLink.Version, Pass.Length: > 0 and <= 100, Epoch.Length: > 0 and <= 100 }:
                    (_pass, _epoch) = (message.Pass, message.Epoch);
                    Name = SharedCards.CleanName(message.Name, Name);
                    break;
                case ShareMessage.People:
                    People = [.. (message.Names ?? []).Take(100).Select(n => SharedCards.CleanName(n, "Guest"))];
                    MayCopy = message.Copy == true;
                    Right = message.Right == "control" ? ShareRight.Control : ShareRight.Preview;
                    HasAsked = message.Asked == true;
                    Changed?.Invoke();
                    break;
                case ShareMessage.Changes when _pass is not null && message.Rev is { } rev:
                    if (message.All == true)
                    {
                        isWhole = true;
                        cards.Clear();
                        lines.Clear();
                        gone.Clear();
                        _sizes.Clear();
                        _textLength = 0;
                    }

                    look = message.Pad is null ? look : SharedCards.Clean(message.Pad);
                    foreach (SharedCard card in (message.Cards ?? []).Select(c => SharedCards.Clean(c)).OfType<SharedCard>())
                    {
                        cards[card.Id] = card;
                        gone.Remove(card.Id);
                        Count(card.Id, card.Text?.Length ?? 0);
                    }

                    foreach (SharedLine line in (message.Lines ?? []).Select(SharedCards.Clean).OfType<SharedLine>())
                    {
                        lines[line.Id] = line;
                        gone.Remove(line.Id);
                        Count(line.Id, 0);
                    }

                    foreach (Guid id in message.Gone ?? [])
                    {
                        cards.Remove(id);
                        lines.Remove(id);
                        gone.Add(id);
                        _textLength -= _sizes.GetValueOrDefault(id);
                        _sizes.Remove(id);
                    }

                    if (_sizes.Count > MaxEntries || gone.Count > MaxEntries || _textLength > MaxTextLength)
                    {
                        return ("This pad is too large to be shown here.", true);
                    }

                    if (message.More == true)
                    {
                        break;
                    }

                    _rev = rev;
                    Stepped?.Invoke(_edits.Take(new PadVisitStep(isWhole, look, [.. cards.Values], [.. lines.Values], [.. gone])));
                    (cards, lines, gone, look, isWhole) = ([], [], [], null, false);
                    if (State != VisitState.Live)
                    {
                        Move(VisitState.Live, null);
                        _ = SendNextEditAsync();
                    }

                    break;
                case ShareMessage.Done when message.N is { } done:
                    if (_edits.Confirm(done, [.. (message.Refs ?? []).OfType<SharedRef>().Take(MaxEntries)]) is { } confirmed)
                    {
                        Stepped?.Invoke(confirmed);
                        Changed?.Invoke();
                        _ = SendNextEditAsync();
                    }

                    break;
                case ShareMessage.Refused when message.N is { } number:
                    if (message.Why == ShareRefusal.Slow)
                    {
                        _ = SendAgainAsync(number);
                    }
                    else
                    {
                        Refuse(number, message.Why ?? ShareRefusal.Error);
                        _ = SendNextEditAsync();
                    }

                    break;
                case ShareMessage.Locks:
                    Locks = (message.Held ?? []).OfType<SharedLock>().Take(1000).DistinctBy(l => l.Id).ToDictionary(l => l.Id, l => SharedCards.CleanName(l.Name, "Somebody"));
                    Changed?.Invoke();
                    break;
                case ShareMessage.File:
                    Take(message);
                    break;
                case ShareMessage.NoFile when _fetch is { } fetch && fetch.Id == message.Id:
                    fetch.Done.TrySetResult(null);
                    break;
                case ShareMessage.Ping or ShareMessage.Refused or ShareMessage.Done or ShareMessage.NoFile:
                    break;
                default:
                    throw new ShareProtocolException("Unknown message.");
            }
        }
    }

    /// <summary>One edit at a time: the next one is made on the version that the answer to this one names.</summary>
    private Task SendNextEditAsync()
    {
        while (State == VisitState.Live && _edits.Next() is { N: { } number } edit && Interlocked.Exchange(ref _sentEdit, number) != number)
        {
            if (edit.Write().Length <= ShareMessage.MaxFromEditor)
            {
                return TrySendAsync(edit);
            }

            // The owner's side would take it for an attack and end the connection.
            Refuse(number, ShareRefusal.Size);
        }

        return Task.CompletedTask;
    }

    private void Refuse(long number, string why)
    {
        if (_edits.Refuse(number, why) is { } refusal)
        {
            Stepped?.Invoke(refusal.View);
            Changed?.Invoke();
            EditRefused?.Invoke(refusal.Refused);
        }
    }

    private async Task SendAgainAsync(long number)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1.1), _stop.Token).ConfigureAwait(false);
            if (Interlocked.CompareExchange(ref _sentEdit, 0, number) == number)
            {
                await SendNextEditAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed.
        }
    }

    /// <summary>A lost connection is noticed by the one who reads; what is not confirmed is sent again after it.</summary>
    private async Task TrySendAsync(ShareMessage message)
    {
        if (_channel is not { } channel)
        {
            return;
        }

        try
        {
            await SendAsync(channel, message, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // See above.
        }
    }

    private void Count(Guid id, int length)
    {
        _textLength += length - _sizes.GetValueOrDefault(id);
        _sizes[id] = length;
    }

    private void Take(ShareMessage part)
    {
        if (_fetch is not { } fetch || part.Id != fetch.Id || part.Tag != fetch.Tag)
        {
            return;
        }

        if (part is not { Data.Length: > 0, Size: > 0 and <= SharedCards.MaxFileBytes } || fetch.Bytes.Length + part.Data.Length > part.Size)
        {
            fetch.Done.TrySetResult(null);
            return;
        }

        fetch.Bytes.Write(part.Data);
        if (fetch.Bytes.Length == part.Size)
        {
            fetch.Done.TrySetResult(fetch.Bytes.ToArray());
        }
    }

    private async Task PingAsync(IShareChannel channel, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_options.Ping, ct).ConfigureAwait(false);
                await SendAsync(channel, new ShareMessage { T = ShareMessage.Ping }, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The reader finds out by itself.
        }
    }

    private async Task<ShareMessage?> ReceiveAsync(IShareChannel channel, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_options.Silence);
        return await channel.ReceiveAsync(() => ShareMessage.MaxFromOwner, limit.Token).ConfigureAwait(false) is { } bytes ? ShareMessage.Read(bytes) : null;
    }

    private async Task SendAsync(IShareChannel channel, ShareMessage message, CancellationToken ct)
    {
        await _sending.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await channel.SendAsync(message.Write(), ct).ConfigureAwait(false);
        }
        finally
        {
            _sending.Release();
        }
    }

    private void Move(VisitState state, string? problem)
    {
        if (State != state || Problem != problem)
        {
            (Problem, State) = (problem, state);
            Changed?.Invoke();
        }
    }

    private static string TextFor(ShareConnectProblem problem) => problem switch
    {
        ShareConnectProblem.NoRoute => "This computer cannot reach the owner's network. Connect to the same network or VPN, then try again.",
        ShareConnectProblem.Refused => "The owner's computer answers, but the pad is not shared now. Ask the owner to share it and to send a new link.",
        ShareConnectProblem.OtherComputer => "Something else answers at this address, so nothing was sent. The owner may have shared again: ask for the new link.",
        _ => "Nobody answers. The owner may be offline, on another network or VPN, or their firewall blocks Maswadda."
    };

    private static string TextFor(string? bye) => bye switch
    {
        ShareBye.Version => ShareLink.VersionProblem,
        ShareBye.Key => "This link does not work any more. Ask the owner for the new link.",
        ShareBye.Denied => "The owner did not let you in.",
        ShareBye.Removed => "The owner removed you from this pad.",
        ShareBye.Full => "The owner's side does not take new people right now. Try again in a minute.",
        _ => "The owner stopped sharing this pad."
    };

    private sealed class Fetch(Guid id, string tag)
    {
        public Guid Id { get; } = id;
        public string Tag { get; } = tag;
        public MemoryStream Bytes { get; } = new();
        public TaskCompletionSource<byte[]?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
