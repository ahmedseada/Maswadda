using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.ScreenTools;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.ScreenTools;

/// <summary>What is recorded, read back from the file: pictures, times, loop, size and colours. The pictures are made up.</summary>
[Collection(TestDoubles.PauseTests.Name)] // the memory of the whole process is measured
public sealed class GifTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaGif_").FullName;

    private string File1 => Path.Combine(_folder, "1.gif");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void EveryPicture_IsThere_WithItsTimeAndPlace_AndItGoesOnForever()
    {
        const int Width = 160;
        const int Height = 90;
        byte[][] pictures = [.. Enumerable.Range(0, 5).Select(i => Picture(Width, Height, i))];
        using (FileStream file = File.Create(File1))
        {
            var gif = new GifWriter(file, Width, Height);
            for (int i = 0; i < pictures.Length; i++)
            {
                Assert.True(gif.Add(pictures[i], TimeSpan.FromMilliseconds(i * 66.7)));
            }

            Assert.True(gif.Add(pictures[4], TimeSpan.FromMilliseconds(400))); // nothing moved: the last one lasts longer
            gif.Finish(TimeSpan.FromMilliseconds(900));
            Assert.Equal(5, gif.Pictures);
            Assert.Equal(file.Length, gif.Length);
        }

        ReadGif read = ReadGif.From(File1);
        Assert.Equal((Width, Height, 5, 0), (read.Width, read.Height, read.Parts.Count, read.Loops));
        Assert.Equal([7, 6, 7, 7, 63], read.Parts.Select(p => p.Delay)); // hundredths; together 0.9 s, with nothing lost by rounding
        Assert.Equal((0, 0, Width, Height), read.Parts[0].Place);
        Assert.Equal((0, 22, 26, 22), read.Parts[1].Place); // the square is 22 wide and went 4 to the right
        for (int i = 0; i < pictures.Length; i++)
        {
            Assert.True(Difference(pictures[i], read.Shown[i]) <= 3, $"picture {i}: {Difference(pictures[i], read.Shown[i])}");
        }
    }

    [Fact]
    public void ManyColours_AreReducedTo256_AndStayClose()
    {
        const int Width = 256;
        byte[] rainbow = new byte[Width * Width * 4];
        for (int i = 0; i < Width * Width; i++)
        {
            (rainbow[i * 4], rainbow[(i * 4) + 1], rainbow[(i * 4) + 2]) = ((byte)(i % 256), (byte)(i / 256), (byte)((i / 256) ^ 0x7F));
        }

        using (FileStream file = File.Create(File1))
        {
            var gif = new GifWriter(file, Width, Width);
            gif.Add(rainbow, TimeSpan.Zero);
            gif.Finish(TimeSpan.FromSeconds(1));
        }

        double average = 0;
        byte[] shown = ReadGif.From(File1).Shown[0];
        for (int i = 0; i < shown.Length; i++)
        {
            average += i % 4 == 3 ? 0 : Math.Abs(shown[i] - rainbow[i]);
        }

        average /= Width * Width * 3;
        output.WriteLine($"average difference {average:0.0} of 255");
        Assert.InRange(average, 0, 12);
    }

    [Fact]
    public async Task ARecording_IsMadeSmaller_TakesItsTime_AndEndsWithStop()
    {
        var screen = new MadeUpScreen();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        ScreenGif gif = (await new ScreenRecorder(screen, new ScreenGifLimits()).RecordAsync(new(-2560, -40, 2560, 1440), File1, stop.Token))!;
        output.WriteLine($"{gif.Pictures} pictures in {gif.Length.TotalSeconds:0.00} s, {gif.Bytes / 1024} KB");
        Assert.Equal((new PixelRect(-2560, -40, 2560, 1440), 1280, 720), Assert.Single(screen.Opened));
        Assert.NotEqual(Environment.CurrentManagedThreadId, screen.Thread);
        Assert.Equal((1280, 720, (2560, 1440), false, false), (gif.Width, gif.Height, gif.Area, gif.HasFewerPictures, gif.IsCut));
        Assert.InRange(gif.Pictures, 8, 32); // 15 a second; a busy test computer has fewer
        ReadGif read = ReadGif.From(File1, draw: false);
        Assert.Equal((1280, 720, gif.Pictures, 0), (read.Width, read.Height, read.Parts.Count, read.Loops));
        Assert.Equal(gif.Length.TotalSeconds, read.Parts.Sum(p => p.Delay) / 100.0, 0.03);
        Assert.InRange(gif.Length.TotalSeconds, 1.9, 3);
        Assert.Equal(new FileInfo(File1).Length, gif.Bytes);
    }

    [Fact]
    public async Task TheTimeLimit_EndsIt_AndSaysSo()
    {
        ScreenGif gif = (await new ScreenRecorder(new MadeUpScreen(), new ScreenGifLimits { Length = TimeSpan.FromMilliseconds(600) }).RecordAsync(new(0, 0, 200, 100), File1, default))!;
        Assert.True(gif.IsCut);
        Assert.Equal(TimeSpan.FromMilliseconds(600), gif.Length);
        Assert.Equal(60, ReadGif.From(File1).Parts.Sum(p => p.Delay));
        Assert.Equal((200, 100), (gif.Width, gif.Height));
    }

    /// <summary>Pictures that share nothing: the file stays under the limit and still covers the whole time.</summary>
    [Fact]
    public async Task TooMuchMovement_GivesFewerPictures_AndNeverALargerFile()
    {
        var limits = new ScreenGifLimits { Length = TimeSpan.FromSeconds(3), Bytes = 2_000_000 };
        ScreenGif gif = (await new ScreenRecorder(new MadeUpScreen { Draw = MadeUpScreen.Noise }, limits).RecordAsync(new(0, 0, 400, 300), File1, default))!;
        output.WriteLine($"{gif.Pictures} pictures, {gif.Bytes:N0} bytes, {gif.Length.TotalSeconds:0.00} s");
        Assert.True(gif.HasFewerPictures);
        Assert.InRange(gif.Bytes, limits.Bytes / 2, limits.Bytes);
        Assert.InRange(gif.Length.TotalSeconds, 2.5, 3);
        Assert.Equal(gif.Pictures, ReadGif.From(File1, draw: false).Parts.Count);
    }

    [Fact]
    public async Task ALockedScreen_GivesNothing()
    {
        using var stop = new CancellationTokenSource(200);
        Assert.Null(await new ScreenRecorder(new MadeUpScreen { IsThere = false }, new ScreenGifLimits()).RecordAsync(new(0, 0, 100, 100), File1, stop.Token));
    }

    [Fact]
    public void TheMemory_StaysTheSame_HoweverLongItGets()
    {
        const int Width = 1280;
        const int Height = 720;
        using var file = new FileStream(File1, FileMode.Create);
        var gif = new GifWriter(file, Width, Height);
        byte[] pixels = new byte[Width * Height * 4];
        long early = 0;
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < 60; i++)
        {
            MadeUpScreen.Noise(pixels, Width, Height, i);
            gif.Add(pixels, TimeSpan.FromSeconds(i / 15.0));
            if (i == 10)
            {
                early = Used();
            }
        }

        long late = Used();
        output.WriteLine($"after 11 pictures {early / 1048576} MB, after 60 {late / 1048576} MB; {Stopwatch.GetElapsedTime(started).TotalMilliseconds / 60:0} ms a picture of noise, {gif.Length / 1048576} MB written");
        Assert.True(late - early < 40 * 1048576, $"{early} {late}");

        static long Used()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using Process me = Process.GetCurrentProcess();
            return me.PrivateMemorySize64;
        }
    }

    private static byte[] Picture(int width, int height, int number)
    {
        byte[] pixels = new byte[width * height * 4];
        MadeUpScreen.MovingSquare(pixels, width, height, number);
        return pixels;
    }

    private static int Difference(byte[] a, byte[] b) => a.Select((v, i) => i % 4 == 3 ? 0 : Math.Abs(v - b[i])).Max();
}

