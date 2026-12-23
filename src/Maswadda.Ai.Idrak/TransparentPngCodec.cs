using System.Buffers.Binary;
using System.IO.Compression;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Minimal pure-.NET 8-bit RGBA PNG encoder (color type 6) used for transparent ink cutouts (L2.06)
/// and alpha subject cutouts (L2.08) where <see cref="Idrak.Imaging.ImageData"/> stores RGB/Grey planes.
/// </summary>
internal static class TransparentPngCodec
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] EncodeRgba(int width, int height, ReadOnlySpan<byte> rgbaPixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (rgbaPixels.Length != checked(width * height * 4))
        {
            throw new ArgumentException($"Expected {width * height * 4} RGBA bytes, got {rgbaPixels.Length}.", nameof(rgbaPixels));
        }

        int stride = width * 4;
        byte[] raw = GC.AllocateUninitializedArray<byte>((stride + 1) * height);
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * (stride + 1);
            raw[dstRow] = 0; // Filter None
            rgbaPixels.Slice(y * stride, stride).CopyTo(raw.AsSpan(dstRow + 1));
        }

        using var ms = new MemoryStream(raw.Length / 4 + 128);
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // RGBA
        ihdr[10..].Clear();
        WriteChunk(ms, "IHDR"u8, ihdr);

        using (var compressed = new MemoryStream(raw.Length / 4 + 64))
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            WriteChunk(ms, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        }

        WriteChunk(ms, "IEND"u8, []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, data.Length);
        stream.Write(buf);
        stream.Write(type);
        stream.Write(data);

        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, type);
        crc = UpdateCrc(crc, data);
        BinaryPrimitives.WriteUInt32BigEndian(buf, crc ^ 0xFFFFFFFFu);
        stream.Write(buf);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
