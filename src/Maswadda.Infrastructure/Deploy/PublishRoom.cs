using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Maswadda.Infrastructure.Deploy;

/// <param name="Cores">How many processors it keeps busy.</param>
/// <param name="Bytes">What it takes when it needs most.</param>
internal readonly record struct PublishNeed(int Cores, long Bytes);

/// <summary>
/// How much is built at the same time: as much as the processors and the free memory of now allow, and one build in any case. The
/// numbers are of builds that were measured; a build that needs more only slows down those beside it. Not safe for several threads.
/// </summary>
internal sealed class PublishRoom(int cores, long memory, Func<long> freeMemory)
{
    private const long Gigabyte = 1L << 30;

    /// <summary>A build takes its memory step by step. Until then what it is going to take is not in the numbers of Windows.</summary>
    private static readonly TimeSpan Growing = TimeSpan.FromSeconds(20);

    private readonly Dictionary<object, (PublishNeed Need, long Since)> _taken = new(ReferenceEqualityComparer.Instance);

    public static PublishRoom OfThisComputer() => new(Environment.ProcessorCount, Look().Total, () => Look().Free);

    public int Cores => cores;

    public int Count => _taken.Count;

    /// <summary>What stays free for everything else on this PC.</summary>
    public long Kept { get; } = Math.Max(Gigabyte, memory / 10);

    /// <summary>What can be taken now.</summary>
    public long Free => freeMemory() - Kept - _taken.Values.Sum(t => (long)(t.Need.Bytes * Math.Max(0, 1 - (Stopwatch.GetElapsedTime(t.Since) / Growing))));

    /// <returns>Null when there is room, and it is taken; otherwise what is missing, for the user.</returns>
    public string? Take(object who, PublishNeed need)
    {
        if (_taken.Count > 0)
        {
            if (_taken.Values.Sum(t => t.Need.Cores) + need.Cores > cores)
            {
                return $"Waiting for its turn: {(_taken.Count == 1 ? "1 build keeps" : $"{_taken.Count} builds keep")} the processors busy";
            }

            if (Free < need.Bytes)
            {
                return "Waiting until other builds are done: this PC has too little free memory for one more";
            }
        }

        _taken[who] = (need, Stopwatch.GetTimestamp());
        return null;
    }

    public void Leave(object who) => _taken.Remove(who);

    private static (long Total, long Free) Look()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? ((long)status.Total, (long)Math.Min(status.Free, status.FreeToCommit)) : (0, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong Total;
        public ulong Free;
        public ulong Commit;
        public ulong FreeToCommit;
        public ulong Virtual;
        public ulong FreeVirtual;
        public ulong FreeExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
