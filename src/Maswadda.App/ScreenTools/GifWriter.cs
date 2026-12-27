using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maswadda.App.ScreenTools;

/// <summary>
/// Writes an animated GIF picture by picture. Windows' own encoder chooses the 256 colours and packs each picture, but it writes no
/// times and no loop and keeps every picture in memory. So each one is packed as a GIF of its own, and its data is put here into
/// one file with its time. Only the part that changed since the picture before is kept, which makes most recordings small.
/// </summary>
/// <remarks>Used on one thread, which is not the window's. At most two pictures and one packed part are in memory.</remarks>
public sealed class GifWriter
{
    private readonly Stream _file;
    private readonly int _width;
    private readonly int _height;
    private readonly byte[] _shown;
    private byte[]? _waiting;
    private long _waitingSince;

    public GifWriter(Stream file, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(width is > 0 and <= ushort.MaxValue && height is > 0 and <= ushort.MaxValue, true);
        (_file, _width, _height) = (file, width, height);
        _shown = new byte[width * height * 4];
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(size[2..], (ushort)height);
        Write("GIF89a"u8);
        Write(size);
        Write([0x70, 0, 0]); // no colours for all pictures: each has its own
        Write([0x21, 0xFF, 11]);
        Write("NETSCAPE2.0"u8);
        Write([3, 1, 0, 0, 0]); // again and again
    }

    /// <summary>Bytes of the file with the picture that waits for its time and the end.</summary>
    public long Length { get; private set; } = 1;

    public int Pictures { get; private set; }

    /// <summary>Adds the picture that is shown from <paramref name="at"/> on; one that is the same as before only lasts longer. False when the file would get larger than <paramref name="most"/>.</summary>
    /// <param name="pixels">Four bytes a pixel: blue, green, red, unused.</param>
    public bool Add(byte[] pixels, TimeSpan at, long most = long.MaxValue)
    {
        if (Changed(pixels) is not { } part)
        {
            return true;
        }

        byte[] packed = Pack(pixels, part);
        long time = Hundredths(at);
        if (_waiting is not null && time - _waitingSince < 2)
        {
            time = _waitingSince + 2; // programs show a shorter time as a tenth of a second
        }

        if (Length + packed.Length + 8 > most)
        {
            return false;
        }

        WriteWaiting(time);
        pixels.CopyTo(_shown);
        (_waiting, _waitingSince) = (packed, time);
        Length += packed.Length + 8;
        Pictures++;
        return true;
    }

    /// <summary>The last picture is shown until <paramref name="at"/>, then the first one comes again.</summary>
    public void Finish(TimeSpan at)
    {
        WriteWaiting(Math.Max(Hundredths(at), _waitingSince + 2));
        _waiting = null;
        _file.WriteByte(0x3B);
        _file.Flush();
    }

    private static long Hundredths(TimeSpan time) => (long)Math.Round(time.TotalMilliseconds / 10);

    private void WriteWaiting(long until)
    {
        if (_waiting is null)
        {
            return;
        }

        var delay = (ushort)Math.Min(ushort.MaxValue, until - _waitingSince);
        _file.Write([0x21, 0xF9, 4, 0b0000_0100, (byte)delay, (byte)(delay >> 8), 0, 0]); // it stays, and the next one is drawn over it
        _file.Write(_waiting);
    }

    private void Write(ReadOnlySpan<byte> bytes)
    {
        _file.Write(bytes);
        Length += bytes.Length;
    }

