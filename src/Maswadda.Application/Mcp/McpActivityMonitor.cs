namespace Maswadda.Application.Mcp;

/// <summary>How a tool call ended.</summary>
public enum McpCallOutcome
{
    Succeeded = 0,
    Failed = 1,
    Cancelled = 2,
    Denied = 3
}

/// <summary>Per-tool statistics (latencies in milliseconds).</summary>
public sealed record McpToolStats(
    string Tool,
    long Calls,
    long Failures,
    long Cancelled,
    long Denied,
    double P50Ms,
    double P99Ms,
    string? LastError,
    DateTimeOffset? LastCallAt);

/// <summary>One refusal the transport answered (wrong token, too many sessions, remote address, ...).</summary>
public sealed record McpRefusalStats(int Status, string Reason, long Count);

/// <summary>Everything the status tool and the workbench show about the server's activity.</summary>
public sealed record McpActivitySnapshot(
    IReadOnlyList<McpToolStats> Tools,
    long ActiveSessions,
    long TotalSessions,
    long Requests,
    long RequestErrors,
    double RequestP50Ms,
    double RequestP99Ms,
    long BytesIn,
    long BytesOut,
    IReadOnlyList<McpRefusalStats> Refusals,
    IReadOnlyList<string> RecentClients);

/// <summary>
/// Collects MCP telemetry with fixed memory: tool calls (from the tool base), sessions, requests and refusals (from
/// Idrak's MCP telemetry events). Percentiles come from a log-scale histogram, 16 buckets an octave.
/// </summary>
public sealed class McpActivityMonitor
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ToolRow> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Status, string Reason), long> _refusals = [];
    private readonly LatencyHistogram _requests = new();
    private readonly LinkedList<string> _clients = new();
    private long _activeSessions;
    private long _totalSessions;
    private long _requestErrors;
    private long _bytesIn;
    private long _bytesOut;

    public event Action? Changed;

    /// <summary>The server's state as its host last reported it (the status tool reads it; the token is never shown there).</summary>
    public Ports.McpServerStatus ServerStatus { get; private set; } = Ports.McpServerStatus.Stopped;

    public void SetServerStatus(Ports.McpServerStatus status)
    {
        ServerStatus = status ?? Ports.McpServerStatus.Stopped;
        Changed?.Invoke();
    }

    public void RecordToolCall(string tool, McpCallOutcome outcome, TimeSpan duration, string? error = null, DateTimeOffset? at = null)
    {
        lock (_gate)
        {
            if (!_tools.TryGetValue(tool, out ToolRow? row))
            {
                _tools[tool] = row = new ToolRow();
            }

            row.Calls++;
            switch (outcome)
            {
                case McpCallOutcome.Failed:
                    row.Failures++;
                    break;
                case McpCallOutcome.Cancelled:
                    row.Cancelled++;
                    break;
                case McpCallOutcome.Denied:
                    row.Denied++;
                    break;
            }

            if (error is not null)
            {
                row.LastError = error.Length > 300 ? error[..300] + "…" : error;
            }

            row.LastCallAt = at ?? DateTimeOffset.UtcNow;
            row.Times.Add(duration);
        }

        Changed?.Invoke();
    }

    public void RecordSessionOpened(string? client)
    {
        lock (_gate)
        {
            _activeSessions++;
            _totalSessions++;
            if (!string.IsNullOrWhiteSpace(client))
            {
                _clients.Remove(client);
                _clients.AddFirst(client);
                while (_clients.Count > 5)
                {
                    _clients.RemoveLast();
                }
            }
        }

        Changed?.Invoke();
    }

    public void RecordSessionClosed()
    {
        lock (_gate)
        {
            _activeSessions = Math.Max(0, _activeSessions - 1);
        }

        Changed?.Invoke();
    }

    public void RecordRequest(TimeSpan duration, long bytesIn, long bytesOut, bool isError)
    {
        lock (_gate)
        {
            _requests.Add(duration);
            _bytesIn += bytesIn;
            _bytesOut += bytesOut;
            _requestErrors += isError ? 1 : 0;
        }
    }

    public void RecordRefusal(int status, string? reason)
    {
        lock (_gate)
        {
            var key = (status, reason ?? string.Empty);
            _refusals[key] = _refusals.GetValueOrDefault(key) + 1;
        }

        Changed?.Invoke();
    }

    /// <summary>Forgets the sessions of a server that stopped (its counters stay).</summary>
    public void ResetSessions()
    {
        lock (_gate)
        {
            _activeSessions = 0;
        }

        Changed?.Invoke();
    }

    public McpActivitySnapshot Snapshot()
    {
        lock (_gate)
        {
            return new McpActivitySnapshot(
                [.. _tools.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new McpToolStats(
                    t.Key,
                    t.Value.Calls,
                    t.Value.Failures,
                    t.Value.Cancelled,
                    t.Value.Denied,
                    Round(t.Value.Times.Quantile(0.5)),
                    Round(t.Value.Times.Quantile(0.99)),
                    t.Value.LastError,
                    t.Value.LastCallAt))],
                _activeSessions,
                _totalSessions,
                _requests.Count,
                _requestErrors,
                Round(_requests.Quantile(0.5)),
                Round(_requests.Quantile(0.99)),
                _bytesIn,
                _bytesOut,
                [.. _refusals.OrderByDescending(r => r.Value).Select(r => new McpRefusalStats(r.Key.Status, r.Key.Reason, r.Value))],
                [.. _clients]);
        }
    }

    private static double Round(double value) => Math.Round(value, 2);

    private sealed class ToolRow
    {
        public long Calls;
        public long Failures;
        public long Cancelled;
        public long Denied;
        public string? LastError;
        public DateTimeOffset? LastCallAt;
        public readonly LatencyHistogram Times = new();
    }
}

/// <summary>Fixed-size log-scale latency histogram (microseconds, 16 buckets an octave, about 4.4 % wide each).</summary>
public sealed class LatencyHistogram
{
    private const int PerOctave = 16;
    private const int Buckets = 40 * PerOctave;
    private readonly long[] _counts = new long[Buckets];

    public long Count { get; private set; }

    public void Add(TimeSpan time)
    {
        double us = Math.Max(0, time.TotalMicroseconds);
        _counts[Math.Clamp((int)(Math.Log2(us + 1) * PerOctave), 0, Buckets - 1)]++;
        Count++;
    }

    /// <summary>The quantile (0..1) in milliseconds, read at its bucket's middle.</summary>
    public double Quantile(double quantile)
    {
        if (Count == 0)
        {
            return 0;
        }

        long rank = Math.Max(1, (long)Math.Ceiling(quantile * Count));
        long seen = 0;
        for (int i = 0; i < Buckets; i++)
        {
            seen += _counts[i];
            if (seen >= rank)
            {
                return (Math.Pow(2, (i + 0.5) / PerOctave) - 1) / 1000.0;
            }
        }

        return 0;
    }
}
