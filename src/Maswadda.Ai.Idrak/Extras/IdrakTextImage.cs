using System.Globalization;
using Idrak.Abstraction.Data;
using Idrak.Imaging;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// The system fonts Idrak draws with when no font is chosen: the Arabic-capable Windows faces in a fixed order, loaded
/// once. Shared by the board rasterizer (L2.12/L2.13), the text sticker (S-E2) and the font preview (S-E3).
/// </summary>
internal static class IdrakSystemFonts
{
    private static readonly Lock Gate = new();
    private static IReadOnlyList<IFontFace>? s_faces;

    /// <summary>The loaded faces, primary first (empty when none of the candidates is installed).</summary>
    public static IReadOnlyList<IFontFace> Faces(ILogger? logger = null)
    {
        if (s_faces is not null)
        {
            return s_faces;
        }

        lock (Gate)
        {
            if (s_faces is not null)
            {
                return s_faces;
            }

            string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string[] candidates =
            [
                Path.Combine(fontsDir, "tahoma.ttf"),
                Path.Combine(fontsDir, "arial.ttf"),
                Path.Combine(fontsDir, "segoeui.ttf"),
                Path.Combine(fontsDir, "calibri.ttf"),
                Path.Combine(fontsDir, "DejaVuSans.ttf"),
            ];

            var loaded = new List<IFontFace>();
            foreach (string path in candidates)
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                try
                {
                    IReadOnlyList<IFontFace> faces = FontFiles.Read(path);
                    if (faces.Count > 0)
                    {
                        loaded.Add(faces[0]);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    logger?.LogDebug(ex, "Skipping font file {FontPath}.", path);
                }
            }

            s_faces = loaded;
            return s_faces;
        }
    }
}

/// <summary>
/// Text drawn to a PNG with Idrak's layout (shaping, bidi, wrapping, fallbacks) and coverage rasterizer: the one
/// renderer behind the text sticker (S-E2) and the font sample (S-E3).
/// </summary>
internal static class IdrakTextImage
{
    /// <summary>Lays out and draws <paramref name="text"/>; a null <paramref name="background"/> gives a transparent PNG.</summary>
    public static (byte[] Png, int Width, int Height) Render(
        string text,
        IFontFace font,
        IReadOnlyList<IFontFace> fallbacks,
        float size,
        (float R, float G, float B) ink,
        (float R, float G, float B)? background,
        int maxWidth,
        int padding,
        bool? rightToLeft,
        float lineSpacing = 1.2f)
    {
        int pad = Math.Clamp(padding, 0, 512);
        var style = new TextStyle(font, Math.Clamp(size, 6f, 512f))
        {
            Fallbacks = fallbacks,
            LineSpacing = lineSpacing,
            Language = rightToLeft == true ? "ar" : null,
        };

        float wrap = Math.Max(32, Math.Clamp(maxWidth, 64, 8192) - (2 * pad));
        TextBlock block = TextLayout.Layout(text, style, wrap, TextAlignment.Start, rightToLeft);
        int width = Math.Max(1, (int)Math.Ceiling(block.Width) + (2 * pad));
        int height = Math.Max(1, (int)Math.Ceiling(block.Height) + (2 * pad));

        float[] coverage = new float[width * height];
        TextRenderer.Draw(block, pad, pad, coverage, width, height);

        if (background is not { } bg)
        {
            byte[] rgba = new byte[width * height * 4];
            byte r = ToByte(ink.R), g = ToByte(ink.G), b = ToByte(ink.B);
            for (int i = 0; i < coverage.Length; i++)
            {
                rgba[4 * i] = r;
                rgba[(4 * i) + 1] = g;
                rgba[(4 * i) + 2] = b;
                rgba[(4 * i) + 3] = ToByte(coverage[i]);
            }

            return (TransparentPngCodec.EncodeRgba(width, height, rgba), width, height);
        }

        int plane = width * height;
        float[] pixels = new float[3 * plane];
        for (int i = 0; i < plane; i++)
        {
            float a = Math.Clamp(coverage[i], 0f, 1f);
            pixels[i] = (bg.R * (1 - a)) + (ink.R * a);
            pixels[plane + i] = (bg.G * (1 - a)) + (ink.G * a);
            pixels[(2 * plane) + i] = (bg.B * (1 - a)) + (ink.B * a);
        }

        return (ImageFileFormats.EncoderNamed("png").Encode(new ImageData(pixels, 3, height, width)), width, height);
    }

    /// <summary>Parses #RRGGBB (or #AARRGGBB, alpha ignored) to 0–1 RGB.</summary>
    public static (float R, float G, float B) ParseHex(string? hex, (float R, float G, float B) fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        string digits = hex.Trim().TrimStart('#');
        if (digits.Length == 8)
        {
            digits = digits[2..];
        }

        if (digits.Length != 6 || !uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
        {
            return fallback;
        }

        return (((value >> 16) & 0xFF) / 255f, ((value >> 8) & 0xFF) / 255f, (value & 0xFF) / 255f);
    }

    private static byte ToByte(float value) => (byte)Math.Round(Math.Clamp(value, 0f, 1f) * 255f);
}