/// <summary>A GIF as it is in the file, read by Windows, and its bytes for what Windows does not say.</summary>
internal sealed record ReadGif(int Width, int Height, int Loops, IReadOnlyList<(int Delay, (int Left, int Top, int Width, int Height) Place)> Parts, IReadOnlyList<byte[]> Shown)
{
    public static ReadGif From(string path, bool draw = true)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(bytes, 0, 6));
        Assert.Equal(0x3B, bytes[^1]);
        int loop = bytes.AsSpan().IndexOf("NETSCAPE2.0"u8);
        Assert.Equal(13 + 3, loop); // before the first picture
        Assert.Equal([3, 1], bytes[(loop + 11)..(loop + 13)]);
        int width = BitConverter.ToUInt16(bytes, 6);
        int height = BitConverter.ToUInt16(bytes, 8);

        using var stream = new MemoryStream(bytes);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        List<(int, (int, int, int, int))> parts = [];
        List<byte[]> shown = [];
        byte[] screen = new byte[width * height * 4];
        foreach (BitmapFrame frame in decoder.Frames)
        {
            var about = (BitmapMetadata)frame.Metadata;
            int Of(string query) => Convert.ToInt32(about.GetQuery(query), System.Globalization.CultureInfo.InvariantCulture);
            (int Left, int Top, int Width, int Height) place = (Of("/imgdesc/Left"), Of("/imgdesc/Top"), Of("/imgdesc/Width"), Of("/imgdesc/Height"));
            Assert.Equal(1, Of("/grctlext/Disposal"));
            Assert.Equal((place.Width, place.Height), (frame.PixelWidth, frame.PixelHeight));
            Assert.True(place.Left + place.Width <= width && place.Top + place.Height <= height);
            parts.Add((Of("/grctlext/Delay"), place));
            if (draw)
            {
                byte[] part = new byte[place.Width * place.Height * 4];
                new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0).CopyPixels(part, place.Width * 4, 0);
                for (int y = 0; y < place.Height; y++)
                {
                    part.AsSpan(y * place.Width * 4, place.Width * 4).CopyTo(screen.AsSpan((((place.Top + y) * width) + place.Left) * 4));
                }

                shown.Add([.. screen]);
            }
        }

        return new ReadGif(width, height, BitConverter.ToUInt16(bytes, loop + 13), parts, shown);
    }
}