    /// <summary>The smallest rectangle with every changed pixel; all of the first picture; null when nothing changed.</summary>
    private PixelRect? Changed(ReadOnlySpan<byte> pixels)
    {
        if (_waiting is null)
        {
            return new PixelRect(0, 0, _width, _height);
        }

        ReadOnlySpan<uint> now = MemoryMarshal.Cast<byte, uint>(pixels);
        ReadOnlySpan<uint> before = MemoryMarshal.Cast<byte, uint>(_shown);
        int first = now.CommonPrefixLength(before);
        if (first == now.Length)
        {
            return null;
        }

        int top = first / _width;
        int bottom = _height - 1;
        while (now.Slice(bottom * _width, _width).SequenceEqual(before.Slice(bottom * _width, _width)))
        {
            bottom--;
        }

        int left = _width;
        int right = -1;
        for (int y = top; y <= bottom; y++)
        {
            ReadOnlySpan<uint> a = now.Slice(y * _width, _width);
            ReadOnlySpan<uint> b = before.Slice(y * _width, _width);
            left = Math.Min(left, a[..left].CommonPrefixLength(b));
            int x = _width - 1;
            while (x > right && a[x] == b[x])
            {
                x--;
            }

            right = x;
        }

        return new PixelRect(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>The part as Windows packs it: its place, its colours and its data, as they stand in a GIF with many pictures.</summary>
    private byte[] Pack(byte[] pixels, PixelRect part)
    {
        using var packed = new MemoryStream();
        GCHandle held = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            int start = ((part.Top * _width) + part.Left) * 4;
            int length = (((part.Height - 1) * _width) + part.Width) * 4;
            var picture = BitmapSource.Create(part.Width, part.Height, 96, 96, PixelFormats.Bgr32, null, Marshal.UnsafeAddrOfPinnedArrayElement(pixels, start), length, _width * 4);
            var reduced = new FormatConvertedBitmap(picture, PixelFormats.Indexed8, new BitmapPalette(picture, 256), 0);
            var encoder = new GifBitmapEncoder { Frames = { BitmapFrame.Create(reduced) } };
            encoder.Save(packed);
        }
        finally
        {
            held.Free();
        }

        return PictureOf(packed.GetBuffer().AsSpan(0, (int)packed.Length), part);
    }

    /// <summary>Takes the one picture out of a GIF.</summary>
    public static byte[] PictureOf(ReadOnlySpan<byte> gif, PixelRect part)
    {
        int at = 13;
        ReadOnlySpan<byte> colours = Colours(gif, gif[10], ref at);
        while (gif[at] == 0x21)
        {
            at += 2;
            Skip(gif, ref at);
        }

        if (gif[at] != 0x2C)
        {
            throw new InvalidDataException("Windows packed no picture.");
        }

        byte flags = gif[at + 9];
        at += 10;
        ReadOnlySpan<byte> own = Colours(gif, flags, ref at);
        colours = own.Length > 0 ? own : colours;
        int data = at++;
        Skip(gif, ref at);

        int size = 0;
        while (2 << size < colours.Length / 3)
        {
            size++;
        }

        byte[] picture = new byte[10 + colours.Length + at - data];
        picture[0] = 0x2C;
        BinaryPrimitives.WriteUInt16LittleEndian(picture.AsSpan(1), (ushort)part.Left);
        BinaryPrimitives.WriteUInt16LittleEndian(picture.AsSpan(3), (ushort)part.Top);
        BinaryPrimitives.WriteUInt16LittleEndian(picture.AsSpan(5), (ushort)part.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(picture.AsSpan(7), (ushort)part.Height);
        picture[9] = (byte)(0x80 | (flags & 0x40) | size);
        colours.CopyTo(picture.AsSpan(10));
        gif[data..at].CopyTo(picture.AsSpan(10 + colours.Length));
        return picture;

        static ReadOnlySpan<byte> Colours(ReadOnlySpan<byte> gif, byte flags, ref int at)
        {
            int length = (flags & 0x80) == 0 ? 0 : 3 * (2 << (flags & 7));
            ReadOnlySpan<byte> found = gif.Slice(at, length);
            at += length;
            return found;
        }

        static void Skip(ReadOnlySpan<byte> gif, ref int at)
        {
            while (gif[at] != 0)
            {
                at += gif[at] + 1;
            }

            at++;
        }
    }
}
