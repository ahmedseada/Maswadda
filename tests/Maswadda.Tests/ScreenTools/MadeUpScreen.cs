using Maswadda.App.ScreenTools;

namespace Maswadda.Tests.ScreenTools;

/// <summary>Made-up pictures instead of the screen: a grey ground and a coloured square that moves with every picture.</summary>
internal sealed class MadeUpScreen : IScreenSource
{
    private int _taken;

    /// <summary>Fills the picture; the number is that of the picture.</summary>
    public Action<byte[], int, int, int> Draw { get; init; } = MovingSquare;

    /// <summary>False for a locked screen.</summary>
    public bool IsThere { get; init; } = true;

    public List<(PixelRect Area, int Width, int Height)> Opened { get; } = [];

    public int Taken => _taken;

    public int? Thread { get; private set; }

    public IScreenPictures Open(PixelRect area, int width, int height)
    {
        Opened.Add((area, width, height));
        Thread = Environment.CurrentManagedThreadId;
        return new Pictures(this, width, height);
    }

    public static void MovingSquare(byte[] pixels, int width, int height, int number)
    {
        int side = Math.Min(width, height) / 4;
        int left = number * 4 % Math.Max(1, width - side);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool inside = x >= left && x < left + side && y >= side && y < side * 2;
                int at = ((y * width) + x) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2]) = inside ? ((byte)40, (byte)80, (byte)220) : ((byte)200, (byte)205, (byte)210);
            }
        }
    }

    /// <summary>Nothing alike from picture to picture: the largest a GIF can get.</summary>
    public static void Noise(byte[] pixels, int width, int height, int number) => new Random(number).NextBytes(pixels.AsSpan(0, width * height * 4));

    private sealed class Pictures(MadeUpScreen screen, int width, int height) : IScreenPictures
    {
        public bool TryTake(byte[] pixels)
        {
            if (screen.IsThere)
            {
                screen.Draw(pixels, width, height, Interlocked.Increment(ref screen._taken) - 1);
            }

            return screen.IsThere;
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>A user who marks the same thing every time, or nobody.</summary>
internal sealed class PretendPicker(PixelLine? answer) : IScreenPicker
{
    public List<ScreenPickKind> Asked { get; } = [];

    /// <summary>Set: the user takes that long.</summary>
    public TaskCompletionSource? Waits { get; init; }

    public PixelLine? Answer { get; set; } = answer;

    public async Task<PixelLine?> PickAsync(ScreenPickKind kind, CancellationToken ct = default)
    {
        Asked.Add(kind);
        if (Waits is { } waits)
        {
            await Task.WhenAny(waits.Task, Task.Delay(-1, ct));
        }

        return ct.IsCancellationRequested ? null : Answer;
    }
}
