using Maswadda.Application.Calendar;

namespace Maswadda.Application.TestServers;

/// <summary>The last lines of a run, in memory only. Any thread can write and read.</summary>
public sealed class TestServerLog
{
    public const int MaxLines = 2_000;

    private const int MaxLine = 4_000;

    private readonly Lock _gate = new();
    private readonly Queue<string> _lines = new();
    private long _version;

    /// <summary>Changes with every line, so that a reader knows whether there is something new.</summary>
    public long Version => Interlocked.Read(ref _version);

    public void Add(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        string clean = OutsideText.Clean(line, MaxLine, keepLines: true).TrimEnd();
        lock (_gate)
        {
            _lines.Enqueue(clean);
            if (_lines.Count > MaxLines)
            {
                _lines.Dequeue();
            }

            _version++;
        }
    }

    public IReadOnlyList<string> Lines()
    {
        lock (_gate)
        {
            return [.. _lines];
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _lines.Clear();
            _version++;
        }
    }
}
