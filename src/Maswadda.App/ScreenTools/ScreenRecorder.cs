using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace Maswadda.App.ScreenTools;

/// <summary>What a recording may take at most.</summary>
public sealed record ScreenGifLimits
{
    public static ScreenGifLimits Default { get; } = new();

    public TimeSpan Length { get; init; } = TimeSpan.FromSeconds(30);

    public int PicturesASecond { get; init; } = 15;

    public int LongSide { get; init; } = 1280;

    public long Bytes { get; init; } = 50 * 1024 * 1024;
}

/// <summary>A finished recording.</summary>
/// <param name="Area">The size of what was recorded; the pictures are smaller when it is larger than allowed.</param>
/// <param name="HasFewerPictures">There was so much movement that pictures were left out to keep the file small enough.</param>
/// <param name="IsCut">It ended by itself, because the time or the size was used up.</param>
public sealed record ScreenGif(string Path, int Width, int Height, (int Width, int Height) Area, int Pictures, TimeSpan Length, long Bytes, bool HasFewerPictures, bool IsCut);

/// <summary>
/// Takes pictures of an area and writes them as a GIF, on a thread of its own. It is done with one picture before it takes the next,
/// so a slow computer gets fewer pictures and never a queue of them in memory.
/// </summary>
public sealed class ScreenRecorder(IScreenSource source, ScreenGifLimits limits)
{
    /// <summary>Records until <paramref name="stop"/> or a limit. Null when Windows gave no picture at all.</summary>
    public Task<ScreenGif?> RecordAsync(PixelRect area, string path, CancellationToken stop) =>
        Task.Factory.StartNew(
            () =>
            {
                try
                {
                    return Record(area, path, stop);
                }
                finally
                {
                    // Windows' encoder is a part of WPF, which gives every thread that uses it a dispatcher.
                    Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
                }
            },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static (int Width, int Height) SizeOf(PixelRect area, int longSide)
    {
        double scale = Math.Min(1, (double)longSide / Math.Max(area.Width, area.Height));
        return (Math.Max(1, (int)Math.Round(area.Width * scale)), Math.Max(1, (int)Math.Round(area.Height * scale)));
    }

    private ScreenGif? Record(PixelRect area, string path, CancellationToken stop)
    {
        (int width, int height) = SizeOf(area, limits.LongSide);
        byte[] pixels = new byte[width * height * 4];
        TimeSpan every = TimeSpan.FromSeconds(1.0 / limits.PicturesASecond);
        TimeSpan next = TimeSpan.Zero;
        bool hasFewer = false;
        bool isFull = false;
        bool isTaken = false;
        using IScreenPictures screen = source.Open(area, width, height);
        using FileStream file = new(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        var gif = new GifWriter(file, width, height);
        long started = Stopwatch.GetTimestamp();
        TimeSpan now = TimeSpan.Zero;
        while ((!stop.IsCancellationRequested || !isTaken) && !isFull && now < limits.Length) // the first picture also when Stop was quick
        {
            isTaken = true;
            if (screen.TryTake(pixels))
            {
                long before = gif.Length;
                isFull = !gif.Add(pixels, now, limits.Bytes);
                TimeSpan wait = WaitFor(gif.Length - before, gif.Length, limits.Length - now);
                hasFewer |= wait > every;
                next += wait > every ? wait : every;
            }
            else
            {
                next += every;
            }

            now = Stopwatch.GetElapsedTime(started);
            next = next < now ? now : next > limits.Length ? limits.Length : next;
            if (next > now) // a slow picture can end after the limit
            {
                _ = stop.WaitHandle.WaitOne(next - now);
            }

            now = Stopwatch.GetElapsedTime(started);
        }

        if (gif.Pictures == 0)
        {
            return null;
        }

        now = now > limits.Length ? limits.Length : now;
        gif.Finish(now);
        return new ScreenGif(path, width, height, (area.Width, area.Height), gif.Pictures, now, file.Length, hasFewer, isFull || !stop.IsCancellationRequested);
    }

    /// <summary>
    /// The first half of the allowed size goes as fast as it can. From then on a picture waits until its size fits into what is left
    /// for the rest of the time.
    /// </summary>
    private TimeSpan WaitFor(long picture, long written, TimeSpan left)
    {
        long free = limits.Bytes - written;
        return written < limits.Bytes / 2 || picture == 0 ? TimeSpan.Zero : free <= 0 ? left : TimeSpan.FromTicks((long)Math.Min(left.Ticks, (double)left.Ticks * picture / free));
    }
}
