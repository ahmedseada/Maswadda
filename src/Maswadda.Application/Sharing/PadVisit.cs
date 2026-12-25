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
public sealed record PadVisitStep(bool IsWhole, SharedPadLook? Look, IReadOnlyList<SharedCard> Cards, IReadOnlyList<SharedLine> Lines, IReadOnlyList<Guid> Gone);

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
    private string? _pass;
    private string? _epoch;
    private long _rev = -1;
    private long _textLength;
    private volatile IShareChannel? _channel;
    private volatile Fetch? _fetch;
    private Task _running = Task.CompletedTask;

    public PadVisit(IShareTransport transport, ShareLink link, string name, ILogger logger, ShareOptions? options = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _link = link ?? throw new ArgumentNullException(nameof(link));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? ShareOptions.Default;
        Name = SharedCards.CleanName(name, "Guest");
    }

    /// <summary><see cref="State"/>, <see cref="People"/> or <see cref="MayCopy"/> is another one.</summary>
    public event Action? Changed;

    public event Action<PadVisitStep>? Stepped;

    public string Name { get; private set; }

    public VisitState State { get; private set; } = VisitState.Connecting;

    /// <summary>What went wrong, in words for the guest.</summary>
    public string? Problem { get; private set; }

    public IReadOnlyList<string> People { get; private set; } = [];

    public bool MayCopy { get; private set; }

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
                Move(VisitState.Ended, problem);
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
                    Stepped?.Invoke(new PadVisitStep(isWhole, look, [.. cards.Values], [.. lines.Values], [.. gone]));
                    (cards, lines, gone, look, isWhole) = ([], [], [], null, false);
                    Move(VisitState.Live, null);
                    break;
                case ShareMessage.File:
                    Take(message);
                    break;
                case ShareMessage.NoFile when _fetch is { } fetch && fetch.Id == message.Id:
                    fetch.Done.TrySetResult(null);
                    break;
                case ShareMessage.Ping or ShareMessage.Refused or ShareMessage.NoFile:
                    break;
                default:
                    throw new ShareProtocolException("Unknown message.");
            }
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
