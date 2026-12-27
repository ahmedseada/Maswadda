using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.LoadTests;
using Maswadda.Application.RequestChains;
using Maswadda.Infrastructure.Web;

namespace Maswadda.Infrastructure.LoadTests;

/// <summary>
/// Runs one planned chain over and over, on connections of its own that end with the test. Each run is one measured answer, and each
/// request it sends, also a try again or a redirect, is taken from the budget before it goes out.
/// </summary>
/// <param name="newRun">Makes a run that sends through the given port.</param>
internal sealed class ChainLoadSender(ChainPlan plan, Func<IApiRequestPort, ChainOptions, ChainRun> newRun) : ILoadSender
{
    private static readonly ChainOptions Options = new() { KeepsAnswers = false };

    private readonly HttpApiRequestPort _http = new(onlyThisComputer: plan.IsLocal);

    public async Task<LoadAnswer?> SendAsync(LoadBudget budget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(budget);
        ct.ThrowIfCancellationRequested();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var port = new CountingPort(_http, plan, budget, stop);
        long start = Stopwatch.GetTimestamp();
        ChainOutcome outcome;
        try
        {
            outcome = await newRun(port, Options).RunAsync(stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ApiRequestException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            return new LoadAnswer(0, "The chain could not start");
        }

        double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (port.IsUsedUp)
        {
            return null; // cut off in the middle: neither good nor failed
        }

        if (!outcome.IsSuccess)
        {
            ct.ThrowIfCancellationRequested(); // the stop broke it
        }

        return new LoadAnswer(milliseconds, outcome.IsSuccess ? null : ReasonOf(outcome, port.NoAnswer));
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Few and short, and never a value of an answer: the many failures of a test are counted by these words, and the card stores them.</summary>
    private static string ReasonOf(ChainOutcome outcome, string? noAnswer) => outcome switch
    {
        { Broken: { } broken } => $"Step {broken.Number}: " + broken.Cause switch
        {
            ChainCause.Status => $"{broken.Status}",
            ChainCause.Check => "a check failed",
            ChainCause.NoAnswer => noAnswer ?? "No answer",
            _ => "not sent"
        },
        { End: ChainEnd.NotAllowed } => "Not allowed any more",
        _ => "It took too long"
    };

    /// <summary>The way out of one run. The steps of a run go one after another, so nothing here meets another thread.</summary>
    private sealed class CountingPort(HttpApiRequestPort http, ChainPlan plan, LoadBudget budget, CancellationTokenSource stop) : IApiRequestPort
    {
        public bool IsUsedUp { get; private set; }

        /// <summary>Why the last request got no answer.</summary>
        public string? NoAnswer { get; private set; }

        public async Task<ApiAnswer> SendAsync(ApiCall call, CancellationToken ct = default)
        {
            try
            {
                return await http.SendAsync(call, address => BeforeRequest(address, ct), ct).ConfigureAwait(false);
            }
            catch (ApiRequestException ex)
            {
                NoAnswer = ex.Reason;
                throw;
            }
        }

        private void BeforeRequest(Uri address, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!plan.IsKnown(address))
            {
                // A redirect, or an address from an answer: the question before the test did not name this computer.
                throw new ApiRequestException("This server was not named before the test.") { Reason = "goes to another server" };
            }

            if (!budget.Take())
            {
                IsUsedUp = true;
                stop.Cancel(); // no later step of this run either
                throw new OperationCanceledException(ct);
            }
        }
    }
}

/// <summary>
/// Reads each saved secret once. The store reads and decrypts a file each time, for one run after another, and a test would measure
/// that. It lives as long as the plan it was made for.
/// </summary>
internal sealed class SecretsReadOnce(IApiSecretStore store) : IApiSecretStore
{
    private readonly ConcurrentDictionary<(Guid Card, string Key), string?> _values = [];
    private readonly ConcurrentDictionary<Guid, IReadOnlyCollection<string>> _keys = [];

    public IReadOnlyCollection<string> Keys(Guid cardId) => _keys.GetOrAdd(cardId, store.Keys);

    public string? Get(Guid cardId, string key) => _values.GetOrAdd((cardId, key), k => store.Get(k.Card, k.Key));

    public void Set(Guid cardId, string key, string? value)
    {
        store.Set(cardId, key, value);
        _values.TryRemove((cardId, key), out _);
        _keys.TryRemove(cardId, out _);
    }

    public void Move(Guid from, Guid to)
    {
        store.Move(from, to);
        _values.Clear();
        _keys.Clear();
    }
}
